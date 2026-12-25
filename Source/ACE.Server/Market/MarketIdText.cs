using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;

namespace ACE.Server.Market
{
    /// <summary>
    /// The item's ID panel as the game client draws it, rebuilt from a listing snapshot for the portal (Caleb, 2026-12-22:
    /// "basically just mimic what the display in game shows"). The client writes most of the panel itself from the
    /// appraisal's numbers (value, burden, workmanship, weapon lines, spells, imbues, mana); the server only sends the
    /// long description (Property Details, Dropped by ...), which is copied as is. Plain ASCII, "\n" line ends.
    /// </summary>
    public static class MarketIdText
    {
        private static readonly string[] Workmanship =
        {
            "", "Poorly crafted", "Well-crafted", "Finely crafted", "Exquisitely crafted", "Magnificent",
            "Nearly flawless", "Flawless", "Utterly flawless", "Incomparable", "Priceless",
        };

        private sealed class Props
        {
            public Dictionary<string, int> Ints;
            public Dictionary<string, long> Int64s;
            public Dictionary<string, double> Floats;
            public Dictionary<string, bool> Bools;
            public Dictionary<string, string> Strings;
            public int? I(PropertyInt p) => Ints != null && Ints.TryGetValue(p.ToString(), out var v) ? v : null;
            public long? L(PropertyInt64 p) => Int64s != null && Int64s.TryGetValue(p.ToString(), out var v) ? v : null;
            public double? F(PropertyFloat p) => Floats != null && Floats.TryGetValue(p.ToString(), out var v) ? v : null;
            public bool B(PropertyBool p) => Bools != null && Bools.TryGetValue(p.ToString(), out var v) && v;
            public string S(PropertyString p) => Strings != null && Strings.TryGetValue(p.ToString(), out var v) ? v : null;
        }

