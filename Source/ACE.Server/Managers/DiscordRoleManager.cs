using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;

using Discord;
using Discord.Net;
using Discord.WebSocket;

using log4net;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Discord role tools (owner 2026-12-02), run by the server's own Discord bot (DiscordChatManager):
    /// - players give themselves the Event role with /event join (drop it with /event leave) or the Join/Leave Event buttons;
    /// - admins move people between the active Dev roles and the Retired Dev role on the web portal's Discord Roles page,
    ///   one at a time or many at once (a preview first, then a background job), and post the Join/Leave Event buttons.
    /// Settings: ServerConfig discord_event_role_id, discord_retired_dev_role_id, discord_active_dev_role_ids, discord_role_log_channel.
    /// Listing the server's members needs SERVER MEMBERS INTENT switched on for the bot in the Discord Developer Portal;
    /// the gateway connection itself is unchanged (no new intents are requested).
    /// </summary>
    public static class DiscordRoleManager
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(DiscordRoleManager));

        public const string EventCommandName = "event";

        /// <summary>Up to this many people are read one at a time; more and the whole member list is read once.</summary>
        private const int MaxFetchOneByOne = 10;
        private const int MaxJobsKept = 20;

        /// <summary>Discord's JSON error code for Missing Access (Discord.Net names it DiscordErrorCode.MissingPermissions).</summary>
        private const int MissingAccessCode = 50001;
        private static readonly TimeSpan PlayerCooldown = TimeSpan.FromSeconds(3);

        private const string MembersIntentHelp =
            "Discord won't list the server's members to the bot. In the Discord Developer Portal open the bot's application > Bot > " +
            "Privileged Gateway Intents, switch on SERVER MEMBERS INTENT and save, then try again (no restart needed).";

        private const string DefaultPanelTitle = "ILT Events";
        private const string DefaultPanelText =
            "Press **Join Event** to get the {role} role and be pinged when ILT events start.\n" +
            "Press **Leave Event** to stop the pings. You can also type `/event join` or `/event leave`.";

        private static DiscordSocketClient _client;
        private static readonly object _playerUseLock = new();
        private static readonly Dictionary<ulong, DateTime> _lastPlayerUse = new();   // guarded by _playerUseLock
        private static readonly ConcurrentDictionary<string, RoleJob> _jobs = new();
        private static readonly SemaphoreSlim _jobGate = new(1, 1);
        private static readonly SemaphoreSlim _commandGate = new(1, 1);
        private static volatile bool _eventCommandActive;
        private static volatile string _commandProblem;
        private static volatile bool _commandScopeMissing;   // Discord said Missing Access to /event: show the scope link
        private static volatile string _runningJobId;

        // how the /event syncs went, for FollowEventRoleSetting (guarded by _syncStateLock)
        private static readonly object _syncStateLock = new();
        private static long _syncedEventRoleId = -1;          // the setting the last successful sync worked from (-1 = none yet)
        private static long _failedEventRoleId = -1;          // the setting the last failed sync worked from
        private static DateTime _retrySyncAfterUtc = DateTime.MinValue;
        private static int _syncFailures;                     // failed syncs in a row for _failedEventRoleId
        private static System.Threading.Timer _settingWatch;   // held here so the timer isn't garbage collected

        /// <summary>Hooks the bot's events. DiscordChatManager.Initialize calls this once with the server's bot.</summary>
        public static void Attach(DiscordSocketClient client)
        {
            if (client == null || ReferenceEquals(_client, client))
                return;

            // a new client replaces the old one: stop listening to the old one
            var old = _client;
            if (old != null)
            {
                old.Ready -= OnReady;
                old.SlashCommandExecuted -= OnSlashCommand;
                old.ButtonExecuted -= OnButton;
            }

            _client = client;
            client.Ready += OnReady;
            client.SlashCommandExecuted += OnSlashCommand;
            client.ButtonExecuted += OnButton;

            // /modifylong discord_event_role_id (or a database edit) changes the setting without the portal: follow it
            _settingWatch?.Dispose();
            _settingWatch = new System.Threading.Timer(_ => FollowEventRoleSetting(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }

        /// <summary>Re-syncs /event when discord_event_role_id differs from the value the last successful sync worked from. A failed
        /// sync is tried again after 1, 2, 4 ... up to 30 minutes; one Discord refused (Missing Access) waits for a new value or the
        /// page's Sync /event command button, since retrying can't fix the bot's invite.</summary>
        private static void FollowEventRoleSetting()
        {
            try
            {
                if (TryGetGuild() == null)
                    return;

                var wanted = (long)CurrentSettings().EventRoleId;
                lock (_syncStateLock)
                {
                    if (wanted == _syncedEventRoleId)
                        return;
                    if (wanted == _failedEventRoleId && DateTime.UtcNow < _retrySyncAfterUtc)
                        return;
                }

                _ = Task.Run(() => SyncEventCommandAsync());
            }
            catch (Exception ex)
            {
                log.Warn($"[DiscordRoles] Checking the Event role setting failed: {ex.Message}");
            }
        }

        public static DiscordRoleSettings CurrentSettings() => new(
            ToId(ServerConfig.discord_event_role_id.Value),
            ToId(ServerConfig.discord_retired_dev_role_id.Value),
            DiscordRolePlanner.ParseIdList(ServerConfig.discord_active_dev_role_ids.Value),
            ToId(ServerConfig.discord_role_log_channel.Value));

        // ---------------------------------------------------------------------------------------------------------------
        // The Discord server
        // ---------------------------------------------------------------------------------------------------------------

        private static SocketGuild TryGetGuild()
        {
            var client = _client;
            var serverId = ConfigManager.Config?.Chat?.ServerId ?? 0;
            if (client == null || serverId <= 0 || client.ConnectionState != ConnectionState.Connected)
                return null;

            return client.GetGuild((ulong)serverId);
        }

        private static SocketGuild RequireGuild()
        {
            var guild = TryGetGuild();
            if (guild == null)
                throw new DiscordRolesException(DescribeConnectionProblem());

            return guild;
        }

        private static string DescribeConnectionProblem()
        {
            var chat = ConfigManager.Config?.Chat;
            if (chat == null || string.IsNullOrWhiteSpace(chat.DiscordToken))
                return "The server's Discord bot is off: set Chat.DiscordToken in Config.js and restart the server.";
            if (_client == null)
                return "The server's Discord bot hasn't started. Check the server log.";
            if (_client.ConnectionState != ConnectionState.Connected)
                return $"The server's Discord bot isn't connected right now ({_client.ConnectionState}). Check the server log, then try again.";
            if (chat.ServerId <= 0)
                return "Set Chat.ServerId in Config.js to the ILT Discord server's ID, then restart the server.";

            return $"The bot can't see the Discord server {chat.ServerId} (Chat.ServerId in Config.js). Is the bot in that server?";
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Status and settings (the portal page)
        // ---------------------------------------------------------------------------------------------------------------

        public static DiscordRolesStatusDto GetStatus()
        {
            var settings = CurrentSettings();
            var status = new DiscordRolesStatusDto
            {
                Settings = ToSettingsDto(settings),
                EventCommandActive = _eventCommandActive,
                RunningJobId = _runningJobId,
                AdminCharacters = DiscordRolesAccess.AllowedCharacters.Select(n => "+" + n).ToList(),
                EveryAdminAccount = DiscordRolesAccess.EveryAdminAccount,
            };

            var guild = TryGetGuild();
            if (guild == null)
            {
                status.Problems.Add(DescribeConnectionProblem());
                return status;
            }

            status.Connected = true;
            status.GuildId = IdText(guild.Id);
            status.GuildName = guild.Name;

            var me = guild.CurrentUser;
            status.BotName = me == null ? _client?.CurrentUser?.Username : me.Nickname ?? me.Username;
            status.BotCanManageRoles = me != null && me.GuildPermissions.ManageRoles;

            foreach (var role in guild.Roles.Where(r => !r.IsEveryone).OrderByDescending(r => r.Position))
            {
                status.Roles.Add(new DiscordRoleInfoDto
                {
                    Id = IdText(role.Id),
                    Name = role.Name,
                    Color = role.Color.RawValue == 0 ? null : "#" + role.Color.RawValue.ToString("x6", CultureInfo.InvariantCulture),
                    Position = role.Position,
                    Managed = role.IsManaged,
                    BotCanAssign = status.BotCanManageRoles && !role.IsManaged && BotRanksAbove(guild, role),
                    RiskyPermissions = DiscordRolePlanner.RiskyPermissionNames(role.Permissions.RawValue).ToList(),
                    Administrator = IsAdministratorRole(role),
                });
            }

            foreach (var channel in guild.Channels.OrderBy(c => c.Position))
            {
                // text and announcement channels; voice channels' chats and threads aren't offered
                if (channel is not ITextChannel || channel is IVoiceChannel || channel is IThreadChannel)
                    continue;

                status.Channels.Add(new DiscordChannelInfoDto { Id = IdText(channel.Id), Name = channel.Name });
            }

            var auditId = ToId(ConfigManager.Config?.Chat?.AdminAuditId ?? 0);
            status.AuditChannelName = auditId == 0 ? null : guild.GetTextChannel(auditId)?.Name;

            status.Problems.AddRange(FindProblems(guild, settings));

            var commandProblem = _commandProblem;
            if (commandProblem != null)
            {
                status.Problems.Add(commandProblem);
                if (_commandScopeMissing)
                    status.CommandsScopeUrl = CommandsScopeUrl();
            }

            return status;
        }

        private static List<string> FindProblems(SocketGuild guild, DiscordRoleSettings settings)
        {
            var problems = new List<string>();
            var me = guild.CurrentUser;
            if (me == null)
            {
                problems.Add("The bot's own membership in the Discord server hasn't loaded yet. Refresh in a moment.");
                return problems;
            }

            var botRole = BotRoleName(me);
            if (!me.GuildPermissions.ManageRoles)
                problems.Add($"The bot needs the Manage Roles permission. In Discord: Server Settings > Roles > {botRole} > Permissions, switch on Manage Roles.");

            void CheckRole(ulong roleId, string what)
            {
                if (roleId == 0)
                    return;

                var role = guild.GetRole(roleId);
                if (role == null)
                    problems.Add($"The {what} (ID {roleId}) no longer exists in Discord. Pick it again under Settings.");
                else if (role.IsManaged)
                    problems.Add($"The {what} ({role.Name}) belongs to a bot or an integration, so nobody can hand it out. Pick another under Settings.");
                else if (!BotRanksAbove(guild, role))
                    problems.Add($"The bot can't hand out the {what} ({role.Name}): its highest role has to be above it. In Discord: Server Settings > Roles, drag {botRole} above {role.Name}.");
            }

            CheckRole(settings.EventRoleId, "Event role");
            CheckRole(settings.RetiredRoleId, "Retired Dev role");
            foreach (var activeRoleId in settings.ActiveRoleIds)
                CheckRole(activeRoleId, "active Dev role");

            var eventRole = settings.EventRoleId == 0 ? null : guild.GetRole(settings.EventRoleId);
            if (eventRole != null)
            {
                if (IsDevOrRetiredRole(settings, eventRole.Id))
                    problems.Add($"The Event role ({eventRole.Name}) is also a Dev or Retired Dev role, so /event and the buttons won't hand it out. Pick a role of its own under Settings.");

                var risky = DiscordRolePlanner.RiskyPermissionNames(eventRole.Permissions.RawValue);
                if (risky.Count > 0)
                    problems.Add($"The Event role ({eventRole.Name}) carries moderator permissions ({string.Join(", ", risky)}), so /event and the buttons won't hand it out. Take them off in Discord.");

                var riskyChannels = DiscordRolePlanner.RiskyChannelAllows(ChannelAllows(guild, eventRole.Id));
                if (riskyChannels.Count > 0)
                    problems.Add($"Channel permissions give the Event role ({eventRole.Name}) moderator permissions: {DiscordRolePlanner.JoinWithLimit(riskyChannels, 300)}. " +
                                 "/event and the buttons won't hand it out until those are taken off (the channel's settings > Permissions).");
            }

            if (settings.LogChannelId != 0 && guild.GetTextChannel(settings.LogChannelId) == null)
                problems.Add("The log channel picked under Settings no longer exists. Pick another one.");

            return problems;
        }

        public static async Task<DiscordRolesStatusDto> SaveSettingsAsync(DiscordRoleSettingsDto dto, string accountName)
        {
            var guild = RequireGuild();
            if (dto == null)
                throw new DiscordRolesException("No settings were sent.");

            var settings = new DiscordRoleSettings(
                ParseId(dto.EventRoleId),
                ParseId(dto.RetiredDevRoleId),
                ParseIds(dto.ActiveDevRoleIds),
                ParseId(dto.LogChannelId));

            var allows = ChannelAllowsByRole(guild);
            var roles = guild.Roles.ToDictionary(
                r => r.Id,
                r => new DiscordRoleFacts(r.Id, r.Name, r.IsEveryone, r.IsManaged, r.Permissions.RawValue,
                    allows.TryGetValue(r.Id, out var roleAllows) ? roleAllows : null));

            var errors = DiscordRolePlanner.ValidateSettings(settings, roles);
            if (settings.LogChannelId != 0 && guild.GetTextChannel(settings.LogChannelId) == null)
                errors.Add("The log channel isn't a text channel in the Discord server.");
            if (errors.Count > 0)
                throw new DiscordRolesException(string.Join(" ", errors));

            ServerConfig.SetValue(nameof(ServerConfig.discord_event_role_id), (long)settings.EventRoleId);
            ServerConfig.SetValue(nameof(ServerConfig.discord_retired_dev_role_id), (long)settings.RetiredRoleId);
            ServerConfig.SetValue(nameof(ServerConfig.discord_active_dev_role_ids), DiscordRolePlanner.FormatIdList(settings.ActiveRoleIds));
            ServerConfig.SetValue(nameof(ServerConfig.discord_role_log_channel), (long)settings.LogChannelId);

            // write them to the database now rather than at the next 5-minute pass (SaveNow writes every queued setting), then
            // check each of the four really went in
            string[] savedKeys =
            {
                nameof(ServerConfig.discord_event_role_id), nameof(ServerConfig.discord_retired_dev_role_id),
                nameof(ServerConfig.discord_active_dev_role_ids), nameof(ServerConfig.discord_role_log_channel),
            };
            await Task.Run(() => ServerConfig.SaveNow(nameof(ServerConfig.discord_role_log_channel))).ConfigureAwait(false);
            var unsaved = savedKeys.Where(ServerConfig.IsPendingSave).ToList();
            if (unsaved.Count > 0)
                log.Warn($"[DiscordRoles] Settings changed but not written to the database yet ({string.Join(", ", unsaved)}); the next property pass writes them.");

            var activeNames = settings.ActiveRoleIds.Count == 0 ? "none" : string.Join(", ", settings.ActiveRoleIds.Select(r => RoleName(guild, r)));
            var logChannel = settings.LogChannelId == 0 ? "the admin audit channel" : "#" + (guild.GetTextChannel(settings.LogChannelId)?.Name ?? IdText(settings.LogChannelId));
            var summary = $"Event role: {NameOrNone(guild, settings.EventRoleId)}. Retired Dev role: {NameOrNone(guild, settings.RetiredRoleId)}. " +
                          $"Active Dev roles: {activeNames}. Log channel: {logChannel}.";
            log.Info($"[DiscordRoles] {accountName} changed the settings. {summary}");

            await SyncEventCommandAsync().ConfigureAwait(false);
            await PostLogAsync(guild, $"Discord Roles: {accountName} (web portal) changed the settings. {summary}").ConfigureAwait(false);

            return GetStatus();
        }

        // ---------------------------------------------------------------------------------------------------------------
        // /event and the Join/Leave Event buttons (players)
        // ---------------------------------------------------------------------------------------------------------------

        private static Task OnReady()
        {
            _ = Task.Run(() => SyncEventCommandAsync());
            return Task.CompletedTask;
        }

        private enum SyncOutcome { Done, Refused, Failed }

        /// <summary>Registers /event while an Event role is picked, and removes it when none is.</summary>
        public static async Task SyncEventCommandAsync()
        {
            await _commandGate.WaitAsync().ConfigureAwait(false);
            long attempted = -1;
            try
            {
                var guild = TryGetGuild();
                if (guild == null)
                    return;

                var eventRoleId = CurrentSettings().EventRoleId;
                attempted = (long)eventRoleId;

                if (eventRoleId != 0)
                {
                    // creating a command with a name that already exists replaces it
                    await guild.CreateApplicationCommandAsync(BuildEventCommand()).ConfigureAwait(false);
                    _eventCommandActive = true;
                    log.Info($"[DiscordRoles] /{EventCommandName} is registered in {guild.Name}.");
                }
                else
                {
                    var commands = await guild.GetApplicationCommandsAsync().ConfigureAwait(false);
                    foreach (var command in commands.Where(c => c.Name == EventCommandName))
                        await command.DeleteAsync().ConfigureAwait(false);

                    _eventCommandActive = false;
                }

                _commandProblem = null;
                _commandScopeMissing = false;
                NoteSync(attempted, SyncOutcome.Done);
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.Forbidden && (int?)ex.DiscordCode == MissingAccessCode)
            {
                _commandScopeMissing = true;
                _commandProblem = "Discord wouldn't let the bot add the /event command (Missing Access): the bot was invited without the " +
                                  "applications.commands scope. Open the link below, pick the ILT server, then press Sync /event command.";
                NoteSync(attempted, SyncOutcome.Refused);
                log.Warn($"[DiscordRoles] /{EventCommandName} refused by Discord: {ex.Message}");
            }
            catch (Exception ex)
            {
                // anything else, a 403 from something in between included: tried again with the backoff
                _commandProblem = $"Couldn't update the /event command: {ex.Message}";
                _commandScopeMissing = false;
                NoteSync(attempted, SyncOutcome.Failed);
                log.Error($"[DiscordRoles] /{EventCommandName} update failed", ex);
            }
            finally
            {
                _commandGate.Release();
            }
        }

        /// <summary>Remembers how a sync went: done = nothing more to do for that setting; refused = wait for a new value or the
        /// button; failed (anything else, likely passing) = try again after 1, 2, 4 ... up to 30 minutes.</summary>
        private static void NoteSync(long eventRoleId, SyncOutcome outcome)
        {
            if (eventRoleId < 0)
                return;   // stopped before reading the setting: the next minute tries again

            lock (_syncStateLock)
            {
                if (outcome == SyncOutcome.Done)
                {
                    _syncedEventRoleId = eventRoleId;
                    _failedEventRoleId = -1;
                    _syncFailures = 0;
                    _retrySyncAfterUtc = DateTime.MinValue;
                    return;
                }

                if (_failedEventRoleId != eventRoleId)
                    _syncFailures = 0;

                // a failed call may still have reached Discord, so what is registered now is unknown: the next sync of any
                // value (even the last one that worked) has to really run
                _syncedEventRoleId = -1;
                _failedEventRoleId = eventRoleId;
                _syncFailures = Math.Min(_syncFailures + 1, 6);
                _retrySyncAfterUtc = outcome == SyncOutcome.Refused
                    ? DateTime.MaxValue
                    : DateTime.UtcNow + TimeSpan.FromMinutes(Math.Min(30, 1 << (_syncFailures - 1)));
            }
        }

        private static SlashCommandProperties BuildEventCommand() =>
            new SlashCommandBuilder()
                .WithName(EventCommandName)
                .WithDescription("Get or drop the Event role (pinged when ILT events start)")
                .AddOption("join", ApplicationCommandOptionType.SubCommand, "Get the Event role so you're pinged when ILT events start")
                .AddOption("leave", ApplicationCommandOptionType.SubCommand, "Drop the Event role")
                .Build();

        private static Task OnSlashCommand(SocketSlashCommand command)
        {
            if (command.CommandName != EventCommandName)
                return Task.CompletedTask;

            var subcommand = command.Data.Options.FirstOrDefault()?.Name;
            var join = !string.Equals(subcommand, "leave", StringComparison.OrdinalIgnoreCase);
            _ = Task.Run(() => SetEventRoleAsync(command, join));
            return Task.CompletedTask;
        }

        private static Task OnButton(SocketMessageComponent component)
        {
            if (!DiscordRolePlanner.TryParseEventButton(component.Data.CustomId, out var join, out var postRoleId))
                return Task.CompletedTask;

            _ = Task.Run(() => SetEventRoleAsync(component, join, postRoleId));
            return Task.CompletedTask;
        }

        /// <param name="postRoleId">For the Join/Leave buttons: the Event role the post was made for (0 = a post without one).
        /// Null for /event.</param>
        private static async Task SetEventRoleAsync(SocketInteraction interaction, bool join, ulong? postRoleId = null)
        {
            try
            {
                if (!TryStartPlayerUse(interaction.User.Id))
                {
                    await interaction.RespondAsync("One moment - try again in a few seconds.", ephemeral: true).ConfigureAwait(false);
                    return;
                }

                await interaction.DeferAsync(ephemeral: true).ConfigureAwait(false);
                var reply = await ChangeEventRoleAsync(interaction, join, postRoleId).ConfigureAwait(false);
                await interaction.FollowupAsync(reply, ephemeral: true, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log.Error($"[DiscordRoles] Event role change for {interaction.User?.Username} failed", ex);
                try
                {
                    const string sorry = "Something went wrong changing your Event role. Please try again later, or let staff know.";
                    if (interaction.HasResponded)
                        await interaction.FollowupAsync(sorry, ephemeral: true).ConfigureAwait(false);
                    else
                        await interaction.RespondAsync(sorry, ephemeral: true).ConfigureAwait(false);
                }
                catch (Exception replyEx)
                {
                    log.Warn($"[DiscordRoles] Couldn't tell {interaction.User?.Username} the change failed: {replyEx.Message}");
                }
            }
        }

        private static async Task<string> ChangeEventRoleAsync(SocketInteraction interaction, bool join, ulong? postRoleId)
        {
            var guild = TryGetGuild();
            if (guild == null || interaction.GuildId != guild.Id || interaction.User is not SocketGuildUser member)
                return "The Event role can only be changed inside the ILT Discord server.";

            var settings = CurrentSettings();

            // a Join/Leave post made for an earlier Event role: never give or take a role other than the one it was made for,
            // and never the old one either (a button ID is not proof of anything): point to the current way in
            if (postRoleId.HasValue && postRoleId.Value != settings.EventRoleId)
            {
                log.Info($"[DiscordRoles] {member.Username} pressed {(join ? "Join" : "Leave")} on an out-of-date Event post (role {postRoleId.Value}).");
                return "This post is out of date: the Event role has changed. Use /event join or /event leave, or the newest Join/Leave " +
                       "Event post. If you still have the old event role, ask staff to take it off.";
            }

            var role = settings.EventRoleId == 0 ? null : guild.GetRole(settings.EventRoleId);
            var problem = EventRoleProblem(guild, role, joining: join);
            if (problem != null)
            {
                log.Warn($"[DiscordRoles] Event role not changed for {member.Username}: {problem}");
                return "The Event role isn't available right now. Please let staff know.";
            }

            var has = member.Roles.Any(r => r.Id == role.Id);
            if (join && has)
                return $"You already have the {role.Name} role.";
            if (!join && !has)
                return $"You don't have the {role.Name} role, so there's nothing to drop.";

            if (join)
            {
                await member.AddRoleAsync(role.Id, Reason("Asked for it (/event join or the Join Event button)")).ConfigureAwait(false);
                return $"You now have the {role.Name} role - you'll be pinged when ILT events start. Use /event leave to drop it.";
            }

            await member.RemoveRoleAsync(role.Id, Reason("Asked to drop it (/event leave or the Leave Event button)")).ConfigureAwait(false);
            return $"Dropped the {role.Name} role. You won't be pinged for events anymore.";
        }

        /// <summary>
        /// Why players can't get (joining) or drop (leaving) the Event role right now, or null when they can. The safety checks
        /// only stop joining: a role that became unsafe must still be easy to drop.
        /// </summary>
        private static string EventRoleProblem(SocketGuild guild, SocketRole role, bool joining = true)
        {
            if (role == null)
                return CurrentSettings().EventRoleId == 0 ? "no Event role is picked" : "the Event role no longer exists";
            if (role.IsManaged || role.IsEveryone)
                return $"{role.Name} can't be handed out";

            if (joining)
            {
                // the portal refuses these when saving, but /modifylong (or a later change in Discord) can bring them about
                if (IsDevOrRetiredRole(CurrentSettings(), role.Id))
                    return $"{role.Name} is also a Dev or Retired Dev role";

                var risky = DiscordRolePlanner.RiskyPermissionNames(role.Permissions.RawValue);
                if (risky.Count > 0)
                    return $"{role.Name} carries moderator permissions ({string.Join(", ", risky)})";

                // a channel overwrite gives the role its permissions in that channel just the same
                var riskyChannels = DiscordRolePlanner.RiskyChannelAllows(ChannelAllows(guild, role.Id));
                if (riskyChannels.Count > 0)
                    return $"channel permissions give {role.Name} moderator permissions ({string.Join(", ", riskyChannels)})";
            }

            var me = guild.CurrentUser;
            if (me == null || !me.GuildPermissions.ManageRoles)
                return "the bot is missing the Manage Roles permission";
            if (!BotRanksAbove(guild, role))
                return $"the bot's highest role isn't above {role.Name}";

            return null;
        }

        private static bool IsDevOrRetiredRole(DiscordRoleSettings settings, ulong roleId) =>
            roleId != 0 && (roleId == settings.RetiredRoleId || settings.ActiveRoleIds.Contains(roleId));

        /// <summary>The per-player cooldown. Check and stamp happen under one lock, so two clicks at once can't both get in.</summary>
        private static bool TryStartPlayerUse(ulong userId)
        {
            lock (_playerUseLock)
            {
                var now = DateTime.UtcNow;
                if (_lastPlayerUse.TryGetValue(userId, out var last) && now - last < PlayerCooldown)
                    return false;

                _lastPlayerUse[userId] = now;

                if (_lastPlayerUse.Count > 5000)
                {
                    foreach (var stale in _lastPlayerUse.Where(p => now - p.Value > TimeSpan.FromMinutes(5)).Select(p => p.Key).ToList())
                        _lastPlayerUse.Remove(stale);
                }

                return true;
            }
        }

        /// <summary>Posts the Join/Leave Event buttons in a channel. The buttons keep working across restarts.</summary>
        public static async Task<DiscordEventPanelResult> PostEventPanelAsync(DiscordEventPanelRequest request, string accountName)
        {
            var guild = RequireGuild();
            var settings = CurrentSettings();
            var role = settings.EventRoleId == 0 ? null : guild.GetRole(settings.EventRoleId);
            if (role == null)
                throw new DiscordRolesException("Pick the Event role under Settings first.");

            var problem = EventRoleProblem(guild, role);
            if (problem != null)
                throw new DiscordRolesException($"The buttons wouldn't work yet: {problem}.");

            var channelId = ParseId(request?.ChannelId);
            var channel = channelId == 0 ? null : guild.GetTextChannel(channelId);
            if (channel == null)
                throw new DiscordRolesException("Pick a text channel for the buttons.");

            var permissions = guild.CurrentUser.GetPermissions(channel);
            if (!permissions.ViewChannel || !permissions.SendMessages || !permissions.EmbedLinks)
                throw new DiscordRolesException($"The bot needs View Channel, Send Messages and Embed Links in #{channel.Name}.");

            var title = string.IsNullOrWhiteSpace(request.Title) ? DefaultPanelTitle : request.Title.Trim();
            var text = string.IsNullOrWhiteSpace(request.Description) ? DefaultPanelText : request.Description.Trim();
            if (title.Length > EmbedBuilder.MaxTitleLength)
                throw new DiscordRolesException($"The title can be at most {EmbedBuilder.MaxTitleLength} characters.");

            // measured after {role} is filled in: each one becomes the role's mention, which is longer
            var description = text.Replace("{role}", role.Mention);
            if (description.Length > EmbedBuilder.MaxDescriptionLength)
                throw new DiscordRolesException($"The text can be at most {EmbedBuilder.MaxDescriptionLength.ToString("N0", CultureInfo.InvariantCulture)} " +
                                                "characters once each {role} is filled in. Shorten it.");

            var embed = new EmbedBuilder()
                .WithTitle(title)
                .WithDescription(description)
                .WithColor(role.Color.RawValue != 0 ? role.Color : new Color(46, 125, 50))
                .Build();

            var buttons = new ComponentBuilder()
                .WithButton("Join Event", DiscordRolePlanner.EventButtonId(true, role.Id), ButtonStyle.Success)
                .WithButton("Leave Event", DiscordRolePlanner.EventButtonId(false, role.Id), ButtonStyle.Secondary)
                .Build();

            var message = await channel.SendMessageAsync(embed: embed, components: buttons, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            var url = $"https://discord.com/channels/{guild.Id}/{channel.Id}/{message.Id}";

            log.Info($"[DiscordRoles] {accountName} posted the Join/Leave Event buttons in #{channel.Name}: {url}");
            await PostLogAsync(guild, $"Discord Roles: {accountName} (web portal) posted the Join/Leave Event buttons in #{channel.Name}: {url}").ConfigureAwait(false);

            return new DiscordEventPanelResult { MessageUrl = url };
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Members, previews and changes (the portal page)
        // ---------------------------------------------------------------------------------------------------------------

        public static async Task<DiscordRosterDto> GetRosterAsync()
        {
            var guild = RequireGuild();
            var settings = CurrentSettings();
            var members = (await FetchAllMembersAsync(guild).ConfigureAwait(false)).Select(ToMemberInfo).ToList();

            List<DiscordMemberDto> Pick(Func<DiscordMemberInfo, bool> filter) => members
                .Where(m => !m.IsBot && filter(m))
                .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(ToMemberDto)
                .ToList();

            return new DiscordRosterDto
            {
                Active = Pick(m => settings.ActiveRoleIds.Any(m.HasRole)),
                Retired = Pick(m => m.HasRole(settings.RetiredRoleId)),
                EventCount = members.Count(m => m.HasRole(settings.EventRoleId)),
                MemberCount = members.Count,
                FetchedAt = DateTime.UtcNow,
            };
        }

        /// <summary>Finds members by username or nickname (as Discord's member search does), or one member by ID.</summary>
        public static async Task<List<DiscordMemberDto>> SearchMembersAsync(string query)
        {
            var guild = RequireGuild();
            var text = (query ?? "").Trim().TrimStart('@').Trim();
            if (text.Length == 0)
                return new List<DiscordMemberDto>();
            if (text.Length > 100)
                text = text.Substring(0, 100);

            // only a real ID or a mention; "2024" is someone's name and goes to the name search
            if (DiscordRolePlanner.TryParseSnowflake(text, out var userId))
            {
                var user = await _client.Rest.GetGuildUserAsync(guild.Id, userId).ConfigureAwait(false);
                if (user != null)
                    return new List<DiscordMemberDto> { ToMemberDto(ToMemberInfo(user)) };

                // a mention means that ID and nothing else; a bare number can also be someone's username
                if (text.StartsWith("<", StringComparison.Ordinal))
                    return new List<DiscordMemberDto>();
            }

            try
            {
                var users = await ((IGuild)guild).SearchUsersAsync(text, 25).ConfigureAwait(false);
                return users.Select(u => ToMemberDto(ToMemberInfo(u))).ToList();
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.Forbidden)
            {
                throw new DiscordRolesException(MembersIntentHelp);
            }
        }

        /// <summary>What a change would do, without doing it.</summary>
        public static async Task<DiscordPreviewDto> PreviewAsync(DiscordRoleChangeRequest request)
        {
            var guild = RequireGuild();
            var plan = PrepareRequest(guild, request);
            var preview = new DiscordPreviewDto
            {
                Action = DiscordRolePlanner.ActionKey(plan.Action),
            };

            // one reading of the roles being given: the warnings shown and the key checked at the start always agree
            var risks = ReadGivenRoleRisks(guild, plan);
            preview.Warnings = WarningsFor(risks);

            var targetIds = new List<ulong>();
            Dictionary<ulong, IGuildUser> members = null;

            if (request.AllEventMembers || request.AllWithRole || !string.IsNullOrWhiteSpace(request.Lookup))
            {
                var all = await FetchAllMembersAsync(guild).ConfigureAwait(false);
                members = new Dictionary<ulong, IGuildUser>();
                foreach (var user in all)
                    members[user.Id] = user;

                var infos = all.Select(ToMemberInfo).ToList();

                if (request.AllEventMembers)
                    targetIds.AddRange(infos.Where(m => m.HasRole(plan.Settings.EventRoleId)).Select(m => m.Id));
                if (request.AllWithRole)
                    targetIds.AddRange(infos.Where(m => m.HasRole(plan.RoleId)).Select(m => m.Id));

                if (!string.IsNullOrWhiteSpace(request.Lookup))
                {
                    var lookup = DiscordRolePlanner.ResolveLookup(request.Lookup, infos);
                    if (lookup.TooLong)
                        throw new DiscordRolesException($"That list is longer than {DiscordRolePlanner.MaxLookupLength.ToString("N0", CultureInfo.InvariantCulture)} characters. Split it into smaller lists.");

                    targetIds.AddRange(lookup.UserIds);
                    preview.NotFound.AddRange(lookup.NotFound);
                    foreach (var ambiguous in lookup.Ambiguous)
                    {
                        preview.Ambiguous.Add(new DiscordAmbiguousDto
                        {
                            Text = ambiguous.Text,
                            Matches = ambiguous.Matches.Select(matchId => ToMemberInfo(members[matchId]).Label).ToList(),
                        });
                    }
                }
            }

            targetIds.AddRange(ParseIds(request.UserIds));
            targetIds = targetIds.Distinct().ToList();
            if (targetIds.Count > DiscordRolePlanner.MaxUsersPerRequest)
                throw new DiscordRolesException($"That's {targetIds.Count} people; one change can name at most {DiscordRolePlanner.MaxUsersPerRequest}.");

            members ??= await FetchMembersAsync(guild, targetIds).ConfigureAwait(false);

            foreach (var targetId in targetIds)
            {
                if (!members.TryGetValue(targetId, out var user))
                {
                    preview.NotFound.Add(IdText(targetId));
                    continue;
                }

                var member = ToMemberInfo(user);
                var change = DiscordRolePlanner.Plan(plan.Action, member, plan.Settings, plan.RoleId);
                if (change == null)
                {
                    preview.Unchanged.Add(Note(member, member.IsBot ? DiscordRolePlanner.BotReason : DiscordRolePlanner.UnchangedReason(plan.Action)));
                    continue;
                }

                preview.Changes.Add(new DiscordPlannedChangeDto
                {
                    UserId = IdText(member.Id),
                    Name = member.Label,
                    Add = change.Add.Select(r => RoleName(guild, r)).ToList(),
                    Remove = change.Remove.Select(r => RoleName(guild, r)).ToList(),
                });
            }

            preview.UserIds = preview.Changes.Select(c => c.UserId).ToList();

            // the people who would really change are the reviewed set: the change has to start with exactly them
            preview.PlanKey = ConfirmKey(plan, risks, ParseIds(preview.UserIds));
            return preview;
        }

        /// <summary>Starts a change in the background; poll GetJob for its progress. One change runs at a time.</summary>
        public static DiscordRoleJobDto StartJob(DiscordRoleChangeRequest request, string accountName)
        {
            var guild = RequireGuild();
            var plan = PrepareRequest(guild, request);
            var userIds = ParseIds(request.UserIds);
            if (userIds.Count == 0)
                throw new DiscordRolesException("No one to change.");
            if (userIds.Count > DiscordRolePlanner.MaxUsersPerRequest)
                throw new DiscordRolesException($"That's {userIds.Count} people; one change can name at most {DiscordRolePlanner.MaxUsersPerRequest}.");

            if (string.IsNullOrEmpty(request.PlanKey))
                throw new DiscordRolesException("Preview the change first.");
            var risks = ReadGivenRoleRisks(guild, plan);
            if (request.PlanKey != ConfirmKey(plan, risks, userIds))
                throw new DiscordRolesException("This isn't the change the preview showed any more: the roles it gives or takes, their moderator " +
                                                "permissions, or the people changed. Preview it again.");

            if (!_jobGate.Wait(0))
                throw new DiscordRolesException("Another role change is still running. Wait for it to finish, then try again.", busy: true);

            RoleJob job;
            try
            {
                job = new RoleJob(plan.Action, accountName, userIds.Count);
                _jobs[job.Id] = job;
                _runningJobId = job.Id;
                ForgetOldJobs();
            }
            catch
            {
                _jobGate.Release();
                throw;
            }

            log.Info($"[DiscordRoles] {accountName} started '{DiscordRolePlanner.ActionKey(plan.Action)}' for {userIds.Count} member(s) (job {job.Id}).");

            _ = Task.Run(async () =>
            {
                string summary = null;
                try
                {
                    summary = await RunJobAsync(job, plan, userIds, RiskText(risks)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    log.Error($"[DiscordRoles] Job {job.Id} stopped", ex);
                    job.Finish(ex is DiscordRolesException ? ex.Message : $"Stopped: {ex.Message}");
                }
                finally
                {
                    _runningJobId = null;
                    _jobGate.Release();
                }

                // after the gate is open again: a slow or stuck log post never holds up the next change
                var logGuild = TryGetGuild();
                if (summary != null && logGuild != null)
                    await PostLogAsync(logGuild, summary).ConfigureAwait(false);
            });

            return job.Snapshot();
        }

        public static DiscordRoleJobDto GetJob(string id) =>
            !string.IsNullOrEmpty(id) && _jobs.TryGetValue(id, out var job) ? job.Snapshot() : null;

        /// <summary>Makes the changes and returns the summary for the log channel (posted by the caller).</summary>
        /// <param name="confirmedRisks">RiskText of the roles being given when the change was confirmed.</param>
        private static async Task<string> RunJobAsync(RoleJob job, PreparedChange plan, List<ulong> userIds, string confirmedRisks)
        {
            var guild = RequireGuild();
            var members = await FetchMembersAsync(guild, userIds).ConfigureAwait(false);
            var reason = $"Web portal Discord Roles: {DiscordRolePlanner.ActionKey(plan.Action)} by {job.StartedBy}";
            string stopped = null;

            for (var i = 0; i < userIds.Count; i++)
            {
                var userId = userIds[i];
                if (!members.TryGetValue(userId, out var user))
                {
                    job.RecordFailed(IdText(userId), IdText(userId), "not in the Discord server");
                    continue;
                }

                var member = ToMemberInfo(user);
                var change = DiscordRolePlanner.Plan(plan.Action, member, plan.Settings, plan.RoleId);
                if (change == null)
                {
                    job.RecordUnchanged(IdText(userId), member.Label, member.IsBot ? DiscordRolePlanner.BotReason : DiscordRolePlanner.UnchangedReason(plan.Action));
                    continue;
                }

                // a role being given picked up (or lost) moderator permissions while this ran: the admin confirmed something
                // else, so stop before giving it to anyone else (what was given stays given and is listed)
                if (change.Add.Count > 0 && RiskText(ReadGivenRoleRisks(guild, plan)) != confirmedRisks)
                {
                    stopped = "A role this change gives had its moderator permissions changed while it ran, so it stopped. " +
                              "Preview it again to finish.";
                    for (var j = i; j < userIds.Count; j++)
                    {
                        var leftId = userIds[j];
                        var leftName = members.TryGetValue(leftId, out var leftUser) ? ToMemberInfo(leftUser).Label : IdText(leftId);
                        job.RecordFailed(IdText(leftId), leftName, "not changed: the change stopped before them");
                    }

                    break;
                }

                // the calls that went through, so a member who fails halfway is reported as such
                var completed = new List<string>();
                try
                {
                    // add before taking away: if Discord stops halfway, someone keeps both roles rather than losing both
                    foreach (var roleId in change.Add)
                    {
                        await user.AddRoleAsync(roleId, Reason(reason)).ConfigureAwait(false);
                        completed.Add("added " + RoleName(guild, roleId));
                    }

                    foreach (var roleId in change.Remove)
                    {
                        await user.RemoveRoleAsync(roleId, Reason(reason)).ConfigureAwait(false);
                        completed.Add("removed " + RoleName(guild, roleId));
                    }

                    job.RecordChanged(IdText(userId), member.Label, DescribeChange(guild, change));
                }
                catch (HttpException ex)
                {
                    job.RecordFailed(IdText(userId), member.Label, DescribePartialFailure(completed, DescribeFailure(ex)));
                }
                catch (Exception ex)
                {
                    job.RecordFailed(IdText(userId), member.Label, DescribePartialFailure(completed, ex.Message));
                }
            }

            job.Finish(stopped);

            var result = job.Snapshot();
            log.Info($"[DiscordRoles] Job {result.Id} ({result.Action}) by {result.StartedBy}: {result.Changed.Count} changed, {result.Unchanged.Count} already right, {result.Failed.Count} failed.");

            return DiscordRolePlanner.BuildJobSummary(
                result.StartedBy,
                plan.Action,
                RoleSummary(guild, plan),
                result.Changed.Select(e => e.Name).ToList(),
                result.Unchanged.Count,
                result.Failed.Select(e => $"{e.Name} ({e.Detail})").ToList());
        }

        private sealed class PreparedChange
        {
            public DiscordRoleAction Action { get; init; }
            public DiscordRoleSettings Settings { get; init; }

            /// <summary>The Dev role for Activate, the role for AddRole / RemoveRole; 0 otherwise.</summary>
            public ulong RoleId { get; init; }
        }

        private static PreparedChange PrepareRequest(SocketGuild guild, DiscordRoleChangeRequest request)
        {
            if (request == null)
                throw new DiscordRolesException("Nothing to change.");
            if (!DiscordRolePlanner.TryParseAction(request.Action, out var action))
                throw new DiscordRolesException($"Unknown action '{request.Action}'.");

            var settings = CurrentSettings();
            ulong roleId = 0;
            if (action is DiscordRoleAction.Activate or DiscordRoleAction.AddRole or DiscordRoleAction.RemoveRole)
            {
                roleId = ParseId(request.RoleId);
                if (roleId == 0 && action == DiscordRoleAction.Activate)
                    roleId = settings.ActiveRoleIds.FirstOrDefault();
            }

            var problem = DiscordRolePlanner.CheckSettingsForAction(action, settings, roleId);
            if (problem != null)
                throw new DiscordRolesException(problem);

            if (request.AllEventMembers && action != DiscordRoleAction.RemoveEvent)
                throw new DiscordRolesException("\"Everyone with the Event role\" only goes with removing the Event role.");
            if (request.AllWithRole && action != DiscordRoleAction.RemoveRole)
                throw new DiscordRolesException("\"Everyone who has it\" only goes with taking a role away.");

            CheckBotCanManage(guild, DiscordRolePlanner.RolesTouched(action, settings, roleId));

            // giving someone Administrator from a web page is one stolen password away from losing the Discord server: do that
            // in Discord itself. This covers every role the action gives (retiring gives the Retired Dev role). Taking such a
            // role away is fine.
            foreach (var givenId in DiscordRolePlanner.RolesGiven(action, settings, roleId))
            {
                var role = guild.GetRole(givenId);
                if (role == null || !IsAdministratorRole(role))
                    continue;

                if (action == DiscordRoleAction.Retire)
                    throw new DiscordRolesException($"The Retired Dev role ({role.Name}) carries the Administrator permission, so the portal won't give it. Take Administrator off it in Discord, or pick another Retired Dev role under Settings.");
                throw new DiscordRolesException($"{role.Name} carries the Administrator permission, so it can't be given from the portal. Give it in Discord itself.");
            }

            return new PreparedChange { Action = action, Settings = settings, RoleId = roleId };
        }

        /// <summary>The moderator permissions one role being given carries, read once (see ReadGivenRoleRisks).</summary>
        private sealed class GivenRoleRisk
        {
            public ulong Id { get; init; }
            public string Name { get; init; }

            /// <summary>On the role itself.</summary>
            public IReadOnlyList<string> Permissions { get; init; }

            /// <summary>Through channel overwrites, as "#name in Category (Manage Messages, ...)" for the warnings.</summary>
            public IReadOnlyList<string> Channels { get; init; }

            /// <summary>The same by channel ID, for the key (two channels can share a name).</summary>
            public IReadOnlyList<string> ChannelKeys { get; init; }
        }

        /// <summary>Reads the moderator permissions of every role the change gives, once, in role ID order.</summary>
        private static List<GivenRoleRisk> ReadGivenRoleRisks(SocketGuild guild, PreparedChange plan)
        {
            var risks = new List<GivenRoleRisk>();
            foreach (var givenId in DiscordRolePlanner.RolesGiven(plan.Action, plan.Settings, plan.RoleId).OrderBy(id => id))
            {
                var role = guild.GetRole(givenId);
                if (role == null)
                    continue;

                var allows = ChannelAllows(guild, givenId);
                risks.Add(new GivenRoleRisk
                {
                    Id = givenId,
                    Name = role.Name,
                    Permissions = DiscordRolePlanner.RiskyPermissionNames(role.Permissions.RawValue),
                    Channels = DiscordRolePlanner.RiskyChannelAllows(allows),
                    ChannelKeys = DiscordRolePlanner.RiskyChannelAllowKeys(allows),
                });
            }

            return risks;
        }

        /// <summary>The moderator permissions of the roles being given, as one comparable text (role and channel IDs, sorted).</summary>
        private static string RiskText(IReadOnlyList<GivenRoleRisk> risks) =>
            string.Join("\n", risks.SelectMany(risk =>
                risk.Permissions.Select(name => $"{risk.Id}:{name}").Concat(risk.ChannelKeys.Select(channel => $"{risk.Id}:#{channel}"))));

        /// <summary>
        /// What the preview showed, as a key: the roles the change gives and takes (DiscordRolePlanner.PlanKey), the moderator
        /// permissions each given role carries (on the role or through a channel, by ID), and the people who would really change
        /// (the preview's UserIds; people it would leave alone are not part of it). Starting the change compares it, so a confirmed
        /// preview never runs with other roles, other people, or without a warning a fresh preview would show.
        /// </summary>
        private static string ConfirmKey(PreparedChange plan, IReadOnlyList<GivenRoleRisk> risks, IEnumerable<ulong> userIds)
        {
            var key = DiscordRolePlanner.PlanKey(plan.Action, plan.Settings, plan.RoleId);
            var people = string.Join(",", userIds.Distinct().OrderBy(id => id));
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(RiskText(risks) + "\npeople:" + people)));
            return $"{key} !{digest.Substring(0, 16)}";
        }

        /// <summary>What channel overwrites allow one role.</summary>
        private static List<DiscordChannelAllow> ChannelAllows(SocketGuild guild, ulong roleId) =>
            ChannelAllowsByRole(guild, roleId).TryGetValue(roleId, out var allows) ? allows : new List<DiscordChannelAllow>();

        /// <summary>What channel overwrites allow each role (or just onlyRoleId): permissions a role's own bits don't show.</summary>
        private static Dictionary<ulong, List<DiscordChannelAllow>> ChannelAllowsByRole(SocketGuild guild, ulong onlyRoleId = 0)
        {
            var result = new Dictionary<ulong, List<DiscordChannelAllow>>();
            foreach (var channel in guild.Channels)
            {
                foreach (var overwrite in channel.PermissionOverwrites)
                {
                    if (overwrite.TargetType != PermissionTarget.Role || overwrite.Permissions.AllowValue == 0)
                        continue;
                    if (onlyRoleId != 0 && overwrite.TargetId != onlyRoleId)
                        continue;

                    if (!result.TryGetValue(overwrite.TargetId, out var list))
                        result[overwrite.TargetId] = list = new List<DiscordChannelAllow>();

                    var category = channel is INestedChannel nested && nested.CategoryId is ulong categoryId ? guild.GetChannel(categoryId)?.Name : null;
                    list.Add(new DiscordChannelAllow(channel.Name, overwrite.Permissions.AllowValue, channel.Id, category));
                }
            }

            return result;
        }

        /// <summary>
        /// Whether the bot's highest role ranks above this role, in Discord's order (position, then the older role on a tie);
        /// the server owner outranks every role. Only then can the bot give it or take it away.
        /// </summary>
        private static bool BotRanksAbove(SocketGuild guild, SocketRole role)
        {
            var me = guild.CurrentUser;
            if (me == null || role == null)
                return false;
            if (guild.OwnerId == me.Id)
                return true;

            var top = me.Roles.OrderByDescending(r => r.Position).ThenBy(r => r.Id).FirstOrDefault();
            return top != null && top.Id != role.Id && DiscordRolePlanner.RanksAbove(top.Position, top.Id, role.Position, role.Id);
        }

        private static bool IsAdministratorRole(SocketRole role) =>
            (role.Permissions.RawValue & DiscordRolePlanner.AdministratorPermission) != 0;

        /// <summary>What the admin should know before confirming: a role being given carries moderator permissions.</summary>
        private static List<string> WarningsFor(IReadOnlyList<GivenRoleRisk> risks)
        {
            var warnings = new List<string>();
            foreach (var risk in risks)
            {
                if (risk.Permissions.Count > 0)
                    warnings.Add($"{risk.Name} carries moderator permissions ({string.Join(", ", risk.Permissions)}): everyone listed below would get them.");
                if (risk.Channels.Count > 0)
                    warnings.Add($"Channel permissions give {risk.Name} moderator permissions in {DiscordRolePlanner.JoinWithLimit(risk.Channels, 300)}: everyone listed below would get them there.");
            }

            return warnings;
        }

        private static void CheckBotCanManage(SocketGuild guild, IEnumerable<ulong> roleIds)
        {
            var me = guild.CurrentUser;
            if (me == null)
                throw new DiscordRolesException("The bot's own membership in the Discord server hasn't loaded yet. Try again in a moment.");
            if (!me.GuildPermissions.ManageRoles)
                throw new DiscordRolesException($"The bot needs the Manage Roles permission. In Discord: Server Settings > Roles > {BotRoleName(me)} > Permissions, switch on Manage Roles.");

            foreach (var roleId in roleIds)
            {
                var role = guild.GetRole(roleId);
                if (role == null)
                    throw new DiscordRolesException($"The role with ID {roleId} no longer exists in Discord. Refresh the page and pick it again (under Settings if it's one of the roles set there).");
                if (role.IsEveryone)
                    throw new DiscordRolesException("@everyone isn't a role anyone can be given or lose.");
                if (role.IsManaged)
                    throw new DiscordRolesException($"{role.Name} can't be handed out by anyone (it belongs to a bot or an integration).");
                if (!BotRanksAbove(guild, role))
                    throw new DiscordRolesException($"The bot can't hand out {role.Name}: its highest role has to be above it. In Discord: Server Settings > Roles, drag {BotRoleName(me)} above {role.Name}.");
            }
        }

        private static async Task<IReadOnlyCollection<IGuildUser>> FetchAllMembersAsync(SocketGuild guild)
        {
            try
            {
                // always Discord's REST API, never the gateway cache: without the members intent, role changes (even the bot's own)
                // don't reach the cache, so it can hold old roles
                var restGuild = await _client.Rest.GetGuildAsync(guild.Id).ConfigureAwait(false)
                    ?? throw new DiscordRolesException("Discord didn't return the server's details. Try again in a moment.");
                var users = await restGuild.GetUsersAsync().FlattenAsync().ConfigureAwait(false);
                return users.Cast<IGuildUser>().ToList();
            }
            catch (HttpException ex) when (ex.HttpCode == HttpStatusCode.Forbidden)
            {
                throw new DiscordRolesException(MembersIntentHelp);
            }
        }

        /// <summary>Reads these members fresh from Discord (the gateway cache may hold old roles). Missing = not in the server.</summary>
        private static async Task<Dictionary<ulong, IGuildUser>> FetchMembersAsync(SocketGuild guild, IReadOnlyCollection<ulong> userIds)
        {
            var result = new Dictionary<ulong, IGuildUser>();
            if (userIds.Count > MaxFetchOneByOne)
            {
                var wanted = new HashSet<ulong>(userIds);
                foreach (var user in await FetchAllMembersAsync(guild).ConfigureAwait(false))
                {
                    if (wanted.Contains(user.Id))
                        result[user.Id] = user;
                }

                return result;
            }

            foreach (var userId in userIds)
            {
                var user = await _client.Rest.GetGuildUserAsync(guild.Id, userId).ConfigureAwait(false);
                if (user != null)
                    result[userId] = user;
            }

            return result;
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The record of changes
        // ---------------------------------------------------------------------------------------------------------------

        private static async Task PostLogAsync(SocketGuild guild, string text)
        {
            try
            {
                var channelId = CurrentSettings().LogChannelId;
                if (channelId == 0)
                    channelId = ToId(ConfigManager.Config?.Chat?.AdminAuditId ?? 0);
                if (channelId == 0)
                    return;

                var channel = guild.GetTextChannel(channelId);
                if (channel == null)
                {
                    log.Warn($"[DiscordRoles] Log channel {channelId} not found; not posted: {text}");
                    return;
                }

                if (text.Length > 2000)
                    text = text.Substring(0, 2000);

                await channel.SendMessageAsync(text, allowedMentions: AllowedMentions.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log.Warn($"[DiscordRoles] Couldn't post to the log channel: {ex.Message}");
            }
        }

        private static string RoleSummary(SocketGuild guild, PreparedChange plan) => plan.Action switch
        {
            DiscordRoleAction.Retire =>
                $"{string.Join(", ", plan.Settings.ActiveRoleIds.Select(r => RoleName(guild, r)))} -> {RoleName(guild, plan.Settings.RetiredRoleId)}",
            DiscordRoleAction.Activate => plan.Settings.RetiredRoleId == 0
                ? $"-> {RoleName(guild, plan.RoleId)}"
                : $"{RoleName(guild, plan.Settings.RetiredRoleId)} -> {RoleName(guild, plan.RoleId)}",
            DiscordRoleAction.RemoveEvent => RoleName(guild, plan.Settings.EventRoleId),
            DiscordRoleAction.AddRole => "+" + RoleName(guild, plan.RoleId),
            DiscordRoleAction.RemoveRole => "-" + RoleName(guild, plan.RoleId),
            _ => "",
        };

        private static string DescribeChange(SocketGuild guild, DiscordRoleChange change)
        {
            var parts = new List<string>();
            if (change.Remove.Count > 0)
                parts.Add("removed " + string.Join(", ", change.Remove.Select(r => RoleName(guild, r))));
            if (change.Add.Count > 0)
                parts.Add("added " + string.Join(", ", change.Add.Select(r => RoleName(guild, r))));
            return string.Join("; ", parts);
        }

        /// <summary>A failure after some of the member's role calls went through: says which, so the admin knows the member is
        /// half changed (e.g. holds both Retired Dev and a Dev role) and that running the change again finishes it.</summary>
        private static string DescribePartialFailure(List<string> completed, string error) =>
            completed.Count == 0
                ? error
                : $"{string.Join(", ", completed)}, then failed: {error}. Run the change again to finish it.";

        private static string DescribeFailure(HttpException ex) => ex.HttpCode switch
        {
            HttpStatusCode.NotFound => "not in the Discord server any more",
            HttpStatusCode.Forbidden => "Discord refused: check the bot's highest role is above these roles",
            _ => $"Discord error {(int)ex.HttpCode}: {ex.Reason ?? ex.Message}",
        };

        // ---------------------------------------------------------------------------------------------------------------
        // Jobs
        // ---------------------------------------------------------------------------------------------------------------

        private sealed class RoleJob
        {
            private readonly object _lock = new();
            private readonly DiscordRoleJobDto _state;

            public RoleJob(DiscordRoleAction action, string startedBy, int total)
            {
                _state = new DiscordRoleJobDto
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Action = DiscordRolePlanner.ActionKey(action),
                    Status = "running",
                    Total = total,
                    StartedBy = startedBy,
                    StartedAt = DateTime.UtcNow,
                };
            }

            public string Id => _state.Id;
            public string StartedBy => _state.StartedBy;
            public DateTime StartedAt => _state.StartedAt;

            public bool IsRunning
            {
                get
                {
                    lock (_lock)
                        return _state.Status == "running";
                }
            }

            public void RecordChanged(string userId, string name, string detail) => Record(_state.Changed, userId, name, detail);
            public void RecordUnchanged(string userId, string name, string detail) => Record(_state.Unchanged, userId, name, detail);
            public void RecordFailed(string userId, string name, string detail) => Record(_state.Failed, userId, name, detail);

            private void Record(List<DiscordJobEntryDto> list, string userId, string name, string detail)
            {
                lock (_lock)
                {
                    list.Add(new DiscordJobEntryDto { UserId = userId, Name = name, Detail = detail });
                    _state.Done++;
                }
            }

            public void Finish(string error = null)
            {
                lock (_lock)
                {
                    if (_state.Status != "running")
                        return;

                    _state.Status = error == null ? "finished" : "failed";
                    _state.Error = error;
                    _state.FinishedAt = DateTime.UtcNow;
                }
            }

            public DiscordRoleJobDto Snapshot()
            {
                lock (_lock)
                {
                    return new DiscordRoleJobDto
                    {
                        Id = _state.Id,
                        Action = _state.Action,
                        Status = _state.Status,
                        Total = _state.Total,
                        Done = _state.Done,
                        Changed = _state.Changed.ToList(),
                        Unchanged = _state.Unchanged.ToList(),
                        Failed = _state.Failed.ToList(),
                        StartedBy = _state.StartedBy,
                        StartedAt = _state.StartedAt,
                        FinishedAt = _state.FinishedAt,
                        Error = _state.Error,
                    };
                }
            }
        }

        private static void ForgetOldJobs()
        {
            if (_jobs.Count <= MaxJobsKept)
                return;

            foreach (var old in _jobs.Values.Where(j => !j.IsRunning).OrderBy(j => j.StartedAt).Take(_jobs.Count - MaxJobsKept).ToList())
                _jobs.TryRemove(old.Id, out _);
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Small helpers
        // ---------------------------------------------------------------------------------------------------------------

        private static ulong ToId(long value) => value > 0 ? (ulong)value : 0;

        private static string IdText(ulong id) => id.ToString(CultureInfo.InvariantCulture);

        private static ulong ParseId(string text) => DiscordRolePlanner.TryParseId(text, out var id) ? id : 0;

        private static List<ulong> ParseIds(IEnumerable<string> texts) =>
            (texts ?? Enumerable.Empty<string>()).Select(ParseId).Where(id => id != 0).Distinct().ToList();

        private static RequestOptions Reason(string text) =>
            new() { AuditLogReason = text.Length > 500 ? text.Substring(0, 500) : text };

        private static string RoleName(SocketGuild guild, ulong roleId) => guild.GetRole(roleId)?.Name ?? IdText(roleId);

        private static string NameOrNone(SocketGuild guild, ulong roleId) => roleId == 0 ? "none" : RoleName(guild, roleId);

        private static string BotRoleName(SocketGuildUser me) =>
            me.Roles.Where(r => !r.IsEveryone).OrderByDescending(r => r.Position).FirstOrDefault()?.Name ?? "the bot's role";

        /// <summary>Re-authorizing with only the applications.commands scope leaves the bot's permissions alone.</summary>
        private static string CommandsScopeUrl()
        {
            // the bot user's ID is its application's ID (true for every bot made since 2016)
            var applicationId = _client?.CurrentUser?.Id ?? 0;
            return applicationId == 0 ? null : $"https://discord.com/oauth2/authorize?client_id={applicationId}&scope=applications.commands";
        }

        private static DiscordMemberInfo ToMemberInfo(IGuildUser user) =>
            new(user.Id, user.Username, user.GlobalName, user.Nickname, user.IsBot, user.RoleIds);

        private static DiscordMemberDto ToMemberDto(DiscordMemberInfo member) => new()
        {
            Id = IdText(member.Id),
            Username = member.Username,
            DisplayName = member.DisplayName,
            Label = member.Label,
            IsBot = member.IsBot,
            RoleIds = member.RoleIds.Select(IdText).ToList(),
        };

        private static DiscordMemberNoteDto Note(DiscordMemberInfo member, string reason) => new()
        {
            UserId = IdText(member.Id),
            Name = member.Label,
            Reason = reason,
        };

        private static DiscordRoleSettingsDto ToSettingsDto(DiscordRoleSettings settings) => new()
        {
            EventRoleId = IdText(settings.EventRoleId),
            RetiredDevRoleId = IdText(settings.RetiredRoleId),
            ActiveDevRoleIds = settings.ActiveRoleIds.Select(IdText).ToList(),
            LogChannelId = IdText(settings.LogChannelId),
        };
    }
}
