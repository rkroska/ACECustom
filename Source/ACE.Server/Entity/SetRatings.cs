using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;

namespace ACE.Server.Entity
{
    /// <summary>Which stat an armour set bonus feeds (design: docs/T11_SET_RATINGS_DESIGN.md).</summary>
    public enum SetLine
    {
        None,
        DamageMelee,        // Soldier's
        DamageMissile,      // Archer's
        DamageMagic,        // Adept's
        DamageResist,       // Defender's
        CritDamage,         // Dexterous
        Crit,               // Swift (crit chance, in percentage points)
        MaxHealthPct,       // Hearty
        HealingBoost,       // Wise
        CritDamageResist,   // Hardened
        CritResist,         // Reinforced
        NetherResist,       // Interlocking
        ElementResist,      // the four proof sets, against their own element only
    }

    /// <summary>How a set percent turns into the rating the game already uses.</summary>
    public enum SetLineKind
    {
        /// <summary>A (100 + R) / 100 rating: +p% needs p x (100 + R) more rating.</summary>
        Positive,
        /// <summary>A 100 / (100 + R) rating: p% less needs (100 + R) x p / (1 - p) more rating.</summary>
        Negative,
        /// <summary>Crit chance: the rating IS percentage points.</summary>
        Points,
        /// <summary>Crit damage (Dexterous, owner 2026-12-02): no rating; x (1 + p) on a crit's FINAL damage, after the Zone
        /// Control crit compression (which shrinks any crit damage RATING gain to the power ~0.23 at T11+).</summary>
        FinalCrit,
    }

    /// <summary>
    /// T9+ armour set bonuses (owner 2026-11-30: percent, T9+). A worn group of 2+ T9+ pieces of one retail set gives a flat
    /// PERCENT in its stat - the same at every tier, so it needs no tier scaling:
    ///   pct = fullPct(set) x countFactor(pieces)
    /// The rating hooks convert the percent into the rating that gives exactly that change on top of what the player already
    /// has, so it shows in the rating numbers too. Pure math only - the per-player cache and hooks live in Creature_SetRatings.
    /// </summary>
    public static class SetRatings
    {
        public readonly record struct LineDef(SetLine Line, double DefaultPct, DamageType Element = DamageType.Undef);

        /// <summary>Full-set percents (owner 2026-11-30). Live overrides: set_ratings_pct_overrides.</summary>
        public static readonly IReadOnlyDictionary<EquipmentSet, LineDef> Lines = new Dictionary<EquipmentSet, LineDef>
        {
            { EquipmentSet.Soldiers,       new LineDef(SetLine.DamageMelee, 10) },
            { EquipmentSet.Archers,        new LineDef(SetLine.DamageMissile, 10) },
            { EquipmentSet.Adepts,         new LineDef(SetLine.DamageMagic, 10) },
            { EquipmentSet.Defenders,      new LineDef(SetLine.DamageResist, 10) },
            { EquipmentSet.Dexterous,      new LineDef(SetLine.CritDamage, 12) },
            { EquipmentSet.Swift,          new LineDef(SetLine.Crit, 5) },
            { EquipmentSet.Hearty,         new LineDef(SetLine.MaxHealthPct, 10) },
            { EquipmentSet.Wise,           new LineDef(SetLine.HealingBoost, 10) },
            { EquipmentSet.Hardened,       new LineDef(SetLine.CritDamageResist, 10) },
            { EquipmentSet.Reinforced,     new LineDef(SetLine.CritResist, 10) },
            { EquipmentSet.Interlocking,   new LineDef(SetLine.NetherResist, 10) },
            { EquipmentSet.Flameproof,     new LineDef(SetLine.ElementResist, 20, DamageType.Fire) },
            { EquipmentSet.Acidproof,      new LineDef(SetLine.ElementResist, 20, DamageType.Acid) },
            { EquipmentSet.Coldproof,      new LineDef(SetLine.ElementResist, 20, DamageType.Cold) },
            { EquipmentSet.Lightningproof, new LineDef(SetLine.ElementResist, 20, DamageType.Electric) },
        };