        /// <summary>The panel text, or null when the snapshot is missing.</summary>
        public static string Build(MarketSnapshot s, Func<int, (string Name, string Description)> spell)
        {
            if (s == null) return null;
            var a = s.Appraisal;
            var p = a != null
                ? new Props { Ints = a.Ints, Int64s = a.Int64s, Floats = a.Floats, Bools = a.Bools, Strings = a.Strings }
                : new Props { Ints = s.Ints, Int64s = s.Int64s, Floats = s.Floats, Bools = s.Bools, Strings = s.Strings };
            // weapon and armor numbers from the stored properties: unbuffed, as the item is once any enchantment wears off
            var b0 = new Props { Ints = s.Ints, Int64s = s.Int64s, Floats = s.Floats, Bools = s.Bools, Strings = s.Strings };
            var spellIds = a != null ? a.Spells : s.Spells.Select(x => x.Id).ToList();
            var type = (ItemType)s.ItemType;

            var blocks = new List<List<string>>();
            List<string> Block() { var b = new List<string>(); blocks.Add(b); return b; }

            // value, burden, workmanship, tinkering
            var head = Block();
            if (p.I(PropertyInt.Value) is int value) head.Add($"Value: {N(value)}");
            if (p.I(PropertyInt.EncumbranceVal) is int burden) head.Add($"Burden: {N(burden)}");
            if (p.I(PropertyInt.ItemWorkmanship) is int work && work > 0)
                head.Add($"Workmanship: {(work < Workmanship.Length ? Workmanship[work] : "Unknown")} ({work})");
            if (p.I(PropertyInt.NumTimesTinkered) is int tinks && tinks > 0)
                head.Add($"This item has been tinkered {tinks} time{(tinks == 1 ? "" : "s")}.");
            if (p.S(PropertyString.TinkerName) is string tinker && tinker.Length > 0) head.Add($"Last tinkered by {tinker}.");
            if (p.S(PropertyString.ImbuerName) is string imbuer && imbuer.Length > 0) head.Add($"Imbued by {imbuer}.");

            // weapon or armor numbers
            var stats = Block();
            var skill = p.I(PropertyInt.WeaponSkill) is int sk && sk > 0 ? ((Skill)sk).ToSentence() : null;
            var def = b0.F(PropertyFloat.WeaponDefense);
            if (type.HasFlag(ItemType.Caster))
            {
                if (def is double cd && Math.Abs(cd - 1) > 0.0001) stats.Add($"Bonus to Melee Defense: {Pct(cd - 1)}.");
            }
            else if (type.HasFlag(ItemType.MeleeWeapon) || type.HasFlag(ItemType.MissileWeapon))
            {
                if (skill != null) stats.Add($"Skill: {skill}");
                var maxDmg = b0.I(PropertyInt.Damage) ?? 0;
                var variance = b0.F(PropertyFloat.DamageVariance) ?? 0;
                var dmgType = DamageName((DamageType)(b0.I(PropertyInt.DamageType) ?? 0));
                if (type.HasFlag(ItemType.MeleeWeapon) && maxDmg > 0)
                    stats.Add($"Damage: {Num(maxDmg * (1 - variance))} - {N(maxDmg)}{(dmgType != null ? ", " + dmgType : "")}");
                if (type.HasFlag(ItemType.MissileWeapon) && b0.F(PropertyFloat.DamageMod) is double dm && dm > 0)
                    stats.Add($"Damage Modifier: {Pct(dm - 1)}");
                if (type.HasFlag(ItemType.MissileWeapon) && b0.I(PropertyInt.ElementalDamageBonus) is int edb && edb > 0)
                    stats.Add($"Elemental Damage Bonus: {edb}{(dmgType != null ? ", " + dmgType : "")}");
                var speed = b0.I(PropertyInt.WeaponTime) ?? 0;
                if (speed > 0) stats.Add($"Speed: {SpeedName((uint)speed)} ({speed})");
                if (b0.F(PropertyFloat.WeaponOffense) is double o && Math.Abs(o - 1) > 0.0001) stats.Add($"Bonus to Attack Skill: {Pct(o - 1)}.");
                if (def is double d && Math.Abs(d - 1) > 0.0001) stats.Add($"Bonus to Melee Defense: {Pct(d - 1)}.");
            }
            if (b0.I(PropertyInt.ArmorLevel) is int al && al > 0)
            {
                stats.Add($"Armor Level: {N(al)}");
                void Prot(string name, PropertyFloat prop)
                {
                    if (b0.F(prop) is double v) stats.Add($"{name}: {ProtName(v)} ({v.ToString("0.00", CultureInfo.InvariantCulture)})");
                }
                Prot("Slashing", PropertyFloat.ArmorModVsSlash); Prot("Piercing", PropertyFloat.ArmorModVsPierce);
                Prot("Bludgeoning", PropertyFloat.ArmorModVsBludgeon); Prot("Fire", PropertyFloat.ArmorModVsFire);
                Prot("Cold", PropertyFloat.ArmorModVsCold); Prot("Acid", PropertyFloat.ArmorModVsAcid);
                Prot("Lightning", PropertyFloat.ArmorModVsElectric); Prot("Nether", PropertyFloat.ArmorModVsNether);
            }
            var ratings = Ratings(p);
            if (ratings.Count > 0) stats.Add("Ratings: " + string.Join(", ", ratings) + ".");

            // spells
            var spells = spellIds.Distinct().Select(id => (id, spell(id))).Where(x => !string.IsNullOrEmpty(x.Item2.Name)).ToList();
            if (spells.Count > 0) Block().Add("Spells: " + string.Join(", ", spells.Select(x => x.Item2.Name)));

            // properties, imbues, caster bonuses, mana
            var props = Block();
            var named = new List<string>();
            if (p.I(PropertyInt.SlayerCreatureType) is int slayer && slayer > 0)
                named.Add(Spaced(((CreatureType)slayer).ToString()) + " slayer");
            if (p.I(PropertyInt.ImbuedEffect) is int imb && imb != 0)
                named.AddRange(ImbueNames((ImbuedEffectType)(uint)imb));
            if (p.I(PropertyInt.ResistanceModifierType) is int rmt && rmt > 0 && DamageName((DamageType)rmt) is string resist)
                named.Add($"Resistance Cleaving: {resist}");
            if (named.Count > 0) props.Add("Properties: " + string.Join(", ", named));
            if (p.I(PropertyInt.ImbuedEffect) is int imb2 && imb2 != 0) props.Add("This item cannot be further imbued.");
            if (p.I(PropertyInt.Attuned) is int att && att > 0) props.Add("This item is attuned to you.");
            if (p.I(PropertyInt.Bonded) is int bonded && bonded > 0) props.Add("Bonded.");
            if (p.B(PropertyBool.Retained)) props.Add("This item is retained.");

            var magic = Block();
            if (p.F(PropertyFloat.ManaConversionMod) is double mcm && mcm > 0) magic.Add($"Bonus to Mana Conversion: {Pct(mcm, false)}.");
            if (type.HasFlag(ItemType.Caster) && p.F(PropertyFloat.ElementalDamageMod) is double edm && edm > 1)
            {
                var element = DamageName((DamageType)(p.I(PropertyInt.DamageType) ?? 0));
                magic.Add($"Damage bonus for {element ?? "all"} spells:");
                magic.Add($" vs. Monsters: {Pct(edm - 1)}.");
                magic.Add($" vs. Players: {Pct((edm - 1) / 2)}.");
            }
            if (p.I(PropertyInt.ItemSpellcraft) is int craft && craft > 0) magic.Add($"Spellcraft: {craft}.");
            if (p.I(PropertyInt.ItemMaxMana) is int maxMana && maxMana > 0)
                magic.Add($"Mana: {p.I(PropertyInt.ItemCurMana) ?? 0} / {maxMana}.");
            if (p.F(PropertyFloat.ManaRate) is double rate && rate < 0)
                magic.Add($"Mana Cost: 1 point per {Math.Round(-1 / rate)} seconds.");

            // wield requirements the client words itself (custom ones are in the long description)
            var wield = Block();
            foreach (var (req, st, diff) in new[]
            {
                (PropertyInt.WieldRequirements, PropertyInt.WieldSkillType, PropertyInt.WieldDifficulty),
                (PropertyInt.WieldRequirements2, PropertyInt.WieldSkillType2, PropertyInt.WieldDifficulty2),
                (PropertyInt.WieldRequirements3, PropertyInt.WieldSkillType3, PropertyInt.WieldDifficulty3),
                (PropertyInt.WieldRequirements4, PropertyInt.WieldSkillType4, PropertyInt.WieldDifficulty4),
            })
            {
                if (p.I(req) is not int r || p.I(diff) is not int dv) continue;
                var skillName = p.I(st) is int sid && Enum.IsDefined(typeof(Skill), sid) ? ((Skill)sid).ToSentence() : null;
                switch ((WieldRequirement)r)
                {
                    case WieldRequirement.Level: wield.Add($"Wield requires level {N(dv)}"); break;
                    case WieldRequirement.Skill when skillName != null: wield.Add($"Wield requires {skillName} {N(dv)}"); break;
                    case WieldRequirement.RawSkill when skillName != null: wield.Add($"Wield requires base {skillName} {N(dv)}"); break;
                }
            }

            // spell descriptions, then the server's own text
            if (spells.Count > 0)
            {
                var desc = Block();
                desc.Add("Spell Descriptions:");
                foreach (var x in spells)
                    desc.Add($"~ {x.Item2.Name}: {x.Item2.Description}");
            }
            if (p.S(PropertyString.Use) is string use && use.Length > 0) Block().Add(use);
            if (p.S(PropertyString.LongDesc) is string ld && ld.Length > 0) Block().Add(ld);

            var sb = new StringBuilder();
            foreach (var b in blocks.Where(b => b.Count > 0))
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(string.Join("\n", b));
            }
            return MarketText.Ascii(sb.ToString().Replace("\r\n", "\n").Replace("\r", "\n"), 12000);
        }

