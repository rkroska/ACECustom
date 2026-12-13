using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// The Bounty Hunters Charm (owner 2026-12-13, from a colleague's proposal). While it is switched on, every item bounty
    /// the player starts asks for fewer kills, worked out once when the bounty starts (ItemBounties.Commit); the reward
    /// stays the same. Its level lives on the PLAYER as the Prestige Coins put in with Charm Infusion Gems (PropertyInt64
    /// BountyHuntersCharmCoins, Player_CharmLevels.cs), as the levelled combat charms do - but it starts at level 0 (no
    /// coins, no discount), and it is not a combat charm: no T11+ rule, no zone cap, its level counts in full everywhere.
    ///
    /// Levels 0-100 (owner: "a 4% price per growth", "remove the level 20 cap", the reward "weighted towards the upper end,
    /// where the cost is highest", "at level 100 a 5000 kill requirement bounty would be reduced to 2500", "start slow at
    /// level 1 with the reductions in kills and ramp up"):
    /// - The price: "coins20" coins reach level 20 in all (6,720 = a week at 40 coins an hour, around the clock), each level
    ///   costing "coingrowth" times the one before (1.04). Level 100 takes 279,294.
    /// - The cut: "percent100" at level 100 (50 = half the kills), each level adding "ramp" times what the level before
    ///   added (1.04, the price growth, so every coin buys the same cut: level 1 takes 0.04 pct, level 20 1.2, level 50 6.2,
    ///   level 90 33.5). Never more than 90 pct, and a bounty always asks for at least 1 kill.
    /// - "maxlevel" (100) can hold everyone lower while the curves stay as they are.
    /// All live: /charm bountyhunters &lt;key&gt; &lt;value&gt; (kept in charm_settings). A price change re-levels everyone from
    /// the coins they have put in; coins are never refunded.
    /// </summary>
    public static partial class CharmSettingsManager
    {
        public static BountyHuntersBlock BountyHunters { get; } = new();

        /// <summary>The coin-levelled charm (a levelled combat charm, or the Bounty Hunters Charm) that grants this ability;
        /// null for any other ability.</summary>
        public static ICoinLevels CoinLevelsFor(int abilityId) =>
            abilityId == CharmAbilityRegistry.BountyHuntersAbilityId ? (ICoinLevels)BountyHunters : LeveledBlockFor(abilityId);

        /// <summary>The ability id a coin-levelled charm's /charm name stands for (a levelled combat charm, or
        /// bountyhunters); 0 when the name is not one.</summary>
        public static int CoinLevelsAbilityId(string charmName) =>
            charmName == BountyHuntersBlock.CharmName ? CharmAbilityRegistry.BountyHuntersAbilityId : LeveledAbilityId(charmName);

        /// <summary>The Bounty Hunters Charm's settings and curves. Reads are lock-free (a bounty start, an appraisal): every
        /// change builds a new <see cref="Values"/> and swaps it in whole.</summary>
        public sealed class BountyHuntersBlock : ICharmBlock, ICoinLevels
        {
            /// <summary>Its /charm name and charm_settings rows.</summary>
            public const string CharmName = "bountyhunters";
            /// <summary>The level "coins20" reaches: the price curve is anchored there.</summary>
            public const int PriceAnchorLevel = 20;
            /// <summary>The highest level: both curves run to it, "percent100" is its cut, and maxlevel is at most this.</summary>
            public const int CurveTop = 100;
            /// <summary>The most a bounty's kills can be cut, in pct, whatever the settings say.</summary>
            public const int MaxDiscountPercent = 90;

            public const int DefaultMaxLevel = 100;
            /// <summary>A week of Prestige Coins at 40 an hour, around the clock: 40 x 24 x 7.</summary>
            public const long DefaultCoins20 = 6720;
            public const double DefaultCoinGrowth = 1.04;
            public const double DefaultPercent100 = 50.0;
            /// <summary>The same as the price growth: every coin buys the same cut.</summary>
            public const double DefaultRamp = 1.04;

            public const long MinCoins20 = 1000, MaxCoins20 = 10_000_000;
            /// <summary>The most coingrowth and ramp can be.</summary>
            public const double MaxGrowth = 1.2;

            /// <summary>One consistent set of settings and the two tables worked out from it.</summary>
            private sealed class Values
            {
                public readonly bool Enabled;
                public readonly int MaxLevel;
                public readonly long Coins20;
                public readonly double CoinGrowth;
                public readonly double Percent100;
                public readonly double Ramp;
                /// <summary>Coins that reach each level, index = level 0-100.</summary>
                public readonly long[] Reach;
                /// <summary>The cut of each level in basis points, index = level 0-100.</summary>
                public readonly int[] Cut;

                public Values(bool enabled, int maxLevel, long coins20, double coinGrowth, double percent100, double ramp)
                {
                    Enabled = enabled; MaxLevel = maxLevel; Coins20 = coins20; CoinGrowth = coinGrowth; Percent100 = percent100; Ramp = ramp;
                    Reach = ReachTable(coins20, coinGrowth);
                    Cut = CutTable(percent100, ramp);
                }

                public Values With(bool? enabled = null, int? maxLevel = null, long? coins20 = null, double? coinGrowth = null, double? percent100 = null, double? ramp = null) =>
                    new Values(enabled ?? Enabled, maxLevel ?? MaxLevel, coins20 ?? Coins20, coinGrowth ?? CoinGrowth, percent100 ?? Percent100, ramp ?? Ramp);
            }

            private static Values Defaults() =>
                new Values(true, DefaultMaxLevel, DefaultCoins20, DefaultCoinGrowth, DefaultPercent100, DefaultRamp);

            private volatile Values v = Defaults();

            /// <summary>One settings change at a time: the console and the game run /charm on different threads, and a change
            /// copies the snapshot it read, so two at once could undo each other (CodeRabbit). Readers stay lock-free. The
            /// save to charm_settings is ordered by CharmSettingsManager's own lock (TrySet), which is held around this one.</summary>
            private readonly object writeLock = new object();

            // -- the curves (pure: the live tables are built from these) -------------------------------------------------

            /// <summary>Coins that reach each level 0-100 on a price curve: level 20 at exactly <paramref name="coins20"/>,
            /// each level costing <paramref name="growth"/> times the one before (1 = every level the same), in whole coins,
            /// every level at least 1 coin.</summary>
            public static long[] ReachTable(long coins20, double growth)
            {
                var reach = new long[CurveTop + 1];
                var g = double.IsFinite(growth) ? Math.Max(1.0, growth) : 1.0;
                var flat = g - 1 < 1e-9;
                var anchor = flat ? PriceAnchorLevel : Math.Pow(g, PriceAnchorLevel) - 1;
                for (var level = 1; level <= CurveTop; level++)
                {
                    var share = flat ? level : Math.Pow(g, level) - 1;
                    // share / anchor first: it is exactly 1 at level 20, so level 20 costs exactly coins20
                    var raw = Math.Min(coins20 * (share / anchor), 9e15);
                    reach[level] = Math.Max(reach[level - 1] + 1, (long)Math.Round(raw, MidpointRounding.AwayFromZero));
                }
                return reach;
            }

            /// <summary>The cut a level gives, in basis points (100 = 1 pct): <paramref name="percent100"/> at level 100, each
            /// level adding <paramref name="ramp"/> times what the level before added (1 = every level the same), so it starts
            /// small and climbs. Held to 0-90 pct.</summary>
            public static int DiscountBasisPoints(int level, double percent100, double ramp)
            {
                if (level <= 0 || !(percent100 > 0)) return 0;
                level = Math.Min(level, CurveTop);
                var r = double.IsFinite(ramp) ? Math.Max(1.0, ramp) : 1.0;
                // the share of the level-100 cut: exactly 1 at level 100, so level 100 cuts exactly percent100
                var share = r - 1 < 1e-9 ? level / (double)CurveTop : (Math.Pow(r, level) - 1) / (Math.Pow(r, CurveTop) - 1);
                var pct = Math.Min(percent100, MaxDiscountPercent) * share;
                if (!double.IsFinite(pct)) return 0;
                return (int)Math.Clamp(Math.Round(pct * 100.0, MidpointRounding.AwayFromZero), 0, MaxDiscountPercent * 100);
            }

            /// <summary>The cut of every level 0-100, in basis points.</summary>
            public static int[] CutTable(double percent100, double ramp)
            {
                var cut = new int[CurveTop + 1];
                for (var level = 1; level <= CurveTop; level++)
                    cut[level] = DiscountBasisPoints(level, percent100, ramp);
                return cut;
            }

            /// <summary>A bounty's kills with a cut taken off: the kills taken off are rounded down, so the cut is never more
            /// than it says, and a bounty always asks for at least 1 kill.</summary>
            public static int DiscountedKills(int kills, int basisPoints)
            {
                if (kills <= 1 || basisPoints <= 0) return kills;
                var off = (long)kills * Math.Min(basisPoints, 10000) / 10000;
                return (int)Math.Max(1, kills - off);
            }

            /// <summary>"50%", "6.17%", "0.04%": a cut in basis points, for players.</summary>
            public static string PercentText(int basisPoints) =>
                (basisPoints / 100.0).ToString("0.##", CultureInfo.InvariantCulture) + "%";

            // -- the live charm --------------------------------------------------------------------------------------------

            public string DisplayName => "Bounty Hunters";
            public bool Enabled => v.Enabled;
            public int FirstLevel => 0;
            public int TopLevel => v.MaxLevel;
            public long Coins20 => v.Coins20;
            public double CoinGrowth => v.CoinGrowth;
            public double Percent100 => v.Percent100;
            public double Ramp => v.Ramp;

            /// <summary>Coins that reach a level (held to 0 .. maxlevel).</summary>
            public long CoinsToReach(int level)
            {
                var s = v;
                return s.Reach[Math.Clamp(level, 0, s.MaxLevel)];
            }

            /// <summary>Coins that would reach a level on the live curve, above maxlevel too (0-100).</summary>
            public long ProjectedCoinsToReach(int level) => v.Reach[Math.Clamp(level, 0, CurveTop)];

            public long MaxCoins
            {
                get { var s = v; return s.Reach[s.MaxLevel]; }
            }

            public int LevelFromCoins(long coins) => LevelIn(v, coins);

            private static int LevelIn(Values s, long coins)
            {
                var level = 0;
                while (level < s.MaxLevel && s.Reach[level + 1] <= coins) level++;
                return level;
            }

            /// <summary>The cut for an item bounty started now by an owner with these coins put in, in basis points, and the
            /// level it comes from: one read of the live settings, so a /charm change at the same moment can't mix two of
            /// them. 0 (and level 0) while the charm is switched off for everyone.</summary>
            public int DiscountFor(long coins, out int level)
            {
                var s = v;
                level = 0;
                if (!s.Enabled) return 0;
                level = LevelIn(s, coins);
                return s.Cut[level];
            }

            /// <summary>The cut of a level on the live settings, in basis points (held to 0 .. maxlevel).</summary>
            public int DiscountBasisPointsAt(int level)
            {
                var s = v;
                return s.Cut[Math.Clamp(level, 0, s.MaxLevel)];
            }

            public string PlayerText(int level)
            {
                var s = v;
                if (!s.Enabled) return "This charm is switched off for everyone at the moment: bounties ask for their full kills.";
                level = Math.Clamp(level, 0, s.MaxLevel);
                if (level <= 0)
                    return $"Level 0: no discount yet. Each level takes a little more off the kills of every item bounty you start while it is on: level 1 takes {PercentText(s.Cut[1])}, level {s.MaxLevel} takes {PercentText(s.Cut[s.MaxLevel])}. Use Charm Infusion Gems on it to raise its level.";
                var bp = s.Cut[level];
                return $"Every item bounty you start while it is on asks for {PercentText(bp)} fewer kills, rounded down (a 5,000 kill bounty asks for {N(DiscountedKills(5000, bp))}). The reward stays the same.";
            }

            /// <summary>/charm curve bountyhunters: the price, total and cut of level 1 and every 5th level to 100 - the levels
            /// above maxlevel marked.</summary>
            public string CurveText()
            {
                var s = v;
                var sb = new StringBuilder();
                sb.Append($"[{DisplayName}] coins20 {N(s.Coins20)}, coingrowth {D(s.CoinGrowth)}, percent100 {D(s.Percent100)}, ramp {D(s.Ramp)}, maxlevel {s.MaxLevel}\n");
                sb.Append("  Level   This level   Total coins   Fewer kills   5,000 kills\n");
                foreach (var level in CurveLevels())
                {
                    var price = s.Reach[level] - s.Reach[level - 1];
                    sb.Append($"  {level,5}   {N(price),10}   {N(s.Reach[level]),11}   {PercentText(s.Cut[level]),11}   {N(DiscountedKills(5000, s.Cut[level])),11}{(level > s.MaxLevel ? "   (above maxlevel)" : "")}\n");
                }
                sb.Append($"Level {s.MaxLevel} needs {N(s.Reach[s.MaxLevel])} Prestige Coins in all.");
                return sb.ToString();
            }

            private static IEnumerable<int> CurveLevels()
            {
                yield return 1;
                for (var level = 5; level <= CurveTop; level += 5) yield return level;
            }

            // -- ICharmBlock -------------------------------------------------------------------------------------------

            /// <summary>The keys that move the price or the cap - a change re-levels every player from their coins.</summary>
            public static bool IsCurveKey(string key) => key is "maxlevel" or "coins20" or "coingrowth";

            public void Reset()
            {
                lock (writeLock)
                    v = Defaults();
            }

            public string TrySet(string key, string value) => Set(key, value, out _);

            /// <summary>A saved value: set as /charm would. One the checks now refuse keeps the current value, and says so in
            /// the log (the row stays as it is until /charm sets the key again).</summary>
            public void ApplyRaw(string key, string value)
            {
                var reply = Set(key, value, out var ok);
                if (reply != null && !ok)
                    log.Warn($"CharmSettingsManager: saved {CharmName}.{key} = '{value}' is refused ({reply}) - the current value is kept. Set it again with /charm.");
            }

            /// <summary>Sets one key; returns the reply (null = no such key), <paramref name="ok"/> = the value was taken.</summary>
            private string Set(string key, string value, out bool ok)
            {
                ok = false;
                key = (key ?? "").ToLowerInvariant();
                if (key is "on" or "off" or "true" or "false") { value = key; key = "enabled"; }
                value = (value ?? "").Trim();
                lock (writeLock)
                {
                    var s = v;
                    switch (key)
                    {
                        case "enabled":
                            if (!ParseBool(value, out var on)) return $"Invalid bool: '{value}'";
                            v = s.With(enabled: on);
                            ok = true;
                            return $"{CharmName}.enabled = {B(on)}";

                        case "maxlevel":
                            if (!ParseInt(value, out var max) || max < 1 || max > CurveTop)
                                return $"{CharmName}.maxlevel must be a whole number from 1 to {CurveTop}.";
                            v = s.With(maxLevel: max);
                            ok = true;
                            return $"{CharmName}.maxlevel = {max}  ({Ends(v)})";

                        case "coins20":
                            if (!long.TryParse(value.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var coins20) || coins20 < MinCoins20 || coins20 > MaxCoins20)
                                return $"{CharmName}.coins20 must be a whole number of coins from {N(MinCoins20)} to {N(MaxCoins20)}.";
                            v = s.With(coins20: coins20);
                            ok = true;
                            return $"{CharmName}.coins20 = {N(coins20)}  ({Ends(v)})";

                        case "coingrowth":
                            if (!ParseDouble(value, out var growth) || growth < 1.0 || growth > MaxGrowth)
                                return $"{CharmName}.coingrowth must be a number from 1 to {D(MaxGrowth)} (1.04 = each level costs 4 pct more than the one before).";
                            v = s.With(coinGrowth: growth);
                            ok = true;
                            return $"{CharmName}.coingrowth = {D(growth)}  ({Ends(v)})";

                        case "percent100":
                            if (!ParseDouble(value, out var percent100) || percent100 < 0 || percent100 > MaxDiscountPercent)
                                return $"{CharmName}.percent100 must be a number from 0 to {MaxDiscountPercent} (pct fewer kills at level {CurveTop}).";
                            v = s.With(percent100: percent100);
                            ok = true;
                            return $"{CharmName}.percent100 = {D(percent100)}  ({Ends(v)})";

                        case "ramp":
                            if (!ParseDouble(value, out var ramp) || ramp < 1.0 || ramp > MaxGrowth)
                                return $"{CharmName}.ramp must be a number from 1 to {D(MaxGrowth)} (1 = every level cuts the same; the coingrowth value = every coin buys the same cut).";
                            v = s.With(ramp: ramp);
                            ok = true;
                            return $"{CharmName}.ramp = {D(ramp)}  ({Ends(v)})";
                    }
                }
                return null;
            }

            public string GetRaw(string key)
            {
                var s = v;
                return (key ?? "").ToLowerInvariant() switch
                {
                    "enabled" => B(s.Enabled),
                    "maxlevel" => s.MaxLevel.ToString(CultureInfo.InvariantCulture),
                    "coins20" => s.Coins20.ToString(CultureInfo.InvariantCulture),
                    "coingrowth" => D(s.CoinGrowth),
                    "percent100" => D(s.Percent100),
                    "ramp" => D(s.Ramp),
                    _ => null,
                };
            }

            public IEnumerable<(string key, string value)> GetAllRaw()
            {
                var s = v;
                yield return ("enabled", B(s.Enabled));
                yield return ("maxlevel", s.MaxLevel.ToString(CultureInfo.InvariantCulture));
                yield return ("coins20", s.Coins20.ToString(CultureInfo.InvariantCulture));
                yield return ("coingrowth", D(s.CoinGrowth));
                yield return ("percent100", D(s.Percent100));
                yield return ("ramp", D(s.Ramp));
            }

            public string Help() =>
                "[Bounty Hunters] Adjustable Settings\n" +
                "  - enabled     on / off (off = no bounty is discounted; coins still go in)\n" +
                $"  - maxlevel    1-{CurveTop}: the highest level players can reach ({DefaultMaxLevel} = all of it)\n" +
                $"  - coins20     {N(MinCoins20)}-{N(MaxCoins20)}: Prestige Coins that reach level {PriceAnchorLevel} in all\n" +
                $"  - coingrowth  1-{D(MaxGrowth)}: each level costs this much more than the one before\n" +
                $"  - percent100  0-{MaxDiscountPercent}: pct fewer kills at level {CurveTop}\n" +
                $"  - ramp        1-{D(MaxGrowth)}: each level adds this much more cut than the one before (= coingrowth: every coin buys the same cut)\n" +
                "\n[Examples]\n" +
                "  - /charm curve bountyhunters   (the price and cut of every 5th level)\n" +
                "  - /charm bountyhunters ramp 1.02   (a quicker start, the same cut at level 100)";

            public string Dump()
            {
                var s = v;
                return "[Bounty Hunters] Current Settings\n" +
                    $"  - Enabled: {B(s.Enabled)}\n" +
                    $"  - Max level: {s.MaxLevel}\n" +
                    $"  - Coins to level {PriceAnchorLevel}: {N(s.Coins20)}\n" +
                    $"  - Coin growth: {D(s.CoinGrowth)}\n" +
                    $"  - Percent at level {CurveTop}: {D(s.Percent100)}\n" +
                    $"  - Ramp: {D(s.Ramp)}\n" +
                    $"  - {Ends(s)}\n";
            }

            /// <summary>"level 20: 6,720 coins, 1.2% fewer kills; level 100: 279,294 coins, 50% fewer kills".</summary>
            private static string Ends(Values s)
            {
                var text = $"level {PriceAnchorLevel}: {N(s.Reach[PriceAnchorLevel])} coins, {PercentText(s.Cut[PriceAnchorLevel])} fewer kills; "
                    + $"level {CurveTop}: {N(s.Reach[CurveTop])} coins, {PercentText(s.Cut[CurveTop])} fewer kills";
                return s.MaxLevel >= CurveTop ? text : text + $"; held at level {s.MaxLevel} for now";
            }

            private static bool ParseDouble(string text, out double result) =>
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);

            private static string D(double value) => value.ToString(CultureInfo.InvariantCulture);
            private static string N(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
        }
    }
}
