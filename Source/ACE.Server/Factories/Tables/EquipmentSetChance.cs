using System.Collections.Generic;
using System.Linq;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Database.Models.World;
using ACE.Server.Factories.Entity;
using ACE.Server.WorldObjects;

namespace ACE.Server.Factories.Tables
{
    public static class EquipmentSetChance
    {
        // t7 and t8 armor has a ~1/3 chance of having an equipment set
        private static readonly ChanceTable<bool> armorSetChance = new ChanceTable<bool>()
        {
            ( false, 0.66f ),
            ( true,  0.34f ),
        };

        private static readonly List<EquipmentSet> armorSets = new List<EquipmentSet>()
        {
            EquipmentSet.Soldiers,
            EquipmentSet.Adepts,
            EquipmentSet.Archers,
            EquipmentSet.Defenders,
            EquipmentSet.Tinkers,
            EquipmentSet.Crafters,
            EquipmentSet.Hearty,
            EquipmentSet.Dexterous,
            EquipmentSet.Wise,
            EquipmentSet.Swift,
            EquipmentSet.Hardened,
            EquipmentSet.Reinforced,
            EquipmentSet.Interlocking,
            EquipmentSet.Flameproof,
            EquipmentSet.Acidproof,
            EquipmentSet.Coldproof,
            EquipmentSet.Lightningproof,
        };

        /// <summary>T11+ loot (owner 2026-11-30, T11+ armour set ratings): the same list without Tinker's and Crafter's,
        /// which have no combat bonus and would only take drops away from the sets that do.</summary>
        private static readonly List<EquipmentSet> armorSetsT11 = armorSets
            .Where(s => s != EquipmentSet.Tinkers && s != EquipmentSet.Crafters)
            .ToList();

        public static EquipmentSet? Roll(WorldObject wo, TreasureDeath profile, TreasureRoll roll)
        {
            if (profile.Tier < 6 || !roll.HasArmorLevel(wo))
                return null;

            if (wo.ClothingPriority == null || (wo.ClothingPriority & (CoverageMask)CoverageMaskHelper.Outerwear) == 0)
                return null;

            var isT11 = profile.Tier >= LootGenerationFactory.ZoneLootSetMinTier;

            // loot quality mod?
            var hasSet = isT11
                ? RollsT11Set(ThreadSafeRandom.Next(0.0f, 1.0f), ACE.Server.Managers.ServerConfig.zc_set_piece_chance.Value, profile.LootQualityMod)
                : armorSetChance.Roll(profile.LootQualityMod);
            if (!hasSet)
                return null;

            // each armor set has an even chance of being selected
            var sets = isT11 && ACE.Server.Managers.ServerConfig.set_ratings_enabled.Value
                ? armorSetsT11 : armorSets;   // only while the set bonuses are on
            var rng = ThreadSafeRandom.Next(0, sets.Count - 1);

            return sets[rng];
        }

        public const double DefaultT11SetChance = 0.34;

        /// <summary>
        /// The T11+ "does this armour piece get a set" roll, against the live zc_set_piece_chance. Same shape as the
        /// ChanceTable roll below T11, so at the default 0.34 nothing changes: the top <paramref name="chance"/> of the
        /// draw wins, and a loot profile whose quality mod is above the miss share (1 - chance) always wins.
        /// 0 or less = no sets (whatever the quality), 1 or more = every piece; NaN reads as the default.
        /// </summary>
        internal static bool RollsT11Set(double draw, double chance, float qualityMod)
        {
            if (double.IsNaN(chance))
                chance = DefaultT11SetChance;
            if (chance <= 0)
                return false;
            if (chance >= 1)
                return true;

            var miss = (float)(1.0 - chance);
            return draw >= miss || qualityMod > miss;
        }
    }

    public static class EquipmentSetChanceT9
    {
        // t9 chance of having an equipment set
        private static readonly ChanceTable<bool> armorSetChanceT9 = new ChanceTable<bool>()
        {
            ( false, 0.25f ),
            ( true,  0.75f ),
        };

        private static readonly List<EquipmentSet> armorSetsT9 = new List<EquipmentSet>()
        {
            EquipmentSet.Soldiers,
            EquipmentSet.Adepts,
            EquipmentSet.Archers,
            EquipmentSet.Defenders,
            EquipmentSet.Tinkers,
            EquipmentSet.Crafters,
            EquipmentSet.Hearty,
            EquipmentSet.Dexterous,
            EquipmentSet.Wise,
            EquipmentSet.Swift,
            EquipmentSet.Hardened,
            EquipmentSet.Reinforced,
            EquipmentSet.Interlocking,
            EquipmentSet.Flameproof,
            EquipmentSet.Acidproof,
            EquipmentSet.Coldproof,
            EquipmentSet.Lightningproof,
        };

        public static EquipmentSet? RollT9(WorldObject wo, TreasureDeath profile, TreasureRoll roll)
        {
            if (profile.Tier <= 8 || !roll.HasArmorLevel(wo))
                return null;

            if (wo.ClothingPriority == null || (wo.ClothingPriority & (CoverageMask)CoverageMaskHelper.Outerwear) == 0)
                return null;

            // loot quality mod?
            if (!armorSetChanceT9.Roll(profile.LootQualityMod))
                return null;

            // each armor set has an even chance of being selected
            var rng = ThreadSafeRandom.Next(0, armorSetsT9.Count - 1);

            return armorSetsT9[rng];
        }
    }

    public static class EquipmentSetChanceT10
    {
        // t10 chance of having an equipment set
        private static readonly ChanceTable<bool> armorSetChanceT10 = new ChanceTable<bool>()
        {
            ( false, 0.15f ),
            ( true,  0.85f ),
        };

        private static readonly List<EquipmentSet> armorSetsT10 = new List<EquipmentSet>()
        {
            EquipmentSet.Soldiers,
            EquipmentSet.Adepts,
            EquipmentSet.Archers,
            EquipmentSet.Defenders,
            EquipmentSet.Tinkers,
            EquipmentSet.Crafters,
            EquipmentSet.Hearty,
            EquipmentSet.Dexterous,
            EquipmentSet.Wise,
            EquipmentSet.Swift,
            EquipmentSet.Hardened,
            EquipmentSet.Reinforced,
            EquipmentSet.Interlocking,
            EquipmentSet.Flameproof,
            EquipmentSet.Acidproof,
            EquipmentSet.Coldproof,
            EquipmentSet.Lightningproof,
        };

        public static EquipmentSet? RollT10(WorldObject wo, TreasureDeath profile, TreasureRoll roll)
        {
            if (profile.Tier <= 9 || !roll.HasArmorLevel(wo))
                return null;

            if (wo.ClothingPriority == null || (wo.ClothingPriority & (CoverageMask)CoverageMaskHelper.Outerwear) == 0)
                return null;

            // loot quality mod?
            if (!armorSetChanceT10.Roll(profile.LootQualityMod))
                return null;

            // each armor set has an even chance of being selected
            var rng = ThreadSafeRandom.Next(0, armorSetsT10.Count - 1);

            return armorSetsT10[rng];
        }
    }
}