        private static List<string> Ratings(Props p)
        {
            var list = new List<string>();
            void R(PropertyInt prop, string name) { if (p.I(prop) is int v && v != 0) list.Add($"{name} {v}"); }
            R(PropertyInt.GearDamage, "Damage"); R(PropertyInt.GearDamageResist, "Damage Resist");
            R(PropertyInt.GearCrit, "Crit"); R(PropertyInt.GearCritResist, "Crit Resist");
            R(PropertyInt.GearCritDamage, "Crit Damage"); R(PropertyInt.GearCritDamageResist, "Crit Damage Resist");
            R(PropertyInt.GearHealingBoost, "Heal Boost"); R(PropertyInt.GearMaxHealth, "Vitality");
            return list;
        }

        private static IEnumerable<string> ImbueNames(ImbuedEffectType t)
        {
            if (t.HasFlag(ImbuedEffectType.CriticalStrike)) yield return "Critical Strike";
            if (t.HasFlag(ImbuedEffectType.CripplingBlow)) yield return "Crippling Blow";
            if (t.HasFlag(ImbuedEffectType.ArmorRending)) yield return "Armor Rending";
            if (t.HasFlag(ImbuedEffectType.SlashRending)) yield return "Slash Rending";
            if (t.HasFlag(ImbuedEffectType.PierceRending)) yield return "Pierce Rending";
            if (t.HasFlag(ImbuedEffectType.BludgeonRending)) yield return "Bludgeon Rending";
            if (t.HasFlag(ImbuedEffectType.AcidRending)) yield return "Acid Rending";
            if (t.HasFlag(ImbuedEffectType.ColdRending)) yield return "Cold Rending";
            if (t.HasFlag(ImbuedEffectType.ElectricRending)) yield return "Lightning Rending";
            if (t.HasFlag(ImbuedEffectType.FireRending)) yield return "Fire Rending";
            if (t.HasFlag(ImbuedEffectType.NetherRending)) yield return "Nether Rending";
            if (t.HasFlag(ImbuedEffectType.MeleeDefense)) yield return "Melee Defense";
            if (t.HasFlag(ImbuedEffectType.MissileDefense)) yield return "Missile Defense";
            if (t.HasFlag(ImbuedEffectType.MagicDefense)) yield return "Magic Defense";
        }

