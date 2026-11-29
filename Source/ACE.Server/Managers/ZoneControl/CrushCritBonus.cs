using System;
using System.Collections.Generic;
using System.Globalization;

using ACE.Entity.Enum.Properties;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// CRUSHING BLOW AS A CRIT-DAMAGE BONUS (owner 2026-11-26).
    ///
    /// THE PROBLEM. On the endgame (T11+) paths the crit multiplier was 1 + max(Crushing Blow, the aug floor) + the aug term,
    /// where the aug floor is kc (0.6-0.8 by grade) x 0.002 x min(augs, tier cap). At endgame aug counts the floor (4.8-6.4 at
    /// 4,000 augs) always beats the card (stored 2.89-3.80 at T15), so the card added exactly nothing; below ~1,900-3,200 augs
    /// it added 1-6 percent after crit compression. A wand's card raced the spell floor the same way.
    ///
    /// THE RULE. Where the endgame rules apply (a player, Zone Control gear, not held by the zone lock) the card leaves that
    /// race - the multiplier is 1 + max(the default 1.0, Crippling Blow, the aug floor) + the aug term, exactly what the same
    /// weapon without the card would have - and instead multiplies the crit's FINAL damage, after crit compression:
    /// <c>final crit x (1 + bonus)</c>, bonus = cap(tier) x cardValue / bandMax.
    ///   cardValue = the card's DISPLAY value from its recorded grade on the weapon's tier band (ZoneStatResolver.CardValue,
    ///               a Bag of Madness over-max grade included - so an over-max card goes a little past the cap; the Bandit
    ///               Hilt's +0.175 is NOT part of it);
    ///   bandMax   = that band's grade-1000 value;
    ///   cap(tier) = weapon_crush_crit_bonus (T11 anchor) / weapon_crush_crit_bonus_t25 (T25 anchor) from the weapon tier's
    ///               Default, the EvaluatedProfile.GetT convention; unset = 0.10 at T11 .. 0.25 at T25 on the line.
    /// Melee, missile, and spells cast with a wand that carries the card (the hand casts whose crit already mirrors melee).
    /// The zone lock is unchanged: a held weapon keeps its capped T10 Crushing Blow in the race and gets no bonus. The base
    /// world (retail gear, Zone Control off) keeps the retail Crushing Blow exactly as before.
    /// </summary>
    public static class CrushCritBonus
    {
        /// <summary>The cap at the best roll on T11 when weapon_crush_crit_bonus is unset.</summary>
        public const double DefaultCapT11 = 0.10;

        /// <summary>The cap at the best roll on T25 when weapon_crush_crit_bonus is unset.</summary>
        public const double DefaultCapT25 = 0.25;

        /// <summary>The crit multiplier (stored / engine space) a weapon has without any Crushing Blow: retail's 1.0, the 2x crit.</summary>
        public const float DefaultCritDamageMultiplier = 1.0f;

        /// <summary>Where a tier sits between the T11 and T25 anchors: 0 at T11 and below, 1 at T25 and above - the same line as
        /// EvaluatedProfile.GetT and ZoneModifiers.WeaponBandAt.</summary>
        public static double TierT(int tier) => Math.Clamp((tier - 11) / 14.0, 0.0, 1.0);

        /// <summary>
        /// The cap at <paramref name="tier"/> from the two anchors, exactly as EvaluatedProfile.GetT reads an anchored stat: no T11
        /// value = the built-in line (0.10 .. 0.25); a T11 value without its T25 twin = that value FLAT at every tier; both = the
        /// line between them. A T25 twin without the T11 value is ignored (the base is what turns the knob on). A per-tier
        /// Default that authors the base alone shadows the v11 twin (ZoneVariantProfile.Merge), which is how one tier is
        /// overridden. Never below 0; a non-finite value counts as unset.
        /// </summary>
        public static double CapAt(double? t11, double? t25, int tier)
        {
            double v;
            if (t11 == null || !double.IsFinite(t11.Value))
                v = DefaultCapT11 + (DefaultCapT25 - DefaultCapT11) * TierT(tier);
            else if (t25 == null || !double.IsFinite(t25.Value))
                v = t11.Value;
            else
                v = t11.Value + (t25.Value - t11.Value) * TierT(tier);
            return Math.Max(0.0, v);
        }

        /// <summary>The cap at <paramref name="tier"/> read off a tier Default's Stats (null = nothing authored).</summary>
        public static double CapFor(int tier, Dictionary<string, StatCurve> stats)
        {
            double? Read(string key) => stats != null && stats.TryGetValue(key, out var c) && c != null ? c.Evaluate(1) : null;
            return CapAt(Read(ZoneStat.WeaponCrushCritBonus), Read(ZoneStat.WeaponCrushCritBonus + ZoneStatHelp.AnchorSuffix), tier);
        }

        /// <summary>The bonus: cap x cardValue / bandMax. 0 for anything unusable.</summary>
        public static double Bonus(double cap, double cardValue, double bandMax)
        {
            if (!double.IsFinite(cap) || cap <= 0 || !double.IsFinite(cardValue) || cardValue <= 0 || !double.IsFinite(bandMax) || bandMax <= 0)
                return 0.0;
            return cap * cardValue / bandMax;
        }

        /// <summary>
        /// The bonus a Crushing Blow card at <paramref name="grade"/> gives on a weapon of <paramref name="tier"/>. The band is the
        /// one the card resolves against (ZoneStatResolver.WeaponResolveBand), and the cap comes from the same tier Default.
        /// <paramref name="stats"/> = that Default's Stats when <paramref name="statsFetched"/>; otherwise they are fetched here.
        /// </summary>
        public static double ForGrade(int tier, int grade, Dictionary<string, StatCurve> stats = null, bool statsFetched = false)
        {
            if (tier <= 0)
                tier = 11;   // as ZoneStatResolver.Compute / OverMaxCards
            if (!statsFetched)
                stats = ServerConfig.zonecontrol_enabled.Value ? ZoneControlManager.GetAnchoredDefaultProfile(tier)?.Stats : null;
            var ws = ZoneStatResolver.SpecCrush;
            var (lo, hi) = ZoneStatResolver.WeaponResolveBand(ws, tier, stats, statsFetched: true);
            var card = ZoneStatResolver.CardValue(ws, lo, hi, grade);
            var bandMax = ZoneStatResolver.CardValue(ws, lo, hi, ZoneStatResolver.GradeMax);
            return Bonus(CapFor(tier, stats), card, bandMax);
        }

        /// <summary>The weapon's recorded Crushing Blow grade, if it carries the card.</summary>
        public static bool TryCardGrade(WorldObject weapon, out int grade)
        {
            grade = 0;
            if (weapon == null)
                return false;
            foreach (var rec in ZoneStatResolver.Read(weapon))
                if (rec.Key == ZoneStatResolver.WeaponCrushKey)
                {
                    grade = rec.Grade;
                    return true;
                }
            return false;
        }

        /// <summary>The bonus this weapon's own card gives (no combat gates): 0 without a recorded Crushing Blow.</summary>
        public static double ForItem(WorldObject weapon, Dictionary<string, StatCurve> stats = null, bool statsFetched = false)
            => TryCardGrade(weapon, out var grade) ? ForGrade(ZoneStatResolver.TierOf(weapon), grade, stats, statsFetched) : 0.0;

        /// <summary>
        /// The grade `/wsforge crush=` records for a forged multiplier (display space, 4.0 = crits deal 4x) on the tier's band
        /// <paramref name="lo"/>..<paramref name="hi"/>: its place on the band, 0-1000. NULL when the value is outside the
        /// band (CodeRabbit #632): clamping it to a grade would let a later re-resolve (a ladder version change; the no-nerf
        /// guard allows a raise) rewrite the forged multiplier to the band's edge - crush=2 on a 3.25..4.00 band became
        /// 3.25x. With no grade the weapon keeps the entered multiplier as a plain crafted one: no record, so no bonus,
        /// exactly as a forged weapon behaved before the bonus existed. A flat band (lo = hi) takes the top grade.
        /// </summary>
        public static int? ForgeGrade(double value, double lo, double hi)
        {
            if (!double.IsFinite(value) || !double.IsFinite(lo) || !double.IsFinite(hi))
                return null;
            if (lo > hi) (lo, hi) = (hi, lo);
            const double eps = 1e-9;   // a value typed as the band's edge is in the band
            if (value < lo - eps || value > hi + eps)
                return null;
            if (hi <= lo)
                return ZoneStatResolver.GradeMax;
            return Math.Clamp((int)Math.Round((value - lo) / (hi - lo) * ZoneStatResolver.GradeMax), 0, ZoneStatResolver.GradeMax);
        }

        /// <summary>
        /// True when the appraisal shows the Crushing Blow line: a stored multiplier above the plain 2x crit (stored 1.0), or
        /// (CodeRabbit #632) a recorded card whose bonus is live - a tier whose band is a flat 2x stores 1.0 and still pays
        /// the bonus. A cardless 2x weapon has no bonus and stays hidden.
        /// </summary>
        public static bool ShowsLine(double? storedMultiplier, double bonus) => storedMultiplier > 1.0 || bonus > 0.0;

        /// <summary>
        /// The crit multiplier (stored space) the weapon starts the race with when its card is a bonus instead: the default 1.0,
        /// plus a Bandit Hilt's +0.175 (Compute adds that share on top of the card, so it is the weapon's own, not the card's).
        /// A weapon without a recorded card keeps its stored value - a crafted CriticalMultiplier is not a card.
        /// </summary>
        public static float WithoutCard(double? stored, bool hasCard, bool hasBanditHilt)
        {
            if (!hasCard)
                return (float)(stored ?? DefaultCritDamageMultiplier);
            return DefaultCritDamageMultiplier + (hasBanditHilt ? (float)ZoneLootMutator.BanditHiltCritMultiplierBonus : 0f);
        }

        /// <summary>
        /// The crit damage mod (stored space) WorldObject.GetWeaponCritDamageMod composes before a zone's monster override - pure.
        /// <paramref name="locked"/>: the zone lock holds the weapon - its capped T10 card (<paramref name="lockedValue"/>) races,
        /// no aug floor, as before. <paramref name="crushAsBonus"/>: the endgame rule - the card leaves the race
        /// (<see cref="WithoutCard"/>). Otherwise the stored value races, as before. Crippling Blow (null = none / suppressed)
        /// and the aug floor race on top.
        /// </summary>
        public static float ComposeCritMod(double? stored, bool hasCard, bool hasBanditHilt, bool locked, float lockedValue,
            bool crushAsBonus, float? cripplingMod, float augFloor)
        {
            var mod = locked ? lockedValue
                : crushAsBonus ? WithoutCard(stored, hasCard, hasBanditHilt)
                : (float)(stored ?? DefaultCritDamageMultiplier);
            if (cripplingMod.HasValue)
                mod = Math.Max(mod, cripplingMod.Value);
            if (!locked)
                mod = Math.Max(mod, augFloor);
            return mod;
        }

        /// <summary>The gate, pure: the bonus (and the card leaving the race) applies to a player's attack with endgame gear the
        /// zone lock does not hold.</summary>
        public static bool Applies(bool isPlayer, bool endgameGear, bool locked) => isPlayer && endgameGear && !locked;

        /// <summary>
        /// The ONE rule for which attack takes the bonus (and loses the card from the race), pure.
        /// <paramref name="spellMirror"/> says what kind of attack it is: NULL = a melee / missile SWING, which follows the
        /// weapon's own gate (<paramref name="swingApplies"/> = <see cref="MeleeApplies"/>); a value = a SPELL, where only a
        /// caster on the caller's Zone Control crit mirror takes it. So a Cast on Strike proc - mirror false, whatever fired
        /// it: a wand, a sword, a bow, jewelry - keeps the card as its crit multiplier and gets no bonus, as procs did before
        /// the bonus existed (their own tuning; Creature.ZcSpellCritMirrorsMelee). CodeRabbit #632: a melee launcher's proc
        /// used to take the swing's gate, so its card left the race on a path the bonus was never meant for.
        /// Never while the zone lock holds the weapon.
        /// </summary>
        public static bool IsBonus(bool locked, bool isCaster, bool? spellMirror, bool swingApplies)
            => !locked && (spellMirror.HasValue ? isCaster && spellMirror.Value : swingApplies);

        /// <summary>
        /// What a spell path passes as <c>spellMirror</c> when its Zone Control crit mirror does not know the REAL proc
        /// status: the void DoT snapshot (its mirror is computed as a hand cast for every DoT) and a ring (its fromProc is
        /// true only for a Zone Control proc, so a retail proc ring reads as a hand cast). The mirror, but never for a proc:
        /// a proc keeps the card as its crit multiplier and gets no bonus on every path. Only the Crushing Blow decision
        /// reads this - the mirror's own crit damage rating behaviour on those paths is unchanged. Pure.
        /// </summary>
        public static bool SpellFlag(bool mirror, bool realProc) => mirror && !realProc;

        /// <summary>The gate for a MELEE / MISSILE swing: <see cref="ZoneControlManager.EndgameRulesApply"/> for a player (Zone
        /// Control on, ZcTier 11+ gear, not locked). Never a caster: a wand's card follows the spell rule (the caller passes it).
        /// <paramref name="locked"/> = the caller's ZcPowerSuppressed answer, so the lock is read once.</summary>
        public static bool MeleeApplies(WorldObject weapon, Creature wielder, bool locked)
            => weapon != null && !(weapon is Caster) && wielder is Player
               && Applies(true, ZoneControlManager.EndgameRulesApplyToPlayerGear(weapon), locked);

        /// <summary>The multiplier on a crit's final damage, 1 + bonus: the weapon's own bonus when <paramref name="applies"/>, else 1.</summary>
        public static float FinalMult(WorldObject weapon, bool applies)
        {
            if (!applies || weapon == null)
                return 1.0f;
            var b = ForItem(weapon);
            return b > 0 && double.IsFinite(b) ? (float)(1.0 + b) : 1.0f;
        }

        /// <summary>The appraisal / bag text appended after the card's value: " (crits +14.3%)". Existing parsers read the first
        /// number after "Crushing Blow: " (MmoInventory DamageModel, AC:Unreal ItemInfo), so the value text stays first.</summary>
        public static string Suffix(double bonus)
            => bonus > 0 && double.IsFinite(bonus)
                ? string.Format(CultureInfo.InvariantCulture, " (crits +{0:0.0}%)", bonus * 100.0)
                : "";
    }
}