        public const int MinTier = 9;

        /// <summary>A "less" line is held under this, so the rating it converts to stays finite.</summary>
        public const double MaxReductionPct = 90;

        public static SetLineKind KindOf(SetLine line) => line switch
        {
            SetLine.Crit => SetLineKind.Points,
            SetLine.CritDamage => SetLineKind.FinalCrit,
            SetLine.DamageResist or SetLine.CritDamageResist or SetLine.CritResist or SetLine.NetherResist or SetLine.ElementResist => SetLineKind.Negative,
            _ => SetLineKind.Positive,
        };

        /// <summary>
        /// The loot tier of a worn piece, or 0 when it is below T9 / unknown. T11+ pieces carry ZcTier. T9/T10 pieces carry no
        /// tier, so it is read from what the loot code stamps on them (checked against every set piece in the 2026-11-09 DB):
        /// T10 = a level 750 or raw skill 600+ wield requirement, or a gear rating of 6+ (T10 armour rolls 6-10);
        /// T9 = a level 500/550 wield requirement, or a gear rating of 3+ (T9 rolls 2-4, T8 never above 2).
        /// </summary>
        public static int PieceTier(int zcTier, int levelReq, int rawSkillReq, int maxGearRating)
        {
            if (zcTier >= 11)
                return zcTier;
            if (levelReq >= 750 || rawSkillReq >= 600 || maxGearRating >= 6)
                return 10;
            if (levelReq >= 500 || maxGearRating >= 3)
                return 9;
            return 0;
        }

        /// <summary>The share of a full set that <paramref name="pieces"/> pieces give. factors[0] is 2 pieces; more pieces than
        /// the list covers use the last entry. Under 2 pieces = 0.</summary>
        public static double CountFactor(int pieces, IReadOnlyList<double> factors)
        {
            if (pieces < 2 || factors == null || factors.Count == 0)
                return 0.0;
            return factors[Math.Min(pieces - 2, factors.Count - 1)];
        }

        /// <summary>The most pieces that count toward one set (2 + one per factor beyond the first).</summary>
        public static int MaxCountedPieces(IReadOnlyList<double> factors) => factors == null || factors.Count == 0 ? 0 : factors.Count + 1;

        /// <summary>The full-set percent for this set (override, else the default).</summary>
        public static double FullPct(EquipmentSet set, Settings s)
        {
            if (!Lines.TryGetValue(set, out var def))
                return 0;
            var pct = s.PctOverrides != null && s.PctOverrides.TryGetValue(set, out var o) ? o : def.DefaultPct;
            return Math.Max(0, pct);
        }

        /// <summary>The percent <paramref name="pieces"/> worn pieces of this set give.</summary>
        public static double Pct(EquipmentSet set, int pieces, Settings s) => FullPct(set, s) * CountFactor(pieces, s.CountFactors);

