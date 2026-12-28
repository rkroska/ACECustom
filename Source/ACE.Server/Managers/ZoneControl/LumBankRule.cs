using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// Luminance bank cap (owner 2026-12-06, zc_lum_bank_max_tier): luminance is being phased out at the top tiers without
    /// punishing the players below them. A player with the augs and Enlightenment for a zone above the cap banks nothing from kills made in a zone above
    /// the cap: not their own share of a kill and not a fellow's share, and none of it passes up. The kill still makes its
    /// luminance, and every fellow or Zone Share member without them gets the same share as before.
    ///
    /// Narrowed 2026-12-28 (owner: "the t16 player should still be able to receive all forms of lum, and pass up all forms of lum,
    /// except from the t16 kills and fellowship while on t16"): kills in lower zones or outside any zone, quest and item rewards,
    /// allegiance pass-up (received and passed on), transfers, sales, deposits and events all pay as normal.
    ///
    /// Tiers are zones, not characters: the player's number here is only the highest zone tier their augs and Enlightenment reach,
    /// <see cref="TierHitGate.RewardTier"/> - Creature/Item/Life plus each tier's Enlightenment - not
    /// TierRewardScale.OwnTier, which is narrowed to the enabled zone tiers and would move whenever a zone is switched off.
    /// On the live (Triune-folded) ladder T16 asks Creature 6,500 and Item / Life 4,500 plus Enlightenment 325, +500 a tier after
    /// that; T15 augs with ENL 325 are still T15 (checked in game 2026-12-06).
    /// </summary>
    public static class LumBankRule
    {
        /// <summary>True when a player of <paramref name="rewardTier"/> banks no luminance from a kill at <paramref name="killTier"/>
        /// (<see cref="KillZoneTier"/>, below 11 = not in a zone) under <paramref name="maxTier"/> (0 or less = off).</summary>
        public static bool Blocks(int rewardTier, int killTier, long maxTier)
            => maxTier > 0 && rewardTier > maxTier && killTier >= TierRewardScale.MinTier && killTier > maxTier;

        /// <summary>The T11+ zone tier a creature stands in, 0 for anywhere else. Unlike TierRewardScale.KillTier it also counts a
        /// creature Zone Control does not govern (an exempt WCID, generator or flag): the cap is about the place, not the rewards.</summary>
        public static int KillZoneTier(Creature creature)
        {
            if (creature == null || creature is Player)
                return 0;

            var tier = ZoneControlManager.GetEffectiveVariation(creature);
            return tier >= TierRewardScale.MinTier && tier <= ZoneRare.MaxTier ? tier : 0;
        }

        /// <summary>The live rule for this player's share of a kill at <paramref name="killTier"/>.</summary>
        public static bool BlocksKill(Player player, int killTier)
        {
            var max = ServerConfig.zc_lum_bank_max_tier.Value;
            // the kill's tier first: it is free, the player's own tier is not
            if (player == null || !Blocks(int.MaxValue, killTier, max))
                return false;

            return Blocks(TierHitGate.RewardTier(player), killTier, max);
        }

        /// <summary>The cap as players see it, for chat lines: "T15".</summary>
        public static string CapText() => $"T{ServerConfig.zc_lum_bank_max_tier.Value}";
    }
}
