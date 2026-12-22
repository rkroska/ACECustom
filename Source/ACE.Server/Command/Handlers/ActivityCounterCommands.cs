using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>Admin read-out of the activity counters (ActivityCounters, docs/ACTIVITY_COUNTERS.md).</summary>
    public static class ActivityCounterCommands
    {
        [CommandHandler("actcount", AccessLevel.Admin, CommandHandlerFlag.None, 0,
            "Shows activity counters: every world count, or one key with a player's own count.", "@actcount [key] [online player name]")]
        public static void HandleActCount(Session session, params string[] parameters)
        {
            void Msg(string line) => CommandHandlerHelper.WriteOutputInfo(session, line);

            var worldAvailable = ActivityCounters.WorldAvailable;
            if (!worldAvailable)
                Msg("The stored world totals cannot be read right now (database problem). Counts made meanwhile are held in memory and saved when it recovers, if the server keeps running.");

            if (parameters.Length == 0)
            {
                if (!worldAvailable)
                    return;
                var all = ActivityCounters.GetAllWorld();
                if (all.Count == 0)
                {
                    Msg("No activity has been counted yet.");
                    return;
                }
                foreach (var kv in all)
                    Msg($"{kv.Key}: {kv.Value:N0} (flag {ActivityCounters.QuestName(kv.Key)})");
                return;
            }

            var key = parameters[0].ToLowerInvariant();
            if (!ActivityCounters.IsValidKey(key))
            {
                Msg("A key is lowercase letters, digits and underscores, starting with a letter, up to " + ActivityCounters.MaxKeyLength + " characters.");
                return;
            }

            if (worldAvailable)
                Msg($"{key}: world {ActivityCounters.GetWorld(key):N0} (flag {ActivityCounters.QuestName(key)})");
            else
                Msg($"{key}: world total unavailable (flag {ActivityCounters.QuestName(key)})");
            if (parameters.Length > 1)
            {
                var name = string.Join(" ", parameters.Skip(1));
                var target = PlayerManager.GetOnlinePlayer(name);
                if (target == null)
                    Msg($"{name} is not online; only online players can be read.");
                else
                    Msg($"{target.Name}: {ActivityCounters.GetPlayer(target, key):N0}");
            }
        }
    }
}
