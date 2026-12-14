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

            // T9, T10 and T11+ each have a live chance (owner 2026-12-05); T7/T8 keep the retail table, loot quality mod included
            var tierChance = SetPieceChanceSetting(profile.Tier);
            var hasSet = tierChance.HasValue
                ? RollsSetPiece(ThreadSafeRandom.Next(0.0f, 1.0f), tierChance.Value, DefaultSetPieceChance(profile.Tier))
                : armorSetChance.Roll(profile.LootQualityMod);
            if (!hasSet)
                return null;

            // each armor set has an even chance of being selected
            var sets = isT11 && ACE.Server.Managers.ServerConfig.set_ratings_enabled.Value
                ? armorSetsT11 : armorSets;   // only while the set bonuses are on
            var rng = ThreadSafeRandom.Next(0, sets.Count - 1);

            return sets[rng];
        }

        public const double DefaultT9SetChance = 0.50;
        public const double DefaultT10SetChance = 0.40;
        public const double DefaultT11SetChance = 0.34;

        /// <summary>The live set-piece chance for a loot tier: zc_set_piece_chance_t9 / _t10, zc_set_piece_chance at T11+.
        /// Null below T9, where the retail table rolls.</summary>
        internal static double? SetPieceChanceSetting(int tier) => tier switch
        {
            >= LootGenerationFactory.ZoneLootSetMinTier => ACE.Server.Managers.ServerConfig.zc_set_piece_chance.Value,
            10 => ACE.Server.Managers.ServerConfig.zc_set_piece_chance_t10.Value,
            9 => ACE.Server.Managers.ServerConfig.zc_set_piece_chance_t9.Value,
            _ => null,
        };

        internal static double DefaultSetPieceChance(int tier) => tier switch
        {
            >= LootGenerationFactory.ZoneLootSetMinTier => DefaultT11SetChance,
            10 => DefaultT10SetChance,
            _ => DefaultT9SetChance,
        };

        /// <summary>
        /// The T9+ "does this armour piece get a set" roll: exactly <paramref name="chance"/> of pieces, whatever the loot
        /// profile's quality mod (owner 2026-12-05 - the retail table let quality 0.75+ T9 profiles skip the miss, so T9 gave a
        /// set on every piece). 0 or less = no sets, 1 or more = every piece; NaN reads as <paramref name="fallback"/>.
        /// </summary>
        internal static bool RollsSetPiece(double draw, double chance, double fallback)
        {
            if (double.IsNaN(chance))
                chance = fallback;
            if (chance <= 0)
                return false;
            if (chance >= 1)
                return true;
            return draw >= 1.0 - chance;
        }
    }
}