        /// <summary>Names one damage type as the panel does; null for none or a mix.</summary>
        private static string DamageName(DamageType t) => t switch
        {
            DamageType.Slash => "Slashing",
            DamageType.Pierce => "Piercing",
            DamageType.Bludgeon => "Bludgeoning",
            DamageType.Cold => "Cold",
            DamageType.Fire => "Fire",
            DamageType.Acid => "Acid",
            DamageType.Electric => "Lightning",
            DamageType.Nether => "Nether",
            DamageType.Slash | DamageType.Pierce => "Slashing/Piercing",
            _ => null,
        };

        private static string SpeedName(uint t) => t switch
        {
            <= 15 => "Very Fast",
            <= 30 => "Fast",
            <= 45 => "Average",
            <= 60 => "Slow",
            _ => "Very Slow",
        };

        private static string ProtName(double v) => v switch
        {
            < 0.4 => "Poor",
            < 0.8 => "Below Average",
            < 1.2 => "Average",
            < 1.6 => "Above Average",
            < 2.0 => "Excellent",
            _ => "Unparalleled",
        };

        private static string Spaced(string camel) => Regex.Replace(camel, "(?<=[a-z0-9])(?=[A-Z])", " ");
        private static string N(long v) => v.ToString("N0", CultureInfo.InvariantCulture);
        private static string Num(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>"+20.0%" from 0.2 (or "+20%" with oneDecimal false).</summary>
        private static string Pct(double frac, bool oneDecimal = true)
        {
            var v = frac * 100;
            var txt = oneDecimal ? v.ToString("0.0", CultureInfo.InvariantCulture) : Math.Round(v).ToString(CultureInfo.InvariantCulture);
            return (v >= 0 ? "+" : "") + txt + "%";
        }
    }
}
