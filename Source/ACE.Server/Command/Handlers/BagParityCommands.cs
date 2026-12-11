using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Network;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.Command.Handlers
{
    /// <summary>@bagparity: Developer-only check that the portal's Salvage Bag sandbox behaves like the game's own bags.</summary>
    public static class BagParityCommands
    {
        [CommandHandler("bagparity", AccessLevel.Developer, CommandHandlerFlag.RequiresWorld, 0,
            "Compares the game's own salvage bag path with the portal sandbox's, tier by tier, and writes a table to a file.",
            "[tiers like 11-16 or 13] [repeats as rN, e.g. r20; default 8] [kinds: melee missile caster armor shield jewelry clothing cloak]\n" +
            "    For each tier, item kind and bag: makes a real item and bag in YOUR pack, compares the checks, the popup, the outcomes\n" +
            "    and the identify panel, then removes them. Uses real bags: run it on a test character on a test server.")]
        public static void HandleBagParity(Session session, params string[] parameters)
        {
            void Msg(string s) => ChatPacket.SendServerMessage(session, s, ChatMessageType.Broadcast);
            var player = session.Player;
            if (player == null)
                return;

            var tiers = new List<int>();
            var repeats = 8;
            var kinds = new List<string>();
            foreach (var arg in parameters)
            {
                var dash = arg.Split('-');
                if (dash.Length == 2 && int.TryParse(dash[0], out var lo) && int.TryParse(dash[1], out var hi))
                {
                    var from = Math.Max(lo, 11);
                    var count = Math.Min(hi, 25) - from + 1;
                    if (count <= 0)
                    {
                        Msg($"bagparity: the tier range {arg} selects no tiers (tiers run 11 to 25, low number first).");
                        return;
                    }
                    tiers.AddRange(Enumerable.Range(from, count));
                }
                else if (int.TryParse(arg, out var n))
                {
                    // a bare number: the first is a tier (11 and up) unless it follows a tier range; use "r20" for repeats
                    if (n >= 11 && tiers.Count == 0) tiers.Add(Math.Min(n, 25));
                    else repeats = Math.Clamp(n, 1, 50);
                }
                else if (arg.Length > 1 && (arg[0] == 'r' || arg[0] == 'R') && int.TryParse(arg.Substring(1), out var rn))
                    repeats = Math.Clamp(rn, 1, 50);
                else
                {
                    var kind = arg.ToLowerInvariant();
                    if (!GearEssences.SandboxKinds.Any(k => k.Kind == kind))
                    {
                        Msg($"bagparity: unknown item kind \"{arg}\". Kinds: {string.Join(" ", GearEssences.SandboxKinds.Select(k => k.Kind))}.");
                        return;
                    }
                    kinds.Add(kind);
                }
            }
            if (tiers.Count == 0)
                tiers.AddRange(Enumerable.Range(11, 6));

            Msg($"bagparity: tiers {string.Join(",", tiers)}, {repeats} repeats. This takes a while; the table's file name follows.");
            var path = GearEssences.RunParity(player, tiers, repeats, kinds);
            if (path == null)
            {
                Msg("bagparity: not started - the character is busy or trading. Try again when idle.");
                return;
            }
            // the client draws only plain ASCII: name the file, not the server's full path (which may hold other characters)
            Msg($"bagparity: done. Table: Logs/{System.IO.Path.GetFileName(path)} in the server folder.");
        }
    }
}
