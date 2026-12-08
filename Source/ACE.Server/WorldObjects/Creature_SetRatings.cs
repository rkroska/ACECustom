using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// T9+ armour set bonuses (owner 2026-11-30, docs/T11_SET_RATINGS_DESIGN.md): the per-player cache the rating getters
    /// read. Rebuilt lazily - after an equip/unequip of a set piece (setRatingsDirty, set in the equipped-items rating
    /// cache add/remove) or a change to any set_ratings_* setting - so a hit never walks the gear.
    /// Players only; nothing while set_ratings_enabled is off. T11+ pieces stop counting while the armor zone lock
    /// holds the worn gear (like every other T11+ line); T9/T10 pieces are not Zone Control gear and count everywhere.
    /// </summary>
    partial class Creature
    {
        private bool setRatingsDirty = true;
        private SetRatings.Totals setRatingsAll;      // every T9+ piece
        private SetRatings.Totals setRatingsUnlocked; // T9/T10 pieces only: what counts under the zone lock
        private SettingsKey setRatingsKey;

        private readonly record struct SettingsKey(string Factors, string Overrides);

        private static SettingsKey parsedSetSettingsKey;
        private static SetRatings.Settings parsedSetSettings;
        private static readonly object parsedSetSettingsLock = new();

        /// <summary>The live set_ratings_* settings, parsed once per change.</summary>
        private static (SettingsKey Key, SetRatings.Settings Settings) CurrentSetSettings()
        {
            var key = new SettingsKey(ServerConfig.set_ratings_count_factors.Value ?? "", ServerConfig.set_ratings_pct_overrides.Value ?? "");
            lock (parsedSetSettingsLock)
            {
                if (parsedSetSettings == null || parsedSetSettingsKey != key)
                {
                    parsedSetSettings = SetRatings.Settings.Parse(key.Factors, key.Overrides);
                    parsedSetSettingsKey = key;
                }
                return (key, parsedSetSettings);
            }
        }

        /// <summary>The loot tier of a set piece (9, 10, 11+), or 0 when it does not count. See SetRatings.PieceTier.</summary>
        public static int GetSetPieceTier(WorldObject wo)
        {
            if (wo == null)
                return 0;
            var level = 0;
            var rawSkill = 0;
            void Req(WieldRequirement req, int? diff)
            {
                if (req == WieldRequirement.Level) level = Math.Max(level, diff ?? 0);
                else if (req == WieldRequirement.RawSkill) rawSkill = Math.Max(rawSkill, diff ?? 0);
            }
            Req(wo.WieldRequirements, wo.WieldDifficulty);
            Req(wo.WieldRequirements2, wo.WieldDifficulty2);
            var gear = new[] { wo.GearDamage, wo.GearDamageResist, wo.GearCrit, wo.GearCritResist, wo.GearCritDamage, wo.GearCritDamageResist, wo.GearHealingBoost }
                .Max(v => v ?? 0);
            return SetRatings.PieceTier(wo.GetProperty(PropertyInt.ZcTier) ?? 0, level, rawSkill, gear);
        }

        private void RefreshSetRatings()
        {
            var (key, settings) = CurrentSetSettings();
            if (!setRatingsDirty && setRatingsAll != null && setRatingsKey == key)
                return;

            var all = new List<(EquipmentSet, int)>();
            var unlocked = new List<(EquipmentSet, int)>();
            foreach (var wo in EquippedObjects.Values)
            {
                var set = wo.EquipmentSetId;
                if (set == null || !SetRatings.Lines.ContainsKey(set.Value))
                    continue;
                var tier = GetSetPieceTier(wo);
                if (tier < SetRatings.MinTier)
                    continue;
                all.Add((set.Value, tier));
                if (tier < 11)
                    unlocked.Add((set.Value, tier));
            }
            setRatingsAll = all.Count == 0 ? SetRatings.Totals.Empty : SetRatings.Totals.Build(all, settings);
            setRatingsUnlocked = unlocked.Count == 0 ? SetRatings.Totals.Empty
                : unlocked.Count == all.Count ? setRatingsAll : SetRatings.Totals.Build(unlocked, settings);
            setRatingsKey = key;
            setRatingsDirty = false;
        }

        /// <summary>This creature's worn set totals: what counts right here (<paramref name="ignoreLock"/> = every piece).</summary>
        public SetRatings.Totals GetSetRatingTotals(bool ignoreLock = false)
        {
            if (this is not Player || !ServerConfig.set_ratings_enabled.Value)
                return SetRatings.Totals.Empty;
            RefreshSetRatings();
            if (ignoreLock || setRatingsUnlocked == setRatingsAll)
                return setRatingsAll;
            return ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(this) ? setRatingsUnlocked : setRatingsAll;
        }

        /// <summary>The set percent for one line, as combat uses it.</summary>
        public double GetSetPct(SetLine line)
        {
            var totals = GetSetRatingTotals();
            return totals.ByLine.Count == 0 ? 0 : totals.Get(line);
        }

        /// <summary>The extra rating a set gives on this line, on top of <paramref name="baseRating"/> (the rating without it).</summary>
        public int GetSetRating(SetLine line, int baseRating) => SetRatings.ToRating(line, GetSetPct(line), baseRating, UsesRetailNegativeCurve(line));

        /// <summary>Damage and nether resist go through GetNegativeRatingMod(r, allow_negative_rating_curve); crit (damage)
        /// resist through GetNegativeRatingMod(r), the reverse formula below 0.</summary>
        private static bool UsesRetailNegativeCurve(SetLine line) => line switch
        {
            SetLine.DamageResist or SetLine.NetherResist or SetLine.ElementResist => ServerConfig.allow_negative_rating_curve.Value,
            _ => false,
        };

        /// <summary>Dexterous (owner 2026-12-02): x (1 + p) on a crit's FINAL damage, after the Zone Control crit compression
        /// - applied next to Crushing Blow's final-crit bonus on every player crit path. 1 for non-players / no set.</summary>
        public float GetSetCritDamageMult() => 1f + (float)(GetSetPct(SetLine.CritDamage) / 100.0);

        /// <summary>Soldier's / Archer's / Adept's: Damage Rating for this attack type only.</summary>
        public int GetSetStyleDamageRating(CombatType combatType, int baseRating) => combatType switch
        {
            CombatType.Melee => GetSetRating(SetLine.DamageMelee, baseRating),
            CombatType.Missile => GetSetRating(SetLine.DamageMissile, baseRating),
            CombatType.Magic => GetSetRating(SetLine.DamageMagic, baseRating),
            _ => 0,
        };

        /// <summary>The proof sets: Damage Resist Rating against this incoming damage type only.</summary>
        public int GetSetElementResistRating(DamageType damageType, int baseRating)
        {
            if (damageType == DamageType.Undef)
                return 0;
            var totals = GetSetRatingTotals();
            if (totals.ByElement.Count == 0)
                return 0;
            return SetRatings.ToRating(SetLine.ElementResist, totals.GetElement(damageType), baseRating, UsesRetailNegativeCurve(SetLine.ElementResist));
        }

        /// <summary>
        /// ID panel block for a T9+ set piece (plain ASCII, "\n" line ends). "Now" is what the examiner's worn pieces of this
        /// set give right where they stand; "Full set" is a full set. Null when there is nothing to show.
        /// </summary>
        public static string BuildSetRatingAppraisal(WorldObject item, Player examiner)
        {
            if (item?.EquipmentSetId == null || !ServerConfig.set_ratings_enabled.Value)
                return null;
            var set = item.EquipmentSetId.Value;
            if (!SetRatings.Lines.ContainsKey(set) || GetSetPieceTier(item) < SetRatings.MinTier)
                return null;

            var (_, settings) = CurrentSetSettings();
            var maxPieces = SetRatings.MaxCountedPieces(settings.CountFactors);
            if (maxPieces < 2)
                return null;
            var full = SetRatings.Pct(set, maxPieces, settings);   // the last count factor applies, as worn
            // a tuned factor list can give a partial set more than a full one ("1,0"): keep the block while any count gives a bonus
            var bestPieces = Enumerable.Range(2, maxPieces - 1).OrderByDescending(n => SetRatings.Pct(set, n, settings)).ThenBy(n => n).First();
            var best = SetRatings.Pct(set, bestPieces, settings);
            if (best <= 0)
                return null;

            var name = SetRatings.DisplayName(set);
            var lines = new List<string>();
            var worn = examiner?.GetSetRatingTotals(ignoreLock: true).Groups.FirstOrDefault(g => g.Set == set);
            if (worn != null && worn.Value.Pieces > 0)
            {
                var all = worn.Value;
                var here = examiner.GetSetRatingTotals().Groups.FirstOrDefault(g => g.Set == set);
                lines.Add($"{name} Set: {all.Pieces} of {maxPieces} worn");
                if (here.Pieces < all.Pieces)
                {
                    // zone lock: the T11+ pieces stop counting here, any T9/T10 ones still do
                    lines.Add(here.Pct > 0
                        ? $"  Now: {SetRatings.Describe(set, here.Pct)} (T11+ pieces locked here)"
                        : "  Now: none here (zone locked)");
                }
                else
                    lines.Add(all.Pct > 0 ? $"  Now: {SetRatings.Describe(set, all.Pct)}"
                        : all.Pieces < 2 ? "  Now: no bonus (2 pieces needed)" : "  Now: no bonus at this piece count");
            }
            else
                lines.Add($"{name} Set");
            lines.Add(full > 0
                ? $"  Full set: {SetRatings.Describe(set, full)}"
                : $"  Best: {SetRatings.Describe(set, best)} with {bestPieces} pieces");
            return string.Join("\n", lines);
        }
    }
}