        /// <summary>
        /// The extra rating that gives exactly <paramref name="pct"/> on top of <paramref name="baseRating"/>.
        /// <paramref name="retailNegativeCurve"/>: how the consumer reads a NEGATIVE resist rating - true = 100 / (100 + R)
        /// (Creature.GetNegativeRatingMod with allowBug, i.e. allow_negative_rating_curve on), false = the reverse formula
        /// (100 - R) / 100. Ratings of 0 and up read the same either way.
        /// </summary>
        public static int ToRating(SetLine line, double pct, int baseRating, bool retailNegativeCurve = true)
        {
            if (pct <= 0 || KindOf(line) == SetLineKind.FinalCrit)
                return 0;
            var basis = Math.Max(1.0, 100.0 + baseRating);   // a negative rating (void DoT on DR) never flips the sign
            double value;
            switch (KindOf(line))
            {
                case SetLineKind.Points:
                    value = pct;
                    break;
                case SetLineKind.Negative:
                    var p = Math.Min(pct, MaxReductionPct) / 100.0;
                    if (baseRating >= 0 || retailNegativeCurve)
                    {
                        // GetNegativeRatingMod clamps the rating at -99, so start from the clamped mod (basis >= 1), then
                        // subtract the real base rating; equals basis * p / (1 - p) for every base rating above -99
                        double retailTarget = 100.0 / basis * (1.0 - p);
                        value = 100.0 / retailTarget - 100.0 - baseRating;
                        break;
                    }
                    // reverse formula below 0: mod = (100 - R) / 100 (> 1); invert the target mod back to a rating
                    double curMod = (100.0 - baseRating) / 100.0;
                    double targetMod = curMod * (1.0 - p);
                    double newResist = targetMod >= 1.0 ? 100.0 - 100.0 * targetMod : 100.0 / targetMod - 100.0;
                    value = newResist - baseRating;
                    break;
                default:
                    // Creature.GetPositiveRatingMod: (100 + R) / 100 for R >= 0, 100 / (100 - R) below 0. Invert the target mod
                    // so a negative Damage Rating (debuffs) still gets the full percent on top.
                    double cur = baseRating >= 0 ? (100.0 + baseRating) / 100.0 : 100.0 / (100.0 - baseRating);
                    double target = cur * (1.0 + pct / 100.0);
                    double newRating = target >= 1.0 ? 100.0 * (target - 1.0) : 100.0 - 100.0 / target;
                    value = newRating - baseRating;
                    break;
            }
            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        }

        /// <summary>The live settings, parsed once per change of the raw values.</summary>
        public sealed class Settings
        {
            public IReadOnlyList<double> CountFactors = new[] { 0.25, 0.5, 0.75, 1.0 };
            public IReadOnlyDictionary<EquipmentSet, double> PctOverrides = new Dictionary<EquipmentSet, double>();

            public static Settings Parse(string countFactors, string pctOverrides)
                => new Settings
                {
                    CountFactors = ParseFactors(countFactors),
                    PctOverrides = ParseOverrides(pctOverrides),
                };
        }

        /// <summary>"0.25,0.5,0.75,1.0" -> list. Bad entries are skipped; an empty result means no set ever counts.</summary>
        public static IReadOnlyList<double> ParseFactors(string raw)
        {
            var list = new List<double>();
            if (string.IsNullOrWhiteSpace(raw))
                return list;
            foreach (var part in raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0)
                    list.Add(v);
            return list;
        }

        /// <summary>"Hearty=8,Swift=4" -> map. Names match the EquipmentSet enum, case and a trailing 's / s ignored
        /// ("Soldier's", "Soldiers", "soldier" all work). Bad entries are skipped.</summary>
        public static IReadOnlyDictionary<EquipmentSet, double> ParseOverrides(string raw)
        {
            var map = new Dictionary<EquipmentSet, double>();
            if (string.IsNullOrWhiteSpace(raw))
                return map;
            foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length != 2)
                    continue;
                if (!TryParseSetName(kv[0], out var set))
                    continue;
                if (double.TryParse(kv[1].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0)
                    map[set] = v;
            }
            return map;
        }

        public static bool TryParseSetName(string name, out EquipmentSet set)
        {
            set = EquipmentSet.Invalid;
            var key = Normalize(name);
            if (key.Length == 0)
                return false;
            foreach (var s in Lines.Keys)
            {
                if (Normalize(s.ToString()) == key)
                {
                    set = s;
                    return true;
                }
            }
            return false;
        }

        private static string Normalize(string name)
        {
            var k = new string((name ?? "").Where(char.IsLetter).ToArray()).ToLowerInvariant();
            return k.EndsWith("s") ? k[..^1] : k;
        }

        /// <summary>Player-facing set name (plain ASCII).</summary>
        public static string DisplayName(EquipmentSet set) => set switch
        {
            EquipmentSet.Soldiers => "Soldier's",
            EquipmentSet.Archers => "Archer's",
            EquipmentSet.Adepts => "Adept's",
            EquipmentSet.Defenders => "Defender's",
            EquipmentSet.Tinkers => "Tinker's",
            EquipmentSet.Crafters => "Crafter's",
            _ => set.ToString(),
        };

