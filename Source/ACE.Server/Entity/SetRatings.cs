using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;

namespace ACE.Server.Entity
{
    /// <summary>Which rating a T11+ armour set feeds (design: docs/T11_SET_RATINGS_DESIGN.md).</summary>
    public enum SetLine
    {
        None,
        DamageMelee,        // Soldier's
        DamageMissile,      // Archer's
        DamageMagic,        // Adept's
        DamageResist,       // Defender's
        CritDamage,         // Dexterous
        Crit,               // Swift (crit chance, rating points = percent)
        MaxHealthPct,       // Hearty (percentage points of max health)
        HealingBoost,       // Wise
        CritDamageResist,   // Hardened
        CritResist,         // Reinforced
        NetherResist,       // Interlocking
        ElementResist,      // the four proof sets, against their own element only
    }

    /// <summary>
    /// T11+ armour set ratings (owner 2026-11-30). A worn group of 2+ T11+ pieces (ZcTier) of one retail set gives a
    /// rating bonus sized like the T11+ gear lines:
    ///   bonus = lineMax x TierScale(setTier) x fullWorth x countFactor(pieces) [x proofMult for the proof sets]
    /// setTier = the lowest tier among the counted pieces (the highest-tier pieces when more are worn than count).
    /// Pure math only - the per-player cache and hooks live in Creature_SetRatings.
    /// </summary>
    public static class SetRatings
    {
        public readonly record struct LineDef(SetLine Line, double LineMax, DamageType Element = DamageType.Undef);

        /// <summary>Line maxes copy the matching ZoneModifiers catalog lines (28/29/31/33/47/50/51/52/53).</summary>
        public static readonly IReadOnlyDictionary<EquipmentSet, LineDef> Lines = new Dictionary<EquipmentSet, LineDef>
        {
            { EquipmentSet.Soldiers,       new LineDef(SetLine.DamageMelee, 69) },
            { EquipmentSet.Archers,        new LineDef(SetLine.DamageMissile, 69) },
            { EquipmentSet.Adepts,         new LineDef(SetLine.DamageMagic, 69) },
            { EquipmentSet.Defenders,      new LineDef(SetLine.DamageResist, 69) },
            { EquipmentSet.Dexterous,      new LineDef(SetLine.CritDamage, 69) },
            { EquipmentSet.Swift,          new LineDef(SetLine.Crit, 3) },
            { EquipmentSet.Hearty,         new LineDef(SetLine.MaxHealthPct, 3) },
            { EquipmentSet.Wise,           new LineDef(SetLine.HealingBoost, 69) },
            { EquipmentSet.Hardened,       new LineDef(SetLine.CritDamageResist, 42) },
            { EquipmentSet.Reinforced,     new LineDef(SetLine.CritResist, 42) },
            { EquipmentSet.Interlocking,   new LineDef(SetLine.NetherResist, 42) },
            { EquipmentSet.Flameproof,     new LineDef(SetLine.ElementResist, 69, DamageType.Fire) },
            { EquipmentSet.Acidproof,      new LineDef(SetLine.ElementResist, 69, DamageType.Acid) },
            { EquipmentSet.Coldproof,      new LineDef(SetLine.ElementResist, 69, DamageType.Cold) },
            { EquipmentSet.Lightningproof, new LineDef(SetLine.ElementResist, 69, DamageType.Electric) },
        };

        public const int MinTier = 11;

        /// <summary>Same curve as ZoneModifiers.TierScale: 1.0 at T11 to 2.0 at T25.</summary>
        public static double TierScale(int tier) => 1.0 + (Math.Clamp(tier, 11, 25) - 11) / 14.0;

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

        /// <summary>The lowest tier among the highest-tier <paramref name="maxPieces"/> pieces.</summary>
        public static int SetTier(IEnumerable<int> pieceTiers, int maxPieces)
        {
            var top = pieceTiers.OrderByDescending(t => t).Take(Math.Max(1, maxPieces)).ToList();
            return top.Count == 0 ? 0 : top.Min();
        }

        public static int Bonus(EquipmentSet set, int pieces, int setTier, Settings s)
        {
            if (!Lines.TryGetValue(set, out var def) || setTier < MinTier)
                return 0;
            var factor = CountFactor(pieces, s.CountFactors);
            if (factor <= 0)
                return 0;
            var worth = s.FullWorthOverrides != null && s.FullWorthOverrides.TryGetValue(set, out var o) ? o : s.FullWorth;
            var value = def.LineMax * TierScale(setTier) * worth * factor;
            if (def.Line == SetLine.ElementResist)
                value *= s.ProofMult;
            return (int)Math.Round(Math.Max(0.0, value), MidpointRounding.AwayFromZero);
        }

