using System;

using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers.WeaponScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// Luminance bank cap (owner 2026-12-06, zc_lum_bank_max_tier): luminance is being phased out at the top tiers without
    /// punishing the players below them. A player whose reward tier is above the cap still earns kill luminance and still
    /// shares it with their fellowship or Zone Share area - every fellow gets the same share as before - but banks none of
    /// it themselves: not their own share of a kill, not a fellow's share, not a quest reward from an NPC, and not the
    /// allegiance pass-up waiting for them (it stays cached until they can bank). Nothing they earn passes up either.
    ///
    /// Untouched on purpose: luminance paid for something the player handed over (Paragon Collector sales), admin grants,
    /// bank deposits of luminance tokens or available luminance, events and community goals.
    ///
    /// The tier is <see cref="TierHitGate.RewardTier"/> - Creature/Item/Life plus each tier's Enlightenment - not
    /// TierRewardScale.OwnTier, which is narrowed to the enabled zone tiers and would move whenever a zone is switched off.
    /// On the live (Triune-folded) ladder T16 asks Creature 6,500 and Item / Life 4,500 plus Enlightenment 325, +500 a tier after
    /// that; T15 augs with ENL 325 are still T15 (checked in game 2026-12-06).
    /// </summary>
    public static class LumBankRule
    {
        /// <summary>True when a player of <paramref name="rewardTier"/> banks no award luminance under <paramref name="maxTier"/> (0 or less = off).</summary>
        public static bool Blocks(int rewardTier, long maxTier) => maxTier > 0 && rewardTier > maxTier;

        /// <summary>The live rule for this player.</summary>
        public static bool BlocksBanking(Player player)
        {
            var max = ServerConfig.zc_lum_bank_max_tier.Value;
            if (max <= 0 || player == null)
                return false;

            return Blocks(TierHitGate.RewardTier(player), max);
        }

        /// <summary>
        /// The live rule for a player who may be offline (an allegiance patron): an online player reads as above; an offline one
        /// is read from the stored record, with the same counts RewardTier uses (Creature.EffectiveCilCounts plus Enlightenment).
        /// </summary>
        public static bool BlocksBanking(IPlayer player)
        {
            if (player is Player online)
                return BlocksBanking(online);

            var max = ServerConfig.zc_lum_bank_max_tier.Value;
            if (max <= 0 || player == null)
                return false;

            return Blocks(StoredRewardTier(player.GetProperty, player.GetProperty(PropertyInt.Enlightenment) ?? 0, WeaponScalingManager.Current.Tiers), max);
        }

        /// <summary>RewardTier from stored properties (an offline character): the same ladder and counts as TierHitGate.RewardTier.</summary>
        public static int StoredRewardTier(Func<PropertyInt64, long?> get, int enlightenment, System.Collections.Generic.IEnumerable<WeaponScalingTier> rows)
        {
            var (creature, item, life) = Creature.EffectiveCilCounts(get);
            return TierHitGate.HighestTier(creature, item, life, rows, enlightenment);
        }

        /// <summary>The cap as players see it, for chat lines: "T15".</summary>
        public static string CapText() => $"T{ServerConfig.zc_lum_bank_max_tier.Value}";
    }
}
