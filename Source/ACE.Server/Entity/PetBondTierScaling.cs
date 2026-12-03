using System;

namespace ACE.Server.Entity
{
    /// <summary>
    /// Pure math for combat pet damage scaling by bond at endgame tiers (owner 2026-11-30).
    ///
    /// Pets are exempt from Zone Control, so a monster's tier defenses (damage resist rating and
    /// monster_damage_taken_mult) cut pet damage more and more each tier. The "gap" for a monster is how much less a
    /// pet does to it than to the same rank of monster at tier 11. A pet closes that gap in step with its bond:
    ///
    ///     multiplier = gap ^ min(1, bond / bondNeeded(tier))
    ///
    /// At bond 0 nothing changes; at the needed bond the pet hits the monster as hard as a tier 11 one.
    /// No server state in here, so it can be unit tested.
    /// </summary>
    public static class PetBondTierScaling
    {
        /// <summary>Bond needed to close the whole gap at this tier: the tier 12 value plus a step per tier above 12.
        /// A result below 1 or not a number means the settings are wrong: returns infinity, so no pet is scaled.</summary>
        public static double BondNeeded(int tier, double bondAtFirstTier, double bondPerTier, int firstTier = 12)
        {
            var needed = bondAtFirstTier + bondPerTier * (tier - firstTier);
            return double.IsFinite(needed) && needed >= 1.0 ? needed : double.PositiveInfinity;
        }

        /// <summary>
        /// How much less a pet does to this monster than to the reference (tier 11, same rank), from the two things that
        /// differ by tier: damage taken multiplier and damage resist rating. Never below 1; 1 on bad input.
        /// </summary>
        public static double Gap(double referenceTakenMult, double referenceDamageResistRating, double takenMult, double damageResistRating)
        {
            if (!(referenceTakenMult > 0) || !(takenMult > 0) || !double.IsFinite(referenceTakenMult) || !double.IsFinite(takenMult))
                return 1.0;

            var referenceFactor = referenceTakenMult * RatingFactor(referenceDamageResistRating);
            var factor = takenMult * RatingFactor(damageResistRating);
            if (!(factor > 0) || !(referenceFactor > 0))
                return 1.0;

            var gap = referenceFactor / factor;
            return double.IsFinite(gap) && gap > 1.0 ? gap : 1.0;
        }

        /// <summary>The damage multiplier for a pet of this bond: gap ^ min(1, bond / bondNeeded), with the gap capped at maxGap.
        /// 1 (no change) when maxGap is 1 or less, or bondNeeded is not a usable number.</summary>
        public static double Multiplier(double gap, int bond, double bondNeeded, double maxGap)
        {
            if (!double.IsFinite(gap) || gap <= 1.0 || bond <= 0)
                return 1.0;
            if (!(bondNeeded >= 1.0) || double.IsInfinity(bondNeeded))
                return 1.0;
            // maxGap below 1 (or not a number) means no bonus at all, never "no limit"
            if (!(maxGap > 1.0))
                return 1.0;
            if (gap > maxGap)
                gap = maxGap;

            var share = Math.Min(1.0, bond / bondNeeded);
            var mult = Math.Pow(gap, share);
            return double.IsFinite(mult) && mult > 1.0 ? mult : 1.0;
        }

        /// <summary>Damage kept after a damage resist rating: 100 / (100 + rating). A negative rating is read as 0.</summary>
        private static double RatingFactor(double rating)
        {
            if (!double.IsFinite(rating) || rating < 0)
                rating = 0;
            return 100.0 / (100.0 + rating);
        }
    }
}
