using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ACE.Common.Extensions;
using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.Enum;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ZoneStatResolver = ACE.Server.Managers.ZoneControl.ZoneStatResolver;

namespace ACE.Server.Network.Structure
{
    /// <summary>
    /// Handles calculating and sending all object appraisal info
    /// </summary>
    public partial class AppraiseInfo
    {
        private static readonly uint EnchantmentMask = 0x80000000;

        public IdentifyResponseFlags Flags;

        public bool Success;    // assessment successful?

        public Dictionary<PropertyInt, int> PropertiesInt;
        public Dictionary<PropertyInt64, long> PropertiesInt64;
        public Dictionary<PropertyBool, bool> PropertiesBool;
        public Dictionary<PropertyFloat, double> PropertiesFloat;
        public Dictionary<PropertyString, string> PropertiesString;
        public Dictionary<PropertyDataId, uint> PropertiesDID;
        public Dictionary<PropertyInstanceId, uint> PropertiesIID;

        public List<uint> SpellBook;

        /// <summary>
        /// Zone Control weapon cards as the item would have them once equipped (<see cref="ZoneStatResolver.FloatsIfEquipped(WorldObject, ZoneStatResolver.Resolved)"/>);
        /// empty for anything without a record. BuildWeapon reads its card values through <see cref="ZcFloat"/> so a stale
        /// muled weapon shows its real numbers.
        /// </summary>
        private Dictionary<PropertyFloat, double> zcFloats = new();

        public ArmorProfile ArmorProfile;
        public CreatureProfile CreatureProfile;
        public WeaponProfile WeaponProfile;
        public HookProfile HookProfile;

        public ArmorMask ArmorHighlight;
        public ArmorMask ArmorColor;
        public WeaponMask WeaponHighlight;
        public WeaponMask WeaponColor;
        public ResistMask ResistHighlight;
        public ResistMask ResistColor;

        public ArmorLevel ArmorLevels;

        // This helps ensure the item will identify properly. Some "items" are technically "Creatures".
        private bool NPCLooksLikeObject;


        [GeneratedRegex("(\\B[A-Z])")]
        private static partial Regex CreatureNameRegex();

        /// <summary>
        /// A portal's Triune Weave requirement in the augmentation counts it now reads (the Triune retire, 2026-11-22): N asks
        /// Creature 6,000 + N and Item and Life 4,000 + N each - the same numbers the portal's refusal names (Portal.cs). The cap
        /// also counts the Triune the login move took (GetInt64ForGate never reads less), so the line names that too.
        /// </summary>
        private static string TriunePortalLine(int min, int max)
        {
            var hasMax = max > 0 && max != 999 && max > min;
            var need = min > 0
                ? $"Restricted to characters with {Creature.CreatureAugBase + min:N0} or more Creature Augmentations and {Creature.SchoolAugBase + min:N0} or more Item and Life Augmentations each."
                : "";
            var cap = hasMax
                ? $"Characters augmented past {Creature.CreatureAugBase + max:N0} Creature / {Creature.SchoolAugBase + max:N0} Item and Life, or who held more than {max:N0} Triune Weave before it was retired, cannot use it."
                : "";
            return string.Join(" ", new[] { need, cap }.Where(x => x.Length > 0));
        }

        public AppraiseInfo()
        {
            Flags = IdentifyResponseFlags.None;
            Success = false;
        }

        /// <summary>
        /// Construct all of the info required for appraising any WorldObject
        /// </summary>
        public AppraiseInfo(WorldObject wo, Player examiner, bool success = true)
        {
            BuildProfile(wo, examiner, success);
        }

        private static bool IsStaff(Player examiner) =>
            examiner != null && (examiner.IsAdmin || examiner.IsSentinel || examiner.IsEnvoy || examiner.IsArch || examiner.IsPsr);

        /// <summary>
        /// Builds the whole appraisal response for <paramref name="wo"/> as <paramref name="examiner"/> sees it: properties,
        /// spells, the Zone Control resolve (T11+ ratings and weapon cards as the item would have them once equipped - display
        /// only, the item is never written), the weapon / armor / creature profiles and the loot properties.
        /// </summary>
        /// <param name="wo">The object being appraised.</param>
        /// <param name="examiner">The player appraising it. null = nobody in the game is looking (the website's Storage page): what depends on the character is left out.</param>
        /// <param name="success">False for a failed appraisal: most details are then withheld.</param>
        public void BuildProfile(WorldObject wo, Player examiner, bool success = true)
        {
            //Console.WriteLine("Appraise: " + wo.Guid);
            Success = success;

            BuildProperties(wo, examiner);
            BuildSpells(wo, examiner);

            // T11+ cloak procs (owner 2026-10-28): the client draws a cloak's retail proc from these two (the spell, or the
            // "reduce damage by 200" text for weave 2). Both stay on the item as the key ZcCloakProcs reads, but the panel
            // shows the new proc in the modifier block instead (PromoteZoneModifierLines).
            if (ZcCloakProcs.Owns(wo))
            {
                PropertiesInt?.Remove(PropertyInt.CloakWeaveProc);
                PropertiesDID?.Remove(PropertyDataId.ProcSpell);
            }

            // Live Stat Resolution (owner 2026-08-22, plan 3b): a piece with a ZcModifiers record is
            // resolved from its grades against the LIVE ladder for the RESPONSE COPY only - wo is
            // never written, never marked dirty (equip is the only re-stamp site: ApplyIfStale).
            var zcResolved = ZoneStatResolver.Compute(wo);
            if (zcResolved != null)
            {
                SubstituteZoneResolvedInts(wo, zcResolved);
                // Weapon cards too (owner 2026-10-29): the stamped float only moves on equip, so an unworn weapon kept showing
                // its pre-retune number. Display only, like the ints: wo is never written. A card equip would ADD (no stored
                // prop yet) is sent too, but only a prop the client is normally sent, and only on a successful appraisal.
                zcFloats = ZoneStatResolver.FloatsIfEquipped(wo, zcResolved);
                foreach (var kv in zcFloats)
                    if (Success && AssessmentProperties.PropertiesDouble.Contains(kv.Key))
                        PropertiesFloat[kv.Key] = kv.Value;
            }

            // Loot properties (owner 2026-10-26): the tier 11+ numbers the panel prints, as ints / floats a loot rule can read.
            // Added after the AssessmentProperties filter on purpose - they are response-only and never stored on the item.
            if (Success && !(wo is Creature))
                ACE.Server.Managers.ZoneControl.ZoneLootProps.Collect(wo, zcResolved, GearEssences.PropertiesCount(wo), IsLegacyTextBlock(zcResolved),
                    PropertiesInt, PropertiesFloat, zcFloats);

            // Item bounties (rework 2026-11-12): a bounty's description is written from its terms as it is appraised, so one
            // made before the rework (whose stored text says to use it on a ring or bracelet) reads the current instructions;
            // a Bounty Ledger shows the examiner's bounties going and their progress when the examiner carries it. Display
            // only - the item is never written.
            if (!(wo is Creature))
            {
                var bountyText = ItemBounties.AppraisalText(wo, examiner);
                if (bountyText != null)
                    PropertiesString[PropertyString.LongDesc] = bountyText;
            }

            // Help us make sure the item identify properly
            NPCLooksLikeObject = wo.GetProperty(PropertyBool.NpcLooksLikeObject) ?? false;

            if (PropertiesIID.ContainsKey(PropertyInstanceId.AllowedWielder) && !PropertiesBool.ContainsKey(PropertyBool.AppraisalHasAllowedWielder))
                PropertiesBool.Add(PropertyBool.AppraisalHasAllowedWielder, true);

            if (PropertiesIID.ContainsKey(PropertyInstanceId.AllowedActivator) && !PropertiesBool.ContainsKey(PropertyBool.AppraisalHasAllowedActivator))
                PropertiesBool.Add(PropertyBool.AppraisalHasAllowedActivator, true);

            if (PropertiesString.ContainsKey(PropertyString.ScribeAccount) && !IsStaff(examiner))
                PropertiesString.Remove(PropertyString.ScribeAccount);

            if (PropertiesString.ContainsKey(PropertyString.HouseOwnerAccount) && !IsStaff(examiner))
                PropertiesString.Remove(PropertyString.HouseOwnerAccount);

            if (PropertiesInt.ContainsKey(PropertyInt.Lifespan))
                PropertiesInt[PropertyInt.RemainingLifespan] = wo.GetRemainingLifespan();

            if (PropertiesInt.TryGetValue(PropertyInt.Faction1Bits, out var faction1Bits))
            {
                // hide any non-default factions, prevent client from displaying ???
                // this is only needed for non-standard faction creatures that use templates, to hide the ??? in the client
                var sendBits = faction1Bits & (int)FactionBits.ValidFactions;
                if (sendBits != faction1Bits)
                {
                    if (sendBits != 0)
                        PropertiesInt[PropertyInt.Faction1Bits] = sendBits;
                    else
                        PropertiesInt.Remove(PropertyInt.Faction1Bits);
                }
            }

            // armor / clothing / shield
            if (wo is Clothing || wo.IsShield)
                BuildArmor(wo);

            if (wo is Creature creature)
                BuildCreature(creature);

            if (wo.Damage != null && !(wo is Clothing) || wo is MeleeWeapon || wo is Missile || wo is MissileLauncher || wo is Ammunition || wo is Caster)
                BuildWeapon(wo, examiner);

            // Owner 2026-08-22: Zone Cantrip lines belong in the Property Details section, not
            // adrift in the description block. Runs here so downstream LongDesc edits see the same
            // shape they always have (a block already pinned to the top).
            PromoteZoneModifierLines(zcResolved, wo, examiner);

            // TODO: Resolve this issue a better way?
            // Because of the way ACE handles default base values in recipe system (or rather the lack thereof)
            // we need to check the following weapon properties to see if they're below expected minimum and adjust accordingly
            // The issue is that the recipe system likely added 0.005 to 0 instead of 1, which is what *should* have happened.
            if (wo.WeaponMagicDefense.HasValue && wo.WeaponMagicDefense.Value > 0 && wo.WeaponMagicDefense.Value < 1 && ((wo.GetProperty(PropertyInt.ImbueStackingBits) ?? 0) & 1) != 0)
                PropertiesFloat[PropertyFloat.WeaponMagicDefense] += 1;
            if (wo.WeaponMissileDefense.HasValue && wo.WeaponMissileDefense.Value > 0 && wo.WeaponMissileDefense.Value < 1 && ((wo.GetProperty(PropertyInt.ImbueStackingBits) ?? 0) & 1) != 0)
                PropertiesFloat[PropertyFloat.WeaponMissileDefense] += 1;

            // Mask real value of AbsorbMagicDamage and/or Add AbsorbMagicDamage for ImbuedEffectType.IgnoreSomeMagicProjectileDamage
            if (PropertiesFloat.ContainsKey(PropertyFloat.AbsorbMagicDamage) || wo.HasImbuedEffect(ImbuedEffectType.IgnoreSomeMagicProjectileDamage))
                PropertiesFloat[PropertyFloat.AbsorbMagicDamage] = 1;

            if (wo is Door || wo is Chest)
            {
                // If wo is not locked, do not send ResistLockpick value. If ResistLockpick is sent for unlocked objects, id panel shows bonus to Lockpick skill
                if (!wo.IsLocked && PropertiesInt.ContainsKey(PropertyInt.ResistLockpick))
                    PropertiesInt.Remove(PropertyInt.ResistLockpick);

                // If wo is locked, append skill check percent, as int, to properties for id panel display on chances of success
                if (wo.IsLocked)
                {
                    var resistLockpick = LockHelper.GetResistLockpick(wo);

                    if (resistLockpick != null && examiner != null)
                    {
                        PropertiesInt[PropertyInt.ResistLockpick] = (int)resistLockpick;

                        var pickSkill = examiner.Skills[Skill.Lockpick].Current;

                        var successChance = SkillCheck.GetSkillChance((int)pickSkill, (int)resistLockpick) * 100;

                        if (!PropertiesInt.ContainsKey(PropertyInt.AppraisalLockpickSuccessPercent))
                            PropertiesInt.Add(PropertyInt.AppraisalLockpickSuccessPercent, (int)successChance);
                    }
                }
                // if wo has DefaultLocked property and is unlocked, add that state to the property buckets
                else if (PropertiesBool.ContainsKey(PropertyBool.DefaultLocked))
                    PropertiesBool[PropertyBool.Locked] = false;
            }

            if (wo is Corpse)
            {
                var timeToRot = wo.TimeToRot;
                if (timeToRot.HasValue && timeToRot.Value != -1)
                {
                    TimeSpan tsSinceLastUpdate = DateTime.UtcNow - (wo.LastTimeToRotUpdate ?? DateTime.UtcNow);
                    TimeSpan tsToRot = TimeSpan.FromSeconds(wo.TimeToRot.Value) - tsSinceLastUpdate;
                    var msg = tsToRot.TotalSeconds < 5 ? $"Corpse is about to decay." : $"Corpse will decay in {tsToRot.GetFriendlyString()}.";
                    if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                        PropertiesString[PropertyString.LongDesc] += $"\n\n{msg}";
                    else
                        PropertiesString[PropertyString.LongDesc] = msg;
                }

                PropertiesBool.Clear();
                PropertiesDID.Clear();
                PropertiesFloat.Clear();
                PropertiesInt64.Clear();

                var discardInts = PropertiesInt.Where(x => x.Key != PropertyInt.EncumbranceVal && x.Key != PropertyInt.Value).Select(x => x.Key).ToList();
                foreach (var key in discardInts)
                    PropertiesInt.Remove(key);
                var discardString = PropertiesString.Where(x => x.Key != PropertyString.LongDesc).Select(x => x.Key).ToList();
                foreach (var key in discardString)
                    PropertiesString.Remove(key);

                PropertiesInt[PropertyInt.Value] = 0;
            }

            if (wo is Portal portal)
            {
                var useCount = portal.PortalUseCount;
                if (useCount.HasValue)
                {
                    var msg = $"Remaining Uses: {useCount.Value}";
                    if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                        PropertiesString[PropertyString.LongDesc] += $"\n\n{msg}";
                    else
                        PropertiesString[PropertyString.LongDesc] = msg;
                }

                foreach (var req in portal.PortalRequirements)
                {
                    if (req.type == PortalRequirement.None) continue;
                    if (req.value.GetValueOrDefault() <= 0 && (req.max.GetValueOrDefault() <= 0 || req.max.GetValueOrDefault() == 999)) continue;

                    string typeName;
                    bool isMultiplier = false;

                    switch (req.type)
                    {
                        case PortalRequirement.CreatureAug: typeName = "Creature Augmentations"; break;
                        case PortalRequirement.ItemAug: typeName = "Item Augmentations"; break;
                        case PortalRequirement.LifeAug: typeName = "Life Augmentations"; break;
                        case PortalRequirement.Enlighten: typeName = "Enlightenment"; break;
                        case PortalRequirement.QuestBonus: typeName = "Quest Bonus"; break;
                        case PortalRequirement.XPMultiplier: typeName = "XP Multiplier"; isMultiplier = true; break;
                        case PortalRequirement.TriuneWeave: typeName = "Triune Weave"; break;
                        default: continue;
                    }

                    var prefix = isMultiplier ? "x" : "";
                    string msg;

                    if (req.type == PortalRequirement.TriuneWeave)
                        msg = TriunePortalLine(req.value.GetValueOrDefault(), req.max.GetValueOrDefault());   // the counter is retired
                    else if (req.max.GetValueOrDefault() > 0 && req.max.GetValueOrDefault() != 999 && req.value.GetValueOrDefault() > 0)
                        msg = $"Restricted to characters of {typeName} between {prefix}{req.value.Value} and {prefix}{req.max.Value}.";
                    else if (req.value.GetValueOrDefault() > 0)
                        msg = $"Restricted to characters of {typeName} {prefix}{req.value.Value} or greater.";
                    else
                        msg = $"Restricted to characters of {typeName} {prefix}{req.max.Value} or lower.";

                    if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                        PropertiesString[PropertyString.LongDesc] += $"\n\n{msg}";
                    else
                        PropertiesString[PropertyString.LongDesc] = msg;
                }

                var timeToRot = portal.TimeToRot;
                if (timeToRot.HasValue && timeToRot.Value != -1) // -1 is a special value meaning "Never"
                {
                    TimeSpan tsSinceLastUpdate = DateTime.UtcNow - (portal.LastTimeToRotUpdate ?? DateTime.UtcNow);
                    TimeSpan tsToRot = TimeSpan.FromSeconds(portal.TimeToRot.Value) - tsSinceLastUpdate;
                    var msg = tsToRot.TotalSeconds < 5 ? "Portal is about to fade." : $"Portal will fade in {tsToRot.GetFriendlyString()}.";
                    if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                        PropertiesString[PropertyString.LongDesc] += $"\n\n{msg}";
                    else
                        PropertiesString[PropertyString.LongDesc] = msg;
                }

                PropertiesInt.Remove(PropertyInt.EncumbranceVal);
            }

            // Weapon aug-scaling: the EXAMINER-projected value, so a drop can be evaluated without
            // equipping it (owner 2026-08-01). Computed from the VIEWER's current item augs — the
            // same resolve combat uses — so re-examining after buying augs refreshes it. Appraisal
            // output only, never persisted; only shows while the system is enabled and the item is
            // stamped (GetFlatBonus returns 0 otherwise). While WIELDED the green damage line
            // already includes the term (WeaponProfile), so the projection is for the unwielded case.
            // (gear / zone lock: no bonus damage where the examiner stands - the line is left out, like the flat term in combat)
            if (examiner != null && wo.Wielder == null && !ACE.Server.Managers.ZoneControl.ZoneControlManager.WeaponPowerSuppressedForDisplay(wo, examiner))
            {
                var projected = ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.GetFlatBonus(wo, examiner);
                var floor = ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.GetFloorBonus(wo);
                if (projected > floor)
                {
                    // The unwielded damage line already shows the wield-FLOOR value (an honest
                    // minimum for any hands), so this line is the examiner's bonus ABOVE that
                    // floor — hidden entirely for a player sitting exactly at the wield req.
                    var msg = $"Bonus Damage to weapon while equipped by you: +{(int)(projected - floor):N0}";

                    // Provenance ("Dropped by:" / "Location:") stays the very last block (owner
                    // 2026-08-01) - insert the per-viewer projection ABOVE it, not after. Legacy
                    // single-line formats ("Dropped by X in...", "Dropped in the...") still match.
                    if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var ldCur) && !string.IsNullOrEmpty(ldCur))
                    {
                        var provIdx = ldCur.IndexOf("Dropped by", StringComparison.Ordinal);
                        if (provIdx < 0)
                            provIdx = ldCur.IndexOf("Dropped in ", StringComparison.Ordinal);
                        if (provIdx < 0)
                            provIdx = ldCur.IndexOf("Created by", StringComparison.Ordinal);   // forged test items
                        if (provIdx < 0)
                            provIdx = ldCur.IndexOf("Location:", StringComparison.Ordinal);
                        if (provIdx >= 0)
                            PropertiesString[PropertyString.LongDesc] = ldCur.Insert(provIdx, $"{msg}\n\n");
                        else
                            PropertiesString[PropertyString.LongDesc] = ldCur + $"\n\n{msg}";
                    }
                    else
                        PropertiesString[PropertyString.LongDesc] = msg;
                }
            }

