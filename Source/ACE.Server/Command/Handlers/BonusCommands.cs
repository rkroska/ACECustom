using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers.Bonuses;
using ACE.Server.Managers.CommunityGoals;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>Bonus engine (2026-12-02): /bonuses for players (/bonus is the XP multiplier command), @bonusadmin for admins. The portal Bonuses page does the same and more.</summary>
    public static class BonusCommands
    {
        private const string Usage =
            "@bonusadmin status | on | off | cap <x>\n" +
            "@bonusadmin start <hours> <Reward=mult[,Reward=mult...]> <name...> | end <eventId> | endall | extend <eventId> <hours>\n" +
            "@bonusadmin rotation on|off | next <weekId|none> | weeks\n" +
            "@bonusadmin why <npcWcid> | recompute | reload | discord <channelId, 0 = off> | percents <10,50,90> | accountcap <Reward> <amount>\n" +
            "Rewards: " + "KillLum PCoins Bounty BountyKills BountyDrops QuestLum QuestCoins QuestEnl Clap Luck Shiny Mutation";

        [CommandHandler("bonuses", AccessLevel.Player, CommandHandlerFlag.RequiresWorld,
            "Shows the bonuses running right now (bonus week, community goal bonuses, events).", "/bonuses")]
        public static void HandleBonus(Session session, params string[] parameters)
        {
            // stored text (event, week and goal names, quest flags) may come from a hand-edited store: ASCII only
            void Msg(string line) => CommandHandlerHelper.WriteOutputInfo(session, BonusRules.Ascii(line, 1000));
            var lines = BonusManager.PlayerLines();
            if (lines.Count == 0)
                Msg("No bonuses are running right now.");
            else
                foreach (var l in lines)
                    Msg(l);
            var goals = CommunityGoalManager.PublicGoals.Where(g => g.State == GoalState.Collecting).ToList();
            foreach (var g in goals)
                Msg($"Community goal {g.Name}: {g.Progress:N0} / {g.Target:N0} - {CommunityGoalManager.Describe(g)}.{CommunityGoalManager.BonusText(g)}");
        }

        [CommandHandler("bonusadmin", AccessLevel.Admin, CommandHandlerFlag.None, 1,
            "Bonus engine: master switch, events, rotation, exclusions.", Usage)]
        public static void HandleBonusAdmin(Session session, params string[] parameters) => Run(session, parameters);

        public static void Run(Session session, string[] parameters)
        {
            void Msg(string line) => CommandHandlerHelper.WriteOutputInfo(session, BonusRules.AsciiLines(line));   // store text can be hand-edited
            var actor = session?.Player?.Name ?? "console";
            string Arg(int i) => parameters.Length > i ? parameters[i] : null;
            var sub = parameters[0].ToLowerInvariant();
            string error = null;

            switch (sub)
            {
                case "status":
                {
                    var s = BonusManager.Snapshot();
                    Msg($"Engine {(s.Enabled ? "ON" : "OFF")}{(BonusManager.LoadFailed ? " (STORE UNREADABLE - all x1)" : "")}, cap x{s.Cap:0.##}, rotation {(s.Rotation.Enabled ? "on" : "off")} (last {s.Rotation.LastWeekId ?? "-"}, next pick {s.Rotation.NextPickId ?? "random"}).");
                    foreach (var e in s.Events.OrderBy(e => e.StartUtc))
                        Msg($"  {e.Id} [{e.Source}] {e.Name}: {BonusRules.Describe(e.Rules)} {e.StartUtc:u} -> {e.EndUtc:u}{(e.EndedEarly ? " (ended early)" : "")}");
                    foreach (var r in BonusManager.Effective().Where(r => r.Effective > 1.0 || r.Parts.Count > 0))
                        Msg($"  {r.Reward}: x{r.Effective:0.###} = {string.Join(" * ", r.Parts.Select(p => $"{p.Name} x{p.Mult:0.##}"))}");
                    foreach (var p in BonusEngine.PaidSummaries())
                        Msg($"  extra paid {p.EventKey} {p.Reward}: {p.Total:N0} over {p.Accounts} account(s), top {p.TopExtra:N0} (account {p.TopAccountId})");
                    return;
                }
                case "on":
                case "off":
                    error = BonusManager.Edit(actor, "settings", $"engine {sub}", s => { s.Enabled = sub == "on"; return null; });
                    break;
                case "cap":
                    if (!double.TryParse(Arg(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var cap) || !double.IsFinite(cap) || cap < 1 || cap > BonusRules.MaxCap)
                    { Msg($"Cap must be between 1 and {BonusRules.MaxCap}."); return; }
                    error = BonusManager.Edit(actor, "settings", $"cap x{cap}", s => { s.Cap = cap; return null; });
                    break;
                case "start":
                {
                    if (parameters.Length < 4 || !double.TryParse(Arg(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
                    { Msg(Usage); return; }
                    var rules = ParseRules(Arg(2), out var perr);
                    if (perr != null) { Msg(perr); return; }
                    error = BonusManager.StartManual(actor, string.Join(" ", parameters.Skip(3)), rules, hours, out var id);
                    if (error == null) Msg($"Started {id}.");
                    break;
                }
                case "end":
                    error = BonusManager.EndEvent(actor, Arg(1));
                    break;
                case "endall":
                    error = BonusManager.EndAll(actor);
                    break;
                case "extend":
                    if (!double.TryParse(Arg(2), NumberStyles.Float, CultureInfo.InvariantCulture, out var ext)) { Msg(Usage); return; }
                    error = BonusManager.ExtendEvent(actor, Arg(1), ext);
                    break;
                case "rotation":
                    if (Arg(1) != "on" && Arg(1) != "off") { Msg(Usage); return; }
                    error = BonusManager.Edit(actor, "rotation", $"rotation {Arg(1)}", s => { s.Rotation.Enabled = Arg(1) == "on"; return null; });
                    break;
                case "next":
                {
                    var wid = Arg(1);
                    if (string.IsNullOrEmpty(wid)) { Msg(Usage); return; }   // 'none' clears the forced pick, nothing else does
                    error = BonusManager.Edit(actor, "rotation", $"next pick {wid}", s =>
                    {
                        if (wid == "none") { s.Rotation.NextPickId = null; return null; }
                        if (!s.Weeks.Any(w => w.Id == wid)) return $"No week {wid}.";
                        s.Rotation.NextPickId = wid;
                        return null;
                    });
                    break;
                }
                case "weeks":
                    foreach (var w in BonusManager.Snapshot().Weeks)
                        Msg($"  {w.Id}: {w.Name} - {BonusRules.Describe(w.Rules)} weight {w.Weight:0.##}{(w.Enabled ? "" : " (off)")}{(w.Rare ? " (rare)" : "")}");
                    return;
                case "why":
                    if (!uint.TryParse(Arg(1), out var wcid)) { Msg(Usage); return; }
                    Msg($"{wcid}: {BonusQuestRules.WhyNot(wcid) ?? "quest bonuses apply (non-attackable NPC, not a converter)"}");
                    return;
                case "recompute":
                    error = BonusQuestRules.Recompute();
                    if (error == null) Msg($"Converter check done: {BonusQuestRules.Converters().Count} converter NPC(s).");
                    break;
                case "reload":
                    error = BonusManager.Reload(actor);
                    break;
                case "discord":
                    if (!long.TryParse(Arg(1), out var ch) || ch < 0) { Msg(Usage); return; }
                    error = BonusManager.Edit(actor, "announce", $"discord channel {ch}", s => { s.Announce.DiscordChannelId = ch; return null; });
                    break;
                case "percents":
                {
                    var list = (Arg(1) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var v) ? v : -1).ToList();
                    if (list.Count == 0 || list.Any(v => v < 1 || v > 99)) { Msg("Percents are 1-99, comma separated."); return; }
                    error = BonusManager.Edit(actor, "announce", $"goal percents {Arg(1)}", s => { s.Announce.GoalPercents = list.Distinct().OrderBy(v => v).ToList(); return null; });
                    break;
                }
                case "accountcap":
                    if (!BonusRewards.TryParse(Arg(1), out var cr) || !long.TryParse(Arg(2), out var amt) || amt < 0) { Msg(Usage); return; }
                    error = BonusManager.Edit(actor, "settings", $"account cap {cr} {amt}", s => { s.AccountCaps[cr.ToString()] = amt; return null; });
                    break;
                default:
                    Msg(Usage);
                    return;
            }
            Msg(error ?? "Done.");
        }

        /// <summary>"KillLum=2,Shiny=3" -> rules (null error) or the error.</summary>
        public static List<BonusRule> ParseRules(string text, out string error)
        {
            error = null;
            var rules = new List<BonusRule>();
            foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length != 2 || !BonusRewards.TryParse(kv[0], out var r) || !double.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m))
                {
                    error = $"Cannot read '{part}' - use Reward=mult, e.g. KillLum=2.";
                    return null;
                }
                rules.Add(new BonusRule { Reward = r, Mult = m });
            }
            if (rules.Count == 0)
                error = "Give at least one Reward=mult.";
            return rules;
        }
    }
}
