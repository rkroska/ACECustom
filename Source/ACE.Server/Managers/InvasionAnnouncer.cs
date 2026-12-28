using System;
using System.Threading.Tasks;

using ACE.Common;

using log4net;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Posts in the Discord events channel (Config.js Chat.EventsChannelId) when the weekly invasion outside Yaraq changes.
    /// It compares the invasion that is on with the last one posted, which is kept in discord_invasion_last. So a change that
    /// happened while the server or Discord was down is still posted, once, and a restart or two weeks in a row with the same
    /// invaders posts nothing.
    /// </summary>
    public static class InvasionAnnouncer
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(InvasionAnnouncer));

        private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(10);

        // The last invasion posted by this run. It wins over the setting, which a settings reload could put back.
        private static string _last;
        private static bool _saved = true;

        /// <summary>Call once, when startup is done.</summary>
        public static void Start()
        {
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    var wait = CheckInterval;
                    try
                    {
                        // paused, not ended, by a restart countdown: that can still be cancelled
                        if (!ServerManager.ShutdownInitiated && !await Check(DateTime.UtcNow))
                            wait = RetryDelay;
                    }
                    catch (Exception ex)
                    {
                        log.Error("[InvasionAnnouncer] check failed", ex);
                        wait = RetryDelay;
                    }
                    await Task.Delay(wait);
                }
            });
        }

        /// <summary>False when a post was due and could not be sent.</summary>
        private static async Task<bool> Check(DateTime nowUtc)
        {
            if (!_saved)
                Save();

            var channel = ConfigManager.Config?.Chat?.EventsChannelId ?? 0;
            if (!ServerConfig.discord_invasion_posts.Value || channel <= 0 || !DiscordChatManager.IsDiscordClientReady)
                return true;

            var invasion = WeeklyRotations.LiveInvasion(nowUtc);
            var last = _last ?? ServerConfig.discord_invasion_last.Value;
            if (invasion == null || invasion.Name == last)
                return true;

            // Nothing to compare with the first time: that invasion did not just change.
            if (!string.IsNullOrEmpty(last))
            {
                if (await DiscordChatManager.SendDiscordChannelMessageAsync(Message(invasion), channel) == null)
                    return false;
                log.Info($"[InvasionAnnouncer] posted: {last} -> {invasion.Name}");
            }

            _last = invasion.Name;
            Save();
            return true;
        }

        /// <summary>Tried again at every check until the database has it, so that a restart does not post it again.</summary>
        private static void Save()
        {
            const string key = nameof(ServerConfig.discord_invasion_last);
            _saved = ServerConfig.TryChange(() => ServerConfig.SetValue(key, _last)) && ServerConfig.SaveNow(key);
        }

        /// <summary>Discord shows the time in each reader's own time zone.</summary>
        internal static string Message(WeeklyRotations.Rotation invasion)
        {
            var end = new DateTimeOffset(invasion.EndUtc.Value).ToUnixTimeSeconds();
            return $"**The invasion outside Yaraq has changed!** Now invading: **{invasion.Name}**, scheduled until <t:{end}:F> (<t:{end}:R>).";
        }
    }
}