            // T9+ armour set bonuses (owner 2026-11-30): what this piece's set gives the EXAMINER now and as a full set.
            // Appraisal output only; inserted above the provenance block like the weapon projection above.
            {
                var setMsg = Creature.BuildSetRatingAppraisal(wo, examiner);
                if (!string.IsNullOrEmpty(setMsg))
                {
                    if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var ldSet) && !string.IsNullOrEmpty(ldSet))
                    {
                        var provIdx = ldSet.IndexOf("Dropped by", StringComparison.Ordinal);
                        if (provIdx < 0)
                            provIdx = ldSet.IndexOf("Dropped in ", StringComparison.Ordinal);
                        if (provIdx < 0)
                            provIdx = ldSet.IndexOf("Created by", StringComparison.Ordinal);
                        if (provIdx < 0)
                            provIdx = ldSet.IndexOf("Location:", StringComparison.Ordinal);
                        PropertiesString[PropertyString.LongDesc] = provIdx >= 0
                            ? ldSet.Insert(provIdx, $"{setMsg}\n\n")
                            : ldSet + $"\n\n{setMsg}";
                    }
                    else
                        PropertiesString[PropertyString.LongDesc] = setMsg;
                }
            }

            // Pet Bonding System - display bond info on PetDevice appraisal
            // This is intentionally done in appraisal output (not persisted to wo.LongDesc).
            if (wo is ACE.Server.WorldObjects.PetDevice petDevice)
            {
                if (petDevice.IsCombatPetDevice())
                {
                    // Show only when the pet device is attuned OR has any bond fields set.
                    var isAttuned = petDevice.IsPetBondAttuned;
                    var bondLevel = petDevice.PetBondLevel;
                    var bondXp = petDevice.PetBondXp;

                    if (isAttuned || bondLevel.HasValue || bondXp.HasValue)
                    {
                        var level = bondLevel.GetValueOrDefault();
                        var xp = bondXp.GetValueOrDefault();

                        // Keep wording player-friendly; avoid implementation details.
                        var msg = isAttuned
                            ? $"Bond Level: {level:N0}\nBond XP: {xp:N0}"
                            : $"Bond (unattuned)\nBond Level: {level:N0}\nBond XP: {xp:N0}";

                        if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                            PropertiesString[PropertyString.LongDesc] += $"\n\n{msg}";
                        else
                            PropertiesString[PropertyString.LongDesc] = msg;
                    }

                    var summonDur = examiner != null ? petDevice.BuildCombatPetSummonDurationAppraisal(examiner) : null;   // "for you"
                    if (!string.IsNullOrWhiteSpace(summonDur))
                    {
                        if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                            PropertiesString[PropertyString.LongDesc] += $"\n\n{summonDur}";
                        else
                            PropertiesString[PropertyString.LongDesc] = summonDur;
                    }

                    var potencyMsg = ACE.Server.Entity.PetPotency.BuildPotencyAppraisalBlock(petDevice);
                    if (!string.IsNullOrWhiteSpace(potencyMsg))
                    {
                        if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                            PropertiesString[PropertyString.LongDesc] += $"\n\n{potencyMsg}";
                        else
                            PropertiesString[PropertyString.LongDesc] = potencyMsg;
                    }

                    var breedingMsg = petDevice.BuildBreedingAppraisalBlock();
                    if (!string.IsNullOrWhiteSpace(breedingMsg))
                    {
                        if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                            PropertiesString[PropertyString.LongDesc] += $"\n\n{breedingMsg}";
                        else
                            PropertiesString[PropertyString.LongDesc] = breedingMsg;
                    }
                }

                var minLumAugSummon = petDevice.GetProperty(PropertyInt.PetDeviceMinLumAugSummonCount);
                if (minLumAugSummon.HasValue && minLumAugSummon.Value > 0 && examiner != null)
                {
                    var req = minLumAugSummon.Value;
                    var current = examiner.GetProperty(PropertyInt64.LumAugSummonCount) ?? 0;
                    var suffix = $"\n\nLuminance Summoning inheritance: {current} (requires at least {req} to use this device).";
                    if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var ld) && !string.IsNullOrEmpty(ld))
                        PropertiesString[PropertyString.LongDesc] = ld + suffix;
                    else
                        PropertiesString[PropertyString.LongDesc] = suffix.TrimStart('\r', '\n');
                }
            }

            // Blacksmithing: a forged weapon says so, with its hone levels (ASCII, explicit \n).
            var forgeMsg = ACE.Server.Entity.ForgeWeaponReader.BuildAppraisalBlock(wo);
            if (!string.IsNullOrEmpty(forgeMsg))
            {
                if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var forgeLd) && !string.IsNullOrEmpty(forgeLd))
                    PropertiesString[PropertyString.LongDesc] = forgeLd + $"\n\n{forgeMsg}";
                else
                    PropertiesString[PropertyString.LongDesc] = forgeMsg;
            }

            // Quiver looks: a charm or launcher with an arrow look / arrow size says so (ASCII, explicit \n).
            var arrowMsg = ACE.Server.Entity.QuiverLook.BuildAppraisalLines(wo);
            if (!string.IsNullOrEmpty(arrowMsg))
            {
                if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var arrowLd) && !string.IsNullOrEmpty(arrowLd))
                    PropertiesString[PropertyString.LongDesc] = arrowLd + $"\n\n{arrowMsg}";
                else
                    PropertiesString[PropertyString.LongDesc] = arrowMsg;
            }

            // Enlarging / Shrinking Stones: an item drawn off its normal size says so (ASCII, explicit \n).
            var sizeMsg = ACE.Server.Entity.SizeStones.BuildAppraisalLine(wo);
            if (!string.IsNullOrEmpty(sizeMsg))
            {
                if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var sizeLd) && !string.IsNullOrEmpty(sizeLd))
                    PropertiesString[PropertyString.LongDesc] = sizeLd + $"\n\n{sizeMsg}";
                else
                    PropertiesString[PropertyString.LongDesc] = sizeMsg;
            }

            // Growth charms + gems carry UnlimitedUse only so Gem.ActOnUse does not self-consume
            // them (gems are consumed by the confirm handler). It is a mechanical flag, not a use
            // counter - hide it so the panel shows no "Number of uses remaining" line.
            if ((wo.WeenieClassId >= 777700030 && wo.WeenieClassId <= 777700034) ||
                (wo.WeenieClassId >= 777700051 && wo.WeenieClassId <= 777700070))
                PropertiesBool.Remove(PropertyBool.UnlimitedUse);

            // The Triune Weave charm and the four attack school charms are keepsakes since the Triune retire (owner 2026-11-22):
            // what they held now sits on the augmentation counts. Appraisal output only, never persisted; levelled charms are
            // other weenies and keep their own text.
            if (wo.WeenieClassId == 777700030 || wo.WeenieClassId == 777700051 || wo.WeenieClassId == 777700056
                || wo.WeenieClassId == 777700061 || wo.WeenieClassId == 777700066)
            {
                const string msg = "This charm's power now lives in your augmentations.";
                if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var charmLd) && !string.IsNullOrEmpty(charmLd))
                    PropertiesString[PropertyString.LongDesc] = charmLd + "\n\n" + msg;
                else
                    PropertiesString[PropertyString.LongDesc] = msg;
            }

            if (wo is SlumLord slumLord)
            {                
                PropertiesBool.Clear();
                PropertiesDID.Clear();
                PropertiesFloat.Clear();
                PropertiesIID.Clear();
                //PropertiesInt.Clear();
                PropertiesInt64.Clear();
                PropertiesString.Clear();

                var longDesc = "";
                if (slumLord.House == null)
                {
                    longDesc = $"This house is not configured correctly, please contact your Server Admin.\n";

                    PropertiesInt.Clear();
                }

                else
                {
                    if (slumLord.HouseOwner.HasValue && slumLord.HouseOwner.Value > 0)
                    {
                        longDesc = $"The current maintenance has {(slumLord.IsRentPaid() || !ServerConfig.house_rent_enabled.Value ? "" : "not ")}been paid.\n";

                        PropertiesInt.Clear();
                    }
                    else
                    {
                        //longDesc = $"This house is {(slumLord.HouseStatus == HouseStatus.Disabled ? "not " : "")}available for purchase.\n"; // this was the retail msg.
                        longDesc = $"This {(slumLord.House.HouseType == HouseType.Undef ? "house" : slumLord.House.HouseType.ToString().ToLower())} is {(slumLord.House.HouseStatus == HouseStatus.Disabled ? "not " : "")}available for purchase.\n";

                        var discardInts = PropertiesInt.Where(x => x.Key != PropertyInt.HouseStatus && x.Key != PropertyInt.HouseType && x.Key != PropertyInt.MinLevel && x.Key != PropertyInt.MaxLevel && x.Key != PropertyInt.AllegianceMinLevel && x.Key != PropertyInt.AllegianceMaxLevel).Select(x => x.Key).ToList();
                        foreach (var key in discardInts)
                            PropertiesInt.Remove(key);
                    }

                    if (slumLord.HouseRequiresMonarch)
                        longDesc += "You must be a monarch to purchase and maintain this dwelling.\n";

                    if (slumLord.AllegianceMinLevel.HasValue)
                    {
                        var allegianceMinLevel = ServerConfig.mansion_min_rank.Value;
                        if (allegianceMinLevel == -1)
                            allegianceMinLevel = slumLord.AllegianceMinLevel.Value;

                        longDesc += $"Restricted to characters of allegiance rank {allegianceMinLevel} or greater.\n";
                    }
                }

                PropertiesString.Add(PropertyString.LongDesc, longDesc);
            }

            if (wo is Container)
            {
                if (PropertiesInt.ContainsKey(PropertyInt.Value))
                {
                    var cachedWeenie = DatabaseManager.World.GetCachedWeenie(wo.WeenieClassId);
                    PropertiesInt[PropertyInt.Value] = cachedWeenie?.GetValue() ?? 0; // Value is masked to base value of Weenie
                }
            }

            if (wo is Storage)
            {
                var longDesc = "";

                if (wo.HouseOwner.HasValue && wo.HouseOwner.Value > 0)
                    longDesc = $"Owned by {wo.ParentLink.HouseOwnerName}\n";

                var discardString = PropertiesString.Where(x => x.Key != PropertyString.Use).Select(x => x.Key).ToList();
                foreach (var key in discardString)
                    PropertiesString.Remove(key);

                PropertiesString.Add(PropertyString.LongDesc, longDesc);
            }

            if (wo is Hook)
            {
                // If the hook has any inventory, we need to send THOSE properties instead.
                var hook = wo as Container;

                string baseDescString = "";
                if (wo.ParentLink.HouseOwner != null)
                {
                    // This is for backwards compatibility. This value was not set/saved in earlier versions.
                    // It will get the player's name and save that to the HouseOwnerName property of the house. This is now done when a player purchases a house.
                    if (wo.ParentLink.HouseOwnerName == null)
                    {
                        var houseOwnerPlayer = PlayerManager.FindByGuid((uint)wo.ParentLink.HouseOwner);
                        if (houseOwnerPlayer != null)
                        {
                            wo.ParentLink.HouseOwnerName = houseOwnerPlayer.Name;
                            wo.ParentLink.SaveBiotaToDatabase();
                        }
                    }
                    baseDescString = "This hook is owned by " + wo.ParentLink.HouseOwnerName + ". "; //if house is owned, display this text
                }

                var containsString = "";
                if (hook.Inventory.Count == 1)
                {
                    WorldObject hookedItem = hook.Inventory.First().Value;

                    // Hooked items have a custom "description", containing the desc of the sub item and who the owner of the house is (if any)
                    BuildProfile(hookedItem, examiner, success);

                    // What that call built for the item: its own LongDesc plus any generated lines (forge, size, ...).
                    PropertiesString.TryGetValue(PropertyString.LongDesc, out var hookedDesc);

                    containsString = "It contains: \n";

                    if (!string.IsNullOrWhiteSpace(hookedDesc))
                    {
                        // generated lines alone do not say what the item is
                        if (string.IsNullOrWhiteSpace(hookedItem.LongDesc))
                            containsString += hookedItem.Name + "\n\n";
                        containsString += hookedDesc;
                    }
                    //else if (PropertiesString.ContainsKey(PropertyString.ShortDesc) && PropertiesString[PropertyString.ShortDesc] != null)
                    //{
                    //    containsString += PropertiesString[PropertyString.ShortDesc];
                    //}
                    else
                    {
                        containsString += hookedItem.Name;
                    }

                    BuildHookProfile(hookedItem);
                }

                //if (PropertiesString.ContainsKey(PropertyString.LongDesc) && PropertiesString[PropertyString.LongDesc] != null)
                //    PropertiesString[PropertyString.LongDesc] = baseDescString + containsString;
                ////else if (PropertiesString.ContainsKey(PropertyString.ShortDesc) && PropertiesString[PropertyString.ShortDesc] != null)
                ////    PropertiesString[PropertyString.LongDesc] = baseDescString + containsString;
                //else
                //    PropertiesString[PropertyString.LongDesc] = baseDescString + containsString;

                PropertiesString[PropertyString.LongDesc] = baseDescString + containsString;

                PropertiesInt.Remove(PropertyInt.Structure);

                // retail should have removed this property and then server side built the same result for the hook longdesc replacement but didn't and ends up with some odd looking appraisals as seen on video/pcaps
                //PropertiesInt.Remove(PropertyInt.AppraisalLongDescDecoration);
            }

            if (wo is ManaStone)
            {
                var useMessage = "";

                if (wo.ItemCurMana.HasValue)
                    useMessage = "Use on a magic item to give the stone's stored Mana to that item.";
                else
                    useMessage = "Use on a magic item to destroy that item and drain its Mana.";

                PropertiesString[PropertyString.Use] = useMessage;
            }

            if (wo.GetProperty(PropertyBool.IsCharm) == true)
            {
                string charmHeader;
                if (wo.GetProperty(PropertyBool.IsAbilityCharm) == true)
                {
                    var tier    = wo.GetProperty(PropertyInt.CharmLevel) ?? 1;
                    var charmAbilityId = wo.GetProperty(PropertyInt.CharmGrantsAbility) ?? 0;
                    // a levelled charm shows its owner's level, worked out from the Prestige Coins they have put in
                    // (2026-10-24). Charms are bonded + attuned, so the one appraising a charm is the one carrying it.
                    var charmBlock = CharmSettingsManager.LeveledBlockFor(charmAbilityId);
                    // the Bounty Hunters Charm (2026-12-13) is levelled by coins too, from level 0 - but it is not a combat
                    // charm, so the T11+ and zone cap lines below stay with charmBlock (the levelled combat charms)
                    var coinBlock = CharmSettingsManager.CoinLevelsFor(charmAbilityId);
                    var charmCoins = coinBlock != null && examiner != null ? examiner.GetCharmCoins(charmAbilityId) : -1;
                    if (charmCoins >= 0) tier = coinBlock.LevelFromCoins(charmCoins);
                    var maxTier = wo.GetProperty(PropertyInt.CharmMaxLevel);
                    var tierStr = maxTier.HasValue ? $"{tier}/{maxTier}" : $"{tier}";
                    var isOn    = wo.GetProperty(PropertyBool.IsCharmActivated) == true;
                    var status  = isOn ? "Status: ON" : "Status: OFF";
                    // the levelled charms (1-100) say "Level" and what the charm does at this level, from the live settings
                    var levelled = coinBlock?.PlayerText(tier);
                    if (charmCoins >= 0)
                    {
                        var charmNext = tier >= coinBlock.TopLevel ? "" : $" - next level in {coinBlock.CoinsToReach(tier + 1) - charmCoins:N0}";
                        charmHeader = $"Charm [{Player.CharmLevelText(coinBlock, charmCoins)}]\nPrestige Coins put in: {charmCoins:N0}{charmNext}\n\n{status}\n\nDouble click to toggle ability on / off. Use a Charm Infusion Gem on it to raise its level.";
                    }
                    else
                        charmHeader = $"Charm [{(levelled != null ? "Level" : "Tier")} {tierStr}]\n\n{status}\n\nDouble click to toggle ability on / off.";
                    // the tier cap (2026-10-25): where the zone holds the charm lower, say so and describe what it does here
                    var hereTier = examiner != null ? ACE.Server.Managers.ZoneControl.ZoneControlManager.GetEffectiveVariation(examiner) : 0;
                    var zoneCap = charmBlock != null && examiner != null && hereTier >= CharmAbilityRegistry.MinCharmTier ? CharmAbilityRegistry.ZoneCharmLevelCap(examiner, hereTier) : null;
                    if (charmBlock != null && examiner != null && hereTier < CharmAbilityRegistry.MinCharmTier)
                        charmHeader += "\n\nWorks only in T11+ zones.";
                    else if (zoneCap.HasValue && tier > zoneCap.Value)
                    {
                        charmHeader += $"\n\nWorks at level {zoneCap.Value} here (this tier's charm cap). Its full level counts again in a higher tier.";
                        levelled = CharmSettingsManager.PlayerTextFor(charmAbilityId, zoneCap.Value);
                    }
                    if (levelled != null) charmHeader += $"\n\n{levelled}";
                }
                else
                {
                    charmHeader = "Charm: Holding this item grants its magical effects.";
                }

                if (PropertiesString.TryGetValue(PropertyString.Use, out var existingUse))
                    PropertiesString[PropertyString.Use] = $"{charmHeader}\n\n{existingUse.TrimStart('\r', '\n')}";
                else
                    PropertiesString[PropertyString.Use] = charmHeader;
            }

            if (wo is CraftTool && (wo.ItemType == ItemType.TinkeringMaterial || wo.WeenieClassId >= 36619 && wo.WeenieClassId <= 36628 || wo.WeenieClassId >= 36634 && wo.WeenieClassId <= 36636))
            {
                PropertiesInt.Remove(PropertyInt.Structure);
            }

            if (!Success)
            {
                // todo: what specifically to keep/what to clear

                //PropertiesBool.Clear();
                //PropertiesDID.Clear();
                //PropertiesFloat.Clear();
                //PropertiesIID.Clear();
                //PropertiesInt.Clear();
                //PropertiesInt64.Clear();
                //PropertiesString.Clear();
            }

            // CR-33: Gem-socket LongDesc population is independent of item expiry.
            // Run this block for all items that have the AppendGemInfo flag set, regardless of whether
            // they also have an ItemExpirationTimestamp. Previously this was entangled inside the
            // expiry block, which would silently skip gem-info for socketable items with no expiry.
            if (PropertiesInt.TryGetValue(PropertyInt.AppraisalLongDescDecoration, out var dec))
            {
                if ((dec & 4) != 0) // AppraisalLongDescDecorations.AppendGemInfo
                {
                    // Gem-socket "set with N <gem>" label suppressed globally (owner 2026-07-14): don't
                    // append it server-side, but still clear the flag so the client doesn't append it either.
                    dec &= ~4;
                    if (dec == 0)
                        PropertiesInt.Remove(PropertyInt.AppraisalLongDescDecoration);
                    else
                        PropertiesInt[PropertyInt.AppraisalLongDescDecoration] = dec;
                }
            }

            if (wo.ItemExpirationTimestamp.HasValue)
            {
                var absoluteExpiration = ACE.Common.Time.GetDateTimeFromTimestamp(wo.ItemExpirationTimestamp.Value);
                var timeToExpiration = absoluteExpiration - DateTime.UtcNow;
                string msg;
                if (timeToExpiration.TotalSeconds < 5)
                {
                    msg = "This item is temporary and is about to crumble to dust.";
                }
                else
                {
                    msg = $"This item is temporary and will crumble to dust in {timeToExpiration.GetFriendlyString()}.";
                }

                if (PropertiesString.ContainsKey(PropertyString.LongDesc))
                    PropertiesString[PropertyString.LongDesc] += $"\n\n{msg}";
                else
                    PropertiesString[PropertyString.LongDesc] = msg;
            }

            BuildFlags();
        }

        private void BuildProperties(WorldObject wo, Player examiner = null)
        {
            PropertiesInt = wo.GetAllPropertyInt().Where(x => AssessmentProperties.PropertiesInt.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            if (ItemRename.HasCustomName(wo))
                PropertiesInt.Remove(PropertyInt.MaterialType);   // a renamed item shows no material (ItemRename.ClientMaterial)
            PropertiesInt64 = wo.GetAllPropertyInt64().Where(x => AssessmentProperties.PropertiesInt64.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            PropertiesBool = wo.GetAllPropertyBools().Where(x => AssessmentProperties.PropertiesBool.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            PropertiesFloat = wo.GetAllPropertyFloat().Where(x => AssessmentProperties.PropertiesDouble.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            PropertiesString = wo.GetAllPropertyString().Where(x => AssessmentProperties.PropertiesString.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            PropertiesDID = wo.GetAllPropertyDataId().Where(x => AssessmentProperties.PropertiesDataId.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            PropertiesIID = wo.GetAllPropertyInstanceId().Where(x => AssessmentProperties.PropertiesInstanceId.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);

            // Int64Stat is a server-side extension the client has no requirement text for — it
            // renders the wield-requirement rows as a blank block (between the native Melee Defense
            // and Mana Conversion sections on casters). Enforcement reads the biota, not appraisal;
            // the authored "Wield requires: N Item Augmentations" line carries the requirement.
            if (PropertiesInt.TryGetValue(PropertyInt.WieldRequirements, out var wieldReqType) &&
                wieldReqType == (int)WieldRequirement.Int64Stat)
            {
                PropertiesInt.Remove(PropertyInt.WieldRequirements);
                PropertiesInt.Remove(PropertyInt.WieldSkillType);
                PropertiesInt.Remove(PropertyInt.WieldDifficulty);
            }

            // Paragon-stamped items (recipe + the ZoneLootMutator pre-Paragon card) carry
            // ItemMaxLevel/ItemBaseXp/ItemTotalXp but no ItemXpStyle, and the client can't compose
            // its item-level section without the style — it renders a blank block instead (between
            // the native Melee Defense and Mana Conversion sections on casters). Real leveling
            // items (cloaks, aetheria) always set ItemXpStyle and keep their display.
            if (PropertiesInt.ContainsKey(PropertyInt.ItemMaxLevel) &&
                !PropertiesInt.ContainsKey(PropertyInt.ItemXpStyle))
            {
                PropertiesInt.Remove(PropertyInt.ItemMaxLevel);
                PropertiesInt64.Remove(PropertyInt64.ItemBaseXp);
                PropertiesInt64.Remove(PropertyInt64.ItemTotalXp);
            }

            if (wo is Player player)
            {
                // handle character options
                if (!player.GetCharacterOption(CharacterOption.AllowOthersToSeeYourDateOfBirth))
                    PropertiesString.Remove(PropertyString.DateOfBirth);
                if (!player.GetCharacterOption(CharacterOption.AllowOthersToSeeYourAge))
                    PropertiesInt.Remove(PropertyInt.Age);
                if (!player.GetCharacterOption(CharacterOption.AllowOthersToSeeYourChessRank))
                    PropertiesInt.Remove(PropertyInt.ChessRank);
                if (!player.GetCharacterOption(CharacterOption.AllowOthersToSeeYourFishingSkill))
                    PropertiesInt.Remove(PropertyInt.FakeFishingSkill);
                if (!player.GetCharacterOption(CharacterOption.AllowOthersToSeeYourNumberOfDeaths))
                    PropertiesInt.Remove(PropertyInt.NumDeaths);
                if (!player.GetCharacterOption(CharacterOption.AllowOthersToSeeYourNumberOfTitles))
                    PropertiesInt.Remove(PropertyInt.NumCharacterTitles);

                // handle dynamic properties for appraisal
                if (player.Allegiance != null && player.AllegianceNode != null)
                {
                    if (player.Allegiance.AllegianceName != null)
                        PropertiesString[PropertyString.AllegianceName] = player.Allegiance.AllegianceName;

                    if (player.AllegianceNode.IsMonarch)
                    {
                        PropertiesInt[PropertyInt.AllegianceFollowers] = player.AllegianceNode.TotalFollowers;
                    }
                    else
                    {
                        var monarch = player.Allegiance.Monarch;
                        var patron = player.AllegianceNode.Patron;

                        PropertiesString[PropertyString.MonarchsTitle] = AllegianceTitle.GetTitle((HeritageGroup)(monarch.Player.Heritage ?? 0), (Gender)(monarch.Player.Gender ?? 0), monarch.Rank) + " " + monarch.Player.Name;
                        PropertiesString[PropertyString.PatronsTitle] = AllegianceTitle.GetTitle((HeritageGroup)(patron.Player.Heritage ?? 0), (Gender)(patron.Player.Gender ?? 0), patron.Rank) + " " + patron.Player.Name;
                    }
                }

                if (player.Fellowship != null)
                    PropertiesString[PropertyString.Fellowship] = player.Fellowship.FellowshipName;
            }

            AddPropertyEnchantments(wo, examiner);
        }

        private void AddPropertyEnchantments(WorldObject wo, Player examiner = null)
        {
            if (wo == null) return;

            if (PropertiesInt.ContainsKey(PropertyInt.ArmorLevel))
                PropertiesInt[PropertyInt.ArmorLevel] += wo.EnchantmentManager.GetArmorMod();

            if (wo.ItemSkillLimit != null)
                PropertiesInt[PropertyInt.AppraisalItemSkill] = (int)wo.ItemSkillLimit;
            else
                PropertiesInt.Remove(PropertyInt.AppraisalItemSkill);

            // zone lock (2026-10-07): a locked ZC weapon's % stats are the T10 values combat uses (ZoneLockFallback.WeaponPercent;
            // unchanged when not locked) - before the enchantment additions below, exactly as combat adds them
            if (wo is MeleeWeapon || wo is MissileLauncher || wo is Caster)
            {
                var pctHolder = (wo.Wielder as Player) ?? examiner;
                foreach (var pctProp in new[] { PropertyFloat.WeaponOffense, PropertyFloat.WeaponDefense, PropertyFloat.WeaponMissileDefense, PropertyFloat.WeaponMagicDefense, PropertyFloat.ManaConversionMod })
                    if (PropertiesFloat.TryGetValue(pctProp, out var pctOwn))
                        PropertiesFloat[pctProp] = ACE.Server.Managers.ZoneControl.ZoneLockFallback.WeaponPercent(wo, pctHolder, pctProp, (float)pctOwn, display: true);
            }

            if (PropertiesFloat.ContainsKey(PropertyFloat.WeaponDefense) && !(wo is Ammunition))
            {
                var defenseMod = wo.EnchantmentManager.GetDefenseMod();
                var auraDefenseMod = wo.Wielder != null && wo.IsEnchantable ? wo.Wielder.EnchantmentManager.GetDefenseMod() : 0.0f;

                PropertiesFloat[PropertyFloat.WeaponDefense] += defenseMod + auraDefenseMod;
            }

            if (PropertiesFloat.TryGetValue(PropertyFloat.ManaConversionMod, out var manaConvMod))
            {
                if (manaConvMod != 0)
                {
                    // hermetic link/void
                    var enchantmentMod = ResistMaskHelper.GetManaConversionMod(wo);

                    if (enchantmentMod != 1.0f)
                    {
                        PropertiesFloat[PropertyFloat.ManaConversionMod] *= enchantmentMod;

                        ResistHighlight = ResistMaskHelper.GetHighlightMask(wo);
                        ResistColor = ResistMaskHelper.GetColorMask(wo);
                    }
                }
                else if (!ServerConfig.show_mana_conv_bonus_0.Value)
                {
                    PropertiesFloat.Remove(PropertyFloat.ManaConversionMod);
                }
            }

            if (PropertiesFloat.ContainsKey(PropertyFloat.ElementalDamageMod))
            {
                // Weapon aug-scaling: show the RESOLVED elemental modifier, not the authored one —
                // the same resolver combat uses, with the same replace semantics. WIELDED reads
                // the wielder's augs; UNWIELDED reads the examiner's, so a drop in a pack reads as
                // what it would do in YOUR hands. Without this the panel would show every tier of
                // caster the same number, which is exactly the confusion the launcher lane hit on
                // 2026-08-06 (two different-tier bows appraising identically, reasonably read as
                // "these weapons are identical").
                var casterHolder = (wo.Wielder as Player) ?? examiner;
                var enchantmentBonus = ResistMaskHelper.GetElementalDamageBonus(wo);

                // gear / zone lock: show what combat uses there (WorldObject_Weapon caster gate) - the T10 caster mod + Spirit Thirst
                // while the zone lock holds (2026-10-07), the stock mod with the master switch off
                var casterLocked = ACE.Server.Managers.ZoneControl.ZoneControlManager.WeaponPowerSuppressedForDisplay(wo, casterHolder);
                if (casterLocked && ACE.Server.Managers.ZoneControl.ZoneLockFallback.Active)
                    PropertiesFloat[PropertyFloat.ElementalDamageMod] = ACE.Server.Managers.ZoneControl.ZoneLockFallback.CasterElementalMod + enchantmentBonus + ACE.Server.Managers.ZoneControl.ZoneLockFallback.ThirstTopUp(wo);
                else if (!casterLocked
                    && ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.TryGetCasterElementalMod(wo, casterHolder, out var gradedElemMod))
                    // the same composition combat uses: the graded mod MULTIPLIES the aura, it does not add to it
                    PropertiesFloat[PropertyFloat.ElementalDamageMod] = ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.ComposeCasterModifier(
                        gradedElemMod, enchantmentBonus, ACE.Server.Managers.WeaponScaling.WeaponScalingManager.Current.CasterAuraRescale);
                else if (enchantmentBonus != 0)
                    PropertiesFloat[PropertyFloat.ElementalDamageMod] += enchantmentBonus;

                if (enchantmentBonus != 0)
                {

                    ResistHighlight = ResistMaskHelper.GetHighlightMask(wo);
                    ResistColor = ResistMaskHelper.GetColorMask(wo);
                }
            }

            var appraisalLongDescDecoration = AppraisalLongDescDecorations.None;

            if (wo.ItemWorkmanship > 0)
                appraisalLongDescDecoration |= AppraisalLongDescDecorations.PrependWorkmanship;
            if (ItemRename.ClientMaterial(wo) > 0)
                appraisalLongDescDecoration |= AppraisalLongDescDecorations.PrependMaterial;
            if (wo.GemType > 0 && wo.GemCount > 0)
                appraisalLongDescDecoration |= AppraisalLongDescDecorations.AppendGemInfo;

            if (appraisalLongDescDecoration > 0 && wo.LongDesc != null && wo.LongDesc.StartsWith(wo.Name))
                PropertiesInt[PropertyInt.AppraisalLongDescDecoration] = (int)appraisalLongDescDecoration;
            else
                PropertiesInt.Remove(PropertyInt.AppraisalLongDescDecoration);
        }


        /// <summary>
        /// Fills the SpellBook: a creature's DoTs cast by the examiner (nearby health), or an item's spell, its proc spell and
        /// its known spells. A Zone Control Cast on Strike and a T11+ cloak proc (ZcCloakProcs) are left out - the panel
        /// names those itself.
        /// </summary>
        private void BuildSpells(WorldObject wo, Player examiner = null)
        {
            SpellBook = new List<uint>();

            if (wo is Creature)
            {
                // Mob HUD (owner 2026-10-17: "Need a way to see the dots on the other mobs too ... Also what we spread to"):
                // a player who switched on nearby health (/nearbyhealth on) also sees, when appraising a monster, the void
                // DoTs on it that THEY cast - by hand or spread by Pandemic - as enchantment entries (the high bit, as items
                // show theirs). Nobody else sees any change.
                // (and the server switch is on; the void-DoT test is the same id check Pandemic uses - review 2026-10-20)
                if (examiner != null && wo is not Player && NearbyHealth.IsOn(examiner) && ServerConfig.nearby_health_updates.Value)
                {
                    var all = wo.Biota.PropertiesEnchantmentRegistry.Clone(wo.BiotaDatabaseLock);
                    if (all != null)
                        foreach (var e in all)
                            if (e.CasterObjectId == examiner.Guid.Full && Creature.IsVoidDotSpell((uint)e.SpellId))
                                SpellBook.Add((uint)e.SpellId | EnchantmentMask);
                }
                return;
            }

            if (wo.SpellDID.HasValue)
                SpellBook.Add(wo.SpellDID.Value);

            // Zone Control "Cast on Strike" withholds its spell id from the client (owner 2026-08-27).
            // The client renders a SpellBook entry's name from its own DAT, so handing it the id would
            // print "Nether Arc I" beside our own Property Details line that deliberately says "Nether
            // Arc" - the level marker reads as a weak spell, which the card is not.
            //
            // GATED ON PROP 9058, NOT ON THE SPELL ID. A spell-id test would also swallow the ~11,700
            // live items carrying player-crafted Ring Glyph procs of the very same spells, rewriting
            // appraisal on gear we never touched. 9058 is stamped by this card and by nothing else.
            var zcArcDmg = wo.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcArcDamagePropId);
            var zcHasProcCard = zcArcDmg.HasValue && zcArcDmg.Value > 0;

            // a T11+ cloak casts nothing any more (ZcCloakProcs): its retail proc spell stays on the item as the mapping key
            // but is not shown - the modifier block names the new proc instead
            if (wo.ProcSpell.HasValue && !zcHasProcCard && !ZcCloakProcs.Owns(wo))
                SpellBook.Add(wo.ProcSpell.Value);

            var woSpellDID = wo.SpellDID;   // prevent recursive lock
            var woProcSpell = wo.ProcSpell;

            foreach (var spellId in wo.Biota.GetKnownSpellsIdsWhere(i => i != woSpellDID && i != woProcSpell, wo.BiotaDatabaseLock))
                SpellBook.Add((uint)spellId);
        }

        private void AddEnchantments(WorldObject wo)
        {
            if (wo == null) return;

            // get all currently active item enchantments on the item
            var woEnchantments = wo.EnchantmentManager.GetEnchantments(MagicSchool.ItemEnchantment);

            foreach (var enchantment in woEnchantments)
                SpellBook.Add((uint)enchantment.SpellId | EnchantmentMask);

            // show auras from wielder, if applicable

            // this technically wasn't a feature in retail

            if (wo.Wielder != null && wo.IsEnchantable && wo.WeenieType != WeenieType.Clothing && !wo.IsShield && ServerConfig.show_aura_buff.Value)
            {
                // get all currently active item enchantment auras on the player
                var wielderEnchantments = wo.Wielder.EnchantmentManager.GetEnchantments(MagicSchool.ItemEnchantment);

                // Only show reflected Auras from player appropriate for wielded weapons
                foreach (var enchantment in wielderEnchantments)
                {
                    if (wo is Caster)
                    {
                        // Caster weapon only item Auras
                        if ((enchantment.SpellCategory == SpellCategory.DefenseModRaising)
                            || (enchantment.SpellCategory == SpellCategory.DefenseModRaisingRare)
                            || (enchantment.SpellCategory == SpellCategory.ManaConversionModRaising)
                            || (enchantment.SpellCategory == SpellCategory.SpellDamageRaising))
                        {
                            SpellBook.Add((uint)enchantment.SpellId | EnchantmentMask);
                        }
                    }
                    else if (wo is Missile || wo is Ammunition)
                    {
                        if ((enchantment.SpellCategory == SpellCategory.DamageRaising)
                            || (enchantment.SpellCategory == SpellCategory.DamageRaisingRare))
                        {
                            SpellBook.Add((uint)enchantment.SpellId | EnchantmentMask);
                        }
                    }
                    else
                    {
                        // Other weapon type Auras
                        if ((enchantment.SpellCategory == SpellCategory.AttackModRaising)
                            || (enchantment.SpellCategory == SpellCategory.AttackModRaisingRare)
                            || (enchantment.SpellCategory == SpellCategory.DamageRaising)
                            || (enchantment.SpellCategory == SpellCategory.DamageRaisingRare)
                            || (enchantment.SpellCategory == SpellCategory.DefenseModRaising)
                            || (enchantment.SpellCategory == SpellCategory.DefenseModRaisingRare)
                            || (enchantment.SpellCategory == SpellCategory.WeaponTimeRaising)
                            || (enchantment.SpellCategory == SpellCategory.WeaponTimeRaisingRare))
                        {
                            SpellBook.Add((uint)enchantment.SpellId | EnchantmentMask);
                        }
                    }
                }
            }
        }

        // The stored per-line marker. The VALUE is frozen plumbing - NEVER change the string: it is
        // baked into live items' LongDesc and four readers key on the exact string (this promoter,
        // the T11 whitelist, ladder diag/migrate). It is stripped before display, so players never
        // see it. Only the const NAME followed the cantrip -> modifier rename (2026-08-28).
        private const string LegacyModifierMarker = "Zone Cantrip:";
        // The section header players DO see. "Cantrips:" -> "Modifiers:" (owner 2026-08-28: the
        // lines are flat stat bonuses, not cantrips - the retail word was a misnomer).
        private const string ModifierSectionHeader = "Modifiers:";
        private const string WeaponDetailsHeader = "Property Details:";

        /// <summary>
        /// Cantrip lines are baked into wo.LongDesc at stamp time (ZoneModifiers.Stamp), so on
        /// armor / clothing / shields / jewelry they render as raw description text - none of those
        /// build a details section, only BuildWeapon does. Owner 2026-08-22: they get their own
        /// "Cantrips:" section. Creature Augmentation used to be lifted in here as a special case
        /// beside them; the fixed gear base that stamped that line was deleted the same day, so
        /// Creature Augs arrives as an ordinary "Zone Cantrip:" line (key 35) like the other augs.
        ///
        /// Lifts them out of the APPRAISAL copy only - wo.LongDesc, the stamped source of truth,
        /// is never touched, so nothing is re-rolled and existing drops re-render correctly on the
        /// next appraise. Bullets stay in STAMP ORDER (owner: no sorting - two identical pieces
        /// must read identically). The "Zone Cantrip:" prefix is a MARKER, not decoration -
        /// FinalizeZoneLongDesc's whitelist deletes any line that lacks it - so it stays in the
        /// stored text and is dropped from the render only.
        ///
        /// Weapons carry their own "Property Details:" block pinned to the top; the cantrip group
        /// becomes a SEPARATE section right after it, never folded in. Armor has no other details
        /// entries, so it gets "Cantrips:" alone rather than an empty outer header (owner ruling).
        /// </summary>
        /// <summary>
        /// Live Stat Resolution (plan 3b, READ-ONLY): swap the response copy's int props for the values
        /// the record resolves to against the live ladder. Only keys the client is sent anyway
        /// (AssessmentProperties - the retail Gear* ratings) are substituted; the 502xx custom block is
        /// not an assessment property today and stays off the wire exactly as before. Armor Level is
        /// carried to the client as PropertyInt.ArmorLevel (ArmorProfile holds only the per-damage-type
        /// mods); BuildProperties already added the enchantment armor mod on top of the stamped base,
        /// so the same mod goes on top of the resolved base. wo is never touched.
        /// </summary>
        private void SubstituteZoneResolvedInts(WorldObject wo, ZoneStatResolver.Resolved r)
        {
            // Resolved Gear* -> Ratings. A Gear* prop that a CANTRIP LINE produced is REMOVED from the
            // Ratings copy instead (owner 2026-08-23: it showed twice - once in the client's Ratings, once
            // under Cantrips). Display only: the prop stays on the item, combat and character totals read it
            // as before. Gated on the record, so pre-T11 gear never enters this path.
            var lineProps = new HashSet<PropertyInt>();
            foreach (var line in r.Lines)
                if (line.Def?.Ints != null)
                    foreach (var (propId, _) in line.Def.Ints)
                        lineProps.Add((PropertyInt)propId);

            foreach (var kv in r.Ints)
            {
                if (!AssessmentProperties.PropertiesInt.Contains(kv.Key))
                    continue;
                if (lineProps.Contains(kv.Key))
                    PropertiesInt.Remove(kv.Key);
                else
                    PropertiesInt[kv.Key] = kv.Value;
            }

            if (r.ArmorLevel.HasValue && AssessmentProperties.PropertiesInt.Contains(PropertyInt.ArmorLevel))
                PropertiesInt[PropertyInt.ArmorLevel] = r.ArmorLevel.Value + wo.EnchantmentManager.GetArmorMod();
        }

        private const string ReinforcedLineName = "Reinforced";

        /// <summary>True for a piece whose modifier block would come from baked "Zone Cantrip:" text only - no record, and at least
        /// one baked line other than Reinforced. The same rule PromoteZoneModifierLines uses to leave off "Properties: X of Y".</summary>
        private bool IsLegacyTextBlock(ZoneStatResolver.Resolved resolved)
        {
            if (resolved != null || !PropertiesString.TryGetValue(PropertyString.LongDesc, out var ld) || string.IsNullOrEmpty(ld))
                return false;
            foreach (var raw in ld.Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith(LegacyModifierMarker, StringComparison.Ordinal))
                    continue;
                var name = line.Substring(LegacyModifierMarker.Length).Trim();
                if (name.Length > 0 && !name.StartsWith(ReinforcedLineName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <param name="resolved">Live Stat Resolution record (null = legacy piece / weapon): when present
        /// the bullets come from the record (record order, specials, Armor Level and the Always Rolled
        /// resists included - owner 2026-09-14) plus any baked Reinforced text line
        /// (earned + frozen, never in the record). The baked "Zone Cantrip:" text is stripped either way.</param>
        private void PromoteZoneModifierLines(ZoneStatResolver.Resolved resolved = null, WorldObject wo = null, Player examiner = null)
        {
            PropertiesString.TryGetValue(PropertyString.LongDesc, out var ld);
            ld ??= "";
            // a piece an essence has worked on keeps its block even after its last text line (or its whole record) is
            // gone; a Tainted armour / jewelry piece always shows the Tainted line (weapons show it in Property Details)
            var worked = wo?.GetProperty(PropertyBool.GearEssenceWorked) == true;
            var showTainted = GearEssences.IsTainted(wo) && !GearEssences.IsWeapon(wo);   // Tainted implies Worked
            // an armour / jewelry piece with a record shows its block from the record even when the "Zone Cantrip:" text is
            // gone - tailoring a look onto a piece replaces its LongDesc (2026-10-05: "T11 stats go poof", the stats were
            // still on the piece, only this block was missing)
            var fromRecord = resolved != null && resolved.Lines.Count > 0 && !GearEssences.IsWeapon(wo);
            // T11+ RARES (owner 2026-10-08): a rare armour / jewelry / clothing piece says so at the top of this block,
            // built live from its flag (weapons say it in Property Details, BuildWeapon - never twice). A rare always
            // shows the block, even in the odd case that it carries no line at all.
            var rareLine = GearEssences.IsWeapon(wo) ? null : ACE.Server.Managers.ZoneControl.ZoneRare.AppraisalLine(wo);
            // T11+ cloak proc (owner 2026-10-28): built live from the cloak's retail proc and the current settings, never baked
            var hasCloakProc = ZcCloakProcs.Owns(wo);
            if (!worked && !fromRecord && rareLine == null && !hasCloakProc && ld.IndexOf(LegacyModifierMarker, StringComparison.Ordinal) < 0)
                return;

            var cantrips = new List<string>();
            var reinforced = new List<string>();
            var rest = new List<string>();
            foreach (var raw in ld.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith(LegacyModifierMarker, StringComparison.Ordinal))
                {
                    var name = line.Substring(LegacyModifierMarker.Length).Trim();
                    if (name.Length == 0)
                        continue;
                    if (resolved == null)
                        cantrips.Add("- " + name);
                    else if (name.StartsWith(ReinforcedLineName, StringComparison.Ordinal))
                        reinforced.Add("- " + name);
                }
                else
                    rest.Add(raw);
            }

            // GEAR / ZONE LOCK (owner 2026-10-05: "Show the real value"): while THIS examiner stands where worn Zone gear is
            // suppressed, each line shows what it gives there - 0 - instead of its rolled value. Armor Level (key 25) is
            // stamped on the item and Reinforced sets protections; both stay on, so both keep their numbers.
            // judged for the WEARER of worn gear (combat does), else the examiner - the same holder the weapon panel uses
            var wornHolder = (wo?.Wielder as Player) ?? examiner;
            var wornLocked = wo != null && wornHolder != null && ACE.Server.Managers.ZoneControl.ZoneControlManager.IsZcGear(wo)
                && ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressedForDisplay(wornHolder);

            if (resolved != null)
            {
                var essenceLock = GearEssences.LockedKey(wo);
                var tinker = ZoneStatResolver.ReadTinkerBonus(wo);
                foreach (var line in resolved.Lines)
                {
                    // the jewelry Cast on Strike is also off while Zone Control is off - combat says so (WorldObject.ZcProcSuppressed)
                    var lineOff = (wornLocked && line.Record.Key != ACE.Server.Managers.ZoneControl.ZoneModifiers.ArmorLevelKey)
                        || (line.Record.Key == ACE.Server.Managers.ZoneControl.ZoneModifiers.JewelProcKey && !ServerConfig.zonecontrol_enabled.Value);
                    // a tinker on the line's own prop (2026-10-05, e.g. Hematite on a Max Health line) shows next to it
                    var tinkered = 0;
                    if (!lineOff && tinker.Count > 0 && line.Def?.Ints != null)
                        foreach (var (propId, _) in line.Def.Ints)
                            if (tinker.TryGetValue(propId, out var add)) { tinkered = add; break; }
                    var lineText = !lineOff ? line.Text
                        : line.Def != null && line.Def.SlotSpecial && string.IsNullOrEmpty(line.Def.ValFmt) ? line.Name + " (off here)"
                        : line.TextAt(0);
                    // jewelry Cast on Strike (key 54, 2026-10-06): which spell and how often, next to the rolled power
                    if (!lineOff && line.Record.Key == ACE.Server.Managers.ZoneControl.ZoneModifiers.JewelProcKey && wo?.ProcSpell != null
                        && ACE.Server.Managers.ZoneControl.ZoneLootMutator.IsJewelProcSpell(wo.ProcSpell.Value))   // only OUR proc
                    {
                        var procSpell = new ACE.Server.Entity.Spell(wo.ProcSpell.Value);
                        lineText += $" - {(procSpell.NotFound ? "spell " + wo.ProcSpell.Value : procSpell.Name)}, {(wo.ProcSpellRate ?? 0) * 100:0.#}% per hit";
                    }
                    cantrips.Add("- " + lineText
                        + (tinkered != 0 ? $" ({tinkered:+#;-#} tinkered)" : "")
                        + (!GearEssences.UsesASlot(line.Def) ? GearEssences.BuiltInMarker : "")   // a null Def = a legacy core resist: no slot either
                        + (line.Record.Key == essenceLock ? " (Locked)" : ""));
                }
                // Reinforced lives only as baked text; a piece that lost its text (tailored) still has the rank stamped
                var rank = wo?.GetProperty((PropertyInt)ACE.Server.Managers.ZoneControl.ZoneModifiers.ReinforcedRank) ?? 0;
                if (reinforced.Count == 0 && rank > 0 && ACE.Server.Managers.ZoneControl.ZoneModifiers.TryGet(ACE.Server.Managers.ZoneControl.ZoneModifiers.ReinforcedKey, out var reinforcedDef))
                    reinforced.Add($"- {reinforcedDef.Name} +{rank} [{reinforcedDef.Min}-{reinforcedDef.Max}]");
                // on a rare, Reinforced is guaranteed and outside the Properties count - marked like every other line that uses no slot
                if (rareLine != null)
                    for (var i = 0; i < reinforced.Count; i++)
                        reinforced[i] += GearEssences.BuiltInMarker;
                cantrips.AddRange(reinforced);
            }

            // the T11+ cloak proc, under the lines - "(off here)" where the armor zone lock holds worn gear, as combat does. Its
            // numbers are the Zone Control dials where that same holder stands (the wearer of a worn cloak, else the examiner).
            var cloakLine = hasCloakProc ? ZcCloakProcs.AppraisalLine(wo, wornLocked, wornHolder) : null;
            if (cloakLine != null)
                cantrips.Add(cloakLine);

            if (showTainted)
                cantrips.Add(GearEssences.TaintedAppraisalLine);

            if (cantrips.Count == 0 && !worked && rareLine == null)
                return;

            // "Properties: 3 of 5" heads the block (owner 2026-10-04): the slot count the drop limit and the bags use. Not on
            // a legacy piece whose bullets come from baked text only (no record to count - a number there could be wrong).
            // Reinforced is always baked text (earned and frozen, never in the record) and the count includes it, so it is not "legacy"
            var legacyText = resolved == null && cantrips.Any(c => c != GearEssences.TaintedAppraisalLine && c != cloakLine
                && !c.StartsWith("- " + ReinforcedLineName, StringComparison.Ordinal));
            // weapons carry the counter in Property Details (BuildWeapon) - never twice
            var propertiesLine = legacyText || GearEssences.IsWeapon(wo) ? null : GearEssences.PropertiesAppraisalLine(wo);
            if (propertiesLine != null)
                cantrips.Insert(0, propertiesLine);
            // Gear Grade (owner 2026-10-05, item 4): display only, armour / jewelry / clothing / cloak with a record - leads the block
            // like Weapon Grade leads the weapon panel
            var gradeLine = legacyText || GearEssences.IsWeapon(wo) ? null : ZoneStatResolver.GearGradeLine(wo);
            if (gradeLine != null)
                cantrips.Insert(0, gradeLine);
            if (rareLine != null)
                cantrips.Insert(0, rareLine);
            if (cantrips.Count == 0)
                return;

            // Armor zone lock (owner 2026-08-30, wording approved): while the holder stands where worn Zone gear is suppressed, the
            // lines above show what they give there (0, since 2026-10-05) and this pinned line says why.
            if (wornLocked)
                cantrips.Insert(0, ACE.Server.Managers.ZoneControl.ZoneControlManager.ZoneLockedAppraisalLine);

            // Collapse the blank runs the pulled lines leave behind: the slot-special stamp joins
            // with a blank line, so removing one can leave three consecutive newlines.
            var body = string.Join("\n", rest);
            while (body.Contains("\n\n\n"))
                body = body.Replace("\n\n\n", "\n\n");
            body = body.Trim('\n');

            var block = ModifierSectionHeader + "\n" + string.Join("\n", cantrips);

            if (body.StartsWith(WeaponDetailsHeader, StringComparison.Ordinal))
            {
                var split = body.IndexOf("\n\n", StringComparison.Ordinal);
                PropertiesString[PropertyString.LongDesc] = split >= 0
                    ? body.Substring(0, split) + "\n\n" + block + body.Substring(split)
                    : body + "\n\n" + block;
                return;
            }

            // Non-weapon: the block goes in the USE string, not LongDesc. That is the position
            // lever (owner 2026-08-22 - the section read too low): the client draws Use ABOVE its
            // native sections and LongDesc BELOW them, which is why the original implementation
            // (Ruggan, PR #327) used Use and why moving it to LongDesc pushed it under Spell
            // Descriptions. The wand problem that forced that move does not apply here - armor,
            // clothing, shields and jewelry have no native caster sections to sit on top of.
            PropertiesString[PropertyString.LongDesc] = body;
            if (string.IsNullOrEmpty(body))
                PropertiesString.Remove(PropertyString.LongDesc);

            var useParts = new List<string> { block };
            if (PropertiesString.TryGetValue(PropertyString.Use, out var existingUse) && !string.IsNullOrWhiteSpace(existingUse))
                useParts.Add(existingUse);

            var use = string.Join("\n\n", useParts);

            // Keep a break between the block and whatever the client draws next (same guard the
            // original carried - without it the section runs straight into the following text).
            if (PropertiesInt.ContainsKey(PropertyInt.ItemMaxLevel) ||
                PropertiesInt.ContainsKey(PropertyInt.ItemSpellcraft) ||
                PropertiesInt.ContainsKey(PropertyInt.WieldRequirements))
                use += "\n";

            PropertiesString[PropertyString.Use] = use;
        }

        private void BuildArmor(WorldObject wo)
        {
            if (!Success)
                return;

            ArmorProfile = new ArmorProfile(wo);
            ArmorHighlight = ArmorMaskHelper.GetHighlightMask(wo);
            ArmorColor = ArmorMaskHelper.GetColorMask(wo);

            AddEnchantments(wo);
        }

        private void BuildCreature(Creature creature)
        {
            CreatureProfile = new CreatureProfile(creature, Success);

            // only creatures?
            ResistHighlight = ResistMaskHelper.GetHighlightMask(creature);
            ResistColor = ResistMaskHelper.GetColorMask(creature);

            if (Success && (creature is Player || !creature.Attackable))
                ArmorLevels = new ArmorLevel(creature);

            AddRatings(creature);

            if (NPCLooksLikeObject)
            {
                var weenie = creature.Weenie ?? DatabaseManager.World.GetCachedWeenie(creature.WeenieClassId);

                if (!weenie.GetProperty(PropertyInt.EncumbranceVal).HasValue)
                    PropertiesInt.Remove(PropertyInt.EncumbranceVal);
            }
            else
                PropertiesInt.Remove(PropertyInt.EncumbranceVal);

            // see notes in CombatPet.Init()
            if (creature is CombatPet && PropertiesInt.ContainsKey(PropertyInt.Faction1Bits))
                PropertiesInt.Remove(PropertyInt.Faction1Bits);
        }

        private void AddRatings(Creature creature)
        {
            if (!Success)
                return;

            var damageRating = creature.GetDamageRating();

            // include heritage / weapon type rating?
            var weapon = creature.GetEquippedWeapon() ?? creature.GetEquippedWand();
            if (creature.GetHeritageBonus(weapon))
                damageRating += 5;

            // factor in weakness here?

            var damageResistRating = creature.GetDamageResistRating();

            // factor in nether dot damage here?

            var critRating = creature.GetCritRating();
            var critDamageRating = creature.GetCritDamageRating();

            var critResistRating = creature.GetCritResistRating();
            var critDamageResistRating = creature.GetCritDamageResistRating();

            var healingBoostRating = creature.GetHealingBoostRating();
            var dotResistRating = creature.GetDotResistanceRating();
            var netherResistRating = creature.GetNetherResistRating();

            var lifeResistRating = creature.GetLifeResistRating();  // drain / harm resistance
            var gearMaxHealth = creature.GetGearMaxHealth();

            var pkDamageRating = creature.GetPKDamageRating();
            var pkDamageResistRating = creature.GetPKDamageResistRating();

            if (damageRating != 0)
                PropertiesInt[PropertyInt.DamageRating] = damageRating;
            if (damageResistRating != 0)
                PropertiesInt[PropertyInt.DamageResistRating] = damageResistRating;

            if (critRating != 0)
                PropertiesInt[PropertyInt.CritRating] = critRating;
            if (critDamageRating != 0)
                PropertiesInt[PropertyInt.CritDamageRating] = critDamageRating;

            if (critResistRating != 0)
                PropertiesInt[PropertyInt.CritResistRating] = critResistRating;
            if (critDamageResistRating != 0)
                PropertiesInt[PropertyInt.CritDamageResistRating] = critDamageResistRating;

            if (healingBoostRating != 0)
                PropertiesInt[PropertyInt.HealingBoostRating] = healingBoostRating;
            if (netherResistRating != 0)
                PropertiesInt[PropertyInt.NetherResistRating] = netherResistRating;
            if (dotResistRating != 0)
                PropertiesInt[PropertyInt.DotResistRating] = dotResistRating;

            if (lifeResistRating != 0)
                PropertiesInt[PropertyInt.LifeResistRating] = lifeResistRating;
            if (gearMaxHealth != 0)
                PropertiesInt[PropertyInt.GearMaxHealth] = gearMaxHealth;

            if (pkDamageRating != 0)
                PropertiesInt[PropertyInt.PKDamageRating] = pkDamageRating;
            if (pkDamageResistRating != 0)
                PropertiesInt[PropertyInt.PKDamageResistRating] = pkDamageResistRating;

            // add ratings from equipped items?
        }

        /// <summary>A weapon card's value as the item would have it once equipped (<see cref="zcFloats"/>), else the stored prop.</summary>
        private double? ZcFloat(WorldObject weapon, PropertyFloat prop) =>
            zcFloats.TryGetValue(prop, out var v) ? v : weapon.GetProperty(prop);

        /// <summary>
        /// The weapon half of the appraisal: the damage profile and the Property Details lines (slayer, crit cards, cleaving,
        /// rends, split arrow, Weapon Grade, wield gate...). Zone Control card values are read through <see cref="ZcFloat"/>
        /// (the if-equipped value), and while the examiner stands where the weapon's Zone power is locked each line shows the
        /// combat fallback instead.
        /// </summary>
        /// <param name="weapon">The weapon being appraised.</param>
        /// <param name="examiner">The player appraising it (skills, zone lock, charms).</param>
        private void BuildWeapon(WorldObject weapon, Player examiner)
        {
            if (!Success)
                return;

            var weaponProfile = new WeaponProfile(weapon, examiner);

            //WeaponHighlight = WeaponMaskHelper.GetHighlightMask(weapon, wielder);
            //WeaponColor = WeaponMaskHelper.GetColorMask(weapon, wielder);
            WeaponHighlight = WeaponMaskHelper.GetHighlightMask(weaponProfile);
            WeaponColor = WeaponMaskHelper.GetColorMask(weaponProfile);

            if (!(weapon is Caster))
                WeaponProfile = weaponProfile;

            // Add split arrow properties to appraisal
            var hasSplitArrows = weapon.GetProperty(PropertyBool.SplitArrows);
            if (hasSplitArrows == true)
            {
                PropertiesBool[PropertyBool.SplitArrows] = true;

                var splitCount = weapon.GetProperty(PropertyInt.SplitArrowCount) ?? Creature.DEFAULT_SPLIT_ARROW_COUNT;
                PropertiesInt[PropertyInt.SplitArrowCount] = splitCount;

                var splitRange = weapon.GetProperty(PropertyFloat.SplitArrowRange) ?? Creature.DEFAULT_SPLIT_ARROW_RANGE;
                PropertiesFloat[PropertyFloat.SplitArrowRange] = splitRange;

                var damageMultiplier = weapon.GetProperty(PropertyFloat.SplitArrowDamageMultiplier) ?? Creature.DEFAULT_SPLIT_ARROW_DAMAGE_MULTIPLIER;
                PropertiesFloat[PropertyFloat.SplitArrowDamageMultiplier] = damageMultiplier;
            }

            // Add all the descriptive enhancements
            var effectDescriptions = new List<string>();

            // GEAR / ZONE LOCK (owner 2026-10-05: "Show the real value"): while THIS examiner stands where the weapon's Zone
            // power is suppressed, every card line below shows what it does there (the combat fallbacks in
            // WorldObject_Weapon / DamageEvent), not the stamped value. Judged for the same holder the damage profile uses: the
            // wielder of a worn weapon, else the examiner.
            var zcLocked = ACE.Server.Managers.ZoneControl.ZoneControlManager.WeaponPowerSuppressedForDisplay(weapon, (weapon.Wielder as Player) ?? examiner);
            // locked WITH Zone Control on = the zone lock's T10 fallback (owner 2026-10-07, ZoneLockFallback); locked with the
            // master switch OFF = inert, as before
            var zcT10 = zcLocked && ACE.Server.Managers.ZoneControl.ZoneLockFallback.Active;

            // Determine skill: explicit WeaponSkill, or fallback for Casters (Wands)
            var checkSkill = weapon.WeaponSkill;
            if (checkSkill == Skill.None && weapon is Caster && examiner != null)
            {
                uint warBase = examiner.GetCreatureSkill(Skill.WarMagic).Base;
                uint voidBase = examiner.GetCreatureSkill(Skill.VoidMagic).Base;
                checkSkill = (voidBase > warBase) ? Skill.VoidMagic : Skill.WarMagic;
            }

            // null = nobody is looking: an effect whose strength comes from the skill shows only its name
            CreatureSkill skill = examiner?.GetCreatureSkill(checkSkill);

            // Bag of Madness (owner 2026-11-26): a card pushed past its band's max says so right after its value. Not while the
            // zone lock holds (the line then shows the fallback, not the rolled value).
            var overMaxCards = zcLocked ? new HashSet<PropertyFloat>() : ZoneStatResolver.OverMaxCards(weapon, p => ZcFloat(weapon, p));
            string OverMax(PropertyFloat prop) => overMaxCards.Contains(prop) ? ZoneStatResolver.OverMaxMarker : "";

            // T11+ card ranges (owner 2026-12-11): every graded card's line ends with the range it rolls at this weapon's tier,
            // " [lo-hi]" like the armour lines, after any "(over max)" and Crushing Blow's crit bonus. Each end is printed in the
            // line's own number format. The zone lock keeps the range, as it does on armour (owner: "show reduced values to match
            // how it currently works with armor"): the line shows the reduced value, the range what the card rolls. Cast on
            // Strike keeps its line as it is (owner 2026-12-11).
            var cardBands = ZoneStatResolver.CardDisplayBands(weapon);
            Func<double, string> multiplierFormat = v => $"{v:0.##}";   // "2.39" - the "x Damage" / "x Crit Dmg" lines
            Func<double, string> percentFormat = v => $"{v:P0}";        // "42%"
            Func<double, string> percentFormat1 = v => $"{v:P1}";       // "68.0%" - Armor Rending
            string CardRange(PropertyFloat prop, Func<double, string> format, string unit = "")
                => cardBands.TryGetValue(prop, out var band) ? ZoneStatResolver.CardBandText(band.Lo, band.Hi, format, unit) : "";

            // Slayer. The forge-only all-creatures flag (PropertyBool 50052) has no species to name.
            var slayerAll = weapon.GetProperty(PropertyBool.SlayerAllCreatures) == true;
            if (weapon.SlayerCreatureType.HasValue || slayerAll)
            {
                var bonus = !zcLocked ? ZcFloat(weapon, PropertyFloat.SlayerDamageBonus) ?? 1.0
                    : zcT10 ? Math.Min(ZcFloat(weapon, PropertyFloat.SlayerDamageBonus) ?? 1.0, ACE.Server.Managers.ZoneControl.ZoneLockFallback.SlayerCap)
                    : 1.0;
                var niceName = slayerAll
                    ? "All Creatures"
                    : CreatureNameRegex().Replace(weapon.SlayerCreatureType.ToString(), " $1");
                effectDescriptions.Add($"- {niceName} Slayer: {bonus:0.##}x Damage{OverMax(PropertyFloat.SlayerDamageBonus)}{CardRange(PropertyFloat.SlayerDamageBonus, multiplierFormat, "x")}");
            }

            // Biting Strike - shown from the if-equipped value, like every other card
            var critFrequency = ZcFloat(weapon, PropertyFloat.CriticalFrequency);
            if (critFrequency.HasValue)
            {
                var val = zcLocked ? WorldObject.LockedCritFrequency(weapon, critFrequency) : critFrequency.Value;   // locked: the combat fallback crit rate
                effectDescriptions.Add($"- Biting Strike: +{val:P0} Crit Chance{OverMax(PropertyFloat.CriticalFrequency)}{CardRange(PropertyFloat.CriticalFrequency, percentFormat)}");
            }

            // Cleaving (multi-target): the raw prop stores TOTAL targets (extra + 1), so raw-prop
            // readouts look one higher than authored — this line shows the true extra-target count.
            // (Improved Cleave charm: the holder's active charm counts - the weapon's own plus the charm's, held to the
            // charm's cap (2026-10-21), "(Charm)" with its reach and arc)
            var cleaveHolder = (weapon.Wielder as Player) ?? examiner;
            var cleaveCharm = cleaveHolder != null ? cleaveHolder.CharmCleaveFor(weapon, zcLocked) : (false, 0, 0f, 0f, false);
            var cleaveOwn = !weapon.IsCleaving ? 0 : !zcLocked ? weapon.CleaveTargets : zcT10 ? Math.Min(weapon.CleaveTargets, ACE.Server.Managers.ZoneControl.ZoneLockFallback.CleaveCap) : 0;
            if (cleaveCharm.Item1)
                effectDescriptions.Add($"- Cleaving: +{Creature.CharmCleaveTotal(cleaveOwn, cleaveCharm.Item2, CharmAbilityRegistry.LevelOf(cleaveHolder, CharmAbilityRegistry.ImprovedCleaveAbilityId))} Targets, {cleaveCharm.Item3:0.#} m, {(cleaveCharm.Item4 >= 359.5f ? "all around" : $"{cleaveCharm.Item4:0} degrees")} (Charm)");
            else if (weapon.IsCleaving)
                effectDescriptions.Add($"- Cleaving: +{cleaveOwn} Targets");

            // Resistance Cleaving (Fixed Resistance Modifier)
            if (weapon.ResistanceModifier.HasValue && weapon.ResistanceModifierType.HasValue)
            {
                var typeName = weapon.ResistanceModifierType.Value.DisplayName();
                var val = weapon.ResistanceModifier.Value;
                effectDescriptions.Add($"- {typeName} Cleaving: +{val:P0} Dmg (Vuln)");
            }

            // Armor Cleaving 
            if (weapon.GetProperty(PropertyFloat.IgnoreArmor).HasValue)
            {
                var mod = weapon.GetArmorCleavingMod();
                var reduction = 1.0f - mod;
                effectDescriptions.Add($"- Armor Cleaving: {reduction:P0} Armor Ignored");
            }

            // Split Arrow - the same reader combat uses, so a locked launcher shows its T10 split (its own count, or the +2
            // a launcher without Split Arrows gets while locked)
            // (Split Arrow charm 2026-10-13: the holder's active charm counts too - the three-argument reader; "(Charm)" when
            // the charm is what gives or raises the number)
            var splitHolder = (weapon.Wielder as Player) ?? examiner;
            var splitOwn = ACE.Server.Managers.ZoneControl.ZoneLockFallback.SplitFor(weapon, zcLocked);
            var splitShown = ACE.Server.Managers.ZoneControl.ZoneLockFallback.SplitFor(weapon, zcLocked, splitHolder);
            if (weapon.GetProperty(PropertyBool.SplitArrows) == true || splitShown.On)
            {
                var splitByCharm = splitShown.On && (!splitOwn.On || splitShown.Count > splitOwn.Count || splitShown.Damage > splitOwn.Damage || splitShown.Range > splitOwn.Range);
                effectDescriptions.Add($"- Split Arrow: +{(splitShown.On ? splitShown.Count : 0)} Targets, {splitShown.Damage:P0} Dmg{(splitByCharm ? " (Charm)" : "")}");
            }

            // Crushing Blow: engine crit damage = 1 + CriticalMultiplier, so the true multiplier the
            // player actually deals is prop + 1 (a stored 1.0 = normal 2x crit).
            // Crushing Blow as a crit-damage bonus (owner 2026-11-26): on Zone Control gear the card's real effect is the bonus
            // on the final crit, appended AFTER the value text so the clients' parsers (first number after "Crushing Blow: ")
            // keep reading the card value. Not while the lock holds (no bonus there), nor on retail gear.
            var crushStored = ZcFloat(weapon, PropertyFloat.CriticalMultiplier);
            var crushBonus = !zcLocked && ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApplyToPlayerGear(weapon)
                ? ACE.Server.Managers.ZoneControl.CrushCritBonus.ForItem(weapon) : 0.0;
            // shown above the plain 2x crit, and (CodeRabbit #632) for a recorded card whose bonus is live on a flat 2x band
            if (ACE.Server.Managers.ZoneControl.CrushCritBonus.ShowsLine(crushStored, crushBonus))
            {
                var val = zcLocked ? WorldObject.LockedCritDamageMultiplier(weapon, crushStored) + 1.0 : (crushStored ?? 1.0) + 1.0;   // locked: the combat fallback (T10 cap, or a plain 2x crit with the master switch off)
                effectDescriptions.Add($"- Crushing Blow: {val:0.##}x Crit Dmg{OverMax(PropertyFloat.CriticalMultiplier)}{ACE.Server.Managers.ZoneControl.CrushCritBonus.Suffix(crushBonus)}{CardRange(PropertyFloat.CriticalMultiplier, multiplierFormat, "x")}");
            }

            // Crippling Blow - hidden only when it is actually inert on THIS weapon. An item panel
            // that advertises an effect doing exactly zero is worse for trust than an absent line,
            // but so is hiding one that works. Since the 2026-09-10 gating, suppression requires
            // ZC-stamped gear, so a RETAIL weapon's imbue is live again and must be shown.
            // CritImbuesSuppressedOnItem is the panel-side form of the combat test - the wielder check
            // is implicit because this panel is only ever built for a player examining something.
            // (The older comment here said "the const alone is the right test", which stopped being
            // true when the const gained the gear gate.)
            if (weapon.HasImbuedEffect(ImbuedEffectType.CripplingBlow)
                && !WorldObject.CritImbuesSuppressedOnItem(weapon))
            {
                effectDescriptions.Add($"- {ImbuedEffectType.CripplingBlow.DisplayName()}" + (skill != null ? $": {WorldObject.GetCripplingBlowMod(skill):0.##}x Crit Dmg" : ""));
            }

            // Armor Rending: fraction of the target's armor IGNORED. Zone Control loot carries a
            // per-weapon override (ArmorRendOverridePropId) = the configured fraction directly, which
            // DamageEvent uses at hit time; retail weapons use the skill formula, which returns armor
            // REMAINING, so the ignored fraction is 1 - that. (Old code showed the skill 'remaining'
            // value mislabeled as "Ignored" and never reflected the Zone override.)
            if (weapon.HasImbuedEffect(ImbuedEffectType.ArmorRending))
            {
                var rendOverride = ZcFloat(weapon, (PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ArmorRendOverridePropId);
                var ignored = zcLocked ? 0.0
                    : rendOverride.HasValue || skill == null
                    ? Math.Clamp(rendOverride ?? 0.0, 0.0, 1.0)
                    : 1.0 - WorldObject.GetArmorRendingMod(skill);
                if (skill == null && !rendOverride.HasValue)
                    effectDescriptions.Add($"- {ImbuedEffectType.ArmorRending.DisplayName()}");
                else
                    effectDescriptions.Add($"- {ImbuedEffectType.ArmorRending.DisplayName()}: {ignored:P1} Ignored{CardRange((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ArmorRendOverridePropId, percentFormat1)}");
            }

            // Critical Strike - hidden for players, same reason as Crippling Blow above.
            if (weapon.HasImbuedEffect(ImbuedEffectType.CriticalStrike)
                && !WorldObject.CritImbuesSuppressedOnItem(weapon))
            {
                // pass the gear half of the gate so the panel shows the floor this weapon actually gets
                // (retail 5 pct vs ZC-stamped 10 pct) - GetCriticalStrikeMod defaults to retail
                effectDescriptions.Add($"- {ImbuedEffectType.CriticalStrike.DisplayName()}" + (skill != null ? $": +{WorldObject.GetCriticalStrikeMod(skill, false,
                    ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApplyToPlayerGear(weapon)):P1} Crit Chance" : ""));
            }

            // Elemental Rendings
            var rendings = new ImbuedEffectType[]
            {
                ImbuedEffectType.SlashRending,
                ImbuedEffectType.PierceRending,
                ImbuedEffectType.BludgeonRending,
                ImbuedEffectType.AcidRending,
                ImbuedEffectType.ColdRending,
                ImbuedEffectType.ElectricRending,
                ImbuedEffectType.FireRending,
                ImbuedEffectType.NetherRending
            };

            foreach (var type in rendings)
            {
                if (weapon.HasImbuedEffect(type))
                {
                    var mod = skill != null ? WorldObject.GetRendingMod(skill) : 1.0f;

                    // Zone Control loot: the rend power override substitutes for the skill formula
                    // (rendingMod = 1 + override), mirroring GetWeaponResistanceModifier, so the tooltip
                    // shows exactly the configured strength (e.g. wire 7.0 -> +700% Dmg).
                    var rendOverride = zcT10 ? null : ZcFloat(weapon, (PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.RendingModOverridePropId);
                    if (rendOverride.HasValue && rendOverride.Value > 0)
                        mod = 1.0f + (float)rendOverride.Value;
                    else if (skill == null)
                    {
                        effectDescriptions.Add($"- {type.DisplayName()}");
                        continue;
                    }

                    // NO "(vuln)" SUFFIX (owner 2026-08-27: "Rend is not a vuln, text should not be
                    // there"). It shared a slot with the vuln multiplier internally - they are MAX'd,
                    // never stacked - but that is an implementation detail of the resist chain and has
                    // no business on a player-facing line. A rend is a rend.
                    var bonusPct = zcLocked && !zcT10 ? 0.0 : (mod - 1.0);   // locked: the retail rend (T10); master switch off: skipped
                    effectDescriptions.Add($"- {type.DisplayName()}: +{bonusPct:P0} Dmg{(rendOverride.HasValue ? OverMax((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.RendingModOverridePropId) : "")}{CardRange((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.RendingModOverridePropId, percentFormat)}");
                }
            }

            // Shield Cleaving: fraction of the target's shield AL the weapon ignores. Stored directly on
            // the weapon (PropertyFloat.IgnoreShield); GetIgnoreShieldMod reads it at hit time.
            var ignoreShield = ZcFloat(weapon, PropertyFloat.IgnoreShield);
            if (ignoreShield.HasValue && ignoreShield.Value > 0)
                effectDescriptions.Add($"- Shield Cleaving: {(zcLocked ? 0.0 : Math.Clamp(ignoreShield.Value, 0.0, 1.0)):P0} Shield Ignored{CardRange(PropertyFloat.IgnoreShield, percentFormat)}");   // locked: off (owner 2026-10-07)

            // Spell Armor Rend (casters): fraction of the monster's Spell Armor level the wand's spells ignore. Stored directly
            // on the weapon (PropertyFloat.ZcSpellArmorRend); Creature.GetZcSpellArmorMod reads it at hit time.
            var spellArmorRend = ZcFloat(weapon, PropertyFloat.ZcSpellArmorRend);
            if (spellArmorRend.HasValue && spellArmorRend.Value > 0)
                effectDescriptions.Add($"- Spell Armor Rend: {(zcLocked ? 0.0 : Math.Clamp(spellArmorRend.Value, 0.0, 1.0)):P0} Spell Armor Ignored{CardRange(PropertyFloat.ZcSpellArmorRend, percentFormat)}");   // locked: off, like the other cards

            // Phantom (hollow): the weapon bypasses the target's protective magic - Impen/Banes on armor
            // and Life prots. RETAIL ONLY as of 2026-08-25: our loot card was deleted, so every weapon
            // reaching this line is a retail hollow weapon (~830 of them) or one a GM made by hand. Some
            // set only one of the two properties, but it is the same category, so one line covers both.
            if (weapon.IgnoreMagicArmor || weapon.IgnoreMagicResist)
                effectDescriptions.Add("- Phantom: Ignores Magic Protections");

            // Calculate Effective Melee Defense (the examiner's own: left out when nobody is looking)
            uint? emdVal = null;
            if (examiner != null)
            {
                var meleeSkill = examiner.GetCreatureSkill(Skill.MeleeDefense).Current;
                var wepMeleeDef = (float)(weapon.WeaponDefense ?? 1.0f);
                if (weapon.WeaponDefense > 0 && weapon.WeaponDefense < 1 && ((weapon.GetProperty(PropertyInt.ImbueStackingBits) ?? 0) & 4) != 0)
                    wepMeleeDef += 1;
                wepMeleeDef = ACE.Server.Managers.ZoneControl.ZoneLockFallback.WeaponPercent(weapon, (weapon.Wielder as Player) ?? examiner, PropertyFloat.WeaponDefense, wepMeleeDef, display: true);   // zone lock: T10 %

                var meleeMod = wepMeleeDef + weapon.EnchantmentManager.GetDefenseMod();
                if (weapon.IsEnchantable)
                    meleeMod += examiner.EnchantmentManager.GetDefenseMod();

                var meleeImbues = examiner.GetDefenseImbues(ImbuedEffectType.MeleeDefense);
                var meleeLum = examiner.LuminanceAugmentMeleeDefenseCount ?? 0;
                var burdenMod = examiner.GetBurdenMod();

                // Option B: stanceMod = 1.0f, not exhausted
                emdVal = (uint)Math.Round(meleeSkill * meleeMod * burdenMod * 1.0f + meleeImbues + meleeLum);
            }

            // Salvage Bag weapon traits (owner 2026-11-28): the bag-only fillers and the banes, sorted in with the cards
            effectDescriptions.AddRange(WeaponTraits.AppraisalLines(weapon, zcLocked));

            effectDescriptions.Sort();

            // Salvage Bags: a card locked by a Bag of Locking, and the Bag of Madness taint
            var essenceLockLine = GearEssences.LockedCardAppraisalLine(weapon);
            if (essenceLockLine != null)
                effectDescriptions.Add(essenceLockLine);
            if (GearEssences.IsTainted(weapon))
                effectDescriptions.Add(GearEssences.TaintedAppraisalLine);

            // Weapon Grade pinned ABOVE the sorted list; wield gate pinned to the very BOTTOM
            // (owner 2026-08-01). Weapons carry these here instead of in the description block
            // (armor/jewelry have no Property Details section and keep the LongDesc line).
            var wsQuality = weapon.GetProperty(PropertyInt.WeaponAugScaleQuality);
            if (wsQuality != null)
            {
                // Sub-grade label (owner 2026-08-03): k and variance both resolve per SUB-grade
                // now, so the label has to carry the same granularity — "B+" is a different
                // weapon from "B-", and showing both as "B" would hide a real damage step.
                var wsGrade = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.GetQualitySubGrade(wsQuality.Value);

                // The percent is DAMAGE relative to a perfect roll, not the quality percentile
                // (owner 2026-08-06). quality/10 was wrong twice over: an F- read "0 pct of max"
                // while dealing 41.7 pct of an S weapon's damage, and two mechanically identical
                // B+ weapons read 86 pct and 88 pct. Resolved off the SAME config the combat path
                // reads, so the number cannot drift from what the weapon actually hits for.
                var wsFamily = ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.GetFamilyKey(weapon);
                var wsCfg = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.Current;
                if (wsFamily != null && wsCfg.Scripts.TryGetValue(wsFamily, out var wsScript))
                {
                    var wsPct = ACE.Server.Managers.WeaponScaling.WeaponScalingManager
                        .RelativeDamagePercent(wsScript, wsCfg.TightenStrength, wsQuality.Value);
                    // "of max DAMAGE" (owner 2026-08-30): the percent measures dealt damage vs a
                    // perfect roll, NOT the quality percentile, and family ladders have different
                    // spreads - a bow F- honestly deals 72% of a perfect bow. Without the word
                    // "damage" that read as a display bug ("how is the worst grade 72%?").
                    effectDescriptions.Insert(0, zcLocked ? (zcT10 ? $"- Weapon Grade: {wsGrade} (T10 damage here)" : $"- Weapon Grade: {wsGrade} (no bonus damage here)") : $"- Weapon Grade: {wsGrade} ({wsPct}% of max damage)");
                }
                else
                    effectDescriptions.Insert(0, $"- Weapon Grade: {wsGrade}");

                // Multi-strike balance (owner 2027-01-01): the damage line above is before the cut, so the weapon says it. Worded by the
                // strike: some of these weapons thrust once at a low bar or with a shield, and that hit is not cut
                if (!zcLocked && ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.GetHitShareScript(weapon, wsCfg) is { } hitShares)
                {
                    var shares = new[] { 1.0f, 0.5f, 0.0f }.Select(bar => (int)Math.Round(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.HitShareMod(hitShares, bar) * 100)).ToArray();
                    var (low, high) = (shares.Min(), shares.Max());
                    effectDescriptions.Insert(1, $"- Multi-strike: each hit deals {(low == high ? $"{low}%" : $"{low}-{high}%")} damage" + (shares[0] == low && low < high ? " (lowest at full power)" : ""));
                }
            }

            // "Properties: 2 of 5" right under Weapon Grade (owner 2026-10-04): the cards that use a slot and the tier's
            // limit - the same count the drop limit and the bags use
            var propertiesLine = GearEssences.PropertiesAppraisalLine(weapon);
            if (propertiesLine != null)
                effectDescriptions.Insert(wsQuality != null ? 1 : 0, propertiesLine);

            // Zone lock (owner 2026-08-30, "add the dormant line"): when the weapon's Zone power is suppressed where its holder
            // stands, say so at the very top - the card lines below show the locked values (since 2026-10-05) and this line says
            // why. Absent when the lock is off, when the item is not ZC-stamped, or inside an authored area.
            if (zcLocked)
                effectDescriptions.Insert(0, ACE.Server.Managers.ZoneControl.ZoneControlManager.ZoneLockedAppraisalLine);

            // T11+ RARES (owner 2026-10-08): a rare says so on the very first line of the block. Built live from the
            // item's flag and tier, never baked into LongDesc - so the LongDesc whitelist needs no entry and the wording
            // can change for rares already in the world.
            var rareLine = ACE.Server.Managers.ZoneControl.ZoneRare.AppraisalLine(weapon);
            if (rareLine != null)
                effectDescriptions.Insert(0, rareLine);

            // Item rename (owner 2026-10-30): a weapon renamed with @item-name says what it was, right under the rare line.
            var originalName = ItemRename.OriginalNameLine(weapon);
            if (originalName != null)
                effectDescriptions.Insert(rareLine != null ? 1 : 0, originalName);

            // Cast on Strike (owner 2026-08-27: "Appraisal line should show Force Arc (13% proc chance)").
            // One line PER SLOT - the arc and the ring are separate entities with separate rates, so a
            // single merged line would hide which one a given rate belongs to. Names come from our own
            // table, never from Spell.Name: the whole point is to drop the level marker.
            var zcArcB = weapon.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcArcDamagePropId);
            var zcRingB = weapon.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcRingDamagePropId);
            if ((zcArcB ?? 0) > 0 || (zcRingB ?? 0) > 0)
            {
                if (weapon.ProcSpell.HasValue &&
                    ACE.Server.Managers.ZoneControl.ZoneLootMutator.TryGetProcDisplayName(weapon.ProcSpell.Value, out var arcName))
                    effectDescriptions.Add($"- Cast on Strike: {arcName} ({(!zcLocked ? (weapon.ProcSpellRate ?? 0f) : zcT10 ? (float)Math.Min(weapon.ProcSpellRate ?? 0f, ACE.Server.Managers.ZoneControl.ZoneLockFallback.ProcRateCap) : 0f) * 100f:0.#}% proc chance)");

                if (weapon.ProcSpell2.HasValue &&
                    ACE.Server.Managers.ZoneControl.ZoneLootMutator.TryGetProcDisplayName(weapon.ProcSpell2.Value, out var ringName))
                    effectDescriptions.Add($"- Cast on Strike: {ringName} ({(!zcLocked ? (weapon.ProcSpellRate2 ?? 0f) : zcT10 ? (float)Math.Min(weapon.ProcSpellRate2 ?? 0f, ACE.Server.Managers.ZoneControl.ZoneLockFallback.ProcRateCap) : 0f) * 100f:0.#}% proc chance)");
            }

            if (emdVal.HasValue)
                effectDescriptions.Add($"- Effective Melee Defense: {emdVal}");

            // the tier wield gates (Creature + Item + Life at every tier since the 2026-11-22 Triune retire) - the same lines, in the
            // same order, as the armour block (LootGenerationFactory.WieldLineFor)
            foreach (var gate in ACE.Server.Factories.LootGenerationFactory.WieldLineFor(weapon).Split('\n'))
                if (gate.Length > 0)
                    effectDescriptions.Add("- " + gate);

            // Property Details renders via the LONG DESCRIPTION, not the Use string (owner
            // 2026-08-01): the client draws its native caster sections (Mana Conversion, "Damage
            // bonus for X spells") AFTER the Use text, so a Use-carried block sat ABOVE them on
            // wands. Prepending to LongDesc puts the block below every native section and above
            // the per-viewer bonus line + provenance (which were inserted earlier in the build).
            var detailsBlock = $"Property Details:\n{string.Join("\n", effectDescriptions)}";
            if (PropertiesString.TryGetValue(PropertyString.LongDesc, out var ldExisting) && !string.IsNullOrEmpty(ldExisting))
                PropertiesString[PropertyString.LongDesc] = $"{detailsBlock}\n\n{ldExisting}";
            else
                PropertiesString[PropertyString.LongDesc] = detailsBlock;

            // item enchantments can also be on wielder currently
            AddEnchantments(weapon);
        }

        private void BuildHookProfile(WorldObject hookedItem)
        {
            HookProfile = new HookProfile();
            if (hookedItem.Inscribable)
                HookProfile.Flags |= HookFlags.Inscribable;
            if (hookedItem is Healer)
                HookProfile.Flags |= HookFlags.IsHealer;
            if (hookedItem is Food)
                HookProfile.Flags |= HookFlags.IsFood;
            if (hookedItem is Lockpick)
                HookProfile.Flags |= HookFlags.IsLockpick;
            if (hookedItem.ValidLocations != null)
                HookProfile.ValidLocations = hookedItem.ValidLocations.Value;
            if (hookedItem.AmmoType != null)
                HookProfile.AmmoType = hookedItem.AmmoType.Value;
        }

        /// <summary>
        /// Constructs the bitflags for appraising a WorldObject
        /// </summary>
        private void BuildFlags()
        {
            if (PropertiesInt.Count > 0)
                Flags |= IdentifyResponseFlags.IntStatsTable;
            if (PropertiesInt64.Count > 0)
                Flags |= IdentifyResponseFlags.Int64StatsTable;         				
			if (PropertiesBool.Count > 0)
                Flags |= IdentifyResponseFlags.BoolStatsTable;
            if (PropertiesFloat.Count > 0)
                Flags |= IdentifyResponseFlags.FloatStatsTable;
            if (PropertiesString.Count > 0)
                Flags |= IdentifyResponseFlags.StringStatsTable;
            if (PropertiesDID.Count > 0)
                Flags |= IdentifyResponseFlags.DidStatsTable;
            if (SpellBook.Count > 0)
                Flags |= IdentifyResponseFlags.SpellBook;

            if (ResistHighlight != 0)
                Flags |= IdentifyResponseFlags.ResistEnchantmentBitfield;
            if (ArmorProfile != null)
                Flags |= IdentifyResponseFlags.ArmorProfile;
            if (CreatureProfile != null && !NPCLooksLikeObject)
                Flags |= IdentifyResponseFlags.CreatureProfile;
            if (WeaponProfile != null)
                Flags |= IdentifyResponseFlags.WeaponProfile;
            if (HookProfile != null)
                Flags |= IdentifyResponseFlags.HookProfile;
            if (ArmorHighlight != 0)
                Flags |= IdentifyResponseFlags.ArmorEnchantmentBitfield;
            if (WeaponHighlight != 0)
                Flags |= IdentifyResponseFlags.WeaponEnchantmentBitfield;
            if (ArmorLevels != null)
                Flags |= IdentifyResponseFlags.ArmorLevels;
        }
    }

    public static class AppraiseInfoExtensions
    {
        /// <summary>
        /// Writes the AppraiseInfo to the network stream
        /// </summary>
        public static void Write(this BinaryWriter writer, AppraiseInfo info)
        {
            writer.Write((uint)info.Flags);
            writer.Write(Convert.ToUInt32(info.Success));
            if (info.Flags.HasFlag(IdentifyResponseFlags.IntStatsTable))
                writer.Write(info.PropertiesInt);
            if (info.Flags.HasFlag(IdentifyResponseFlags.Int64StatsTable))
                writer.Write(info.PropertiesInt64);
            if (info.Flags.HasFlag(IdentifyResponseFlags.BoolStatsTable))
                writer.Write(info.PropertiesBool);
            if (info.Flags.HasFlag(IdentifyResponseFlags.FloatStatsTable))
                writer.Write(info.PropertiesFloat);
            if (info.Flags.HasFlag(IdentifyResponseFlags.StringStatsTable))
                writer.Write(info.PropertiesString);
            if (info.Flags.HasFlag(IdentifyResponseFlags.DidStatsTable))
                writer.Write(info.PropertiesDID);
            if (info.Flags.HasFlag(IdentifyResponseFlags.SpellBook))
                writer.Write(info.SpellBook);
            if (info.Flags.HasFlag(IdentifyResponseFlags.ArmorProfile))
                writer.Write(info.ArmorProfile);
            if (info.Flags.HasFlag(IdentifyResponseFlags.CreatureProfile))
                writer.Write(info.CreatureProfile);
            if (info.Flags.HasFlag(IdentifyResponseFlags.WeaponProfile))
                writer.Write(info.WeaponProfile);
            if (info.Flags.HasFlag(IdentifyResponseFlags.HookProfile))
                writer.Write(info.HookProfile);
            if (info.Flags.HasFlag(IdentifyResponseFlags.ArmorEnchantmentBitfield))
            {
                writer.Write((ushort)info.ArmorHighlight);
                writer.Write((ushort)info.ArmorColor);
            }
            if (info.Flags.HasFlag(IdentifyResponseFlags.WeaponEnchantmentBitfield))
            {
                writer.Write((ushort)info.WeaponHighlight);
                writer.Write((ushort)info.WeaponColor);
            }
            if (info.Flags.HasFlag(IdentifyResponseFlags.ResistEnchantmentBitfield))
            {
                writer.Write((ushort)info.ResistHighlight);
                writer.Write((ushort)info.ResistColor);
            }
            if (info.Flags.HasFlag(IdentifyResponseFlags.ArmorLevels))
                writer.Write(info.ArmorLevels);
        }

        private static readonly PropertyIntComparer PropertyIntComparer = new PropertyIntComparer(16);
        private static readonly PropertyInt64Comparer PropertyInt64Comparer = new PropertyInt64Comparer(8);
        private static readonly PropertyBoolComparer PropertyBoolComparer = new PropertyBoolComparer(8);
        private static readonly PropertyFloatComparer PropertyFloatComparer = new PropertyFloatComparer(8);
        private static readonly PropertyStringComparer PropertyStringComparer = new PropertyStringComparer(8);
        private static readonly PropertyDataIdComparer PropertyDataIdComparer = new PropertyDataIdComparer(8);

        // TODO: generics
        public static void Write(this BinaryWriter writer, Dictionary<PropertyInt, int> _properties)
        {
            PackableHashTable.WriteHeader(writer, _properties.Count, PropertyIntComparer.NumBuckets);

            var properties = new SortedDictionary<PropertyInt, int>(_properties, PropertyIntComparer);

            foreach (var kvp in properties)
            {
                writer.Write((uint)kvp.Key);
                writer.Write(kvp.Value);
            }
        }

        public static void Write(this BinaryWriter writer, Dictionary<PropertyInt64, long> _properties)
        {
            PackableHashTable.WriteHeader(writer, _properties.Count, PropertyInt64Comparer.NumBuckets);

            var properties = new SortedDictionary<PropertyInt64, long>(_properties, PropertyInt64Comparer);

            foreach (var kvp in properties)
            {
                writer.Write((uint)kvp.Key);
                writer.Write(kvp.Value);
            }
        }

        public static void Write(this BinaryWriter writer, Dictionary<PropertyBool, bool> _properties)
        {
            PackableHashTable.WriteHeader(writer, _properties.Count, PropertyBoolComparer.NumBuckets);

            var properties = new SortedDictionary<PropertyBool, bool>(_properties, PropertyBoolComparer);

            foreach (var kvp in properties)
            {
                writer.Write((uint)kvp.Key);
                writer.Write(Convert.ToUInt32(kvp.Value));
            }
        }

        public static void Write(this BinaryWriter writer, Dictionary<PropertyFloat, double> _properties)
        {
            PackableHashTable.WriteHeader(writer, _properties.Count, PropertyFloatComparer.NumBuckets);

            var properties = new SortedDictionary<PropertyFloat, double>(_properties, PropertyFloatComparer);

            foreach (var kvp in properties)
            {
                writer.Write((uint)kvp.Key);
                writer.Write(kvp.Value);
            }
        }

        public static void Write(this BinaryWriter writer, Dictionary<PropertyString, string> _properties)
        {
            PackableHashTable.WriteHeader(writer, _properties.Count, PropertyStringComparer.NumBuckets);

            var properties = new SortedDictionary<PropertyString, string>(_properties, PropertyStringComparer);

            foreach (var kvp in properties)
            {
                writer.Write((uint)kvp.Key);
                writer.WriteString16L(kvp.Value);
            }
        }

        public static void Write(this BinaryWriter writer, Dictionary<PropertyDataId, uint> _properties)
        {
            PackableHashTable.WriteHeader(writer, _properties.Count, PropertyDataIdComparer.NumBuckets);

            var properties = new SortedDictionary<PropertyDataId, uint>(_properties, PropertyDataIdComparer);

            foreach (var kvp in properties)
            {
                writer.Write((uint)kvp.Key);
                writer.Write(kvp.Value);
            }
        }
    }
}
