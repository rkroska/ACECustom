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
        /// <summary>Channels read at most, however many player_reports_channels names (/modifystring can set more).</summary>
        public const int MaxChannels = 20;

        /// <summary>At most this many messages are read from one channel or thread.</summary>
        private const int MaxMessagesPerChannel = 5000;
        /// <summary>Open threads read per channel (the busiest Discord forum has far fewer open at once).</summary>
        private const int MaxThreadsPerChannel = 50;
        /// <summary>People not in the bot's cache looked up one at a time to see whether they are staff; past it they count as players.</summary>
        private const int MaxMemberLookups = 300;
        /// <summary>Room for Claude's answer and, on models that think by default, its thinking.</summary>
        private const int MaxOutputTokens = 32000;
        private const int ReportsListed = 90;
        private const int MaxDailyTries = 3;
        private static readonly TimeSpan DailyRetryWait = TimeSpan.FromMinutes(30);
        /// <summary>How long the page's view of the daily state may be reused before the database is asked again.</summary>
        private static readonly TimeSpan DailyStateMaxAge = TimeSpan.FromMinutes(1);

        private const string ApiKeyHelp =
            "No Claude API key is set. Put an Anthropic API key in Config.js (\"Anthropic\": { \"ApiKey\": \"...\" }) or in the " +
            "ANTHROPIC_API_KEY environment variable, then restart the server.";

        private static readonly Regex ModelName = new(@"^[a-z0-9][a-z0-9.\-]{2,63}$", RegexOptions.CultureInvariant);

        /// <summary>How many ended reports' outcomes the page can still look up by number.</summary>
        private const int RecentRunsKept = 20;

        /// <summary>This run of the server: report numbers start again at 1 when it restarts, so the page tells them apart by this.</summary>
        private static readonly string ServerInstance = Guid.NewGuid().ToString("N");

        private static DiscordSocketClient _client;
        private static System.Threading.Timer _scheduleTimer;   // held here so the timer isn't garbage collected
        private static readonly SemaphoreSlim _runGate = new(1, 1);

        // the report being made and the ones that ended (guarded by _stateLock)
        private static readonly object _stateLock = new();
        private static DateTime? _runningSinceUtc;
        private static string _runningFor;
        private static string _runningStep;
        private static long _runsStarted;               // numbers the reports made since the server started (1, 2, 3 ...)
        private static long _runsFinished;              // the number of the last one that ended
        private static readonly List<RunOutcome> _recentRuns = new();   // the last RecentRunsKept that ended, oldest first
        private static string _lastError;
        private static DateTime? _lastErrorUtc;
        private static DailyState _daily;               // the page's view of today's daily report; null = not read yet

        /// <summary>Whether the day's daily report is made, the tries at it, and the last daily report (from the database).</summary>
        private sealed record DailyState(DateTime Day, bool Done, int Attempts, DateTime? RetryAfterUtc, DateTime? LastDailyUtc, DateTime ReadUtc);

        /// <summary>How the report numbered <paramref name="Run"/> went.</summary>
        private sealed record RunOutcome(long Run, bool Ok, long? ReportId, string Error, DateTime FinishedUtc);

        private sealed record ReportSettings(bool Enabled, IReadOnlyList<string> Channels, int ConfiguredChannels, int HourUtc, int WindowHours,
            string Model, int MaxChars, int KeepDays);

        private static ReportSettings CurrentSettings()
        {
            var channels = PlayerReportBuilder.ParseChannelList(ServerConfig.player_reports_channels.Value);
            return new ReportSettings(
                ServerConfig.player_reports_enabled.Value,
                channels.Take(MaxChannels).ToList(),
                channels.Count,
                (int)Math.Clamp(ServerConfig.player_reports_hour_utc.Value, 0, 23),
                (int)Math.Clamp(ServerConfig.player_reports_window_hours.Value, 1, MaxWindowHours),
                string.IsNullOrWhiteSpace(ServerConfig.player_reports_model.Value) ? SuggestedModels[0] : ServerConfig.player_reports_model.Value.Trim(),
                (int)Math.Clamp(ServerConfig.player_reports_max_chars.Value, MinChars, MaxChars),
                (int)Math.Clamp(ServerConfig.player_reports_keep_days.Value, 0, 3650));
        }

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

        /// <summary>
        /// The Discord channels the server mirrors in-game chat to (Config.js Chat: General, Trade, LFG, Roleplay and the society
        /// channels). Only there is one of the bot's own "Name : text" posts in-game chat: the bot posts that form elsewhere too
        /// (the admin audit channel, exports, performance alerts).
        /// </summary>
        private static HashSet<ulong> ChatMirrorChannelIds()
        {
            var ids = new HashSet<ulong>();
            var chat = ConfigManager.Config?.Chat;
            if (chat == null)
                return ids;

            foreach (var id in new[]
                     {
                         chat.GeneralChannelId, chat.TradeChannelId, chat.LFGChannelId, chat.RoleplayChannelId,
                         chat.SocietyCelHanChannelId, chat.SocietyEldrytchWebChannelId, chat.SocietyRadiantBloodChannelId,
                     })
            {
                if (id > 0)
                    ids.Add((ulong)id);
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
                ServerInstance = ServerInstance,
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
                status.RunsStarted = _runsStarted;
                status.RunsFinished = _runsFinished;
                status.RecentRuns = _recentRuns
                    .Select(r => new PlayerReportRunDto { Run = r.Run, Ok = r.Ok, ReportId = r.ReportId, Error = r.Error, FinishedUtc = r.FinishedUtc })
                    .ToList();
                status.LastError = _lastError;
                status.LastErrorUtc = _lastErrorUtc;
            }

            // when the daily report can next run, by the scheduler's own rules (a day already made, tries used up, a retry wait)
            var now = DateTime.UtcNow;
            var daily = DailyStateForPage(PlayerReportBuilder.LastSlotUtc(now, settings.HourUtc).Date);
            if (daily != null)
            {
                status.LastDailyUtc = daily.LastDailyUtc;
                status.DailyTriesToday = daily.Attempts;
                if (settings.Enabled)
                    status.NextRunUtc = PlayerReportBuilder.NextDailyRunUtc(now, settings.HourUtc, daily.Done, daily.Attempts, daily.RetryAfterUtc, MaxDailyTries);
            }
            else
            {
                status.Problems.Add("The report history couldn't be read from the database. Check the server log.");
            }

            if (!status.ApiKeySet)
                status.Problems.Add(ApiKeyHelp);
            if (settings.ConfiguredChannels > MaxChannels)
                status.Problems.Add($"player_reports_channels names {settings.ConfiguredChannels} channels; only the first {MaxChannels} are read. Pick fewer under Settings.");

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

            // inside the property save lock, so a reload that read the database before this can't put an old value back
            var set = false;
            var changed = ServerConfig.TryChange(() =>
            {
                set = ServerConfig.SetValue(nameof(ServerConfig.player_reports_enabled), dto.Enabled)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_channels), string.Join(",", channels))
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_hour_utc), (long)dto.HourUtc)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_window_hours), (long)dto.WindowHours)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_model), model)
                      & ServerConfig.SetValue(nameof(ServerConfig.player_reports_max_chars), (long)dto.MaxChars);
            });
            if (!changed)
                throw new PlayerReportsException("The server is busy saving settings right now. Nothing was changed; try again in a moment.");
            if (!set)
                throw new PlayerReportsException("The server refused one of the settings. Check the server log.");

            // write them to the database now rather than at the next 5-minute pass
            var saved = await Task.Run(() => ServerConfig.SaveAllNow(
                nameof(ServerConfig.player_reports_enabled), nameof(ServerConfig.player_reports_channels),
                nameof(ServerConfig.player_reports_hour_utc), nameof(ServerConfig.player_reports_window_hours),
                nameof(ServerConfig.player_reports_model), nameof(ServerConfig.player_reports_max_chars))).ConfigureAwait(false);
            if (!saved)
                log.Warn("[PlayerReports] Settings changed, but writing them to the database couldn't be confirmed yet; the next property pass writes any that are left.");

            log.Info($"[PlayerReports] {accountName} changed the settings: daily report {(dto.Enabled ? "on" : "off")} at {dto.HourUtc:00}:00 UTC, " +
                     $"{dto.WindowHours} hours of messages from {string.Join(", ", channels)}, model {model}, at most {dto.MaxChars} characters" +
                     (saved ? "." : " (database write not confirmed yet)."));

            var status = GetStatus();
            status.SettingsSavePending = !saved;
            return status;
        }

        /// <summary>Run now: starts a report in the background. The answer carries its number (StartedRun) and ServerInstance: the
        /// page follows it until RunsFinished reaches that number on the same ServerInstance (even when it ends before the answer
        /// arrives), then reads how it went from RecentRuns.</summary>
        public static PlayerReportsStatusDto Start(string accountName)
        {
            if (TryGetGuild() == null)
                throw new PlayerReportsException(DescribeConnectionProblem());
            if (ApiKey(out _) == null)
                throw new PlayerReportsException(ApiKeyHelp);
            if (!_runGate.Wait(0))
                throw new PlayerReportsException("A report is being made right now. It shows up here when it's done.", busy: true);

            var runNumber = MarkRunning(accountName);
            try
            {
                _ = Task.Run(() => RunHeldAsync(TriggerManual, accountName, null, runNumber));
            }
            catch
            {
                ClearRunning();
                _runGate.Release();
                throw;
            }

            var status = GetStatus();
            status.StartedRun = runNumber;
            return status;
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The daily report
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>Reads <paramref name="day"/>'s daily state from the database, and keeps it for the page.</summary>
        private static DailyState ReadDailyState(DateTime day)
        {
            var (done, attempts, retryAfter) = PlayerReportStore.DailyState(day);
            var last = PlayerReportStore.LastCreatedUtc(TriggerDaily);
            var state = new DailyState(day.Date, done, attempts, retryAfter, last, DateTime.UtcNow);
            lock (_stateLock)
                _daily = state;
            return state;
        }

        /// <summary>The page's view of <paramref name="day"/>'s daily state: kept for up to a minute; null when the database can't say.</summary>
        private static DailyState DailyStateForPage(DateTime day)
        {
            lock (_stateLock)
            {
                if (_daily != null && _daily.Day == day.Date && DateTime.UtcNow - _daily.ReadUtc < DailyStateMaxAge)
                    return _daily;
            }

            try
            {
                return ReadDailyState(day);
            }
            catch (Exception ex)
            {
                log.Warn($"[PlayerReports] Couldn't read the daily report state: {ex.GetBaseException().Message}");
                return null;
            }
        }

        private static void ForgetDailyState()
        {
            lock (_stateLock)
                _daily = null;
        }

        /// <summary>
        /// Every 5 minutes: makes the day's daily report once its time has come. Decided after taking the run gate, from the
        /// database, so a report that just finished (or one made before a restart) is seen: the day's report is made once, a failed
        /// try waits 30 minutes, and a day is given up after three tries (the tries are stored, so a restart doesn't reset them).
        /// </summary>
        private static void CheckSchedule()
        {
            try
            {
                var settings = CurrentSettings();
                if (!settings.Enabled || ApiKey(out _) == null || TryGetGuild() == null)
                    return;

                if (!_runGate.Wait(0))
                    return;   // a report is being made right now

                var started = false;
                try
                {
                    var now = DateTime.UtcNow;
                    var day = PlayerReportBuilder.LastSlotUtc(now, settings.HourUtc).Date;
                    var state = ReadDailyState(day);
                    var next = PlayerReportBuilder.NextDailyRunUtc(now, settings.HourUtc, state.Done, state.Attempts, state.RetryAfterUtc, MaxDailyTries);
                    if (next > now)
                        return;

                    // counted before it runs: a try that never finishes (a crash, a restart) still uses one of the day's tries
                    PlayerReportStore.RecordDailyAttempt(day, now + DailyRetryWait);
                    ForgetDailyState();

                    var runNumber = MarkRunning("the daily report");
                    try
                    {
                        _ = Task.Run(() => RunHeldAsync(TriggerDaily, null, day, runNumber));
                        started = true;
                    }
                    catch
                    {
                        ClearRunning();
                        throw;
                    }
                }
                finally
                {
                    if (!started)
                        _runGate.Release();
                }
            }
            catch (Exception ex)
            {
                log.Warn($"[PlayerReports] Checking whether the daily report is due failed: {ex.GetBaseException().Message}");
            }
        }

        /// <summary>Marks a report as being made and returns its number.</summary>
        private static long MarkRunning(string runningFor)
        {
            lock (_stateLock)
            {
                _runningSinceUtc = DateTime.UtcNow;
                _runningFor = runningFor;
                _runningStep = "Starting";
                return ++_runsStarted;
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
        /// <param name="dailyDay">The UTC day a daily report is for; null for Run now.</param>
        private static async Task RunHeldAsync(string trigger, string requestedBy, DateTime? dailyDay, long runNumber)
        {
            var stopwatch = Stopwatch.StartNew();
            long? savedId = null;
            string failure = null;
            try
            {
                var report = await MakeReportAsync(trigger, requestedBy).ConfigureAwait(false);
                report.Seconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);

                SetStep("Saving the report");
                var keepDays = CurrentSettings().KeepDays;
                var id = await Task.Run(() =>
                {
                    var newId = PlayerReportStore.Save(report, dailyDay);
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

                savedId = id;
                lock (_stateLock)
                {
                    _lastError = null;
                    _lastErrorUtc = null;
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

                failure = message;
                lock (_stateLock)
                {
                    _lastError = message;
                    _lastErrorUtc = DateTime.UtcNow;
                }

                if (dailyDay is DateTime day)
                {
                    try
                    {
                        PlayerReportStore.RecordDailyFailure(day, message, DateTime.UtcNow + DailyRetryWait);
                    }
                    catch (Exception storeEx)
                    {
                        log.Warn($"[PlayerReports] Couldn't record the failed daily report: {storeEx.GetBaseException().Message}");
                    }
                }
            }
            finally
            {
                // the outcome and the count move together: once RunsFinished reaches a number, that run's outcome is listed
                lock (_stateLock)
                {
                    var ok = savedId != null;
                    _recentRuns.Add(new RunOutcome(runNumber, ok, savedId, ok ? null : failure ?? "The report stopped. Check the server log.", DateTime.UtcNow));
                    if (_recentRuns.Count > RecentRunsKept)
                        _recentRuns.RemoveAt(0);
                    _runsFinished = runNumber;
                }
                ForgetDailyState();
                ClearRunning();
                _runGate.Release();
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Making a report
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>A message read from Discord, before it is cleaned: where it is and what it is.</summary>
        private sealed record RawMessage(IMessage Message, ulong ChannelId, bool ChatMirror, string Place, PlayerReportChannelDto Channel);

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
            if (settings.ConfiguredChannels > MaxChannels)
                report.Notes.Add($"Only the first {MaxChannels} of the {settings.ConfiguredChannels} channels in Settings were read.");
            if (channels.Count == 0)
                throw new PlayerReportsException("None of the report's channels were found in the Discord server. Pick them under Settings.");

            // 1. read the messages (only those inside the window: anything posted while reading belongs to the next report)
            var raw = new List<RawMessage>();
            var since = new DateTimeOffset(start);
            var until = new DateTimeOffset(end);
            var chatMirrors = ChatMirrorChannelIds();
            var readable = 0;
            var sourcesRead = 0;
            string firstReadError = null;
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
                        foreach (var message in await ReadWindowAsync(text, since, until).ConfigureAwait(false))
                            raw.Add(new RawMessage(message, channel.Id, chatMirrors.Contains(channel.Id), info.Name, info));
                        sourcesRead++;
                    }
                    catch (HttpException ex)
                    {
                        firstReadError ??= ex.Message;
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

                    // a forum has no messages of its own: listing its posts is reading it (an empty forum is a successful read)
                    if (channel is SocketForumChannel)
                        sourcesRead++;
                }
                catch (HttpException ex)
                {
                    firstReadError ??= ex.Message;
                    report.Notes.Add($"The open threads in #{channel.Name} couldn't be listed ({ex.Message}), so only the channel itself was read.");
                    threads = Array.Empty<RestThreadChannel>();
                }

                var unreadable = 0;
                foreach (var thread in threads.Where(t => t.Type != ThreadType.PrivateThread).Take(MaxThreadsPerChannel))
                {
                    try
                    {
                        var place = $"#{channel.Name} > {thread.Name}";
                        var messages = await ReadWindowAsync(thread, since, until).ConfigureAwait(false);
                        sourcesRead++;
                        if (messages.Count == 0)
                            continue;

                        info.Threads++;
                        foreach (var message in messages)
                            raw.Add(new RawMessage(message, thread.Id, false, place, info));
                    }
                    catch (HttpException ex)
                    {
                        firstReadError ??= ex.Message;
                        unreadable++;
                    }
                }

                if (unreadable > 0)
                    report.Notes.Add($"{unreadable} open thread(s) in #{channel.Name} couldn't be read.");
            }

            if (readable == 0)
                throw new PlayerReportsException("The bot can't read any of the report's channels. In Discord, give its role View Channel and Read Message History there.");
            if (sourcesRead == 0)
                throw new PlayerReportsException($"Discord didn't return any of the report's channels ({firstReadError ?? "no answer"}). Nothing was saved; try again later.");

            // 2. who wrote what: in-game chat by player name, staff marked, names for the mentions
            SetStep("Looking up who wrote what");
            var botId = _client?.CurrentUser?.Id ?? 0;
            var members = await LookUpMembersAsync(guild, raw).ConfigureAwait(false);
            var names = new Dictionary<ulong, string>();
            foreach (var item in raw)
            {
                var author = item.Message.Author;
                if (author != null && !names.ContainsKey(author.Id))
                    names[author.Id] = members.TryGetValue(author.Id, out var member) && member.Name != null ? member.Name : DisplayName(author);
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

            // 3. what Claude reads: the transcript itself is kept under the size limit
            var (sent, transcript) = PlayerReportBuilder.BuildWithinBudget(all, settings.MaxChars, out var leftOut);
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
            if (sent.Count == 0)
                throw new PlayerReportsException("None of the messages fit under the size limit in Settings. Raise it and try again.");

            var places = report.Channels.Where(c => c.MessagesSent > 0).Select(c => c.Name).ToList();
            var prompt = PlayerReportBuilder.BuildUserPrompt(transcript, start, end, places, leftOut);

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

        /// <summary>The messages of a channel or thread sent from <paramref name="since"/> to <paramref name="until"/> (at most
        /// MaxMessagesPerChannel). Discord pages them newest first, so reading stops at the first one before the window.</summary>
        private static async Task<List<IMessage>> ReadWindowAsync(IMessageChannel channel, DateTimeOffset since, DateTimeOffset until)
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

                    if (message.Timestamp <= until)
                        list.Add(message);
                }

                if (reachedOlder)
                    break;
            }

            return list;
        }

        /// <summary>Whether someone is staff, and their server nickname (null when they couldn't be read).</summary>
        private sealed record MemberFacts(bool Staff, string Name);

        /// <summary>
        /// Whether each person who wrote is staff, and their server nickname: the server owner always is; everyone in the bot's
        /// cache is checked from it; people not in the cache are read one at a time (reading one member doesn't need the Server
        /// Members intent), at most MaxMemberLookups of them, and the rest count as players.
        /// </summary>
        private static async Task<Dictionary<ulong, MemberFacts>> LookUpMembersAsync(SocketGuild guild, IReadOnlyList<RawMessage> raw)
        {
            var staffRoles = StaffRoleIds(guild);
            var result = new Dictionary<ulong, MemberFacts>();
            var people = raw.Select(r => r.Message.Author)
                .Where(a => a != null && !a.IsBot && !a.IsWebhook)
                .Select(a => a.Id)
                .Distinct()
                .ToList();

            var lookups = 0;
            foreach (var id in people)
            {
                IGuildUser member = guild.GetUser(id);
                if (member == null && lookups < MaxMemberLookups)
                {
                    lookups++;
                    try
                    {
                        member = await _client.Rest.GetGuildUserAsync(guild.Id, id).ConfigureAwait(false);
                    }
                    catch (HttpException ex)
                    {
                        log.Debug($"[PlayerReports] Looking up Discord member {id} failed: {ex.Message}");
                    }
                }

                var staff = id == guild.OwnerId || (member != null && member.RoleIds.Any(staffRoles.Contains));
                if (member == null && !staff)
                    continue;   // left the server, or not read: a player

                result[id] = new MemberFacts(staff, member == null ? null : member.Nickname ?? member.GlobalName ?? member.Username);
            }

            return result;
        }

        private static string DisplayName(IUser user) => (user as IGuildUser)?.Nickname ?? user.GlobalName ?? user.Username;

        /// <summary>One message as the report reads it; null for messages that aren't a person speaking (system messages, other
        /// bots, webhooks, and the bot's own posts other than its mirror of in-game chat in a chat mirror channel).</summary>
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
                // the only bot posts that count: the bot's own mirror of in-game chat (TurbineChatHandler), which it posts only in
                // the chat mirror channels; the name and text are read from its "Name : text" form
                if (author.Id != botId || !item.ChatMirror || !PlayerReportBuilder.TryParseRelayLine(content, out var player, out var said))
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
