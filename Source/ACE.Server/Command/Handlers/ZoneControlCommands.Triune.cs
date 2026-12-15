using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>
    /// /zonecontrol triune ... - the hunting rewards per tier (TriuneEarning.cs, owner 2026-11-01; the Triune Weave itself is
    /// retired 2026-11-22): on / off, the school gems, the T11-T14 drip, the login move, the weekly reset, and each tier's
    /// floor / ceiling kills an hour, slow / fast weeks and points. Every edit is saved and live at once.
    /// </summary>
    public static partial class ZoneControlCommands
    {
        private const string TriuneUsage =
            "triune [show] | get | on | off | gems on|off | gemloot on|off | skillstop on|off | gembase <n> | drip on|off | dripbase <creature> <item/life> | reload | "
            + "movestatus | move on|off | "
            + "reset <day> <hour 0-23> [time zone id...] | tier <11-25|all> [floor <kph>] [ceiling <kph>] [slow <weeks>] [fast <weeks>] [points <n>] [gemslow <weeks>] [gemfast <weeks>] [odds <1 in N kills, 0 = off; T15+ = band 1>] [odds2 <1 in N kills in band 2, 0 = none; T15+>] | "
            + "rollattack <0-100 % to the attack skills> | rollcap <kills an hour, 0 = no cap> | "
            + "cilpace [<15-25|all> [<fast weeks> [<slow weeks>] | off]]";

        /// <summary>'/zonecontrol triune cilpace' (owner 2026-12-04): Creature / Item / Life on a weekly pace of their own.</summary>
        private const string CilPaceUsage =
            "Usage: triune cilpace [<15-25|all> [<fast weeks> [<slow weeks>] | off]]   (Creature / Item / Life only: fast = weeks around the clock at the "
            + "ceiling kph or more - the quickest a tier can be finished; slow = at the floor kph, 1.5 x fast if left out. On a kill-roll tier the roll then "
            + "grows the attack skills only, at the same chance; 'off' = Creature / Item / Life back on the roll. No tier = show every tier's pace. Changes need Admin.)";

        private static readonly HashSet<string> TriuneWriteVerbs = new() { "on", "off", "gems", "gemloot", "skillstop", "gembase", "drip", "dripbase", "reload", "reset", "tier", "move", "rollattack", "rollcap" };

        /// <param name="args">The re-tokenized /zonecontrol arguments: args[0] is "triune", args[1] the verb.</param>
        private static void HandleTriune(Session session, List<string> args, Action<string> Msg)
        {
            var verb = args.Count > 1 ? args[1].ToLowerInvariant() : "show";

            // Triune is augmentation power: looking is Developer (the /zonecontrol level), changing it is Admin, like a Bounty
            // (a mistyped verb gets the usage line below, not this). 'cilpace' with a tier only looks; with a pace or 'off' it changes
            var write = TriuneWriteVerbs.Contains(verb) || (verb == "cilpace" && args.Count > 3);
            if (write && session != null && session.AccessLevel < AccessLevel.Admin)
            { Msg("Changing the hunting rewards needs Admin access."); return; }

            try
            {
                HandleTriuneVerb(session, verb, args, Msg);
            }
            catch (InvalidOperationException ex)
            {
                // the store could not be read (TriuneEarning refuses to save over it), or an edit refused itself inside
                // TriuneEarning.Mutate (RefuseTooQuick: a pace one kill could not grant) - nothing changed
                Msg("Hunting rewards: " + ex.Message);
            }
        }

        private static void HandleTriuneVerb(Session session, string verb, List<string> args, Action<string> Msg)
        {
            switch (verb)
            {
                case "get":
                {
                    // the plugin's Triune page (2026-11-02): one machine line, eaten before the chat window
                    var payload = BuildTriunePayload(TriuneEarning.Current);
                    if (session != null) SendChunked(session, payload);
                    else Msg(payload);
                    return;
                }

                case "show":
                case "list":
                    ShowTriune(TriuneEarning.Current, Msg);
                    return;

                case "on":
                case "off":
                {
                    var on = verb == "on";
                    var cfg = TriuneEarning.Mutate(c => c.Enabled = on);
                    ShowTriune(cfg, Msg);
                    WarnTriuneVsHitGate(cfg, Msg);   // with rewards off nobody new climbs past the luminance caps
                    return;
                }

                case "gems":
                {
                    var onOff = args.Count < 3 ? "" : args[2].ToLowerInvariant();
                    if (onOff != "on" && onOff != "off") { Msg("Usage: triune gems on|off"); return; }
                    var on = onOff == "on";
                    var cfg = TriuneEarning.Mutate(c => c.GemsEnabled = on);
                    ShowTriune(cfg, Msg);
                    WarnTriuneVsHitGate(cfg, Msg);
                    return;
                }

                case "gemloot":
                {
                    var onOff = args.Count < 3 ? "" : args[2].ToLowerInvariant();
                    if (onOff != "on" && onOff != "off") { Msg("Usage: triune gemloot on|off   (on = every hunting aug - Creature / Item / Life, the kill roll, the T11-T14 pool, the T15+ attack skills - drops as an earned gem in the top damager's corpse; off = +1 straight onto the aug)"); return; }
                    var on = onOff == "on";
                    var cfg = TriuneEarning.Mutate(c => c.GemsAsLoot = on);
                    ShowTriune(cfg, Msg);
                    return;
                }

                case "skillstop":
                {
                    // owner 2026-12-03: past both weekly bands the T15+ attack skills keep the second band's pace (off, the
                    // default); on = they stop there with Creature / Item / Life until the week turns (the rule before)
                    var onOff = args.Count < 3 ? "" : args[2].ToLowerInvariant();
                    if (onOff != "on" && onOff != "off")
                    { Msg("Usage: triune skillstop on|off   (off = T15+ attack skills keep the second band's pace past both weekly bands; on = they stop there with Creature / Item / Life until the week turns)"); return; }
                    var on = onOff == "on";
                    var cfg = TriuneEarning.Mutate(c => c.SkillsStopWeekly = on);
                    ShowTriune(cfg, Msg);
                    return;
                }

                case "gembase":
                {
                    if (args.Count < 3 || !int.TryParse(args[2], out var b) || b < 0 || b > TriuneEarning.MaxGemBaseCap)
                    { Msg($"Usage: triune gembase <0-{TriuneEarning.MaxGemBaseCap:N0}>   (bought school augs a gem needs; 4000 default)"); return; }
                    var cfg = TriuneEarning.Mutate(c => c.GemBaseCap = b);
                    ShowTriune(cfg, Msg);
                    WarnTriuneVsHitGate(cfg, Msg);   // the T15+ gem ladder starts here: it must still meet what T16+ asks
                    return;
                }

                case "drip":
                {
                    var onOff = args.Count < 3 ? "" : args[2].ToLowerInvariant();
                    if (onOff != "on" && onOff != "off") { Msg("Usage: triune drip on|off   (the T11-T14 aug pool: own-tier kills grow all eight augs together)"); return; }
                    var on = onOff == "on";
                    var cfg = TriuneEarning.Mutate(c => c.DripEnabled = on);
                    ShowTriune(cfg, Msg);
                    WarnTriuneVsHitGate(cfg, Msg);
                    return;
                }

                case "rollattack":
                {
                    // the T11-T14 kill roll (2026-11-28): the share of hits that go to War / Void / Melee / Missile / Summon
                    if (args.Count < 3 || !double.TryParse(args[2].TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) || !double.IsFinite(pct) || pct < 0 || pct > 100)
                    { Msg("Usage: triune rollattack <0-100>   (the % of kill-roll augs that go to the attack skills; 80 default)"); return; }
                    pct = Math.Abs(pct);   // "-0" reads as 0, never "-0%"
                    var cfg = TriuneEarning.Mutate(c => c.RollAttackShare = pct / 100.0);
                    Msg(DescribeRoll(cfg));
                    return;
                }

                case "rollcap":
                {
                    if (args.Count < 3 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cap) || cap < 0 || cap > AugRoll.MaxPerHourLimit)
                    { Msg($"Usage: triune rollcap <0-{AugRoll.MaxPerHourLimit:N0}>   (own-tier kills that roll per character per hour; 0 = no cap; 1000 default)"); return; }
                    var cfg = TriuneEarning.Mutate(c => c.RollMaxPerHour = cap);
                    Msg(DescribeRoll(cfg));
                    return;
                }

                case "cilpace":
                    // Creature / Item / Life at a weekly pace of their own on any T15-T25 tier (owner 2026-12-04)
                    HandleCilPace(args, Msg);
                    return;

                case "dripbase":
                {
                    if (args.Count < 4 || !int.TryParse(args[2], out var bc) || !int.TryParse(args[3], out var bi)
                        || bc < 0 || bi < 0 || bc > TriuneEarning.MaxGemBaseCap || bi > TriuneEarning.MaxGemBaseCap)
                    { Msg("Usage: triune dripbase <creature> <item/life>   (the T11 entry ladder; 4000 2000 default)"); return; }
                    var cfg = TriuneEarning.Mutate(c => { c.DripBaseCreature = bc; c.DripBaseItem = bi; });
                    ShowTriune(cfg, Msg);
                    WarnTriuneVsHitGate(cfg, Msg);
                    return;
                }

                case "movestatus":
                    foreach (var line in AugMove.Status())
                        Msg(line);
                    return;

                case "move":
                {
                    var onOff = args.Count < 3 ? "" : args[2].ToLowerInvariant();
                    if (onOff != "on" && onOff != "off") { Msg("Usage: triune move on|off   (the login move of the retired Triune / charm counts)"); return; }
                    var off = onOff == "off";
                    if (!off && session == null)
                    { Msg("Run 'triune move on' in game, not from the server console (it moves online characters)."); return; }
                    var movedNow = 0;
                    TriuneEarning.Mutate(c => c.MoveOff = off);
                    // the audit line only once the change is saved (an unreadable store throws above: nothing changed)
                    ACE.Server.Managers.PlayerManager.BroadcastToAuditChannel(session?.Player, $"{(session != null ? session.Player.Name : "CONSOLE")} set triune move {onOff}");
                    if (!off)
                        movedNow = AugMove.MoveOnline();   // online characters held back while it was off move now
                    Msg($"Triune move at login: {(off ? "OFF" : "ON")}."
                        + (!off ? $" {movedNow:N0} online characters were moved now; the rest move at their next login." : ""));
                    return;
                }

                case "reload":
                    try { TriuneEarning.Reload(); }
                    catch (Exception ex)
                    {
                        Msg($"Hunting rewards: the stored settings could not be read ({ex.Message}) - the running settings are kept.");
                        return;
                    }
                    ShowTriune(TriuneEarning.Current, Msg);
                    // a reload can turn the move back on (a hand-edited store, or settings that read again): online characters
                    // held back meanwhile move now in game; from the console they move at their next login
                    if (!TriuneEarning.LoadFailed && !TriuneEarning.Current.MoveOff)
                    {
                        if (session != null)
                        {
                            var movedNow = AugMove.MoveOnline();
                            if (movedNow > 0)
                                Msg($"{movedNow:N0} online characters were moved now.");
                        }
                        else
                            Msg("Online characters not moved yet move at their next login (or run 'triune move on' in game).");
                    }
                    return;

                case "reset":
                {
                    if (args.Count < 4 || !TryParseDay(args[2], out var day) || !int.TryParse(args[3], out var hour) || hour < 0 || hour > 23)
                    { Msg("Usage: triune reset <day> <hour 0-23> [time zone id...]   e.g. triune reset friday 12 Eastern Standard Time"); return; }
                    var tzId = args.Count > 4 ? string.Join(" ", args.Skip(4)) : null;
                    if (tzId != null)
                    {
                        try { TimeZoneInfo.FindSystemTimeZoneById(tzId); }
                        catch (Exception) { Msg($"Unknown time zone '{tzId}'. Examples: Eastern Standard Time, Central Standard Time, UTC."); return; }
                    }
                    ShowTriune(TriuneEarning.Mutate(c => { c.ResetDay = (int)day; c.ResetHour = hour; if (tzId != null) c.ResetTimeZone = tzId; }), Msg);
                    return;
                }

                case "tier":
                {
                    if (args.Count < 5 || (args.Count - 3) % 2 != 0)
                    { Msg("Usage: " + TriuneUsage); return; }

                    var tiers = new List<int>();
                    var all = args[2].Equals("all", StringComparison.OrdinalIgnoreCase);
                    if (all)
                        for (var t = TriuneEarning.FirstTier; t <= TriuneEarning.MaxTier; t++) tiers.Add(t);
                    else if (int.TryParse(args[2].TrimStart('t', 'T'), out var one) && one >= TriuneEarning.FirstTier && one <= TriuneEarning.MaxTier)
                        tiers.Add(one);
                    else
                    { Msg($"Tier must be {TriuneEarning.FirstTier}-{TriuneEarning.MaxTier} or all ({TriuneEarning.DripMinTier}-{TriuneEarning.DripMaxTier} = the aug drip, {TriuneEarning.MinTier}+ = hunting rewards)."); return; }

                    // an edit and the rows it may touch: with 'all', odds only changes tiers whose kill roll is already on (a tier
                    // kept on its old rules - T15 today - is turned on by its own number), odds2 only the T15+ ones among them.
                    // Each check reads the row as the edits before it left it (they run in the typed order).
                    var edits = new List<(Func<TriuneTierRow, bool> Applies, Action<TriuneTierRow> Edit)>();
                    var skipped = new SortedSet<int>();
                    bool AnyRow(TriuneTierRow r) => true;
                    bool RollRow(TriuneTierRow r) => !all || AugRoll.IsOn(r);
                    bool BandRollRow(TriuneTierRow r) => !TriuneEarning.IsDripTier(r.Tier) && RollRow(r);
                    for (var i = 3; i + 1 < args.Count; i += 2)
                    {
                        var field = args[i].ToLowerInvariant();
                        if (!double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
                        { Msg($"'{args[i + 1]}' is not a number."); return; }

                        // every value finite and inside its range (never NaN / Infinity / 1e308 / a tiny divisor)
                        bool InLimits(double min, double max, string unit)
                        {
                            if (v >= min && v <= max) return true;
                            Msg($"{field} must be {min:0.##} - {max:N0} {unit}.");
                            return false;
                        }
                        switch (field)
                        {
                            case "floor": if (!InLimits(TriuneEarning.MinKph, TriuneEarning.MaxKph, "kills an hour")) return; edits.Add((AnyRow, r => r.FloorKph = v)); break;
                            case "ceiling": if (!InLimits(TriuneEarning.MinKph, TriuneEarning.MaxKph, "kills an hour")) return; edits.Add((AnyRow, r => r.CeilingKph = v)); break;
                            case "slow": if (!InLimits(TriuneEarning.MinWeeks, TriuneEarning.MaxWeeks, "weeks")) return; edits.Add((AnyRow, r => r.SlowWeeks = v)); break;
                            case "fast": if (!InLimits(TriuneEarning.MinWeeks, TriuneEarning.MaxWeeks, "weeks")) return; edits.Add((AnyRow, r => r.FastWeeks = v)); break;
                            case "points": if (v != Math.Floor(v)) { Msg("points must be a whole number."); return; } if (!InLimits(0, TriuneEarning.MaxPoints, "points")) return; edits.Add((AnyRow, r => r.Points = (int)v)); break;
                            case "gemslow": if (!InLimits(TriuneEarning.MinWeeks, TriuneEarning.MaxWeeks, "weeks")) return; edits.Add((AnyRow, r => r.GemSlowWeeks = v)); break;
                            case "gemfast": if (!InLimits(TriuneEarning.MinWeeks, TriuneEarning.MaxWeeks, "weeks")) return; edits.Add((AnyRow, r => r.GemFastWeeks = v)); break;
                            case "odds":
                                // the kill roll (2026-11-28): 1 in N own-tier kills, 0 = off. T11-T14 every kill (off = the pool);
                                // T15+ the first weekly band (off = the old rewards + school gains)
                                if (v != 0 && !InLimits(1, AugRoll.MaxOdds, "kills (0 = off)")) return;
                                // 'all odds 0' would leave no roll tier for a later 'all odds N' to find: tier by tier only
                                if (all && v == 0) { Msg("'tier all odds 0' is refused (a later 'tier all odds N' would find no tier to change) - turn the roll off tier by tier: tier <n> odds 0."); return; }
                                edits.Add((RollRow, r => r.RollOdds = v)); break;
                            case "odds2":
                                // the T15+ kill roll's second weekly band (2026-11-28 step 2): 1 in N, 0 = no rolls in band 2
                                if (!all && tiers.Any(TriuneEarning.IsDripTier)) { Msg($"odds2 is T{TriuneEarning.DripMaxTier + 1}+ only (T11-T14 have no weekly bands)."); return; }
                                if (v != 0 && !InLimits(1, AugRoll.MaxOdds, "kills (0 = none)")) return;
                                edits.Add((BandRollRow, r => r.RollOdds2 = v)); break;
                            default: Msg($"Unknown field '{field}'. Use floor / ceiling / slow / fast / points / gemslow / gemfast / odds / odds2."); return;
                        }
                    }

                    var cfg = TriuneEarning.Mutate(c =>
                    {
                        foreach (var r in c.Tiers.Where(r => tiers.Contains(r.Tier)))
                            foreach (var (applies, edit) in edits)
                            {
                                if (applies(r)) edit(r);
                                else skipped.Add(r.Tier);
                            }
                        // the same limit as 'cilpace' (owner 2026-12-04): floor / ceiling / slow / fast / points / odds can all move
                        // what one kill of a Creature / Item / Life reward row is worth
                        RefuseTooQuick(c, tiers);
                    });
                    foreach (var r in cfg.Tiers.Where(r => tiers.Contains(r.Tier)))
                        Msg(DescribeTriuneTier(cfg, r));
                    Msg("(A ceiling at or below the floor, or fast weeks above slow weeks, is corrected when saved.)");
                    if (skipped.Count > 0)
                        Msg($"'all' left odds / odds2 alone on {string.Join(", ", skipped.Select(t => "T" + t))} (kill roll off there, or no weekly bands for odds2) - set a tier by its number to change it.");
                    WarnTriuneVsHitGate(cfg, Msg);
                    return;
                }

                default:
                    Msg("Usage: " + TriuneUsage);
                    return;
            }
        }

        /// <summary>
        /// '/zonecontrol triune cilpace [&lt;15-25|all&gt; [&lt;fast weeks&gt; [&lt;slow weeks&gt;] | off]]' (owner 2026-12-04: "a command ...
        /// that can change the pacing for any tier when run by an admin"): Creature / Item / Life at a weekly pace of their own on
        /// any T15-T25 tier. It sets the tier's slow / fast weeks - read by the Creature / Item / Life rewards only (Rate1 /
        /// Rate2); the attack skills read gemslow / gemfast, the bands and the roll's odds, none of which change - and, on a
        /// kill-roll tier, takes Creature / Item / Life off the roll (CilBands: the roll then grows the attack skills only, at the
        /// same chance). Fast weeks = around the clock at the ceiling kph or more, the quickest a tier can be finished; slow =
        /// at the floor kph (1.5 x fast if left out, today's 6 / 4 shape). 'off' puts Creature / Item / Life back on the roll.
        /// T11-T14 are refused: Creature / Item / Life can be bought with luminance up to the T14 end there, so a kill pace sets
        /// no minimum. No tier = every tier's pace (looking is Developer, a change Admin - see HandleTriune).
        /// </summary>
        private static void HandleCilPace(List<string> args, Action<string> Msg)
        {
            var cfg = TriuneEarning.Current;
            if (args.Count == 2)
            {
                foreach (var r in cfg.Tiers.Where(r => r.Tier >= TriuneEarning.MinTier))
                    Msg("  " + TriuneEarning.CilPaceText(r));
                return;
            }

            var tiers = new List<int>();
            var tierArg = args[2].TrimStart('t', 'T');
            if (args[2].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                for (var t = TriuneEarning.MinTier; t <= TriuneEarning.MaxTier; t++)
                    tiers.Add(t);
            }
            else if (int.TryParse(tierArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var one) && one >= TriuneEarning.MinTier && one <= TriuneEarning.MaxTier)
                tiers.Add(one);
            else if (int.TryParse(tierArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var low) && TriuneEarning.IsDripTier(low))
            {
                Msg($"T{low}: Creature, Item and Life can be bought with luminance up to the T{TriuneEarning.DripMaxTier} end, so no kill pace sets how long a tier takes there."
                    + $" cilpace covers T{TriuneEarning.MinTier}-T{TriuneEarning.MaxTier}; T{low}'s kill share is set with 'tier {low} odds' (or the pool weeks).");
                return;
            }
            else
            {
                Msg(CilPaceUsage);
                return;
            }

            if (args.Count == 3)
            {
                foreach (var r in cfg.Tiers.Where(r => tiers.Contains(r.Tier)))
                    Msg("  " + TriuneEarning.CilPaceText(r));
                return;
            }

            var off = args[3].Equals("off", StringComparison.OrdinalIgnoreCase);
            if (args.Count > 5 || (off && args.Count != 4))
            {
                Msg(CilPaceUsage);
                return;
            }

            TriuneEarning.Config saved;
            if (off)
                saved = TriuneEarning.Mutate(c =>
                {
                    foreach (var r in c.Tiers.Where(r => tiers.Contains(r.Tier)))
                        r.CilBands = false;
                });
            else
            {
                if (!double.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var fast) || !double.IsFinite(fast)
                    || fast < TriuneEarning.MinWeeks || fast > TriuneEarning.MaxWeeks)
                {
                    Msg(FormattableString.Invariant($"Fast weeks must be {TriuneEarning.MinWeeks:0.##} - {TriuneEarning.MaxWeeks:N0}. ") + CilPaceUsage);
                    return;
                }
                var slow = Math.Min(TriuneEarning.MaxWeeks, fast * TriuneEarning.CilSlowPerFast);
                if (args.Count == 5 && (!double.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out slow) || !double.IsFinite(slow)
                    || slow < fast || slow > TriuneEarning.MaxWeeks))
                {
                    Msg(FormattableString.Invariant($"Slow weeks must be from the fast weeks ({fast:0.##}) to {TriuneEarning.MaxWeeks:N0}. ") + CilPaceUsage);
                    return;
                }
                saved = TriuneEarning.Mutate(c =>
                {
                    foreach (var r in c.Tiers.Where(r => tiers.Contains(r.Tier)))
                    {
                        r.CilBands = true;
                        r.SlowWeeks = slow;
                        r.FastWeeks = fast;
                    }
                    RefuseTooQuick(c, tiers);
                });
            }
            foreach (var r in saved.Tiers.Where(r => tiers.Contains(r.Tier)))
                Msg("  " + TriuneEarning.CilPaceText(r));
            // 'off' moves nothing on a tier without the kill roll: its Creature / Item / Life already earn on its slow / fast weeks
            var noRoll = saved.Tiers.Where(r => tiers.Contains(r.Tier) && !AugRoll.IsOn(r)).Select(r => "T" + r.Tier).ToList();
            if (off && noRoll.Count > 0)
                Msg($"  {string.Join(", ", noRoll)}: no kill roll there, so 'off' changes nothing - Creature / Item / Life earn on the tier's slow / fast weeks ('cilpace <tier> <fast> [slow]' sets them).");
            Msg("  The attack skills' pace is unchanged (gemslow / gemfast, the bands and the roll's odds are not touched).");
        }

        /// <summary>
        /// The rows an edit touched, as they will be saved, may not pay Creature / Item / Life faster than one kill can grant
        /// (TriuneEarning.RewardsFitOneKill; GrantRewards drops whole rewards past the limit - CodeRabbit #660). Called inside
        /// TriuneEarning.Mutate: it throws InvalidOperationException naming the tiers, so the whole edit is refused, the store
        /// stays as it was and HandleTriune shows the message. Only rows whose rewards read the slow / fast weeks count
        /// (TriuneEarning.CilRewardsReadWeeks).
        /// </summary>
        private static void RefuseTooQuick(TriuneEarning.Config c, List<int> tiers)
        {
            TriuneEarning.Normalize(c);   // the numbers as they will be saved (Mutate normalizes again; the same result)
            var tooQuick = c.Tiers.Where(r => tiers.Contains(r.Tier) && TriuneEarning.CilRewardsReadWeeks(r) && !TriuneEarning.RewardsFitOneKill(r))
                .Select(r => "T" + r.Tier).ToList();
            if (tooQuick.Count > 0)
                throw new InvalidOperationException($"{string.Join(", ", tooQuick)}: one kill would be worth more than {TriuneEarning.MaxRewardsPerKill} Creature / Item / Life rewards"
                    + " (the most a kill grants) at that pace on those bands - give it more weeks or wider bands. Nothing was changed.");
        }

        /// <summary>
        /// Each tier's rewards should end where the NEXT tier's gates start (weapon scaling MinWieldCreature / MinWieldAugs /
        /// MinWieldLife) - the two are tuned separately, so say so when they part (e.g. points 400 at T15 strands players 100
        /// short of what T16 asks).
        /// </summary>
        private static void WarnTriuneVsHitGate(TriuneEarning.Config cfg, Action<string> Msg)
        {
            // the coin-bought Triune and charms are retired: past the luminance caps only rewards and school gems climb
            if (!cfg.Enabled || !cfg.GemsEnabled)
                Msg($"  WARNING: hunting rewards {(cfg.Enabled ? "ON" : "OFF")}, school gems {(cfg.GemsEnabled ? "ON" : "OFF")} - with either OFF nobody new can climb past T15 (T16 asks past the luminance caps).");
            for (var t = TriuneEarning.FirstTier; t < TriuneEarning.MaxTier; t++)
            {
                var next = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.GetTier(t + 1);
                if (next == null) continue;
                var c = TriuneEarning.DripCeiling(cfg, t, cfg.DripBaseCreature);
                var i = TriuneEarning.DripCeiling(cfg, t, cfg.DripBaseItem);
                if (next.MinWieldCreature > 0 && next.MinWieldCreature != c)
                    Msg($"  WARNING: T{t} rewards end at Creature {c:N0}, but T{t + 1} asks for {next.MinWieldCreature:N0} (weapon scaling MinWieldCreature).");
                if (next.MinWieldAugs > 0 && next.MinWieldAugs != i)
                    Msg($"  WARNING: T{t} rewards end at Item {i:N0}, but T{t + 1} asks for {next.MinWieldAugs:N0} (weapon scaling MinWieldAugs).");
                if (next.MinWieldLife > 0 && next.MinWieldLife != i)
                    Msg($"  WARNING: T{t} rewards end at Life {i:N0}, but T{t + 1} asks for {next.MinWieldLife:N0} (weapon scaling MinWieldLife).");
                // the attack school gate (every tier since 2026-11-22): a tier's school gems should end where the next tier asks
                var g = TriuneEarning.GemCeiling(cfg, t);
                if (next.MinWieldSkillCharm > 0 && next.MinWieldSkillCharm != g)
                    Msg($"  WARNING: T{t} school gems end at {g:N0}, but T{t + 1} starts at {next.MinWieldSkillCharm:N0} attack skill augs (weapon scaling minwieldskillcharm).");
            }
        }

        /// <summary>
        /// [[ZCTR]] (2026-11-02, the plugin's Triune page): on=0|1|gems=0|1|base=N|day=0-6|hour=0-23|tz=id|next=text|
        /// t=tier~floor~ceiling~slow~fast~points~gemslow~gemfast;... - fields by NAME, numbers invariant; tz ids hold none of | ~ ;
        /// </summary>
        private static string BuildTriunePayload(TriuneEarning.Config cfg)
        {
            static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
            static string Row(TriuneTierRow r) => string.Join("~", r.Tier.ToString(CultureInfo.InvariantCulture), N(r.FloorKph), N(r.CeilingKph),
                N(r.SlowWeeks), N(r.FastWeeks), r.Points.ToString(CultureInfo.InvariantCulture), N(r.GemSlowWeeks), N(r.GemFastWeeks));
            // t= stays T15+ (what the plugin page has always read); the T11-T14 drip rows ride at the END as dt= (append-only)
            var tiers = string.Join(";", cfg.Tiers.Where(r => r.Tier >= TriuneEarning.MinTier).Select(Row));
            var dripTiers = string.Join(";", cfg.Tiers.Where(r => TriuneEarning.IsDripTier(r.Tier)).Select(Row));
            return "[[ZCTR]]" + string.Join("|",
                "on=" + (cfg.Enabled ? "1" : "0"),
                "gems=" + (cfg.GemsEnabled ? "1" : "0"),
                "base=" + cfg.GemBaseCap.ToString(CultureInfo.InvariantCulture),
                "day=" + cfg.ResetDay.ToString(CultureInfo.InvariantCulture),
                "hour=" + cfg.ResetHour.ToString(CultureInfo.InvariantCulture),
                "tz=" + (cfg.ResetTimeZone ?? "UTC").Replace("|", "").Replace("~", "").Replace(";", ""),
                "next=" + TriuneEarning.NextResetText(cfg).Replace("|", " "),
                "t=" + tiers,
                "drip=" + (cfg.DripEnabled ? "1" : "0"),
                "dbase=" + cfg.DripBaseCreature.ToString(CultureInfo.InvariantCulture) + "~" + cfg.DripBaseItem.ToString(CultureInfo.InvariantCulture),
                "dt=" + dripTiers,
                // 2026-11-25, appended: 1 = T15+ school gains drop as corpse gems (the old way), 0 = straight onto the aug
                "loot=" + (cfg.GemsAsLoot ? "1" : "0"),
                // 2026-11-28, appended: the T11-T14 kill roll - attack share %, hourly cap, tier~odds per T11-T14 row (0 = off)
                "rattack=" + N(cfg.RollAttackShare * 100),
                "rcap=" + cfg.RollMaxPerHour.ToString(CultureInfo.InvariantCulture),
                "rodds=" + string.Join(";", cfg.Tiers.Where(r => TriuneEarning.IsDripTier(r.Tier)).Select(r => r.Tier.ToString(CultureInfo.InvariantCulture) + "~" + N(r.RollOdds))),
                // 2026-11-28 step 2, appended: the T15+ kill roll - tier~band-1 odds~band-2 odds per T15-T25 row (0 = off)
                "rodds15=" + string.Join(";", cfg.Tiers.Where(r => !TriuneEarning.IsDripTier(r.Tier)).Select(r => r.Tier.ToString(CultureInfo.InvariantCulture) + "~" + N(r.RollOdds) + "~" + N(r.RollOdds2))),
                // 2026-12-03, appended: 1 = T15+ attack skills stop past both weekly bands ('skillstop on'), 0 = they keep the
                // second band's pace there (the default)
                "sstop=" + (cfg.SkillsStopWeekly ? "1" : "0"),
                // 2026-12-04, appended: the kill-roll tiers whose Creature / Item / Life earn on a weekly pace of their own
                // ('cilpace'; the t= row's slow / fast are theirs, the roll grows the attack skills only), ';'-separated, may be empty
                "cilb=" + string.Join(";", cfg.Tiers.Where(r => TriuneEarning.CilOnBands(r)).Select(r => r.Tier.ToString(CultureInfo.InvariantCulture))));
        }

        private static bool TryParseDay(string s, out DayOfWeek day)
        {
            day = DayOfWeek.Friday;
            if (int.TryParse(s, out var n) && n >= 0 && n <= 6) { day = (DayOfWeek)n; return true; }
            foreach (DayOfWeek d in Enum.GetValues(typeof(DayOfWeek)))
                if (d.ToString().StartsWith(s, StringComparison.OrdinalIgnoreCase) && s.Length >= 2) { day = d; return true; }
            return false;
        }

        private static void ShowTriune(TriuneEarning.Config cfg, Action<string> Msg)
        {
            Msg($"Hunting rewards T15-T25 ('on' / 'off'): {(cfg.Enabled ? "ON" : "OFF")}. Own-tier kills only, top damager; each reward +1 to ONE of Creature / Item / Life at random (Points rolls per school per tier), straight onto the aug count, up to the tier's end.");
            Msg($"T11-T14 aug pool ('drip on' / 'drip off'): {(cfg.DripEnabled ? "ON" : "OFF")}. Each own-tier kill's value grows Creature, Item, Life and the five attack skills (War / Void / Melee / Missile / Summon) together, priced like the luminance NPC (skills at half), all eight reaching the next tier's gate on the same day.");
            Msg(DescribeRoll(cfg));
            // owner 2026-12-04: every hunting aug as an earned gem instead of the +1
            Msg(cfg.GemsAsLoot
                ? "  Hunting augs as gems ('gemloot on'): every gain above drops as an earned gem of that aug in the top damager's corpse, at the same pace; the earner uses it with a double-click or /usegems (Yes / No first), up to the end of the tier it dropped at. Gems stack to 1,000."
                : "  Hunting augs as gems ('gemloot off'): every gain above adds +1 straight onto the aug.");
            // owner 2026-12-04: the kill-roll tiers whose Creature / Item / Life earn on a weekly pace of their own
            var ownPaceTiers = cfg.Tiers.Where(r => TriuneEarning.CilOnBands(r)).Select(r => "T" + r.Tier).ToList();
            Msg("  Creature / Item / Life on a weekly pace of their own beside the kill roll ('cilpace'): "
                + (ownPaceTiers.Count > 0 ? string.Join(", ", ownPaceTiers) + " - there a roll that picks one of them adds nothing." : "none."));
            Msg($"  Ladder from Creature {cfg.DripBaseCreature:N0} / Item-Life {cfg.DripBaseItem:N0} at T11 ('dripbase'). Login move of the retired Triune / charm counts: {(cfg.MoveOff ? "OFF" : "ON")}.");
            Msg($"T15+ attack skill gains ('gems on' / 'gems off'): {(cfg.GemsEnabled ? "ON" : "OFF")}, {(cfg.GemsAsLoot ? "as corpse gems ('gemloot on')" : "straight onto the aug")}. A roll per skill at the floor ({cfg.GemBaseCap:N0}) and under the tier's ceiling."
                + (cfg.SkillsStopWeekly ? " Past both weekly bands they stop with Creature / Item / Life until the week turns ('skillstop on')."
                    : " Past both weekly bands they keep the second band's pace; Creature / Item / Life stop there ('skillstop off')."));
            Msg($"  Week turns {(DayOfWeek)cfg.ResetDay} {cfg.ResetHour:00}:00 {cfg.ResetTimeZone} (next: {TriuneEarning.NextResetText(cfg)}).");
            foreach (var r in cfg.Tiers)
                Msg(DescribeTriuneTier(cfg, r));
        }

        private static string DescribeRoll(TriuneEarning.Config cfg)
            => $"  Kill roll (a tier's 'odds' > 0: T11-T14 replaces the pool, T15+ the rewards + skill gains inside the weekly bands): {cfg.RollAttackShare * 100:0.#}% of hits to War / Void / Melee / Missile / Summon, the rest to Creature / Item / Life ('rollattack');"
                + $" a capped aug re-rolls to the open ones; {(cfg.RollMaxPerHour > 0 ? $"first {cfg.RollMaxPerHour:N0} own-tier kills an hour roll" : "no hourly cap")} ('rollcap').";

        private static string DescribeTriuneTier(TriuneEarning.Config cfg, TriuneTierRow r)
        {
            if (TriuneEarning.IsDripTier(r.Tier) && AugRoll.IsOn(r))
                return $"  T{r.Tier} (kill roll): 1 in {r.RollOdds:N0} own-tier kills adds +1 to one aug, no weekly bands, ends at Creature {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseCreature):N0} / the rest {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseItem):N0} ('odds 0' = back to the pool)";
            if (AugRoll.IsOn(r))
            {
                // past both weekly bands (owner 2026-12-03): the second band's odds for the attack skills only, unless 'skillstop on'
                // or 'rollattack 0'
                var pastOdds = AugRoll.SkillOnlyOddsFor(cfg, r, TriuneEarning.IsDripTier(r.Tier), double.PositiveInfinity);
                // Creature / Item / Life on a weekly pace of their own (owner 2026-12-04, 'cilpace'): the roll is the attack skills'
                var ownPace = TriuneEarning.CilOnBands(r);
                return $"  T{r.Tier} (kill roll{(ownPace ? " for the attack skills only" : "")}, weekly bands): first {TriuneEarning.Band1Kills(r):N0} kills a week 1 in {r.RollOdds:N0}"
                    + (r.RollOdds2 >= 1 ? $", next {TriuneEarning.Band2Kills(r):N0} 1 in {r.RollOdds2:N0}" : "")
                    + (pastOdds >= 1 ? $", then 1 in {pastOdds:N0} for the attack skills only (a Creature / Item / Life pick adds nothing)" : ", then nothing") + "; no floor,"
                    + $" ends at Creature {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseCreature):N0} / the rest {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseItem):N0}"
                    + (!ownPace ? ""
                        : $"; Creature / Item / Life on their own pace ('cilpace'): {r.Points} rolls each | floor {r.FloorKph:0.#} kph = {r.SlowWeeks:0.#} wk"
                            + $" ({TriuneEarning.RewardPace(TriuneEarning.Rate1(r))} to {TriuneEarning.Band1Kills(r):N0}/wk) | ceiling {r.CeilingKph:0.#} kph = {r.FastWeeks:0.#} wk"
                            + $" ({TriuneEarning.RewardPace(TriuneEarning.Rate2(r))} to {TriuneEarning.Band1Kills(r) + TriuneEarning.Band2Kills(r):N0}/wk)")
                    + $" (bands = floor {r.FloorKph:0.#} / ceiling {r.CeilingKph:0.#} kph x 168; 'odds 0' = back to the rewards + school gains)";
            }
            if (TriuneEarning.IsDripTier(r.Tier))
                return $"  T{r.Tier} (aug pool): tier value {AugPool.TierValue(cfg, r.Tier) / 1e12:0.0}T, ends at Creature {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseCreature):N0} / the rest {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseItem):N0}"
                    + $" | floor {r.FloorKph:0.#} kph = {r.SlowWeeks:0.##} wk ({AugPool.ValueOfRate(cfg, r, TriuneEarning.Rate1(r)) / 1e6:N0}M a kill to {TriuneEarning.Band1Kills(r):N0}/wk)"
                    + $" | ceiling {r.CeilingKph:0.#} kph = {r.FastWeeks:0.##} wk ({AugPool.ValueOfRate(cfg, r, TriuneEarning.Rate2(r)) / 1e6:N0}M a kill to {TriuneEarning.Band1Kills(r) + TriuneEarning.Band2Kills(r):N0}/wk)";
            var done = $"ends at Creature {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseCreature):N0} / Item-Life {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseItem):N0}";
            return $"  T{r.Tier}: {r.Points} rolls per school, {done} | floor {r.FloorKph:0.#} kph = {r.SlowWeeks:0.#} wk"
                + $" ({TriuneEarning.RewardPace(TriuneEarning.Rate1(r))} to {TriuneEarning.Band1Kills(r):N0}/wk)"
                + $" | ceiling {r.CeilingKph:0.#} kph = {r.FastWeeks:0.#} wk ({TriuneEarning.RewardPace(TriuneEarning.Rate2(r))} to"
                + $" {TriuneEarning.Band1Kills(r) + TriuneEarning.Band2Kills(r):N0}/wk)"
                + $" | gems {r.GemSlowWeeks:0.#} / {r.GemFastWeeks:0.#} wk: 1 per {TriuneEarning.KillsPerPoint(TriuneEarning.GemChance1(r))}"
                + $" then 1 per {TriuneEarning.KillsPerPoint(TriuneEarning.GemChance2(r))} kills per school"
                + (TriuneEarning.SkillChancePastBands(cfg, r) > 0 ? " (the same past the bands)" : " (none past the bands)")
                + $", school ceiling {TriuneEarning.GemCeiling(cfg, r.Tier):N0}";
        }
    }
}
