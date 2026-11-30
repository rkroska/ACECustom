using System;

using ACE.Server.Entity;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    public static partial class ZoneControlManager
    {
        // Tier 11 reference numbers per rank for the pet tier gap. Evaluating a Default takes _lock, and this is asked on
        // every pet hit, so the answer is kept for a short time. Short enough that a Zone Control edit shows within seconds.
        private const int PetTierGapReferenceTier = 11;
        private const long PetTierGapCacheMs = 15000;
        private sealed class PetTierGapReference
        {
            public long ReadAtMs;
            public bool Missing;   // no tier 11 Default for this rank: remembered too, so a miss is not re-read under _lock on every hit
            public double TakenMult;
            public double DamageResistRating;
        }
        private static readonly PetTierGapReference[] _petTierGapReference = new PetTierGapReference[Enum.GetValues(typeof(ZcRank)).Length];

        /// <summary>
        /// For combat pet bond scaling: how much less a pet does to this zone monster than to a tier 11 monster of the same
        /// rank (<see cref="PetBondTierScaling.Gap"/>), and the monster's tier. Returns 1 (no gap) for anything that is not
        /// a Zone Control monster above tier 11, or when either side has no usable numbers.
        /// </summary>
        public static double PetTierGapFor(Creature monster, out int tier)
        {
            tier = 0;
            if (!ServerConfig.zonecontrol_enabled.Value || monster == null || monster is Player || monster is CombatPet)
                return 1.0;

            // An exempt monster is never re-priced by its zone, so it has no tier defenses for a pet to overcome.
            if (IsZoneScalingExempt(monster))
                return 1.0;

            var zr = FindZoneRef(monster);
            if (zr == null)
                return 1.0;

            tier = monster.Location?.Variation ?? 0;
            if (tier <= PetTierGapReferenceTier)
                return 1.0;

            var rank = RankOf(zr, monster);
            var profile = zr.Wcid.TryGetValue(monster.WeenieClassId, out var wp) ? wp[(int)rank] : zr.ByRank[(int)rank];
            if (profile == null)
                return 1.0;

            var reference = PetTierGapReferenceFor(rank);
            if (reference == null)
                return 1.0;

            return PetBondTierScaling.Gap(reference.TakenMult, reference.DamageResistRating, TakenMultOf(profile), DamageResistRatingOf(profile));
        }

        private static PetTierGapReference PetTierGapReferenceFor(ZcRank rank)
        {
            var index = (int)rank;
            if (index < 0 || index >= _petTierGapReference.Length)
                return null;

            var now = Environment.TickCount64;
            var cached = _petTierGapReference[index];
            if (cached != null && now - cached.ReadAtMs < PetTierGapCacheMs)
                return cached.Missing ? null : cached;

            var profile = EvaluateDefaultForDisplay(PetTierGapReferenceTier, rank);
            var fresh = profile == null
                ? new PetTierGapReference { ReadAtMs = now, Missing = true }
                : new PetTierGapReference
                {
                    ReadAtMs = now,
                    TakenMult = TakenMultOf(profile),
                    DamageResistRating = DamageResistRatingOf(profile),
                };
            _petTierGapReference[index] = fresh;
            return fresh.Missing ? null : fresh;
        }

        // Same bounds as MonsterDamageTakenMultFor: unset or out of range reads as x1.
        private static double TakenMultOf(EvaluatedProfile profile)
        {
            if (!profile.Has(ZoneStat.MonsterDamageTakenMult))
                return 1.0;
            var m = profile.Get(ZoneStat.MonsterDamageTakenMult);
            return double.IsFinite(m) && m >= DamageMultMin && m <= DamageMultMax ? m : 1.0;
        }

        private static double DamageResistRatingOf(EvaluatedProfile profile)
        {
            if (!profile.Has(ZoneStat.DamageResistRating))
                return 0.0;
            var r = profile.Get(ZoneStat.DamageResistRating);
            return double.IsFinite(r) && r > 0 ? r : 0.0;
        }
    }
}
