using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// T11+ armour set ratings (owner 2026-11-30, docs/T11_SET_RATINGS_DESIGN.md): the per-player cache the rating getters
    /// read. Rebuilt lazily - after an equip/unequip of a set piece (setRatingsDirty, set in the equipped-items rating
    /// cache add/remove) or a change to any zc_set_* setting - so a hit never walks the gear.
    /// Players only; 0 everywhere while zc_set_ratings_enabled is off or the armor zone lock holds the worn gear.
    /// </summary>
    partial class Creature
    {
        private bool setRatingsDirty = true;
        private SetRatings.Totals setRatingsCache;
        private SettingsKey setRatingsKey;

        private readonly record struct SettingsKey(double FullWorth, double ProofMult, string Factors, string Overrides);

        private static SettingsKey parsedSetSettingsKey;
        private static SetRatings.Settings parsedSetSettings;
        private static readonly object parsedSetSettingsLock = new();

        /// <summary>The live zc_set_* settings, parsed once per change.</summary>
        private static (SettingsKey Key, SetRatings.Settings Settings) CurrentSetSettings()
        {
            var key = new SettingsKey(
                ServerConfig.zc_set_full_worth.Value,
                ServerConfig.zc_set_proof_mult.Value,
                ServerConfig.zc_set_count_factors.Value ?? "",
                ServerConfig.zc_set_full_worth_overrides.Value ?? "");
            lock (parsedSetSettingsLock)
            {
                if (parsedSetSettings == null || parsedSetSettingsKey != key)
                {
                    parsedSetSettings = SetRatings.Settings.Parse(key.FullWorth, key.ProofMult, key.Factors, key.Overrides);
                    parsedSetSettingsKey = key;
                }
                return (key, parsedSetSettings);
            }
        }

        /// <summary>This creature's worn set totals, ignoring the zone lock (the ID panel shows what the set gives).</summary>
        public SetRatings.Totals GetSetRatingTotals()
        {
            if (this is not Player || !ServerConfig.zc_set_ratings_enabled.Value)
                return SetRatings.Totals.Empty;

            var (key, settings) = CurrentSetSettings();
            if (setRatingsDirty || setRatingsCache == null || setRatingsKey != key)
            {
                var worn = new List<(EquipmentSet, int)>();
                foreach (var wo in EquippedObjects.Values)
                {
                    var set = wo.EquipmentSetId;
                    if (set == null)
                        continue;
                    var tier = wo.GetProperty(PropertyInt.ZcTier) ?? 0;
                    if (tier >= SetRatings.MinTier)
                        worn.Add((set.Value, tier));
                }
                setRatingsCache = worn.Count == 0 ? SetRatings.Totals.Empty : SetRatings.Totals.Build(worn, settings);
                setRatingsKey = key;
                setRatingsDirty = false;
            }
            return setRatingsCache;
        }

        /// <summary>The set bonus for one line, as combat uses it (0 while the armor zone lock holds the gear).</summary>
        public int GetSetRating(SetLine line)
        {
            if (this is not Player || !ServerConfig.zc_set_ratings_enabled.Value)
                return 0;
            var totals = GetSetRatingTotals();
            if (totals.ByLine.Count == 0)
                return 0;
            if (ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(this))
                return 0;
            return totals.Get(line);
        }

        /// <summary>Soldier's / Archer's / Adept's: Damage Rating for this attack type only.</summary>
        public int GetSetStyleDamageRating(CombatType combatType) => combatType switch
        {
            CombatType.Melee => GetSetRating(SetLine.DamageMelee),
            CombatType.Missile => GetSetRating(SetLine.DamageMissile),
            CombatType.Magic => GetSetRating(SetLine.DamageMagic),
            _ => 0,
        };

        /// <summary>The proof sets: Damage Resist Rating against this incoming damage type only.</summary>
        public int GetSetElementResistRating(DamageType damageType)
        {
            if (this is not Player || !ServerConfig.zc_set_ratings_enabled.Value || damageType == DamageType.Undef)
                return 0;
            var totals = GetSetRatingTotals();
            if (totals.ByElement.Count == 0)
                return 0;
            if (ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(this))
                return 0;
            return totals.GetElement(damageType);
        }

        /// <summary>
        /// ID panel block for a T11+ set piece (plain ASCII, "\n" line ends). "Now" is what the examiner's worn pieces of
        /// this set give; "Full set" is what a full set at this piece's tier gives. Null when there is nothing to show.
        /// </summary>
        public static string BuildSetRatingAppraisal(WorldObject item, Player examiner)
        {
            if (item?.EquipmentSetId == null || !ServerConfig.zc_set_ratings_enabled.Value)
                return null;
            var set = item.EquipmentSetId.Value;
            var tier = item.GetProperty(PropertyInt.ZcTier) ?? 0;
            if (tier < SetRatings.MinTier || !SetRatings.Lines.ContainsKey(set))
                return null;

            var (_, settings) = CurrentSetSettings();
            var maxPieces = SetRatings.MaxCountedPieces(settings.CountFactors);
            if (maxPieces < 2)
                return null;
            var full = SetRatings.Bonus(set, maxPieces, tier, settings);
            if (full <= 0)
                return null;

            var name = SetRatings.DisplayName(set);
            var lines = new List<string>();
            var group = examiner?.GetSetRatingTotals().Groups.FirstOrDefault(g => g.Set == set);
            if (group != null && group.Value.Pieces > 0)
            {
                var g = group.Value;
                lines.Add($"{name} Set (T{g.Tier}): {g.Pieces} of {maxPieces} worn");
                // "Now" is what combat really gives, so it follows the true lock (not the mule-spot display exemption)
                if (g.Bonus > 0 && ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(examiner))
                    lines.Add("  Now: none here (zone locked)");
                else
                    lines.Add(g.Bonus > 0 ? $"  Now: {SetRatings.Describe(set, g.Bonus)}" : "  Now: no bonus (2 pieces needed)");
            }
            else
                lines.Add($"{name} Set (T{tier})");
            lines.Add($"  Full set: {SetRatings.Describe(set, full)}");
            return string.Join("\n", lines);
        }
    }
}
