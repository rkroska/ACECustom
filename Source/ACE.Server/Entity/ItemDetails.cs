using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Common.Extensions;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Network.Structure;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// An item in words for the website's Storage page: what the game's examine window shows, from the same data (AppraiseInfo) - the client puts
    /// its part of the text together by itself, so that part is written out here. The generated lines (weapon cards, modifiers, forge, size ...) are
    /// the examine window's own, untouched.
    /// </summary>
    public sealed class ItemDetails
    {
        public sealed record Row(string Label, string Value);
        public sealed record SpellRow(string Name, string Text);

        public string Name { get; private init; }
        public List<Row> Rows { get; } = new();
        /// <summary>Armor: what it stops of each damage type.</summary>
        public List<Row> Protections { get; } = new();
        public List<SpellRow> Spells { get; } = new();
        public string Text { get; private set; }
        public string Use { get; private set; }
        public string Inscription { get; private set; }
        /// <summary>The character some of the lines are about (its skills, its set); null = nobody, and those lines are left out.</summary>
        public string SeenBy { get; private init; }

        private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

        private static string N(long value) => value.ToString("N0", Plain);
        private static string F(double value) => value.ToString("0.##", Plain);
        private static string Bonus(double multiplier) => ((multiplier - 1) * 100).ToString("+0.#;-0.#;0", Plain) + "%";
        private static string Count(int n, string what) => $"{N(n)} {what}{(n == 1 ? "" : "s")}";

        /// <summary>"AlduressaRelic" as "Alduressa Relic".</summary>
        private static string Words(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]) ? " " + c : c.ToString()));

        /// <summary>Just a name, for a thing whose words are not worth reading.</summary>
        public static ItemDetails Named(string name) => new() { Name = name ?? "?" };

        /// <summary>World queue (an item in the world may change under another thread). <paramref name="examiner"/> null = nobody is in the game.</summary>
        public static ItemDetails Of(WorldObject wo, Player examiner)
        {
            var info = new AppraiseInfo(wo, examiner);
            var details = new ItemDetails { Name = wo.NameWithMaterial ?? wo.Name ?? "?", SeenBy = examiner?.Name };
            int I(PropertyInt p) => info.PropertiesInt.GetValueOrDefault(p);
            double? D(PropertyFloat p) => info.PropertiesFloat.TryGetValue(p, out var v) ? v : null;
            string S(PropertyString p) => info.PropertiesString.GetValueOrDefault(p);
            bool B(PropertyBool p) => info.PropertiesBool.GetValueOrDefault(p);
            void Add(string label, string value)
            {
                if (!string.IsNullOrEmpty(value))
                    details.Rows.Add(new Row(label, value));
            }

            details.Text = (S(PropertyString.LongDesc) ?? S(PropertyString.ShortDesc))?.Trim();
            const string heading = "Property Details:";   // a plain weapon has nothing under it when nobody looks at it
            if (details.Text != null && details.Text.StartsWith(heading) && details.Text[heading.Length..].Split('\n') is var lines && (lines.Length < 2 || string.IsNullOrWhiteSpace(lines[1])))
                details.Text = details.Text[heading.Length..].TrimStart();
            details.Use = S(PropertyString.Use);
            if (S(PropertyString.Inscription) is { Length: > 0 } inscription)
                details.Inscription = S(PropertyString.ScribeName) is { Length: > 0 } scribe ? $"{inscription}\n- {scribe}" : inscription;

            Add("Value", N(I(PropertyInt.Value)));
            Add("Burden", N(I(PropertyInt.EncumbranceVal)));

            // ---- weapons ----
            var element = (DamageType)I(PropertyInt.DamageType);
            var elementName = element == DamageType.Undef ? "" : string.Join(" / ", Enum.GetValues<DamageType>().Where(d => IsOneBit((uint)d) && element.HasFlag(d)).Select(d => d.DisplayName()));
            if (info.WeaponProfile is { } weapon)
            {
                if (weapon.WeaponSkill != Skill.None)
                    Add("Skill", weapon.WeaponSkill.ToSentence());
                if (wo is MissileLauncher)
                {
                    if (weapon.Damage > 0)
                        Add("Damage bonus", $"+{N(weapon.Damage)}");
                    Add("Damage modifier", Bonus(weapon.DamageMod));
                }
                else if (weapon.Damage > 0)
                {
                    var least = weapon.Damage * (1 - weapon.DamageVariance);
                    Add("Damage", (weapon.Damage - least < 0.5 ? N(weapon.Damage) : $"{least.ToString("#,0.#", Plain)} - {N(weapon.Damage)}") + (elementName.Length > 0 ? $" {elementName}" : ""));
                }
                if (I(PropertyInt.ElementalDamageBonus) is var extra && extra > 0)
                    Add("Elemental bonus", $"+{N(extra)}{(elementName.Length > 0 ? $" {elementName}" : "")}");
                if (wo is not Ammunition)
                {
                    if (weapon.WeaponTime > 0)
                        Add("Speed", $"{weapon.WeaponTime} (lower is faster)");
                    if (Math.Abs(weapon.WeaponOffense - 1) > 0.0001 && weapon.WeaponOffense > 0)
                        Add("Attack skill", Bonus(weapon.WeaponOffense));
                }
            }
            if (D(PropertyFloat.ElementalDamageMod) is double spellMod && spellMod > 1)
                Add($"{(elementName.Length > 0 ? elementName + " spell" : "Spell")} damage", Bonus(spellMod));
            foreach (var (property, label) in new[] { (PropertyFloat.WeaponDefense, "Melee defense"), (PropertyFloat.WeaponMissileDefense, "Missile defense"), (PropertyFloat.WeaponMagicDefense, "Magic defense") })
                if (D(property) is double defense && defense > 0 && Math.Abs(defense - 1) > 0.0001)
                    Add(label, Bonus(defense));
            if (D(PropertyFloat.ManaConversionMod) is double conversion && conversion != 0)
                Add("Mana conversion", $"+{F(conversion * 100)}%");

            // ---- armor, and where it is worn ----
            var armorLevel = I(PropertyInt.ArmorLevel);
            if (armorLevel != 0)
                Add(wo.IsShield ? "Shield level" : "Armor level", N(armorLevel));
            if (info.ArmorProfile is { } armor && armorLevel > 0)
                foreach (var (name, protection) in new[] { ("Slashing", armor.SlashingProtection), ("Piercing", armor.PiercingProtection), ("Bludgeoning", armor.BludgeoningProtection),
                    ("Fire", armor.FireProtection), ("Cold", armor.ColdProtection), ("Acid", armor.AcidProtection), ("Lightning", armor.LightningProtection), ("Void", armor.NetherProtection) })
                    details.Protections.Add(new Row(name, N((long)Math.Round(armorLevel * protection))));
            if ((wo.ValidLocations ?? 0) is var slots && (slots & (EquipMask.Armor | EquipMask.Clothing | EquipMask.Jewelry | EquipMask.Cloak | EquipMask.Sigil)) != 0)
                Add("Worn on", string.Join(", ", Enum.GetValues<EquipMask>().Where(m => IsOneBit((uint)m) && slots.HasFlag(m)).Select(WornOn).Distinct()));
            if (I(PropertyInt.EquipmentSetId) is var set && set > 0)
                Add("Set", Words(SetRatings.DisplayName((EquipmentSet)set)));

            // ---- what it needs ----
            var wield = new[] { (PropertyInt.WieldRequirements, PropertyInt.WieldSkillType, PropertyInt.WieldDifficulty), (PropertyInt.WieldRequirements2, PropertyInt.WieldSkillType2, PropertyInt.WieldDifficulty2),
                    (PropertyInt.WieldRequirements3, PropertyInt.WieldSkillType3, PropertyInt.WieldDifficulty3), (PropertyInt.WieldRequirements4, PropertyInt.WieldSkillType4, PropertyInt.WieldDifficulty4) }
                .Select(w => Requirement((WieldRequirement)I(w.Item1), I(w.Item2), I(w.Item3))).Where(r => r != null).ToList();
            Add("To wield", string.Join(", ", wield));
            var activate = new List<string>();
            if (I(PropertyInt.ItemDifficulty) > 0)
                activate.Add($"Arcane Lore {N(I(PropertyInt.ItemDifficulty))}");
            if (I(PropertyInt.ItemSkillLevelLimit) > 0 && I(PropertyInt.AppraisalItemSkill) > 0)
                activate.Add($"{((Skill)I(PropertyInt.AppraisalItemSkill)).ToSentence()} {N(I(PropertyInt.ItemSkillLevelLimit))}");
            if (I(PropertyInt.ItemAllegianceRankLimit) > 0)
                activate.Add($"Allegiance rank {I(PropertyInt.ItemAllegianceRankLimit)}");
            if (I(PropertyInt.HeritageGroup) > 0)
                activate.Add(Words(((HeritageGroup)I(PropertyInt.HeritageGroup)).ToString()));
            Add("To activate", string.Join(", ", activate));
            var use = new List<string>();
            if (I(PropertyInt.UseRequiresLevel) > 0)
                use.Add($"Level {I(PropertyInt.UseRequiresLevel)}");
            if (I(PropertyInt.UseRequiresSkill) > 0 && I(PropertyInt.UseRequiresSkillLevel) > 0)
                use.Add($"{((Skill)I(PropertyInt.UseRequiresSkill)).ToSentence()} {N(I(PropertyInt.UseRequiresSkillLevel))}");
            if (I(PropertyInt.UseRequiresSkillSpec) > 0)
                use.Add($"Specialized {((Skill)I(PropertyInt.UseRequiresSkillSpec)).ToSentence()}");
            Add("To use", string.Join(", ", use));

            // ---- magic ----
            if (I(PropertyInt.ItemSpellcraft) > 0)
                Add("Spellcraft", N(I(PropertyInt.ItemSpellcraft)));
            if (I(PropertyInt.ItemMaxMana) > 0)
                Add("Mana", $"{N(I(PropertyInt.ItemCurMana))} of {N(I(PropertyInt.ItemMaxMana))}" + (D(PropertyFloat.ManaRate) is double rate && rate < 0 ? $", 1 every {Math.Round(-1 / rate).ToString("0", Plain)} s" : ""));
            foreach (var id in info.SpellBook.Distinct())
            {
                const uint cast = 0x80000000;   // a spell that is on the item now, not one it has
                var spell = new Spell(id & ~cast);
                details.Spells.Add(spell.NotFound ? new SpellRow($"Spell {id & ~cast}", null) : new SpellRow(spell.Name + ((id & cast) != 0 ? " (active)" : ""), spell.Description));
            }

            // ---- how it was made ----
            var salvaged = I(PropertyInt.NumItemsInMaterial);
            if (I(PropertyInt.ItemWorkmanship) is var workmanship && workmanship > 0)
                Add("Workmanship", F(salvaged > 1 ? (double)workmanship / salvaged : workmanship));
            if (I(PropertyInt.NumTimesTinkered) is var tinkered && tinkered > 0)
                Add("Tinkered", Count(tinkered, "time"));
            if (I(PropertyInt.GemCount) > 0 && I(PropertyInt.GemType) > 0)
                Add("Set with", $"{I(PropertyInt.GemCount)} {ACE.Server.Managers.RecipeManager.GetMaterialName((MaterialType)I(PropertyInt.GemType))}");
            uint imbues = 0;
            foreach (var p in new[] { PropertyInt.ImbuedEffect, PropertyInt.ImbuedEffect2, PropertyInt.ImbuedEffect3, PropertyInt.ImbuedEffect4, PropertyInt.ImbuedEffect5 })
                imbues |= (uint)I(p);
            Add("Imbued", string.Join(", ", Enum.GetValues<ImbuedEffectType>().Where(e => IsOneBit((uint)e) && (imbues & (uint)e) != 0)
                .Where(e => !((e is ImbuedEffectType.CripplingBlow or ImbuedEffectType.CriticalStrike) && WorldObject.CritImbuesSuppressedOnItem(wo)))
                .Select(e => e.DisplayName()).Where(e => details.Text?.Contains(e, StringComparison.Ordinal) != true)));   // the lines of the text say it with its numbers

            var ratings = new[]
            {
                (PropertyInt.GearDamage, "Damage"), (PropertyInt.GearDamageResist, "Damage resist"), (PropertyInt.GearCrit, "Crit"), (PropertyInt.GearCritResist, "Crit resist"),
                (PropertyInt.GearCritDamage, "Crit damage"), (PropertyInt.GearCritDamageResist, "Crit damage resist"), (PropertyInt.GearHealingBoost, "Healing boost"), (PropertyInt.GearNetherResist, "Nether resist"),
                (PropertyInt.GearLifeResist, "Life resist"), (PropertyInt.GearMaxHealth, "Max health"), (PropertyInt.GearPKDamageRating, "PK damage"), (PropertyInt.GearPKDamageResistRating, "PK damage resist"),
                (PropertyInt.GearOverpower, "Overpower"), (PropertyInt.GearOverpowerResist, "Overpower resist"),
                (PropertyInt.DamageRating, "Damage"), (PropertyInt.DamageResistRating, "Damage resist"), (PropertyInt.CritRating, "Crit"), (PropertyInt.CritResistRating, "Crit resist"),
                (PropertyInt.CritDamageRating, "Crit damage"), (PropertyInt.CritDamageResistRating, "Crit damage resist"), (PropertyInt.HealingBoostRating, "Healing boost"),
            };
            Add("Ratings", string.Join(", ", ratings.Where(r => I(r.Item1) != 0).Select(r => $"{r.Item2} {I(r.Item1).ToString("+0;-0", Plain)}")));

            if (I(PropertyInt.ItemMaxLevel) is var maxLevel && maxLevel > 0 && info.PropertiesInt64.TryGetValue(PropertyInt64.ItemBaseXp, out var baseXp) && baseXp > 0)
            {
                var xp = info.PropertiesInt64.GetValueOrDefault(PropertyInt64.ItemTotalXp);
                Add("Item level", $"{ExperienceSystem.ItemTotalXPToLevel((ulong)Math.Max(0, xp), (ulong)baseXp, maxLevel, (ItemXpStyle)I(PropertyInt.ItemXpStyle))} of {maxLevel}");
            }

            // ---- uses, and what may be done with it ----
            var left = wo.Structure ?? 0;   // the examine window gets none for salvage
            if (salvaged > 0)
                Add("Units", N(left));
            else if (B(PropertyBool.UnlimitedUse))
                Add("Uses left", "no limit");
            else if (I(PropertyInt.MaxStructure) > 0)
                Add("Uses left", $"{N(left)} of {N(I(PropertyInt.MaxStructure))}");
            if (D(PropertyFloat.CooldownDuration) is double cooldown && cooldown > 0)
                Add("Cooldown", TimeSpan.FromSeconds(Math.Min(cooldown, int.MaxValue)).GetFriendlyString());
            if (I(PropertyInt.RemainingLifespan) > 0)
                Add("Expires in", TimeSpan.FromSeconds(I(PropertyInt.RemainingLifespan)).GetFriendlyString());
            var marks = new List<string>();
            if (I(PropertyInt.Attuned) > 0)
                marks.Add("Attuned");
            if ((BondedStatus)I(PropertyInt.Bonded) is var bonded && bonded != BondedStatus.Normal)
                marks.Add(bonded == BondedStatus.Destroy ? "Destroyed on death" : bonded.ToString());
            if (B(PropertyBool.Retained))
                marks.Add("Retained");
            if (info.PropertiesBool.TryGetValue(PropertyBool.IsSellable, out var sellable) && !sellable)
                marks.Add("Cannot be sold");
            if (I(PropertyInt.Unique) is var unique && unique > 0)
                marks.Add(unique == 1 ? "You can carry only one" : $"You can carry only {unique}");
            Add("Marks", string.Join(", ", marks));
            Add("Made by", S(PropertyString.CraftsmanName));
            Add("Tinkered by", S(PropertyString.TinkerName));
            Add("Imbued by", S(PropertyString.ImbuerName));
            return details;
        }

        private static bool IsOneBit(uint mask) => mask != 0 && (mask & (mask - 1)) == 0;

        private static string WornOn(EquipMask slot) => slot switch
        {
            EquipMask.WristWearLeft or EquipMask.WristWearRight => "Wrist",
            EquipMask.FingerWearLeft or EquipMask.FingerWearRight => "Finger",
            EquipMask.HeadWear => "Head",
            EquipMask.HandWear => "Hands",
            EquipMask.ChestWear or EquipMask.ChestArmor => "Chest",
            EquipMask.AbdomenWear or EquipMask.AbdomenArmor => "Abdomen",
            EquipMask.UpperArmWear or EquipMask.UpperArmArmor => "Upper arms",
            EquipMask.LowerArmWear or EquipMask.LowerArmArmor => "Lower arms",
            EquipMask.UpperLegWear or EquipMask.UpperLegArmor => "Upper legs",
            EquipMask.LowerLegWear or EquipMask.LowerLegArmor => "Lower legs",
            _ => slot.ToFriendlyString(),
        };

        private static string Requirement(WieldRequirement type, int what, int amount) => type switch
        {
            WieldRequirement.Level => $"Level {amount}",
            WieldRequirement.Skill => $"{((Skill)what).ToSentence()} {N(amount)}",
            WieldRequirement.RawSkill => $"Base {((Skill)what).ToSentence()} {N(amount)}",
            WieldRequirement.Attrib => $"{(PropertyAttribute)what} {N(amount)}",
            WieldRequirement.RawAttrib => $"Base {(PropertyAttribute)what} {N(amount)}",
            WieldRequirement.SecondaryAttrib => $"{((PropertyAttribute2nd)what).ToSentence()} {N(amount)}",
            WieldRequirement.RawSecondaryAttrib => $"Base {((PropertyAttribute2nd)what).ToSentence()} {N(amount)}",
            WieldRequirement.Training => $"{(amount >= (int)SkillAdvancementClass.Specialized ? "Specialized" : "Trained")} {((Skill)what).ToSentence()}",
            WieldRequirement.HeritageType => Words(((HeritageGroup)amount).ToString()),
            _ => null,   // the stat ones have no words in the client either; an item that uses one says it in its text
        };
    }
}
