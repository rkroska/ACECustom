using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using ACE.Entity.Enum;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Web
{
    /// <summary>
    /// Tells a player in game that staff replied to their bug report: at once when they are online, and at each login
    /// while the reply is still unread on the website. Only a pointer to it is sent, never the reply itself.
    /// </summary>
    public static class PortalFeedbackNotices
    {
        /// <summary>Characters of the title quoted in the notice.</summary>
        public const int TitleShown = 60;

        /// <summary>The login notice waits this long, so it is not lost among the login messages.</summary>
        private static readonly TimeSpan LoginDelay = TimeSpan.FromSeconds(6);

        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(PortalFeedbackNotices));

        /// <summary>The notice for one or more unread replies. The client only draws plain ASCII.</summary>
        internal static string Text(IReadOnlyList<string> titles)
        {
            if (titles.Count > 1)
                return $"Staff replied to {titles.Count} of your reports. Read them on the website under Report a bug.";

            var title = Plain(titles[0]);
            var named = title.Length == 0 ? "" : $" \"{title}\"";
            return $"Staff replied to your report{named}. Read it on the website under Report a bug.";
        }

        /// <summary>
        /// A player's title as printable ASCII: no line breaks, no quotes to end the notice's own early, and no angle
        /// brackets, which the client reads as chat links.
        /// </summary>
        private static string Plain(string title)
        {
            var text = new StringBuilder();
            foreach (var c in title ?? "")
            {
                if (c == '"')
                    text.Append('\'');
                else if (c >= ' ' && c <= '~' && c != '<' && c != '>')
                    text.Append(c);
                else if (char.IsWhiteSpace(c))
                    text.Append(' ');
            }
            var plain = string.Join(" ", text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return plain.Length <= TitleShown ? plain : plain.Substring(0, TitleShown).TrimEnd() + "...";
        }

        /// <summary>A reply was just saved: tell the sender's characters that are in game. No database access.</summary>
        internal static void ReplySaved(uint accountId, string title)
        {
            var text = Text(new[] { title });
            // The web request's thread: the send is handed to the world's own queue.
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.PlayerNetworking_EnqueueSend, () =>
            {
                foreach (var player in PlayerManager.GetAllOnline().Where(p => p.Session?.AccountId == accountId))
                    Send(player, text);
            }));
        }

        /// <summary>Called as a character enters the world. Returns at once; the database is read on another thread.</summary>
        public static void OnLogin(Player player)
        {
            var accountId = player.Session?.AccountId;
            // With the website off there is nowhere to read the reply.
            if (accountId == null || !ServerConfig.enable_web_portal.Value)
                return;

            _ = Task.Run(async () =>
            {
                await Task.Delay(LoginDelay);
                CheckAtLogin(player, accountId.Value, attemptsLeft: 3);
            });
        }

        /// <summary>
        /// Reads the unread replies off the world thread, then sends the notice on it only if none was opened on the
        /// website in between; otherwise reads them again, so a reply already read is never announced.
        /// </summary>
        private static void CheckAtLogin(Player player, uint accountId, int attemptsLeft)
        {
            try
            {
                var feedback = PortalFeedback.Instance;
                var readCount = feedback.ReadCount(accountId);
                var titles = feedback.UnreadReplyTitles(accountId);
                if (titles.Count == 0)
                    return;

                var text = Text(titles);
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.PlayerNetworking_EnqueueSend, () =>
                {
                    // still the same character in game
                    if (PlayerManager.GetOnlinePlayer(player.Guid) != player)
                        return;
                    if (!feedback.SendIfNoneReadSince(accountId, readCount, () => Send(player, text)) && attemptsLeft > 1)
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(TimeSpan.FromSeconds(2)); // the lock may be busy with a save
                            CheckAtLogin(player, accountId, attemptsLeft - 1);
                        });
                }));
            }
            catch (Exception ex)
            {
                log.Warn($"[FEEDBACK] Could not check replies at login: {ex.Message}");
            }
        }

        private static void Send(Player player, string text)
        {
            try
            {
                player.Session?.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
            }
            catch (Exception ex)
            {
                log.Warn($"[FEEDBACK] Could not send the reply notice: {ex.Message}");
            }
        }
    }
}
