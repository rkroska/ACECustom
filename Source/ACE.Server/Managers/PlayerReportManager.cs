using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;

using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;

using log4net;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Player Reports (owner 2026-12-11): once a day the server's Discord bot (DiscordChatManager) reads what players wrote in a
    /// few Discord channels (default #general, #feedback and #in-game-general, with their open threads), Claude turns it into
    /// action items ranked most critical first, and the report is kept for the web portal's Player Reports page (admins only).
    /// Admins can also make one at any time with Run now.
    /// Settings: ServerConfig player_reports_*. The Claude API key: Config.js Anthropic.ApiKey, or ANTHROPIC_API_KEY.
    /// Reading message text needs MESSAGE CONTENT INTENT switched on for the bot in the Discord Developer Portal (it is on for
    /// ILT's bot as of 2026-12-11). The gateway connection itself is unchanged: messages are read through Discord's REST API.
    /// </summary>
    public static class PlayerReportManager
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(PlayerReportManager));

        public const string TriggerDaily = "daily";
        public const string TriggerManual = "manual";

        public static readonly IReadOnlyList<string> SuggestedModels = new[] { "claude-sonnet-5-5", "claude-opus-5-5", "claude-haiku-5-5", "claude-fable-5-2" };

        public const int MinChars = 20_000;
        public const int MaxChars = 2_000_000;
        public const int MaxWindowHours = 72;
        public const int MaxChannels = 20;

        /// <summary>At most this many messages are read from one channel or thread.</summary>
        private const int MaxMessagesPerChannel = 5000;
        /// <summary>Open threads read per channel (the busiest Discord forum has far fewer open at once).</summary>
        private const int MaxThreadsPerChannel = 50;
        /// <summary>People looked up to see whether they are staff; the rest count as players.</summary>
        private const int MaxMemberLookups = 300;
        /// <summary>Room for Claude's answer and, on models that think by default, its thinking.</summary>
        private const int MaxOutputTokens = 32000;
        private const int ReportsListed = 90;
        private const int MaxDailyTries = 3;
        private static readonly TimeSpan DailyRetryWait = TimeSpan.FromMinutes(30);

        private const string ApiKeyHelp =
            "No Claude API key is set. Put an Anthropic API key in Config.js (\"Anthropic\": { \"ApiKey\": \"...\" }) or in the " +
            "ANTHROPIC_API_KEY environment variable, then restart the server.";

        private static readonly Regex ModelName = new(@"^[a-z0-9][a-z0-9.\-]{2,63}$", RegexOptions.CultureInvariant);

        private static DiscordSocketClient _client;
        private static System.Threading.Timer _scheduleTimer;   // held here so the timer isn't garbage collected
        private static readonly SemaphoreSlim _runGate = new(1, 1);

        // the report being made and how the daily ones went (guarded by _stateLock)
        private static readonly object _stateLock = new();
        private static DateTime? _runningSinceUtc;
        private static string _runningFor;
        private static string _runningStep;
        private static string _lastError;
        private static DateTime? _lastErrorUtc;
        private static DateTime? _lastDailyUtc;          // null = not read from the database yet; DateTime.MinValue = never
        private static DateTime _failedSlotUtc;          // the daily slot the failures below are for
        private static int _slotFailures;
        private static DateTime _retryDailyAfterUtc;

        private sealed record ReportSettings(bool Enabled, IReadOnlyList<string> Channels, int HourUtc, int WindowHours, string Model, int MaxChars, int KeepDays);

        private static ReportSettings CurrentSettings() => new(
            ServerConfig.player_reports_enabled.Value,
            PlayerReportBuilder.ParseChannelList(ServerConfig.player_reports_channels.Value),
            (int)Math.Clamp(ServerConfig.player_reports_hour_utc.Value, 0, 23),
            (int)Math.Clamp(ServerConfig.player_reports_window_hours.Value, 1, MaxWindowHours),
            string.IsNullOrWhiteSpace(ServerConfig.player_reports_model.Value) ? SuggestedModels[0] : ServerConfig.player_reports_model.Value.Trim(),
            (int)Math.Clamp(ServerConfig.player_reports_max_chars.Value, MinChars, MaxChars),
            (int)Math.Clamp(ServerConfig.player_reports_keep_days.Value, 0, 3650));

        /// <summary>DiscordChatManager.Initialize calls this once with the server's bot. Starts the daily check.</summary>
        public static void Attach(DiscordSocketClient client)
        {
            if (client == null || ReferenceEquals(_client, client))
                return;

            _client = client;
            _scheduleTimer?.Dispose();
            _scheduleTimer = new System.Threading.Timer(_ => CheckSchedule(), null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5));
        }

        /// <summary>The Claude API key and where it came from; null when there is none.</summary>
        private static string ApiKey(out string source)
        {
            var key = ConfigManager.Config?.Anthropic?.ApiKey?.Trim();
            if (!string.IsNullOrEmpty(key))
            {
                source = "Config.js";
                return key;
            }

            key = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")?.Trim();
            source = string.IsNullOrEmpty(key) ? null : "the ANTHROPIC_API_KEY environment variable";
            return string.IsNullOrEmpty(key) ? null : key;
        }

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

        /// <summary>Text, announcement and forum channels (not voice channels' chats, threads or categories).</summary>
        private static bool IsReportChannel(SocketGuildChannel channel) =>
            (channel is SocketTextChannel && channel is not SocketVoiceChannel && channel is not SocketThreadChannel) ||
            channel is SocketForumChannel;

        /// <summary>The setting's entries as channels (an id first, then a name), and the entries that match none.</summary>
        private static (List<SocketGuildChannel> Found, List<string> Missing) ResolveChannels(SocketGuild guild, IReadOnlyList<string> entries)
        {
            var candidates = guild.Channels.Where(IsReportChannel).ToList();
            var found = new List<SocketGuildChannel>();
            var missing = new List<string>();
            foreach (var entry in entries)
            {
                SocketGuildChannel match = null;
                if (ulong.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                    match = candidates.FirstOrDefault(c => c.Id == id);
                match ??= candidates
                    .Where(c => string.Equals(c.Name, entry, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(c => c.Position)
                    .FirstOrDefault();

                if (match == null)
                    missing.Add(entry);
                else if (!found.Contains(match))
                    found.Add(match);
            }

            return (found, missing);
        }

        private static bool CanRead(SocketGuild guild, SocketGuildChannel channel)
        {
            var me = guild.CurrentUser;
            if (me == null)
                return false;

            var permissions = me.GetPermissions(channel);
            return permissions.ViewChannel && permissions.ReadMessageHistory;
        }

        /// <summary>Roles that make someone ILT staff for the report: a role with Administrator, Manage Server, Manage Messages,
        /// Kick Members or Ban Members, and the active Dev roles set on the Discord Roles page.</summary>
        private static HashSet<ulong> StaffRoleIds(SocketGuild guild)
        {
            var ids = new HashSet<ulong>(DiscordRolePlanner.ParseIdList(ServerConfig.discord_active_dev_role_ids.Value));
            foreach (var role in guild.Roles)
            {
                if (role.IsEveryone || role.IsManaged)
                    continue;

                var p = role.Permissions;
                if (p.Administrator || p.ManageGuild || p.ManageMessages || p.KickMembers || p.BanMembers)
                    ids.Add(role.Id);
            }

            return ids;
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The page
        // ---------------------------------------------------------------------------------------------------------------

        public static PlayerReportsStatusDto GetStatus()
        {
            var settings = CurrentSettings();
            var apiKeySet = ApiKey(out var apiKeySource) != null;
            var status = new PlayerReportsStatusDto
            {
                Settings = new PlayerReportSettingsDto
                {
                    Enabled = settings.Enabled,
                    Channels = settings.Channels.ToList(),
                    HourUtc = settings.HourUtc,
                    WindowHours = settings.WindowHours,
                    Model = settings.Model,
                    MaxChars = settings.MaxChars,
                },
                ApiKeySet = apiKeySet,
                ApiKeySource = apiKeySource,
                SuggestedModels = SuggestedModels.ToList(),
                KeepDays = settings.KeepDays,
                MinChars = MinChars,
                MaxChars = MaxChars,
                MaxWindowHours = MaxWindowHours,
            };

            lock (_stateLock)
            {
                status.Running = _runningSinceUtc != null;
                status.RunningSinceUtc = _runningSinceUtc;
                status.RunningFor = _runningFor;
                status.RunningStep = _runningStep;
                status.LastError = _lastError;
                status.LastErrorUtc = _lastErrorUtc;
            }

            var lastDaily = LastDailyUtc();
            if (lastDaily != null && lastDaily.Value != DateTime.MinValue)
                status.LastDailyUtc = lastDaily;
            if (settings.Enabled && lastDaily != null)
                status.NextRunUtc = PlayerReportBuilder.NextDueUtc(DateTime.UtcNow, settings.HourUtc, lastDaily.Value);

            if (!status.ApiKeySet)
                status.Problems.Add(ApiKeyHelp);

            var guild = TryGetGuild();
            if (guild == null)
            {
                status.Problems.Add(DescribeConnectionProblem());
                return status;
            }

            status.Connected = true;
            status.GuildName = guild.Name;

            var (found, missing) = ResolveChannels(guild, settings.Channels);
            status.MissingChannels = missing;
            foreach (var channel in guild.Channels.Where(IsReportChannel).OrderBy(c => CategoryPosition(c)).ThenBy(c => c.Position))
            {
                status.Channels.Add(new PlayerReportChannelOptionDto
                {
                    Id = channel.Id.ToString(CultureInfo.InvariantCulture),
                    Name = channel.Name,
                    Category = (channel as INestedChannel)?.CategoryId is ulong categoryId ? guild.GetCategoryChannel(categoryId)?.Name : null,
                    Forum = channel is SocketForumChannel,
                    CanRead = CanRead(guild, channel),
                    Selected = found.Contains(channel),
                });
            }

            foreach (var channel in found.Where(c => !CanRead(guild, c)))
                status.Problems.Add($"The bot can't read #{channel.Name}: in Discord, give its role View Channel and Read Message History there.");
            if (missing.Count > 0)
            {
                var names = string.Join(", ", missing.Select(m => $"\"{m}\""));
                status.Problems.Add($"No channel matches {names}. Pick the channels under Settings.");
            }
            if (found.Count == 0)
                status.Problems.Add("None of the report's channels were found. Pick them under Settings.");

            return status;
        }

        private static int CategoryPosition(SocketGuildChannel channel) =>
            channel is INestedChannel nested && nested.CategoryId is ulong categoryId && channel.Guild.GetCategoryChannel(categoryId) is { } category
                ? category.Position
                : -1;

        public static List<PlayerReportListItemDto> ListReports() => PlayerReportStore.List(ReportsListed);

        public static PlayerReportDto GetReport(long id) => PlayerReportStore.Load(id);

        public static async Task<PlayerReportsStatusDto> SaveSettingsAsync(PlayerReportSettingsDto dto, string accountName)
        {
            if (dto == null)
                throw new PlayerReportsException("No settings were sent.");

            var errors = new List<string>();
            if (dto.HourUtc < 0 || dto.HourUtc > 23)
                errors.Add("The hour must be 0 to 23 (UTC).");
            if (dto.WindowHours < 1 || dto.WindowHours > MaxWindowHours)
                errors.Add($"Each report reads 1 to {MaxWindowHours} hours of messages.");
            if (dto.MaxChars < MinChars || dto.MaxChars > MaxChars)
                errors.Add($"The size limit must be {MinChars.ToString("N0", CultureInfo.InvariantCulture)} to {MaxChars.ToString("N0", CultureInfo.InvariantCulture)} characters.");

            var model = (dto.Model ?? "").Trim();
            if (!ModelName.IsMatch(model))
                errors.Add("Pick a Claude model (for example claude-sonnet-5-5).");

            var channels = PlayerReportBuilder.ParseChannelList(string.Join(",", (dto.Channels ?? new List<string>()).Select(c => (c ?? "").Replace(',', ' '))));
            if (channels.Count == 0)
                errors.Add("Pick at least one channel.");
            if (channels.Count > MaxChannels)
                errors.Add($"Pick at most {MaxChannels} channels.");

            if (errors.Count > 0)
                throw new PlayerReportsException(string.Join(" ", errors));

            var set = ServerConfig.SetValue(nameof(ServerConfig.player_reports_enabled), dto.Enabled)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_channels), string.Join(",", channels))
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_hour_utc), (long)dto.HourUtc)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_window_hours), (long)dto.WindowHours)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_model), model)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_max_chars), (long)dto.MaxChars);
            if (!set)
                throw new PlayerReportsException("The server refused one of the settings. Check the server log.");

            // write them to the database now rather than at the next 5-minute pass
            var saved = await Task.Run(() => ServerConfig.SaveAllNow(
                nameof(ServerConfig.player_reports_enabled), nameof(ServerConfig.player_reports_channels),
                nameof(ServerConfig.player_reports_hour_utc), nameof(ServerConfig.player_reports_window_hours),
                nameof(ServerConfig.player_reports_model), nameof(ServerConfig.player_reports_max_chars))).ConfigureAwait(false);
            if (!saved)
                log.Warn("[PlayerReports] Settings changed, but writing them to the database couldn't be confirmed yet; the next property pass writes any that are left.");

            lock (_stateLock)
            {
                // new settings deserve a fresh try at today's report
                _slotFailures = 0;
                _retryDailyAfterUtc = DateTime.MinValue;
            }

            log.Info($"[PlayerReports] {accountName} changed the settings: daily report {(dto.Enabled ? "on" : "off")} at {dto.HourUtc:00}:00 UTC, " +
                     $"{dto.WindowHours} hours of messages from {string.Join(", ", channels)}, model {model}, at most {dto.MaxChars} characters.");
            return GetStatus();
        }

        /// <summary>Run now: starts a report in the background. The page follows it through the status.</summary>
        public static PlayerReportsStatusDto Start(string accountName)
        {
            if (TryGetGuild() == null)
                throw new PlayerReportsException(DescribeConnectionProblem());
            if (ApiKey(out _) == null)
                throw new PlayerReportsException(ApiKeyHelp);
            if (!_runGate.Wait(0))
                throw new PlayerReportsException("A report is being made right now. It shows up here when it's done.", busy: true);

            try
            {
                MarkRunning(accountName);
                _ = Task.Run(() => RunHeldAsync(TriggerManual, accountName, default));
            }
            catch
            {
                ClearRunning();
                _runGate.Release();
                throw;
            }

            return GetStatus();
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The daily report
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>When the last daily report was made (DateTime.MinValue = never); null when the database couldn't say.</summary>
        private static DateTime? LastDailyUtc()
        {
            lock (_stateLock)
            {
                if (_lastDailyUtc != null)
                    return _lastDailyUtc;
            }

            try
            {
                var last = PlayerReportStore.LastCreatedUtc(TriggerDaily) ?? DateTime.MinValue;
                lock (_stateLock)
                {
                    _lastDailyUtc ??= last;
                    return _lastDailyUtc;
                }
            }
            catch (Exception ex)
            {
                log.Warn($"[PlayerReports] Couldn't read when the last daily report was made: {ex.GetBaseException().Message}");
                return null;
            }
        }

        /// <summary>Every 5 minutes: makes the daily report once its time has come, at most once per day, trying again after 30
        /// minutes when it failed (three tries a day).</summary>
        private static void CheckSchedule()
        {
            try
            {
                var settings = CurrentSettings();
                if (!settings.Enabled || ApiKey(out _) == null || TryGetGuild() == null)
                    return;

                var lastDaily = LastDailyUtc();
                if (lastDaily == null)
                    return;   // the database couldn't say: never risk a second report for the same day

                var now = DateTime.UtcNow;
                var slot = PlayerReportBuilder.LastSlotUtc(now, settings.HourUtc);
                if (lastDaily.Value >= slot)
                    return;

                lock (_stateLock)
                {
                    if (_failedSlotUtc == slot && (_slotFailures >= MaxDailyTries || now < _retryDailyAfterUtc))
                        return;
                }

                if (!_runGate.Wait(0))
                    return;   // a report is being made right now

                try
                {
                    MarkRunning("the daily report");
                    _ = Task.Run(() => RunHeldAsync(TriggerDaily, null, slot));
                }
                catch
                {
                    ClearRunning();
                    _runGate.Release();
                    throw;
                }
            }
            catch (Exception ex)
            {
                log.Warn($"[PlayerReports] Checking whether the daily report is due failed: {ex.Message}");
            }
        }

        private static void MarkRunning(string runningFor)
        {
            lock (_stateLock)
            {
                _runningSinceUtc = DateTime.UtcNow;
                _runningFor = runningFor;
                _runningStep = "Starting";
            }
        }

        private static void SetStep(string step)
        {
            lock (_stateLock)
                _runningStep = step;
        }

        private static void ClearRunning()
        {
            lock (_stateLock)
            {
                _runningSinceUtc = null;
                _runningFor = null;
                _runningStep = null;
            }
        }

        /// <summary>Makes and saves one report. The caller holds _runGate; this releases it.</summary>
        private static async Task RunHeldAsync(string trigger, string requestedBy, DateTime slotUtc)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                var report = await MakeReportAsync(trigger, requestedBy).ConfigureAwait(false);
                report.Seconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);

                SetStep("Saving the report");
                var keepDays = CurrentSettings().KeepDays;
                var id = await Task.Run(() =>
                {
                    var newId = PlayerReportStore.Save(report);
                    try
                    {
                        var pruned = PlayerReportStore.Prune(keepDays);
                        if (pruned > 0)
                            log.Info($"[PlayerReports] Deleted {pruned} report(s) older than {keepDays} days.");
                    }
                    catch (Exception ex)
                    {
                        log.Warn($"[PlayerReports] Deleting old reports failed: {ex.GetBaseException().Message}");
                    }

                    return newId;
                }).ConfigureAwait(false);

                lock (_stateLock)
                {
                    _lastError = null;
                    _lastErrorUtc = null;
                    if (trigger == TriggerDaily)
                    {
                        _lastDailyUtc = report.CreatedUtc;
                        _slotFailures = 0;
                    }
                }

                log.Info($"[PlayerReports] Report {id} ({trigger}{(requestedBy == null ? "" : ", " + requestedBy)}): {report.Items.Count} action item(s) " +
                         $"from {report.MessagesSent} of {report.MessagesRead} message(s), {report.InputTokens} input and {report.OutputTokens} output tokens, " +
                         $"{report.Seconds:0.#} s.");
            }
            catch (Exception ex)
            {
                var message = ex is PlayerReportsException or ClaudeApiException
                    ? ex.Message
                    : $"Something went wrong making the report: {ex.GetBaseException().Message}";
                if (ex is PlayerReportsException or ClaudeApiException)
                    log.Warn($"[PlayerReports] The {trigger} report failed: {message}");
                else
                    log.Error($"[PlayerReports] The {trigger} report failed", ex);

                lock (_stateLock)
                {
                    _lastError = message;
                    _lastErrorUtc = DateTime.UtcNow;
                    if (trigger == TriggerDaily)
                    {
                        if (_failedSlotUtc != slotUtc)
                        {
                            _failedSlotUtc = slotUtc;
                            _slotFailures = 0;
                        }

                        _slotFailures++;
                        _retryDailyAfterUtc = DateTime.UtcNow + DailyRetryWait;
                    }
                }
            }
            finally
            {
                ClearRunning();
                _runGate.Release();
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Making a report
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>A message read from Discord, before it is cleaned: where it is and what it is.</summary>
        private sealed record RawMessage(IMessage Message, ulong ChannelId, string Place, PlayerReportChannelDto Channel);

        private static async Task<PlayerReportDto> MakeReportAsync(string trigger, string requestedBy)
        {
            var guild = TryGetGuild() ?? throw new PlayerReportsException(DescribeConnectionProblem());
            var apiKey = ApiKey(out _) ?? throw new PlayerReportsException(ApiKeyHelp);
            var settings = CurrentSettings();

            var end = DateTime.UtcNow;
            var start = end.AddHours(-settings.WindowHours);
            var report = new PlayerReportDto
            {
                CreatedUtc = end,
                WindowStartUtc = start,
                WindowEndUtc = end,
                Trigger = trigger,
                RequestedBy = requestedBy,
                Model = settings.Model,
            };

            var (channels, missing) = ResolveChannels(guild, settings.Channels);
            foreach (var entry in missing)
                report.Notes.Add($"No channel matches \"{entry}\" (Settings), so it wasn't read.");
            if (channels.Count == 0)
                throw new PlayerReportsException("None of the report's channels were found in the Discord server. Pick them under Settings.");

            // 1. read the messages
            var raw = new List<RawMessage>();
            var since = new DateTimeOffset(start);
            var readable = 0;
            foreach (var channel in channels)
            {
                var info = new PlayerReportChannelDto { Id = channel.Id.ToString(CultureInfo.InvariantCulture), Name = "#" + channel.Name };
                report.Channels.Add(info);
                if (!CanRead(guild, channel))
                {
                    report.Notes.Add($"The bot can't read #{channel.Name} (it needs View Channel and Read Message History there), so it wasn't read.");
                    continue;
                }

                readable++;

                SetStep($"Reading #{channel.Name}");
                if (channel is SocketTextChannel text)
                {
                    try
                    {
                        foreach (var message in await ReadSinceAsync(text, since).ConfigureAwait(false))
                            raw.Add(new RawMessage(message, channel.Id, info.Name, info));
                    }
                    catch (HttpException ex)
                    {
                        report.Notes.Add($"#{channel.Name} couldn't be read ({ex.Message}).");
                    }
                }

                IReadOnlyCollection<RestThreadChannel> threads;
                try
                {
                    threads = channel switch
                    {
                        SocketForumChannel forum => await forum.GetActiveThreadsAsync().ConfigureAwait(false),
                        SocketTextChannel textChannel => await textChannel.GetActiveThreadsAsync().ConfigureAwait(false),
                        _ => Array.Empty<RestThreadChannel>(),
                    };
                }
                catch (HttpException ex)
                {
                    report.Notes.Add($"The open threads in #{channel.Name} couldn't be listed ({ex.Message}), so only the channel itself was read.");
                    threads = Array.Empty<RestThreadChannel>();
                }

                var unreadable = 0;
                foreach (var thread in threads.Where(t => t.Type != ThreadType.PrivateThread).Take(MaxThreadsPerChannel))
                {
                    try
                    {
                        var place = $"#{channel.Name} > {thread.Name}";
                        var messages = await ReadSinceAsync(thread, since).ConfigureAwait(false);
                        if (messages.Count == 0)
                            continue;

                        info.Threads++;
                        foreach (var message in messages)
                            raw.Add(new RawMessage(message, thread.Id, place, info));
                    }
                    catch (HttpException)
                    {
                        unreadable++;
                    }
                }

                if (unreadable > 0)
                    report.Notes.Add($"{unreadable} open thread(s) in #{channel.Name} couldn't be read.");
            }

            if (readable == 0)
                throw new PlayerReportsException("The bot can't read any of the report's channels. In Discord, give its role View Channel and Read Message History there.");

            // 2. who wrote what: in-game chat by player name, staff marked, names for the mentions
            SetStep("Looking up who wrote what");
            var botId = _client?.CurrentUser?.Id ?? 0;
            var members = await LookUpMembersAsync(guild, raw).ConfigureAwait(false);
            var names = new Dictionary<ulong, string>();
            foreach (var item in raw)
            {
                var author = item.Message.Author;
                if (author != null && !names.ContainsKey(author.Id))
                    names[author.Id] = members.TryGetValue(author.Id, out var member) ? member.Name : DisplayName(author);
            }

            string UserName(ulong id) => names.TryGetValue(id, out var name) ? name : guild.GetUser(id) is { } user ? DisplayName(user) : null;
            string RoleName(ulong id) => guild.GetRole(id)?.Name;
            string ChannelName(ulong id) => guild.GetChannel(id)?.Name;

            var all = new List<PlayerReportMessage>();
            foreach (var item in raw)
            {
                var message = ToReportMessage(item, guild.Id, botId, members, names, UserName, RoleName, ChannelName);
                if (message == null)
                    continue;

                all.Add(message);
                item.Channel.MessagesRead++;
            }

            report.MessagesRead = all.Count;
            if (all.Count == 0)
            {
                report.Overview = $"No player messages in {string.Join(", ", report.Channels.Select(c => c.Name))} in these {settings.WindowHours} hours, so there is nothing to report.";
                return report;
            }

            // 3. what Claude reads
            var sent = PlayerReportBuilder.Number(PlayerReportBuilder.FitToBudget(all, settings.MaxChars, out var leftOut));
            report.MessagesSent = sent.Count;
            report.MessagesLeftOut = leftOut;
            var channelOf = raw.GroupBy(r => r.ChannelId).ToDictionary(g => g.Key, g => g.First().Channel);
            foreach (var message in sent)
            {
                if (channelOf.TryGetValue(message.ChannelId, out var channelInfo))
                    channelInfo.MessagesSent++;
            }

            if (leftOut > 0)
                report.Notes.Add($"{leftOut.ToString("N0", CultureInfo.InvariantCulture)} of {all.Count.ToString("N0", CultureInfo.InvariantCulture)} messages " +
                                 "(very short ones, then ones with no sign of a problem, then the oldest) were left out to stay under the size limit in Settings.");

            var places = report.Channels.Where(c => c.MessagesSent > 0).Select(c => c.Name).ToList();
            var prompt = PlayerReportBuilder.BuildUserPrompt(PlayerReportBuilder.BuildTranscript(sent), start, end, places, leftOut);

            // 4. Claude writes and ranks the action items
            SetStep($"Claude ({settings.Model}) is reading {sent.Count.ToString("N0", CultureInfo.InvariantCulture)} messages");
            var body = new JsonObject
            {
                ["model"] = settings.Model,
                ["max_tokens"] = MaxOutputTokens,
                ["system"] = PlayerReportBuilder.SystemPrompt,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
                ["output_config"] = new JsonObject
                {
                    ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = PlayerReportBuilder.OutputSchema() },
                },
            };

            var answer = await ClaudeApiClient.SendAsync(apiKey, body, CancellationToken.None).ConfigureAwait(false);
            report.Model = string.IsNullOrEmpty(answer.Model) ? settings.Model : answer.Model;
            report.InputTokens = answer.InputTokens;
            report.OutputTokens = answer.OutputTokens;

            switch (answer.StopReason)
            {
                case "refusal":
                    throw new PlayerReportsException("Claude declined to write this report (it stopped with \"refusal\"). Try again, or pick another model under Settings.");
                case "max_tokens":
                    throw new PlayerReportsException("Claude's answer was cut off at its length limit. Try again, or lower the size limit under Settings.");
                case "model_context_window_exceeded":
                    throw new PlayerReportsException("The messages were too long for the model. Lower the size limit under Settings.");
            }

            PlayerReportBuilder.ParsedAnswer parsed;
            try
            {
                parsed = PlayerReportBuilder.ParseAnswer(answer.Text, sent);
            }
            catch (Exception ex) when (ex is JsonException || ex is FormatException)
            {
                throw new PlayerReportsException($"Claude's answer couldn't be read ({ex.Message}). Try again.");
            }

            report.Overview = parsed.Overview;
            report.Items = parsed.Items;
            report.Notes.AddRange(parsed.Notes);
            return report;
        }

        /// <summary>The messages of a channel or thread sent at or after <paramref name="since"/>, newest first (at most
        /// MaxMessagesPerChannel). Discord pages them newest first, so reading stops at the first older one.</summary>
        private static async Task<List<IMessage>> ReadSinceAsync(IMessageChannel channel, DateTimeOffset since)
        {
            var list = new List<IMessage>();
            await foreach (var page in channel.GetMessagesAsync(MaxMessagesPerChannel, CacheMode.AllowDownload).ConfigureAwait(false))
            {
                var reachedOlder = false;
                foreach (var message in page)
                {
                    if (message.Timestamp < since)
                    {
                        reachedOlder = true;
                        continue;
                    }

                    list.Add(message);
                }

                if (reachedOlder)
                    break;
            }

            return list;
        }

        private sealed record MemberFacts(bool Staff, string Name);

        /// <summary>
        /// Whether each person who wrote is staff, and their server nickname. From the bot's cache when it holds them, otherwise one
        /// REST lookup each (reading one member doesn't need the Server Members intent), at most MaxMemberLookups people.
        /// </summary>
        private static async Task<Dictionary<ulong, MemberFacts>> LookUpMembersAsync(SocketGuild guild, IReadOnlyList<RawMessage> raw)
        {
            var staffRoles = StaffRoleIds(guild);
            var result = new Dictionary<ulong, MemberFacts>();
            var people = raw.Select(r => r.Message.Author)
                .Where(a => a != null && !a.IsBot && !a.IsWebhook)
                .Select(a => a.Id)
                .Distinct()
                .Take(MaxMemberLookups)
                .ToList();

            foreach (var id in people)
            {
                IGuildUser member = guild.GetUser(id);
                if (member == null)
                {
                    try
                    {
                        member = await _client.Rest.GetGuildUserAsync(guild.Id, id).ConfigureAwait(false);
                    }
                    catch (HttpException ex)
                    {
                        log.Debug($"[PlayerReports] Looking up Discord member {id} failed: {ex.Message}");
                    }
                }

                if (member == null)
                    continue;   // left the server, or couldn't be read: a player

                var staff = id == guild.OwnerId || member.RoleIds.Any(staffRoles.Contains);
                result[id] = new MemberFacts(staff, member.Nickname ?? member.GlobalName ?? member.Username);
            }

            return result;
        }

        private static string DisplayName(IUser user) => (user as IGuildUser)?.Nickname ?? user.GlobalName ?? user.Username;

        /// <summary>One message as the report reads it; null for messages that aren't a person speaking (system messages, other
        /// bots, webhooks, and the bot's own posts other than its mirror of in-game chat).</summary>
        private static PlayerReportMessage ToReportMessage(RawMessage item, ulong guildId, ulong botId, IReadOnlyDictionary<ulong, MemberFacts> members,
            IReadOnlyDictionary<ulong, string> names, Func<ulong, string> userName, Func<ulong, string> roleName, Func<ulong, string> channelName)
        {
            var m = item.Message;
            var author = m.Author;
            if (author == null || m.Source == MessageSource.System)
                return null;

            var content = m.Content ?? "";
            var hasAttachment = m.Attachments != null && m.Attachments.Count > 0;
            var message = new PlayerReportMessage
            {
                MessageId = m.Id,
                ChannelId = item.ChannelId,
                Place = item.Place,
                TimeUtc = m.Timestamp.UtcDateTime,
                HasAttachment = hasAttachment,
                ReplyToId = m.Reference != null && m.Reference.MessageId.IsSpecified ? m.Reference.MessageId.Value : 0,
                Url = $"https://discord.com/channels/{guildId}/{item.ChannelId}/{m.Id}",
            };

            if (author.IsBot || author.IsWebhook || m.Source != MessageSource.User)
            {
                // the only bot posts that count are the bot's own mirror of in-game chat
                if (author.Id != botId || !PlayerReportBuilder.TryParseRelayLine(content, out var player, out var said))
                    return null;

                message.InGame = true;
                message.AuthorName = player;
                message.AuthorKey = "g:" + player.ToLowerInvariant();
                content = said;
            }
            else
            {
                message.AuthorId = author.Id;
                message.AuthorKey = "d:" + author.Id.ToString(CultureInfo.InvariantCulture);
                message.AuthorName = names.TryGetValue(author.Id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : author.Username;
                message.Staff = members.TryGetValue(author.Id, out var facts) && facts.Staff;
            }

            message.Text = PlayerReportBuilder.CleanText(content, userName, roleName, channelName);
            if (message.Text.Length == 0 && !hasAttachment)
                return null;   // stickers, embeds only, or empty

            return message;
        }
    }
}