        /// <summary>"10", "2.5" - at most one decimal.</summary>
        public static string FormatPct(double pct) => pct.ToString("0.#", CultureInfo.InvariantCulture);

        /// <summary>What the bonus does, for the ID panel (plain ASCII).</summary>
        public static string Describe(EquipmentSet set, double pct)
        {
            if (!Lines.TryGetValue(set, out var def))
                return "";
            if (KindOf(def.Line) == SetLineKind.Negative)
                pct = Math.Min(pct, MaxReductionPct);   // what ToRating actually applies
            var v = FormatPct(pct);
            return def.Line switch
            {
                SetLine.DamageMelee => $"+{v}% damage with melee attacks",
                SetLine.DamageMissile => $"+{v}% damage with missile attacks",
                SetLine.DamageMagic => $"+{v}% damage with spells",
                SetLine.DamageResist => $"{v}% less damage taken",
                SetLine.CritDamage => $"+{v}% critical damage",
                SetLine.Crit => $"+{v}% critical hit chance",
                SetLine.MaxHealthPct => $"+{v}% max health",
                SetLine.HealingBoost => $"+{v}% healing received",
                SetLine.CritDamageResist => $"{v}% less critical damage taken",
                SetLine.CritResist => $"{v}% fewer critical hits taken",
                SetLine.NetherResist => $"{v}% less nether damage taken",
                SetLine.ElementResist => $"{v}% less {ElementName(def.Element)} damage taken",
                _ => "",
            };
        }

        private static string ElementName(DamageType t) => t switch
        {
            DamageType.Fire => "fire",
            DamageType.Acid => "acid",
            DamageType.Cold => "cold",
            DamageType.Electric => "lightning",
            _ => t.ToString().ToLowerInvariant(),
        };

        /// <summary>One worn set group, for the ID panel.</summary>
        public readonly record struct Group(EquipmentSet Set, int Pieces, double Pct);

        /// <summary>The percents a player's worn sets give, by line (element resists by element).</summary>
        public sealed class Totals
        {
            public static readonly Totals Empty = new Totals();
            public readonly Dictionary<SetLine, double> ByLine = new();
            public readonly Dictionary<DamageType, double> ByElement = new();
            public readonly List<Group> Groups = new();

            public double Get(SetLine line) => ByLine.TryGetValue(line, out var v) ? v : 0;

            /// <summary>Percent less damage vs this damage type. A mixed type (e.g. a fire+slash weapon) takes the best match.</summary>
            public double GetElement(DamageType damageType)
            {
                if (ByElement.Count == 0 || damageType == DamageType.Undef)
                    return 0;
                var best = 0.0;
                foreach (var kv in ByElement)
                    if ((damageType & kv.Key) != 0 && kv.Value > best)
                        best = kv.Value;
                return best;
            }

            /// <summary>Builds the totals from worn (set, tier) pairs. Pieces below T9, and sets with no line, are ignored.</summary>
            public static Totals Build(IEnumerable<(EquipmentSet Set, int Tier)> worn, Settings s)
            {
                var t = new Totals();
                var maxPieces = MaxCountedPieces(s.CountFactors);
                foreach (var g in worn.Where(w => w.Tier >= MinTier && Lines.ContainsKey(w.Set)).GroupBy(w => w.Set))
                {
                    var pieces = Math.Min(g.Count(), maxPieces);
                    var pct = Pct(g.Key, pieces, s);
                    t.Groups.Add(new Group(g.Key, pieces, pct));
                    if (pct <= 0)
                        continue;
                    var def = Lines[g.Key];
                    if (def.Line == SetLine.ElementResist)
                    {
                        t.ByElement.TryGetValue(def.Element, out var cur);
                        t.ByElement[def.Element] = cur + pct;
                    }
                    else
                    {
                        t.ByLine.TryGetValue(def.Line, out var cur);
                        t.ByLine[def.Line] = cur + pct;
                    }
                }
                return t;
            }
        }
    }
}
