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
            + "rollcap <kills an hour, 0 = no cap>";

        private static readonly HashSet<string> TriuneWriteVerbs = new() { "on", "off", "gems", "gemloot", "skillstop", "gembase", "drip", "dripbase", "reload", "reset", "tier", "move", "rollcap" };

        /// <param name="args">The re-tokenized /zonecontrol arguments: args[0] is "triune", args[1] the verb.</param>
        private static void HandleTriune(Session session, List<string> args, Action<string> Msg)
        {
            var verb = args.Count > 1 ? args[1].ToLowerInvariant() : "show";

            // Triune is augmentation power: looking is Developer (the /zonecontrol level), changing it is Admin, like a Bounty
            // (a mistyped verb gets the usage line below, not this)
            if (TriuneWriteVerbs.Contains(verb) && session != null && session.AccessLevel < AccessLevel.Admin)
            { Msg("Changing the hunting rewards needs Admin access."); return; }

            try
            {
                HandleTriuneVerb(session, verb, args, Msg);
            }
            catch (InvalidOperationException ex)
            {
                // the store could not be read (TriuneEarning refuses to save over it) - nothing changed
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
                    if (onOff != "on" && onOff != "off") { Msg("Usage: triune gemloot on|off   (off = T15+ attack skills and Summon gain straight onto the aug; on = the old corpse gems for the attack skills - Summon has no gem and still gains straight onto the aug)"); return; }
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
                    { Msg("Usage: triune skillstop on|off   (off = T15+ attack skills and Summon keep the second band's pace past both weekly bands; on = they stop there with Creature / Item / Life until the week turns)"); return; }
                    var on = onOff == "on";
                    var cfg = TriuneEarning.Mutate(c => c.SkillsStopWeekly = on);
                    ShowTriune(cfg, Msg);
                    return;
                }

                case "gembase":
                {
                    if (args.Count < 3 || !int.TryParse(args[2], out var b) || b < 0 || b > TriuneEarning.MaxGemBaseCap)
                    { Msg($"Usage: triune gembase <0-{TriuneEarning.MaxGemBaseCap:N0}>   (the T15+ school ceiling base: T15 ends at base + 500; 4000 default. No school floor since 2026-12-03)"); return; }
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
                    // retired 2026-12-03 (owner: "remove the weights on school vs creature item and life"): nothing to set any more
                    Msg("rollattack is retired: a kill-roll hit picks among the augs still under the tier's end, weighted by the luminance price of each one's next +1 (no attack-skill share).");
                    return;

                case "rollcap":
                {
                    if (args.Count < 3 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cap) || cap < 0 || cap > AugRoll.MaxPerHourLimit)
                    { Msg($"Usage: triune rollcap <0-{AugRoll.MaxPerHourLimit:N0}>   (own-tier kills that roll per character per hour; 0 = no cap; 1000 default)"); return; }
                    var cfg = TriuneEarning.Mutate(c => c.RollMaxPerHour = cap);
                    Msg(DescribeRoll(cfg));
                    return;
                }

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
                // 2026-11-28, appended: the T11-T14 kill roll - attack share %, hourly cap, tier~odds per T11-T14 row (0 = off).
                // Since 2026-12-03 no 'rollattack': rattack = the schools' share (four attack skills + Summon) with all eight open at
                // one price (5 of 8 = 62.5); the real pick leans to the cheaper augs (rcost= below)
                "rattack=" + N(AugRoll.EvenAttackShare * 100),
                "rcap=" + cfg.RollMaxPerHour.ToString(CultureInfo.InvariantCulture),
                "rodds=" + string.Join(";", cfg.Tiers.Where(r => TriuneEarning.IsDripTier(r.Tier)).Select(r => r.Tier.ToString(CultureInfo.InvariantCulture) + "~" + N(r.RollOdds))),
                // 2026-11-28 step 2, appended: the T15+ kill roll - tier~band-1 odds~band-2 odds per T15-T25 row (0 = off)
                "rodds15=" + string.Join(";", cfg.Tiers.Where(r => !TriuneEarning.IsDripTier(r.Tier)).Select(r => r.Tier.ToString(CultureInfo.InvariantCulture) + "~" + N(r.RollOdds) + "~" + N(r.RollOdds2))),
                // 2026-12-03, appended: 1 = T15+ attack skills stop past both weekly bands ('skillstop on'), 0 = they keep the
                // second band's pace there (the default)
                "sstop=" + (cfg.SkillsStopWeekly ? "1" : "0"),
                // 2026-12-03, appended: the kill roll's price weights - the cheapest open aug's weight over the dearest's (2 = twice
                // as likely; AugRoll.CostWeights)
                "rcost=" + N(AugRoll.CheapWeight / AugRoll.DearWeight));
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
            Msg($"T11-T14 aug pool ('drip on' / 'drip off'): {(cfg.DripEnabled ? "ON" : "OFF")}. Each own-tier kill's value grows Creature, Item, Life, all four attack skills and Summon together, priced like the luminance NPC (skills and Summon at half), all eight reaching the next tier's gate on the same day.");
            Msg(DescribeRoll(cfg));
            Msg($"  Ladder from Creature {cfg.DripBaseCreature:N0} / Item-Life {cfg.DripBaseItem:N0} at T11 ('dripbase'). Login move of the retired Triune / charm counts: {(cfg.MoveOff ? "OFF" : "ON")}.");
            Msg($"T15+ attack skill and Summon gains ('gems on' / 'gems off'): {(cfg.GemsEnabled ? "ON" : "OFF")}, {(cfg.GemsAsLoot ? "as corpse gems ('gemloot on'; Summon has no gem and still gains straight onto the aug)" : "straight onto the aug ('gemloot off')")}. A roll per school (War / Void / Melee / Missile / Summon) from any count up to the tier's ceiling (base {cfg.GemBaseCap:N0} + the tier's points; no floor since 2026-12-03)."
                + (cfg.SkillsStopWeekly ? " Past both weekly bands they stop with Creature / Item / Life until the week turns ('skillstop on')."
                    : " Past both weekly bands they keep the second band's pace; Creature / Item / Life stop there ('skillstop off')."));
            Msg($"  Week turns {(DayOfWeek)cfg.ResetDay} {cfg.ResetHour:00}:00 {cfg.ResetTimeZone} (next: {TriuneEarning.NextResetText(cfg)}).");
            foreach (var r in cfg.Tiers)
                Msg(DescribeTriuneTier(cfg, r));
        }

        private static string DescribeRoll(TriuneEarning.Config cfg)
            => $"  Kill roll (a tier's 'odds' > 0: T11-T14 replaces the pool, T15+ the rewards + skill gains inside the weekly bands): each hit adds +1 to one aug still under the tier's end, weighted by the luminance price of its next +1 (the cheapest open aug {AugRoll.CheapWeight:0.#}, the dearest {AugRoll.DearWeight:0.#}, the rest in between);"
                + $" {(cfg.RollMaxPerHour > 0 ? $"first {cfg.RollMaxPerHour:N0} own-tier kills an hour roll" : "no hourly cap")} ('rollcap').";

        private static string DescribeTriuneTier(TriuneEarning.Config cfg, TriuneTierRow r)
        {
            if (TriuneEarning.IsDripTier(r.Tier) && AugRoll.IsOn(r))
                return $"  T{r.Tier} (kill roll): 1 in {r.RollOdds:N0} own-tier kills adds +1 to one aug, no weekly bands, ends at Creature {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseCreature):N0} / the rest {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseItem):N0} ('odds 0' = back to the pool)";
            if (AugRoll.IsOn(r))
            {
                // past both weekly bands (owner 2026-12-03): the second band's odds for the schools only, unless 'skillstop on'
                var pastOdds = AugRoll.SkillOnlyOddsFor(cfg, r, TriuneEarning.IsDripTier(r.Tier), double.PositiveInfinity);
                return $"  T{r.Tier} (kill roll, weekly bands): first {TriuneEarning.Band1Kills(r):N0} kills a week 1 in {r.RollOdds:N0}"
                    + (r.RollOdds2 >= 1 ? $", next {TriuneEarning.Band2Kills(r):N0} 1 in {r.RollOdds2:N0}" : "")
                    + (pastOdds >= 1 ? $", then 1 in {pastOdds:N0} for the attack skills and Summon only (a Creature / Item / Life pick adds nothing)" : ", then nothing") + "; no floor,"
                    + $" ends at Creature {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseCreature):N0} / the rest {TriuneEarning.DripCeiling(cfg, r.Tier, cfg.DripBaseItem):N0}"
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