        /// <summary>The live settings, parsed once per change of the raw values.</summary>
        public sealed class Settings
        {
            public double FullWorth = 2.0;
            public double ProofMult = 2.0;
            public IReadOnlyList<double> CountFactors = new[] { 0.25, 0.5, 0.75, 1.0 };
            public IReadOnlyDictionary<EquipmentSet, double> FullWorthOverrides;

            public static Settings Parse(double fullWorth, double proofMult, string countFactors, string overrides)
                => new Settings
                {
                    FullWorth = fullWorth,
                    ProofMult = proofMult,
                    CountFactors = ParseFactors(countFactors),
                    FullWorthOverrides = ParseOverrides(overrides),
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

        /// <summary>"Dexterous=1.0,Swift=1.0" -> map. Names match the EquipmentSet enum, case and a trailing 's / s ignored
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
                if (double.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0)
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

        /// <summary>What the bonus does, for the ID panel (plain ASCII).</summary>
        public static string Describe(EquipmentSet set, int value)
        {
            if (!Lines.TryGetValue(set, out var def))
                return "";
            return def.Line switch
            {
                SetLine.DamageMelee => $"+{value:N0} Damage Rating (melee attacks)",
                SetLine.DamageMissile => $"+{value:N0} Damage Rating (missile attacks)",
                SetLine.DamageMagic => $"+{value:N0} Damage Rating (spells)",
                SetLine.DamageResist => $"+{value:N0} Damage Resist Rating",
                SetLine.CritDamage => $"+{value:N0} Critical Damage Rating",
                SetLine.Crit => $"+{value:N0} Critical Rating",
                SetLine.MaxHealthPct => $"+{value:N0} pct Max Health",
                SetLine.HealingBoost => $"+{value:N0} Healing Boost Rating",
                SetLine.CritDamageResist => $"+{value:N0} Critical Damage Resist Rating",
                SetLine.CritResist => $"+{value:N0} Critical Resist Rating",
                SetLine.NetherResist => $"+{value:N0} Nether Resist Rating",
                SetLine.ElementResist => $"+{value:N0} Damage Resist Rating vs {ElementName(def.Element)}",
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
        public readonly record struct Group(EquipmentSet Set, int Pieces, int Tier, int Bonus);

        /// <summary>The totals a player's worn sets give, by line (element resists by element).</summary>
        public sealed class Totals
        {
            public static readonly Totals Empty = new Totals();
            public readonly Dictionary<SetLine, int> ByLine = new();
            public readonly Dictionary<DamageType, int> ByElement = new();
            public readonly List<Group> Groups = new();

            public int Get(SetLine line) => ByLine.TryGetValue(line, out var v) ? v : 0;

            /// <summary>Damage Resist vs this damage type. A mixed type (e.g. a fire+slash weapon) takes the best match.</summary>
            public int GetElement(DamageType damageType)
            {
                if (ByElement.Count == 0 || damageType == DamageType.Undef)
                    return 0;
                var best = 0;
                foreach (var kv in ByElement)
                    if ((damageType & kv.Key) != 0 && kv.Value > best)
                        best = kv.Value;
                return best;
            }

            /// <summary>Builds the totals from worn (set, tier) pairs. Pieces below T11 and sets with no line are ignored.</summary>
            public static Totals Build(IEnumerable<(EquipmentSet Set, int Tier)> worn, Settings s)
            {
                var t = new Totals();
                var maxPieces = MaxCountedPieces(s.CountFactors);
                foreach (var g in worn.Where(w => w.Tier >= MinTier && Lines.ContainsKey(w.Set)).GroupBy(w => w.Set))
                {
                    var tiers = g.Select(w => w.Tier).ToList();
                    var pieces = Math.Min(tiers.Count, maxPieces);
                    var tier = SetTier(tiers, maxPieces);
                    var bonus = Bonus(g.Key, pieces, tier, s);
                    t.Groups.Add(new Group(g.Key, pieces, tier, bonus));
                    if (bonus <= 0)
                        continue;
                    var def = Lines[g.Key];
                    if (def.Line == SetLine.ElementResist)
                    {
                        t.ByElement.TryGetValue(def.Element, out var cur);
                        t.ByElement[def.Element] = cur + bonus;
                    }
                    else
                    {
                        t.ByLine.TryGetValue(def.Line, out var cur);
                        t.ByLine[def.Line] = cur + bonus;
                    }
                }
                return t;
            }
        }
    }
}
