using ACE.Common;
using ACE.Common.Extensions;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories.Enum;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Structure;
using ACE.Server.WorldObjects.Entity;
using Google.Protobuf.WellKnownTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using static Google.Protobuf.Compiler.CodeGeneratorResponse.Types;

namespace ACE.Server.WorldObjects.Managers
{
    public enum StackType
    {
        None,
        Initial,
        Surpass,
        Refresh,
        Surpassed,
    };

    public class EnchantmentManager
    {
        public WorldObject WorldObject { get; }
        public Player Player { get; }

        /// <summary>
        /// Returns TRUE if this object has any active enchantments in the registry
        /// </summary>
        public virtual bool HasEnchantments => WorldObject.Biota.PropertiesEnchantmentRegistry.HasEnchantments(WorldObject.BiotaDatabaseLock);

        /// <summary>
        /// Returns TRUE If this object has a vitae penalty
        /// </summary>
        public virtual bool HasVitae => WorldObject.Biota.PropertiesEnchantmentRegistry.HasEnchantment((uint)SpellId.Vitae, WorldObject.BiotaDatabaseLock);

        /// <summary>
        /// Constructs a new EnchantmentManager for a WorldObject
        /// </summary>
        public EnchantmentManager(WorldObject obj)
        {
            WorldObject = obj;
            Player = obj as Player;
        }


        /// <summary>
        /// Returns TRUE if registry contains spellId for this creature
        /// </summary>
        public bool HasSpell(uint spellId)
        {
            return WorldObject.Biota.PropertiesEnchantmentRegistry.HasEnchantment(spellId, WorldObject.BiotaDatabaseLock);
        }

        /// <summary>
        /// Returns the enchantments for a specific spell
        /// </summary>
        public PropertiesEnchantmentRegistry GetEnchantment(uint spellID, uint? casterGuid = null)
        {
            return WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentBySpell((int)spellID, casterGuid, WorldObject.BiotaDatabaseLock);
        }

        /// <summary>
        /// The layer of one spell that lasts longest (a permanent one, Duration &lt;= 0, counts as longest). When preferCasterId has
        /// any layer of the spell, only that caster's layers are considered; otherwise all layers are.
        /// GetEnchantment returns the FIRST layer in collection order, which can be an old layer that is about to run out
        /// while a newer one has hours left (Auto-Rebuff Charm: NeedsRebuff read the old one and recast every 5 seconds).
        /// </summary>
        public PropertiesEnchantmentRegistry GetLongestLastingEnchantment(uint spellID, uint? preferCasterId = null)
        {
            WorldObject.BiotaDatabaseLock.EnterReadLock();
            try
            {
                return PickLongestLasting(WorldObject.Biota.PropertiesEnchantmentRegistry?.Where(e => e.SpellId == (int)spellID), preferCasterId);
            }
            finally
            {
                WorldObject.BiotaDatabaseLock.ExitReadLock();
            }
        }

        internal static PropertiesEnchantmentRegistry PickLongestLasting(IEnumerable<PropertiesEnchantmentRegistry> layers, uint? preferCasterId = null)
        {
            PropertiesEnchantmentRegistry best = null;
            var bestRemaining = double.MinValue;

            if (layers == null)
                return null;

            // With a preferred caster (the charm's own player), that caster's layers decide when it has any: a permanent or long
            // layer of the same spell from an equipped item or another player must not hide an expiring layer of the player's own.
            if (preferCasterId.HasValue)
            {
                var own = layers.Where(l => l.CasterObjectId == preferCasterId.Value).ToList();

                if (own.Count > 0)
                    layers = own;
            }

            foreach (var layer in layers)
            {
                // StartTime counts down from 0 to -Duration, so remaining = Duration + StartTime; Duration <= 0 never expires
                var remaining = layer.Duration > 0.0 ? layer.Duration + layer.StartTime : double.MaxValue;

                if (best == null || remaining > bestRemaining)
                {
                    best = layer;
                    bestRemaining = remaining;
                }
            }

            return best;
        }

        /// <summary>
        /// Returns the enchantments for a specific spell from an equipment set
        /// </summary>
        public PropertiesEnchantmentRegistry GetEnchantment(uint spellID, EquipmentSet equipmentSet)
        {
            return WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentBySpellSet((int)spellID, equipmentSet, WorldObject.BiotaDatabaseLock);
        }

        /// <summary>
        /// Returns a list of all the active enchantments for a magic school
        /// </summary>
        public List<PropertiesEnchantmentRegistry> GetEnchantments(MagicSchool magicSchool)
        {
            var spells = new List<PropertiesEnchantmentRegistry>();

            var topLayerEnchantments = WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentsTopLayer(WorldObject.BiotaDatabaseLock, SpellSet.SetSpells);

            foreach (var enchantment in topLayerEnchantments)
            {
                if (enchantment.SpellId > SpellCategory_Cooldown)
                    continue;

                var spell = new Spell(enchantment.SpellId);

                if (spell.NotFound)
                {
                    Console.WriteLine($"EnchantmentManager.GetEnchantments({magicSchool}): couldn't find spell {enchantment.SpellId} for {WorldObject.Name}");
                    continue;
                }

                if (spell.School == magicSchool)
                    spells.Add(enchantment);
            }

            return spells;
        }

        /// <summary>
        /// Returns all of the enchantments for a category
        /// </summary>
        public List<PropertiesEnchantmentRegistry> GetEnchantments(SpellCategory spellCategory)
        {
            return WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentsByCategory(spellCategory, WorldObject.BiotaDatabaseLock);
        }

        /// <summary>
        /// Returns the top layers in each spell category for a StatMod type
        /// </summary>
        public List<PropertiesEnchantmentRegistry> GetEnchantments_TopLayer(EnchantmentTypeFlags statModType)
        {
            return WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentsTopLayerByStatModType(statModType, WorldObject.BiotaDatabaseLock, SpellSet.SetSpells);
        }

        /// <summary>
        /// Returns the top layers in each spell category for a StatMod type + key
        /// </summary>
        public List<PropertiesEnchantmentRegistry> GetEnchantments_TopLayer(EnchantmentTypeFlags statModType, uint statModKey, bool handleMultiple = false)
        {
            return WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentsTopLayerByStatModType(statModType, statModKey, WorldObject.BiotaDatabaseLock, SpellSet.SetSpells, handleMultiple);
        }

        /// <summary>
        /// Add/update an enchantment in this object's registry
        /// </summary>
        /// <summary>Set by the Pandemic charm around its Add of a spread copy (same thread, set and cleared in one go): the
        /// copy lands without the landing tick a cast gets. A flag and not a parameter, so Add keeps its signature.</summary>
        [ThreadStatic] public static bool ZcHoldLandingTick;

        /// <summary>Set by WorldObject.CreateEnchantment around its Add (same thread, set and cleared in one go): the
        /// enchantment being added comes from a PROC or an item's own spell, not the player's hand cast.
        /// Creature.ZcStoreDotSnapshot reads it for the Crushing Blow bonus, which is the hand cast's only
        /// (CrushCritBonus.SpellFlag). A flag and not a parameter, like <see cref="ZcHoldLandingTick"/>, so Add keeps its
        /// signature. False for every other caller of Add (the Pandemic charm's spread copies are copies of a hand cast).</summary>
        [ThreadStatic] public static bool ZcDotFromProc;

        public virtual AddEnchantmentResult Add(Spell spell, WorldObject caster, WorldObject weapon, bool equip = false)
        {
            var result = new AddEnchantmentResult();

            // check for existing spell in this category
            var entries = GetEnchantments(spell.Category);

            if (caster is Player cursePlayer && Creature.IsDestructiveCurseSpell(spell.Id) && WorldObject is Creature cursed
                && cursed.ZcDebuffCompressed && ServerConfig.zc_curse_damage_cut.Value && cursed.IsImmuneToCurseCut())
                cursePlayer.NotifyCurseCutImmune(cursed);

            // LANDING TICK (owner 2026-10-13): a player's void DoT that is NEW on a Zone Control monster from this caster deals
            // one tick at once. A re-cast (refresh) deals none, and neither does a second level of the same DoT from the same
            // caster - or casting it again and again would be a direct-damage spell.
            var landingTick = spell.IsDamageOverTime && caster is Player && IsZcVoidHarmfulOnCompressed(spell)
                && ServerConfig.zc_dot_spell_math.Value && ServerConfig.zc_dot_landing_tick.Value && !ZcHoldLandingTick
                && !entries.Any(x => x.CasterObjectId == caster.Guid.Full);

            // if none, add new record
            if (entries.Count == 0)
            {
                var newEntry = BuildEntry(spell, caster, weapon, equip);
                newEntry.LayerId = 1;
                WorldObject.Biota.PropertiesEnchantmentRegistry.AddEnchantment(newEntry, WorldObject.BiotaDatabaseLock);
                WorldObject.ChangesDetected = true;
                if (landingTick) (WorldObject as Creature)?.ZcDotLandingTick(newEntry);

                result.Enchantment = newEntry;
                result.StackType = StackType.Initial;
                return result;
            }

            result.BuildStack(entries, spell, caster, equip, WorldObject);

            // handle cases:
            // surpassing: new spell is written to next layer
            // refreshing: - key by caster guid
            // surpassed:  - underpowered spell is written to next layer?

            // note that these cases are not exclusive,
            // consider case: strength 3 -> strength 6 -> strength 3
            // for the 2nd cast of strength 3, it would have 1 refresh and 1 surpassed
            // would 2nd cast of strength 3 refresh the 1st, but still be surpassed by 6?

            var refreshSpell = result.Refresh.Count > 0 ? result.RefreshCaster : null;

            if (refreshSpell == null)
            {
                var newEntry = BuildEntry(spell, caster, weapon, equip);
                newEntry.LayerId = result.NextLayerId;
                WorldObject.Biota.PropertiesEnchantmentRegistry.AddEnchantment(newEntry, WorldObject.BiotaDatabaseLock);
                if (landingTick) (WorldObject as Creature)?.ZcDotLandingTick(newEntry);

                result.Enchantment = newEntry;
            }
            else
            {
                // for multiple void casters casting the same DoT,
                // we might want to sort by StatModValue in GetEnchantments_TopLayer()
                // (on a T11+ monster the void stamp ranks them by the casters' void augs instead - see BuildEntry)

                // for the same void caster re-casting the same DoT on a T11+ monster, the value is rebuilt below (IsZcVoidHarmfulOnCompressed)

                var duration = spell.Duration;
                if (caster is Player player && (player.AugmentationIncreasedSpellDuration > 0 || (player.LuminanceAugmentSpellDurationCount ?? 0) > 0 || player.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) > 0) && spell.DotDuration == 0 && !spell.IsFellowshipSpell)
                {
                    duration *= 1.0f + (player.AugmentationIncreasedSpellDuration * 0.2f) + ((player.LuminanceAugmentSpellDurationCount ?? 0) * 0.05f)
                        + (player.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) * 0.2f);
                }
                // A void DoT re-cast on a T11+ monster REFRESHES since its entry carries the caster's void augs (BuildEntry) - before,
                // every re-cast surpassed with a fresh entry. So that refresh gives what a fresh cast would: the DoT duration augs
                // (BuildEntry's DotDuration branch) and the current damage per tick (a void DoT has nothing else baked into its
                // value). ONLY that case: every other refresh keeps its value and duration exactly as before (review 2026-10-04 -
                // a life DoT / HoT carries a life-aug bake that a rebuild from the raw spell would drop).
                else if (caster is Player dotPlayer && spell.DotDuration > 0 && IsZcVoidHarmfulOnCompressed(spell))
                {
                    duration *= 1.0f + (dotPlayer.AugmentationIncreasedSpellDuration * 0.2f) + ((dotPlayer.LuminanceAugmentSpellDurationCount ?? 0) * ServerConfig.void_dot_duration_aug_effect.Value)
                        + (dotPlayer.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) * 0.2f);
                }
                if (spell.IsDamageOverTime && caster != null && IsZcVoidHarmfulOnCompressed(spell))
                {
                    var heartbeatInterval = WorldObject.HeartbeatInterval ?? 5.0f;
                    var baseTick = heartbeatInterval != 5.0f ? spell.GetDamagePerTick((float)heartbeatInterval) : spell.StatModVal;
                    refreshSpell.StatModValue = caster.CalculateDotEnchantment_StatModValue(spell, WorldObject, weapon, baseTick);
                }

                // A bane / surge cast on an item, or a buff cast on another player, is stored with no aug stamp, so a recast by the
                // same caster refreshes this layer, as a zero-aug caster's always did (before, the caster's augs made every recast
                // "surpass" and add a layer: 1,000+ layers of one bane on one piece of armor). Take everything a fresh cast would
                // have now, value AND stamp: the value tracks the caster's current augs up or down (what the newest layer used to
                // give), and an old unstamped row of a spell that is stamped today (legacy data) picks up its stamp. Only the
                // unstamped Item / Creature case; every other refresh keeps its value exactly as before.
                if (AddEnchantmentResult.IsItemOrCreatureSchool(spell)
                    && !spell.IsDamageOverTime && refreshSpell.AugmentationLevelWhenCast == null)
                {
                    var fresh = BuildEntry(spell, caster, weapon, equip);
                    refreshSpell.StatModValue = fresh.StatModValue;
                    refreshSpell.AugmentationLevelWhenCast = fresh.AugmentationLevelWhenCast;
                    duration = fresh.Duration; // a fellowship buff gets no duration augs (BuildEntry), same as a fresh cast
                }

                var timeRemaining = refreshSpell.Duration + refreshSpell.StartTime;

                if (duration > timeRemaining)
                {
                    refreshSpell.StartTime = 0;
                    refreshSpell.Duration = duration;
                }

                result.Enchantment = refreshSpell;
            }
            WorldObject.ChangesDetected = true;

            // output message is from StackType,
            // which is the largest of the combined StackTypes

            return result;
        }

        /// <summary>A harmful void spell (DoT or curse) on a T11+ debuff-compressed monster - the one case whose stacking this
        /// branch changed (BuildEntry stamps the caster's void augs, so a re-cast refreshes instead of surpassing). Callers add
        /// their own DoT check.</summary>
        private bool IsZcVoidHarmfulOnCompressed(Spell spell)
            => spell.School == MagicSchool.VoidMagic && spell.IsHarmful && WorldObject is Creature target && target.ZcDebuffCompressed;

        /// <summary>
        /// Builds an enchantment registry entry from a spell ID
        /// </summary>
        private PropertiesEnchantmentRegistry BuildEntry(Spell spell, WorldObject caster = null, WorldObject weapon = null, bool equip = false)
        {
            var entry = new PropertiesEnchantmentRegistry
            {
                EnchantmentCategory = (uint)spell.MetaSpellType,
                SpellId = (int)spell.Id,
                SpellCategory = spell.Category,
                PowerLevel = spell.Power,
                CasterObjectId = caster?.Guid.Full ?? WorldObject.Guid.Full,
                DegradeModifier = spell.DegradeModifier,
                DegradeLimit = spell.DegradeLimit,
                StatModType = spell.StatModType,
                StatModKey = spell.StatModKey,
                StatModValue = spell.StatModVal,
            };

            if (caster is Creature)
            {
                entry.Duration = spell.Duration;

                if (caster is Player player && !spell.IsFellowshipSpell && (player.AugmentationIncreasedSpellDuration > 0 || (player.LuminanceAugmentSpellDurationCount ?? 0) > 0 || player.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) > 0) && spell.DotDuration == 0)
                {
                    entry.Duration *= 1.0f + (player.AugmentationIncreasedSpellDuration * 0.2f) + ((player.LuminanceAugmentSpellDurationCount ?? 0) * 0.05f)
                        + (player.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) * 0.2f);
                    //entry.Duration *= (caster as Player).LuminanceAugmentSpellDurationCount ?? 0 * 0.001f;
                }
                else if (caster is Player dotPlayer && (dotPlayer.AugmentationIncreasedSpellDuration > 0 || (dotPlayer.LuminanceAugmentSpellDurationCount ?? 0) > 0 || dotPlayer.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) > 0) && spell.DotDuration > 0)
                {
                    entry.Duration *= 1.0f + (dotPlayer.AugmentationIncreasedSpellDuration * 0.2f) + ((dotPlayer.LuminanceAugmentSpellDurationCount ?? 0) * ServerConfig.void_dot_duration_aug_effect.Value)
                        + (dotPlayer.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) * 0.2f);
                }
            }
            else
            {
                if (!equip)
                {
                    entry.Duration = spell.Duration;
                }
                else
                {
                    // enchantments from equipping items are active until the item is dequipped
                    entry.Duration = -1.0;
                    entry.StartTime = 0;
                }
            }
            //calculate luminance aug additions for statmod
            if (caster != null && caster is Creature)
            {
                ApplyCreatureCasterAugs(entry, spell, caster as Creature);
            }
            else
            {                
                // Handle ItemEnchantment spells on wielded items when caster is not a Creature
                // (e.g., spells cast from scrolls, gems, or other items)
                if (WorldObject.WielderId != null && spell.School == MagicSchool.ItemEnchantment && !equip)
                {
                    var wielder = WorldObject.CurrentLandblock?.GetObject(WorldObject.WielderId.Value) as Player;

                    if (wielder != null)
                    {
                        entry.AugmentationLevelWhenCast = wielder.EffectiveItemAugCount;
                    }
                }

                // Debuff compression (owner 2026-10-04): a vuln / Imperil cast BY an item counts like the wielder's cast - the
                // bonus on a T11+ monster ramps on the WIELDER's life augs (Creature.GetZcDebuffBonus reads this field).
                if (ProcDebuffAugLevel(spell, caster, WorldObject) is long procAugs)
                    entry.AugmentationLevelWhenCast = procAugs;
            }


            if (spell.IsDamageOverTime)
            {
                var heartbeatInterval = WorldObject.HeartbeatInterval ?? 5.0f;

                // scale StatModValue for HeartbeatIntervals other than the default 5s
                if (heartbeatInterval != 5.0f)
                {
                    entry.StatModValue = spell.GetDamagePerTick((float)heartbeatInterval);
                }

                // calculate runtime StatModValue for enchantment
                if (caster != null)
                {
                    entry.StatModValue = caster.CalculateDotEnchantment_StatModValue(spell, WorldObject, weapon, entry.StatModValue);
                }
                //Console.WriteLine($"enchantment_statModVal: {entry.StatModValue}");

                // owner 2026-10-04: DoTs on their own (faster) ticker when dot_tick_seconds < 5
                (WorldObject as Creature)?.EnsureDotTicker();
            }

            // handle equipment sets
            if (caster != null && caster.HasItemSet && caster.ItemSetContains(spell.Id))
            {
                entry.HasSpellSetId = true;
                entry.SpellSetId = (EquipmentSet)caster.EquipmentSetId;
            }

            return entry;
        }

        /// <summary>
        /// A creature caster's luminance aug bonus baked into a new enchantment entry (StatModValue + AugmentationLevelWhenCast),
        /// by school and stat - the body BuildEntry has always run. QB Deeds runs it too for its permanent surges, so they carry
        /// exactly what the player's own cast of the same spell would.
        /// </summary>
        public void ApplyCreatureCasterAugs(PropertiesEnchantmentRegistry entry, Spell spell, Creature player)
        {
            bool selfCastEligible = (spell.IsBeneficial && spell.IsSelfTargeted) || spell.IsHarmful;

            if (spell.School == MagicSchool.CreatureEnchantment && !spell.IsFellowshipSpell && spell.Id != 5753 && spell.IsBeneficial && spell.IsSelfTargeted)
            {
                entry.StatModValue += player.EffectiveCreatureAugCount;
                entry.AugmentationLevelWhenCast = player.EffectiveCreatureAugCount;
            }
            else if (spell.School == MagicSchool.CreatureEnchantment && spell.IsHarmful)
            {
                entry.StatModValue -= player.EffectiveCreatureAugCount;
                entry.AugmentationLevelWhenCast = player.EffectiveCreatureAugCount;
            }

            if (spell.School == MagicSchool.ItemEnchantment)
            {
                // Impen: StatModKey == 28, but exclude Brittlemail/Tattercoat spell IDs
                if (spell.StatModKey == 28)
                {
                    if (spell.Id == 1487 || spell.Id == 1488 || spell.Id == 1489 || spell.Id == 1490 ||
                        spell.Id == 1491 || spell.Id == 1492 || spell.Id == 4399 || spell.Id == 2100) // Brittlemail/Tattercoat
                    {
                        entry.StatModValue -= (player.EffectiveItemAugCount) * 1.00f;
                    }
                    else // Impen
                    {
                        entry.StatModValue += (player.EffectiveItemAugCount) * 1.00f;
                    }
                    // This is required for sorting in PropertiesEnchantmentRegistryExtensions.GetEnchantmentsTopLayerByStatModType()
                    // Otherwise, Impenetrability will not be prioritized over spells that arent affected by luminance augs
                    // Example: ShadowArmor from olthoi infused shadow armor has powerlevel 900 which overrides impen unless we set AugmentationLevelWhenCast
                    entry.AugmentationLevelWhenCast = player.EffectiveItemAugCount;
                }
                else if (spell.StatModKey == 360 && selfCastEligible) //blood drinker buffed
                {
                    entry.StatModValue += (player.EffectiveItemAugCount) * 0.5f;
                }
                else if (spell.StatModKey == 170 && selfCastEligible) //spirit drinker
                {
                    entry.StatModValue += (player.EffectiveItemAugCount) * 0.005f;
                }
                else if (spell.Name.Contains("Bane") || spell.StatModKey == 171
                    || spell.StatModKey == 318 || spell.StatModKey ==  317) //banes and surges
                {
                    entry.StatModValue += (player.EffectiveItemAugCount) * 0.01f;
                }
                // 168 = Heart Seeker (WeaponAuraOffense), 169 = Defender.
                //
                // INTENTIONAL - DO NOT "FIX" THE PRECEDENCE (owner ruling 2026-08-21).
                // This parses as `168 || (169 && selfCastEligible)`: Heart Seeker gets the
                // item-aug bonus UNCONDITIONALLY. That is load-bearing: melee attack skill
                // ~= skill x (1.2 + 0.001 x itemAugs) ~= 44-64k at endgame, and 200+ custom
                // mobs carry MeleeDefense 3k-99k tuned against exactly that scale (60k
                // Thrungi, 65k Sagittarii, 99.5k Warren mobs...). Adding parentheses drops
                // melee attack ~4.5x and makes all of that content unhittable - it is
                // melee-only-hittable BY this mechanism (casters have no aura equivalent
                // and bounce off those mobs' 50-100k MagicDefense by design).
                else if (spell.StatModKey == 168 || spell.StatModKey == 169 && selfCastEligible)
                {
                    entry.StatModValue += GetItemAugPercentageRating(player.EffectiveItemAugCount); //(player.EffectiveItemAugCount) * 0.01f;
                }
                else if (spell.StatModKey == 361 && selfCastEligible) //eg atlans alacrity
                {
                    entry.StatModValue -= (player.EffectiveItemAugCount) * 1.0f;
                }
                if (selfCastEligible)
                {
                    entry.AugmentationLevelWhenCast = player.EffectiveItemAugCount;
                }                    
            }
            // owner 2026-10-04: a void DoT's bonus on a T11+ monster ramps on the caster's VOID augs (Creature_DebuffCompression).
            // T11+ monster targets only - the stamp also drives stacking (AddEnchantmentResult), so retail / PvP keep retail stacking
            if (spell.School == MagicSchool.VoidMagic && spell.IsHarmful && WorldObject is Creature zcTarget && zcTarget.ZcDebuffCompressed)
                entry.AugmentationLevelWhenCast = player.EffectiveVoidAugCount;
            if (spell.School == MagicSchool.LifeMagic)
            {
                if (spell.IsBeneficial && spell.IsSelfTargeted) //buffs
                {
                    if (spell.StatModKey == 0) //armor -- single point
                    {
                        entry.StatModValue += (player.EffectiveLifeAugCount);
                    }
                    else if (spell.StatModKey == 64 || spell.StatModKey == 65 || spell.StatModKey == 66 //slash, pierce, bludge
                        || spell.StatModKey == 67 || spell.StatModKey == 68 || spell.StatModKey == 69 || spell.StatModKey == 70) //fire, cold, acid, electric
                    {
                        entry.StatModValue -= GetLifeAugProtectRating(player.EffectiveLifeAugCount);
                    }
                    else
                    {
                        entry.StatModValue += (player.EffectiveLifeAugCount) * 0.10f;
                    }                        
                }
                else if (spell.IsHarmful) //debuffs -- single point
                {
                    if (spell.StatModKey == 0)
                    {
                        entry.StatModValue -= (player.EffectiveLifeAugCount);
                    }
                    else if (spell.StatModKey == 64 || spell.StatModKey == 65 || spell.StatModKey == 66 //slash, pierce, bludge
                        || spell.StatModKey == 67 || spell.StatModKey == 68 || spell.StatModKey == 69 || spell.StatModKey == 70 //fire, cold, acid, electric
                        || spell.StatModKey == 312 || spell.StatModKey == 307 || spell.StatModKey == 318 || spell.StatModKey == 308 || spell.StatModKey == 317) //surge of regeneration
                    {
                        entry.StatModValue += (player.EffectiveLifeAugCount) * 0.01f;
                    }
                    else
                    {
                        entry.StatModValue -= (player.EffectiveLifeAugCount) * 0.10f;
                    }
                }
                entry.AugmentationLevelWhenCast = player.EffectiveLifeAugCount;
            }
        }

        // Implements diminishing returns using the formula (1.0 - (1.0 - r)^a)
        // TODO(Ruggan): once on the new calc unconditionally, remove the force_new_calc parameter.

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float GetLifeAugProtectRatingNew(long LifeAugAmt, Creature creature)
        {
            double r = Math.Clamp(
                creature?.GetProperty(PropertyFloat.LifeAugTuningConstantOverride) ?? ServerConfig.life_aug_prot_tuning_constant.Value,
                0.0,
                1.0);

            double max_bonus = Math.Clamp(
                creature?.GetProperty(PropertyFloat.LifeAugProtMaxBonusOverride) ?? ServerConfig.life_aug_prot_max_bonus.Value,
                0.0,
                1.0);

            return (float)Math.Clamp(
                max_bonus * (1.0 - Math.Pow(1.0 - r, LifeAugAmt)),
                0.0,
                1.0);

        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float GetLifeAugProtectRating(long LifeAugAmt)
        {
            // Beyond the last band every point adds the same 0.00001f, so the tail is closed-form.
            // This runs on damage-resistance checks via AugmentationLevelWhenCast, and charm-driven
            // effective counts are not bounded by the purchase caps - the loop must not scale with them.
            float bonus = 0;
            if (LifeAugAmt > 225)
            {
                bonus += (LifeAugAmt - 225) * 0.0000100f;
                LifeAugAmt = 225;
            }
            for (int x = 0; x < LifeAugAmt; x++)
            {
                if (x < 10)
                {
                    bonus += 0.01f;
                }
                else if (x < 30)
                {
                    bonus += 0.005f;
                }
                else if (x < 50)
                {
                    bonus += 0.0025f;
                }
                else if (x < 70)
                {
                    bonus += 0.00125f;
                }
                else if (x < 100)
                {
                    bonus += 0.000625f;
                }
                else if (x < 120)
                {
                    bonus += 0.000312f;
                }
                else if (x < 150)
                {
                    bonus += 0.000156f;
                }
                else if (x < 175)
                {
                    bonus += 0.000078f;
                }
                else if (x < 200)
                {
                    bonus += 0.000039f;
                }
                else if (x < 225)
                {
                    bonus += 0.0000195f;
                }
                else
                {
                    bonus += 0.0000100f;
                }
            }
            return bonus;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float GetItemAugPercentageRating(long itemAugAmt)
        {
            // Beyond the last band every point adds the same 0.00100f, so the tail is closed-form.
            float bonus = 0;
            if (itemAugAmt > 450)
            {
                bonus += (itemAugAmt - 450) * 0.00100f;
                itemAugAmt = 450;
            }
            for (int x = 0; x < itemAugAmt; x++)
            {
                if (x < 100)
                {
                    bonus += 0.01f;
                }
                else if (x < 150)
                {
                    bonus += 0.0075f;
                }
                else if (x < 200)
                {
                    bonus += 0.005625f;
                }
                else if (x < 250)
                {
                    bonus += 0.004218f;
                }
                else if (x < 300)
                {
                    bonus += 0.003164f;
                }
                else if (x < 350)
                {
                    bonus += 0.002373f;
                }
                else if (x < 400)
                {
                    bonus += 0.001779f;
                }
                else if (x < 450)
                {
                    bonus += 0.001334f;
                }
                else
                {
                    bonus += 0.00100f;
                }
            }
            return bonus;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float GetItemAugBloodDrinkerRating(long itemAugAmt,  WorldObject weapon)
        {
            if (weapon.W_WeaponType == WeaponType.TwoHanded) //TwoHanded
            {
                return itemAugAmt * 0.25f;
            }
            if (weapon.IsCleaving && weapon.W_AttackType == AttackType.MultiStrike) //Both cleave, multi
            {
                return itemAugAmt * 0.25f;
            }
            if (weapon.IsCleaving || weapon.W_AttackType == AttackType.MultiStrike) //Either cleave, multi
            {
                return itemAugAmt * 0.5f;
            }
            return itemAugAmt;
        }

        private static PropertiesEnchantmentRegistry CreateCooldownEnchantmentRegistry(int spellId, float durationSeconds, uint casterObjectId)
        {
            return new PropertiesEnchantmentRegistry
            {
                SpellId = spellId,
                SpellCategory = (SpellCategory)SpellCategory_Cooldown,
                HasSpellSetId = true,
                Duration = durationSeconds,
                CasterObjectId = casterObjectId,
                DegradeLimit = -666,
                StatModType = EnchantmentTypeFlags.Cooldown,
                EnchantmentCategory = (uint)EnchantmentMask.Cooldown,
                LayerId = 1      // cooldown at layer 1, any spells at layer 2?
            };
        }

        /// <summary>
        /// Adds a cooldown spell to the enchantment registry
        /// </summary>
        public virtual bool StartCooldown(WorldObject item)
        {
            var cooldownID = item.CooldownId;
            if (cooldownID == null)
                return false;

            var newEntry = CreateCooldownEnchantmentRegistry(
                (int)GetCooldownSpellID(cooldownID.Value),
                (float)(item.CooldownDuration ?? 0.0),
                item.Guid.Full);
            WorldObject.Biota.PropertiesEnchantmentRegistry.AddEnchantment(newEntry, WorldObject.BiotaDatabaseLock);
            WorldObject.ChangesDetected = true;

            Player.Session.Network.EnqueueSend(new GameEventMagicUpdateEnchantment(Player.Session, new Enchantment(Player, newEntry)));

            return true;
        }

        /// <summary>
        /// Like <see cref="StartCooldown"/> but with an explicit duration and caster guid (e.g. pet recall block on summoning device).
        /// Replaces an existing cooldown enchantment with the same spell id and caster.
        /// </summary>
        public bool StartOrRefreshItemCooldown(uint casterItemGuid, int sharedCooldownId, float durationSeconds)
        {
            if (Player?.Session == null || durationSeconds <= 0)
                return false;

            var spellId = (int)GetCooldownSpellID(sharedCooldownId);
            var existing = GetEnchantment((uint)spellId, casterItemGuid);
            if (existing != null)
                Remove(existing, sound: false);

            var newEntry = CreateCooldownEnchantmentRegistry(spellId, durationSeconds, casterItemGuid);
            WorldObject.Biota.PropertiesEnchantmentRegistry.AddEnchantment(newEntry, WorldObject.BiotaDatabaseLock);
            WorldObject.ChangesDetected = true;

            Player.Session.Network.EnqueueSend(new GameEventMagicUpdateEnchantment(Player.Session, new Enchantment(Player, newEntry)));
            return true;
        }

        /// <summary>
        /// Removes a spell from the enchantment registry, and
        /// sends the relevant network messages for spell removal
        /// </summary>
        public virtual void Remove(PropertiesEnchantmentRegistry entry, bool sound = true)
        {
            if (entry == null)
                return;

            var spellID = entry.SpellId;

            if (WorldObject.Biota.PropertiesEnchantmentRegistry.TryRemoveEnchantment(entry.SpellId, entry.CasterObjectId, WorldObject.BiotaDatabaseLock))
                WorldObject.ChangesDetected = true;

            if (Player != null)
            {
                var layer = (entry.SpellId == (uint)SpellId.Vitae) ? (ushort)0 : entry.LayerId; // this line is to force vitae to be layer 0 to match retail pcaps. We save it as layer 1 to make EF Core happy.
                Player.Session.Network.EnqueueSend(new GameEventMagicRemoveEnchantment(Player.Session, (ushort)entry.SpellId, layer));

                if (sound && entry.SpellCategory != (SpellCategory)SpellCategory_Cooldown)
                    Player.Session.Network.EnqueueSend(new GameMessageSound(Player.Guid, Sound.SpellExpire, 1.0f));
            }
            else
            {
                var ownerID = WorldObject.OwnerId ?? WorldObject.WielderId;

                if (ownerID != null)
                {
                    var owner = PlayerManager.GetOnlinePlayer((uint)ownerID);

                    if (owner != null)
                    {
                        var spell = new Spell(spellID);

                        owner.Session.Network.EnqueueSend(new GameMessageSystemChat($"The spell {spell.Name} on {WorldObject.Name} has expired.", ChatMessageType.Magic));

                        if (sound)
                            owner.Session.Network.EnqueueSend(new GameMessageSound(owner.Guid, Sound.SpellExpire, 1.0f));
                    }
                }
            }
        }

        /// <summary>
        /// Removes all enchantments except for vitae and item spells
        /// Called on player death
        /// </summary>
        public virtual void RemoveAllEnchantments()
        {
            // exclude cooldowns and enchantments from items
            var spellsToExclude = WorldObject.Biota.PropertiesEnchantmentRegistry.Clone(WorldObject.BiotaDatabaseLock).Where(i => i.Duration == -1 || i.SpellId > short.MaxValue).Select(i => i.SpellId);

            WorldObject.Biota.PropertiesEnchantmentRegistry.RemoveAllEnchantments(spellsToExclude, WorldObject.BiotaDatabaseLock);
            WorldObject.ChangesDetected = true;
        }

        /// <summary>
        /// Returns the vitae enchantment
        /// </summary>
        public PropertiesEnchantmentRegistry GetVitae()
        {
            return GetEnchantment((uint)SpellId.Vitae);
        }

        /// <summary>
        /// Returns the minimum vitae for a player level
        /// </summary>
        public float GetMinVitae(uint level)
        {
            var propVitae = 1.0 - ServerConfig.vitae_penalty_max.Value;

            var maxPenalty = (level - 1) * 3;
            if (maxPenalty < 1)
                maxPenalty = 1;

            var globalMax = 100 - (uint)Math.Round(propVitae * 100);
            if (maxPenalty > globalMax)
                maxPenalty = globalMax;

            var minVitae = (100 - maxPenalty) / 100.0f;
            if (minVitae < propVitae)
                minVitae = (float)propVitae;

            return minVitae;
        }

        /// <summary>
        /// Called on player death
        /// </summary>
        public virtual float UpdateVitae(int? vpAmt)
        {
            if (Player == null) return 0;
            PropertiesEnchantmentRegistry vitae;
            if (!HasVitae)
            {
                // TODO refactor this so it uses the existing Add() method.

                // add entry for new vitae
                var spell = new Spell(SpellId.Vitae);

                vitae = BuildEntry(spell);
                vitae.EnchantmentCategory = (uint)EnchantmentMask.Vitae;
                vitae.LayerId = 1; // This should be 0 but EF Core seems to be very unhappy with 0 as the layer id now that we're using layer as part of the composite key.
                if (vpAmt.HasValue)
                {
                    vitae.StatModValue = 1.0f - ((float)vpAmt.Value / 100);
                }
                else
                {
                    vitae.StatModValue = 1.0f - (float)ServerConfig.vitae_penalty.Value;
                
                }                               
                WorldObject.Biota.PropertiesEnchantmentRegistry.AddEnchantment(vitae, WorldObject.BiotaDatabaseLock);
                WorldObject.ChangesDetected = true;
            }
            else
            {
                // update existing vitae
                vitae = GetVitae();
                if (vpAmt.HasValue)
                {
                    vitae.StatModValue -= ((float)vpAmt.Value / 100);
                }
                else
                {
                    vitae.StatModValue -= (float)ServerConfig.vitae_penalty.Value;

                }
                WorldObject.ChangesDetected = true;
            }

            var minVitae = GetMinVitae((uint)Player.Level);

            if (vitae.StatModValue < minVitae)
                vitae.StatModValue = minVitae;
            if (vitae.StatModValue > 1.0f)
                vitae.StatModValue = 1.0f;

            return vitae.StatModValue;
        }

        /// <summary>
        /// Called when player crosses the VitaeCPPool threshold
        /// </summary>
        public virtual float ReduceVitae()
        {
            var vitae = GetVitae();
            vitae.StatModValue += 0.01f;

            if (vitae.StatModValue.EpsilonEquals(1.0f) || vitae.StatModValue > 1.0f)
                return 1.0f;

            return vitae.StatModValue;
        }

        /// <summary>
        /// Removes the vitae penalty for a player
        /// </summary>
        public void RemoveVitae()
        {
            if (Player == null)
                return;

            var vitae = GetVitae();

            Remove(vitae);
        }


        /// <summary>
        /// Silently removes a spell from the enchantment registry, and sends the relevant network message for dispel
        /// </summary>
        public virtual void Dispel(PropertiesEnchantmentRegistry entry)
        {
            if (entry == null)
                return;

            var spellID = entry.SpellId;

            if (WorldObject.Biota.PropertiesEnchantmentRegistry.TryRemoveEnchantment(entry.SpellId, entry.CasterObjectId, WorldObject.BiotaDatabaseLock))
                WorldObject.ChangesDetected = true;

            if (Player != null)
            {
                var spell = new Spell(entry.SpellId);
                if (Player.HasAutoRebuffCharm && CharmSettingsManager.AutoRebuff.Enabled && !spell.NotFound && spell.IsBeneficial && !Player.IsOwnRemoval)
                {
                    if (!Player.IsDispelMessageTriggered)
                    {
                        Player.IsDispelMessageTriggered = true;
                        Player.Session?.Network?.EnqueueSend(new GameMessageSystemChat("You have been dispelled! The Auto-Rebuff Charm will not auto-rebuff you until 3 minutes after your last dispel.", ChatMessageType.Broadcast));
                    }
                    Player.LastDispelTimestamp = Time.GetUnixTime();
                }
                Player.Session?.Network?.EnqueueSend(new GameEventMagicDispelEnchantment(Player.Session, (ushort)entry.SpellId, entry.LayerId));
            }
        }

        /// <summary>
        /// Silently removes multiple spells from the enchantment registry, and sends the relevent network messages for dispel
        /// </summary>
        public virtual void Dispel(List<PropertiesEnchantmentRegistry> entries)
        {
            if (entries == null || entries.Count == 0)
                return;

            foreach (var entry in entries)
            {
                if (WorldObject.Biota.PropertiesEnchantmentRegistry.TryRemoveEnchantment(entry.SpellId, entry.CasterObjectId, WorldObject.BiotaDatabaseLock))
                    WorldObject.ChangesDetected = true;
            }
            if (Player != null)
            {
                var removedBeneficial = entries.Any(e =>
                {
                    var spell = new Spell(e.SpellId);
                    return !spell.NotFound && spell.IsBeneficial;
                });

                if (Player.HasAutoRebuffCharm && CharmSettingsManager.AutoRebuff.Enabled && removedBeneficial && !Player.IsOwnRemoval)
                {
                    if (!Player.IsDispelMessageTriggered)
                    {
                        Player.IsDispelMessageTriggered = true;
                        Player.Session?.Network?.EnqueueSend(new GameMessageSystemChat("You have been dispelled! The Auto-Rebuff Charm will not auto-rebuff you until 3 minutes after your last dispel.", ChatMessageType.Broadcast));
                    }
                    Player.LastDispelTimestamp = Time.GetUnixTime();
                }
                Player.Session?.Network?.EnqueueSend(new GameEventMagicDispelMultipleEnchantments(Player.Session, entries));
            }
        }

        /// <summary>
        /// Removes all enchantments from the player on server, and sends network messages to silently dispel the enchantments
        /// </summary>
        public void DispelAllEnchantments()
        {
            var enchantments = WorldObject.Biota.PropertiesEnchantmentRegistry
                .Clone(WorldObject.BiotaDatabaseLock)
                .Where(e => e.Duration != -1) // Avoid indefinite enchantments (items, charms).
                .ToList();

            Dispel(enchantments);
        }

        /// <summary>
        /// Selects a list of spells to dispel
        /// </summary>
        /// <param name="spell">The dispel spell</param>
        public List<SpellEnchantment> SelectDispel(Spell spell)
        {
            // NOTE: in the default 16PY db,
            // there are a lot of dispels where the actual #s do not match up with the spell descriptions...
            // ie. the description will say it dispels 3-6 spells, and it will only dispel 2-4 etc.

            // dispel factors:
            // min_power - the minimum power level of spell to dispel (unused?)
            // max_power - the maximum power level of spell to dispel
            // power_variance - rng for power level, unused?
            // dispel_school - the magic school to dispel, 0 if all
            // align - type of spells to dispel: positive, negative, or all
            // number - the maximum # of spells to dispel
            // number_variance - number * number_variance = the minimum # of spells to dispel
            var minPower = spell.MinPower;
            var maxPower = spell.MaxPower;
            var powerVariance = spell.PowerVariance;
            var dispelSchool = spell.DispelSchool;
            var align = spell.Align;
            var number = spell.Number;
            var numberVariance = spell.NumberVariance;

            //var enchantments = GetEnchantments_TopLayer(WorldObject.Biota.GetEnchantments(WorldObject.BiotaDatabaseLock));
            var enchantments = WorldObject.Biota.PropertiesEnchantmentRegistry.Clone(WorldObject.BiotaDatabaseLock);

            var filtered = enchantments.Where(e => e.PowerLevel >= minPower && e.PowerLevel <= maxPower);

            // no dispel for enchantments from item sources (and vitae)
            filtered = filtered.Where(e => e.Duration != -1);

            // for dispelSchool and align,
            // we probably could do some calculations to figure out these values directly from the enchantments
            // but it would be far easier and more reliable to just do them through the spells
            // since dispels are not a time-critical function, this should still be fine
            var spells = new List<SpellEnchantment>();
            foreach (var filter in filtered)
            {
                var spellEnchantment = new SpellEnchantment(filter);

                if (!spellEnchantment.Spell.NotFound)
                    spells.Add(spellEnchantment);
            }

            var filterSpells = spells;
            if (dispelSchool != MagicSchool.None)
                filterSpells = filterSpells.Where(s => s.Spell != null && s.Spell.School == dispelSchool).ToList();

            if (align != DispelType.All)
            {
                if (align == DispelType.Positive)
                    filterSpells = filterSpells.Where(s => s.Spell != null && s.Spell.IsBeneficial).ToList();
                else if (align == DispelType.Negative)
                    filterSpells = filterSpells.Where(s => s.Spell != null && s.Spell.IsHarmful).ToList();
            }

            // dispel all
            if (number == -1)
                return filterSpells;

            // get number of spells to dispel
            var dispelNum = number;
            if (numberVariance != 1.0f)
            {
                var maxDispelNum = dispelNum;
                var minDispelNum = (int)Math.Round(dispelNum * (1.0f - numberVariance));

                // factor in rng variance
                dispelNum = ThreadSafeRandom.Next(minDispelNum, maxDispelNum);
            }

            // randomize the filtered spell list
            filterSpells.Shuffle();

            // select the required # of spells
            return filterSpells.Take(dispelNum).ToList();
        }


        /// <summary>
        /// Gets the VitalRate key for a CreatureVital
        /// </summary>
        public PropertyFloat GetVitalRateKey(CreatureVital vital)
        {
            return vital.Vital switch
            {
                PropertyAttribute2nd.MaxHealth => PropertyFloat.HealthRate,
                PropertyAttribute2nd.MaxStamina => PropertyFloat.StaminaRate,
                PropertyAttribute2nd.MaxMana => PropertyFloat.ManaRate,
                _ => 0,
            };
        }

        /// <summary>
        /// Gets the ArmorModVsType key for a DamageType
        /// </summary>
        public PropertyFloat GetImpenBaneKey(DamageType damageType)
        {
            return damageType switch
            {
                DamageType.Slash => PropertyFloat.ArmorModVsSlash,
                DamageType.Pierce => PropertyFloat.ArmorModVsPierce,
                DamageType.Bludgeon => PropertyFloat.ArmorModVsBludgeon,
                DamageType.Fire => PropertyFloat.ArmorModVsFire,
                DamageType.Cold => PropertyFloat.ArmorModVsCold,
                DamageType.Acid => PropertyFloat.ArmorModVsAcid,
                DamageType.Electric => PropertyFloat.ArmorModVsElectric,
                DamageType.Nether => PropertyFloat.ArmorModVsNether,
                _ => 0,
            };
        }

        /// <summary>
        /// Gets the resistance PropertyFloat for a DamageType
        /// </summary>
        public PropertyFloat GetResistanceKey(DamageType damageType)
        {
            return damageType switch
            {
                DamageType.Slash => PropertyFloat.ResistSlash,
                DamageType.Pierce => PropertyFloat.ResistPierce,
                DamageType.Bludgeon => PropertyFloat.ResistBludgeon,
                DamageType.Fire => PropertyFloat.ResistFire,
                DamageType.Cold => PropertyFloat.ResistCold,
                DamageType.Acid => PropertyFloat.ResistAcid,
                DamageType.Electric => PropertyFloat.ResistElectric,
                DamageType.Nether => PropertyFloat.ResistNether,
                _ => 0,
            };
        }

        // refactor me

        /// <summary>
        /// Returns the additive modifers to an attribute from enchantments
        /// </summary>
        public virtual int GetAttributeMod_Additive(PropertyAttribute attribute)
        {
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.Attribute | EnchantmentTypeFlags.Additive, (uint)attribute, true);

            var attributeMod = 0;
            foreach (var enchantment in enchantments)
                attributeMod += (int)enchantment.StatModValue;

            return attributeMod;
        }

        /// <summary>
        /// Returns the multiplicative modifiers to an attribute from enchantments
        /// </summary>
        public virtual float GetAttributeMod_Multiplier(PropertyAttribute attribute)
        {
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.Attribute | EnchantmentTypeFlags.Multiplicative, (uint)attribute, true);

            var multiplier = 1.0f;
            foreach (var enchantment in enchantments)
                multiplier *= enchantment.StatModValue;

            return multiplier;
        }

        /// <summary>
        /// Gets the additive modifiers to a vital / secondary attribute
        /// </summary>
        public virtual float GetVitalMod_Additives(CreatureVital vital)
        {
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.SecondAtt | EnchantmentTypeFlags.Additive, (uint)vital.Vital, true);

            // additive
            var modifier = 0.0f;
            foreach (var enchantment in enchantments)
                modifier += enchantment.StatModValue;

            return modifier;
        }

        /// <summary>
        /// Gets the multiplicative modifiers to a vital / secondary attribute
        /// </summary>
        public virtual float GetVitalMod_Multiplier(CreatureVital vital)
        {
            // multiplicatives (asheron's lesser benediction)
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.SecondAtt | EnchantmentTypeFlags.Multiplicative, (uint)vital.Vital, true);

            var multiplier = 1.0f;
            foreach (var enchantment in enchantments)
                multiplier *= enchantment.StatModValue;

            return multiplier;
        }

        /// <summary>
        /// Returns the additive bonus from XP enchantments, such as Augmented Understanding
        /// </summary>
        public virtual float GetXPBonus()
        {
            var enchantments = GetEnchantments(SpellCategory.TrinketXPRaising);

            // TODO: temporary code to handle both additive and multiplicative mods
            // should be additive in database, update when everything is in sync
            var modifier = 0.0f;

            foreach (var enchantment in enchantments.OrderByDescending(i => i.PowerLevel).Take(1))
            {
                if (enchantment.StatModType.HasFlag(EnchantmentTypeFlags.Multiplicative))
                    modifier += enchantment.StatModValue - 1.0f;
                else
                    modifier += enchantment.StatModValue;
            }
            return modifier;
        }

        /// <summary>
        /// Returns the additive modifiers to a skill from enchantments
        /// </summary>
        public virtual int GetSkillMod_Additives(Skill skill)
        {
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.Skill | EnchantmentTypeFlags.Additive, (uint)skill, true);

            var skillMod = 0;
            foreach (var enchantment in enchantments)
                skillMod += (int)enchantment.StatModValue;

            if (SkillHelper.DefenseSkills.Contains(skill))
                skillMod += GetDefenseDebuffMod();

            if (SkillHelper.AttackSkills.Contains(skill))
                skillMod += GetAttackDebuffMod();

            return skillMod;
        }

        /// <summary>
        /// Returns the multiplicative modifiers to a skill from enchantments
        /// </summary>
        public virtual float GetSkillMod_Multiplier(Skill skill)
        {
            // shroud spells
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.Skill | EnchantmentTypeFlags.Multiplicative, (uint)skill, true);

            var multiplier = 1.0f;
            foreach (var enchantment in enchantments)
                multiplier *= enchantment.StatModValue;

            return multiplier;
        }

        /// <summary>
        /// Returns the sum of the StatModValues for an EnchantmentTypeFlag
        /// </summary>
        public int GetModifier(EnchantmentTypeFlags type, bool? positive = null)
        {
            var enchantments = GetEnchantments_TopLayer(type);

            var modifier = 0;
            foreach (var enchantment in enchantments)
            {
                var statModVal = (int)enchantment.StatModValue;

                if (positive == null || positive.Value && statModVal > 0 || !positive.Value && statModVal < 0)
                {
                    modifier += statModVal;
                }
            }
            return modifier;
        }

        /// <summary>
        /// Returns the sum of the modifiers for a StatModKey
        /// </summary>
        public int GetAdditiveMod(PropertyInt statModKey)
        {
            List<PropertiesEnchantmentRegistry> enchantments = null;
                   
            enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.Additive, (uint)statModKey);

            var modifier = 0;
            foreach (var enchantment in enchantments.Where(e => (e.StatModType & EnchantmentTypeFlags.Skill) == 0))
            {
                modifier += (int)enchantment.StatModValue;
            }

            return modifier;
        }

        /// <summary>
        /// Returns the sum of the enchantment statmod values
        /// </summary>
        public float GetAdditiveMod(List<PropertiesEnchantmentRegistry> enchantments)
        {
            var modifier = 0.0f;
            foreach (var enchantment in enchantments)
                modifier += enchantment.StatModValue;

            return modifier;
        }

        public float GetAdditiveMod(PropertyFloat statModKey)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Additive;

            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)statModKey);

            var modifier = 0.0f;
            foreach (var enchantment in enchantments)
                modifier += enchantment.StatModValue;

            return modifier;
        }

        /// <summary>
        /// Returns the product of the modifiers for a StatModKey
        /// </summary>
        public float GetMultiplicativeMod(PropertyFloat statModKey)
        {
            var enchantments = GetEnchantments_TopLayer(EnchantmentTypeFlags.Multiplicative, (uint)statModKey);

            // multiplicative
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
                modifier *= enchantment.StatModValue;

            return modifier;
        }


        /// <summary>
        /// Returns the base armor modifier from enchantments
        /// </summary>
        public virtual int GetBodyArmorMod()
        {
            return GetModifier(EnchantmentTypeFlags.BodyArmorValue);
        }

        /// <summary>
        /// Returns either the positive body armor from life spells (ie. Armor Self)
        /// or the negative body armor (ie. Imperil)
        /// </summary>
        public virtual int GetBodyArmorMod(bool positive)
        {
            return GetModifier(EnchantmentTypeFlags.BodyArmorValue, positive);
        }

        /// <summary>
        /// Gets the resistance modifier for a damage type
        /// </summary>
        public virtual float GetResistanceMod(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var resistance = GetResistanceKey(damageType);
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)resistance);

            // multiplicative
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
                modifier *= enchantment.StatModValue;

            return modifier;
        }

        /// <summary>
        /// Gets the resistance modifier for a damage type
        /// </summary>
        public virtual float GetProtectionResistanceMod(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var resistance = GetResistanceKey(damageType);
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)resistance);

            // multiplicative
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
            {
                if (enchantment.StatModValue < 1.0f)
                    modifier *= enchantment.StatModValue;
            }

            // Don't allow a negative modifier (this will flip the damage sign, causing unintended behavior).
            return Math.Max(modifier, 0f);
        }


        /// <summary>
        /// Gets the resistance modifier for a damage type
        /// </summary>
        public virtual float GetProtectionResistanceModNew(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var resistance = GetResistanceKey(damageType);
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)resistance);

            // multiplicative
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
            {
                // TODO(Ruggan): Remove and merge into the normal calc once rolled out.
                // For now, we just calculate the new value by backing out the old bonus and adding back in the new one.
                // This is a little hacky, but it avoids the need to save a new field to the database, prevents devs/players
                // from needing to rebuff to see the changes, and still gives us hot-swapping. Eventually, this should get
                // cleaned up by getting rid of the "StatModValueNew" variable and setting "StatModValue" directly using
                // the new life curve. Since a caching layer wraps this layer in all prod use, this calculation is only
                // done once at the time of first need - future reads are pulled from the cache.
                var StatModValueNew = enchantment.StatModValue
                    + GetLifeAugProtectRating(enchantment.AugmentationLevelWhenCast ?? 0)
                    - GetLifeAugProtectRatingNew(enchantment.AugmentationLevelWhenCast ?? 0, WorldObject as Creature);
                if (StatModValueNew < 1.0f)
                    modifier *= StatModValueNew;
            }

            // Don't allow a negative modifier (this will flip the damage sign, causing unintended behavior).
            return Math.Max(modifier, 0f);
        }


        /// <summary>
        /// Gets the resistance modifier for a damage type
        /// </summary>
        public virtual float GetVulnerabilityResistanceMod(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var resistance = GetResistanceKey(damageType);
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)resistance);

            // multiplicative
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
            {
                if (enchantment.StatModValue > 1.0f)
                    modifier *= enchantment.StatModValue;
            }

            return modifier;
        }

        /// <summary>
        /// Debuff compression (2026-10-04): the aug level a harmful Life spell cast BY AN ITEM carries - its wielder's life augs -
        /// or null. Most procs never get here: a weapon / jewelry proc is cast through the wielder (TryProcItem ->
        /// TryCastSpell -> CreateEnchantment with the player as caster), and the Creature branch of BuildEntry stamps the life
        /// augs itself. This covers an item that is ITSELF the caster (a gem-class item). T11+ debuff-compressed monster targets
        /// ONLY: the value also drives stacking (AddEnchantmentResult.BuildStack reads this same rule, so a repeat cast REFRESHES
        /// instead of surpassing), and retail / PvP targets keep retail stacking (review 2026-10-04).
        /// </summary>
        internal static long? ProcDebuffAugLevel(Spell spell, WorldObject caster, WorldObject target)
            => caster != null && !(caster is Creature) && spell.School == MagicSchool.LifeMagic && spell.IsHarmful
               && caster.Wielder is Creature wielder && target is Creature t && t.ZcDebuffCompressed
                ? wielder.EffectiveLifeAugCount : null;

        /// <summary>Debuff compression (2026-10-04): the top-layer VULN entries (above 1.0) on this resistance - the same ones
        /// GetVulnerabilityResistanceMod multiplies - so the bonus can read each one's spell and caster life augs.</summary>
        public List<PropertiesEnchantmentRegistry> GetVulnerabilityEntries(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            return GetEnchantments_TopLayer(typeFlags, (uint)GetResistanceKey(damageType)).Where(e => e.StatModValue > 1.0f).ToList();
        }

        /// <summary>Debuff compression (2026-10-04): the top-layer NEGATIVE body-armor entries (Imperil).</summary>
        public List<PropertiesEnchantmentRegistry> GetImperilEntries()
        {
            return GetEnchantments_TopLayer(EnchantmentTypeFlags.BodyArmorValue).Where(e => e.StatModValue < 0).ToList();
        }

        /// <summary>
        /// Gets the regeneration modifier for a vital type
        /// (regeneration / rejuvenation / mana renewal)
        /// </summary>
        public virtual float GetRegenerationMod(CreatureVital vital)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var vitalKey = GetVitalRateKey(vital);
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)vitalKey);

            // multiplicative
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
                modifier *= enchantment.StatModValue;

            return modifier;
        }

        /// <summary>
        /// Regen mod with specific spell ids excluded BEFORE top-layer selection (a retail regen buff underneath
        /// an excluded one still applies). Zone Control Suppression (Prodigal block) calls this per vital tick.
        /// DELIBERATELY non-virtual and uncached: EnchantmentManagerWithCaching's regen cache only invalidates on
        /// enchantment change, not movement, so a cached zone-dependent value would go stale at zone borders.
        /// </summary>
        public float GetRegenerationMod(CreatureVital vital, HashSet<int> excludeSpellIds)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var vitalKey = GetVitalRateKey(vital);
            var enchantments = WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentsTopLayerByStatModType(
                typeFlags, (uint)vitalKey, WorldObject.BiotaDatabaseLock, SpellSet.SetSpells, excludeSpellIds);

            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
                modifier *= enchantment.StatModValue;

            return modifier;
        }


        /// <summary>
        /// Returns the weapon damage bonus, ie. Blood Drinker
        /// </summary>
        public virtual int GetDamageBonus()
        {
            var damageMod = GetAdditiveMod(PropertyInt.Damage);
            var auraDamageMod = GetAdditiveMod(PropertyInt.WeaponAuraDamage);

            // there is an unfortunate situation in the spell db,
            // where blood drinker 1-7 are defined as PropertyInt.Damage
            // (possibly from also being cast as direct item spells elsewhere?)
            // and blood drinker 8 is properly defined as aura...

            /*if (WorldObject is Creature && auraDamageMod != 0)
                return auraDamageMod;
            else
                return damageMod;*/

            return auraDamageMod + damageMod;
        }

        /// <summary>
        /// Returns the DamageMod for bow / crossbow
        /// </summary>
        public virtual float GetDamageMod()
        {
            return GetAdditiveMod(PropertyFloat.DamageMod);
        }

        /// <summary>
        /// Returns the attack skill modifier, ie. Heart Seeker
        /// </summary>
        public virtual float GetAttackMod()
        {
            var offenseMod = GetAdditiveMod(PropertyFloat.WeaponOffense);
            var auraOffenseMod = GetAdditiveMod(PropertyFloat.WeaponAuraOffense);

            /*if (WorldObject is Creature && auraOffenseMod != 0)
                return auraOffenseMod;
            else
                return offenseMod;*/

            return auraOffenseMod + offenseMod;
        }

        /// <summary>
        /// Returns the weapon speed modifier, ie. Swift Killer
        /// </summary>
        public virtual int GetWeaponSpeedMod()
        {
            var speedMod = GetAdditiveMod(PropertyInt.WeaponTime);
            var auraSpeedMod = GetAdditiveMod(PropertyInt.WeaponAuraSpeed);

            /*if (WorldObject is Creature && auraSpeedMod != 0)
                return auraSpeedMod;
            else
                return speedMod;*/

            return auraSpeedMod + speedMod;
        }

        /// <summary>
        /// Returns the defense skill modifier, ie. Defender
        /// </summary>
        public virtual float GetDefenseMod()
        {
            var defenseMod = GetAdditiveMod(PropertyFloat.WeaponDefense);
            var auraDefenseMod = GetAdditiveMod(PropertyFloat.WeaponAuraDefense);

            /*if (WorldObject is Creature && auraDefenseMod != 0)
                return auraDefenseMod;
            else
                return defenseMod;*/

            return auraDefenseMod + defenseMod;
        }

        /// <summary>
        /// Returns the mana conversion bonus modifier, ie. Hermetic Link / Void
        /// </summary>
        public virtual float GetManaConvMod()
        {
            var manaConvMod = GetMultiplicativeMod(PropertyFloat.ManaConversionMod);
            var manaConvAuraMod = GetMultiplicativeMod(PropertyFloat.WeaponAuraManaConv);

            /*if (WorldObject is Creature && manaConvAuraMod != 1.0f)
                return manaConvAuraMod;
            else
                return manaConvMod;*/

            return manaConvAuraMod * manaConvMod;
        }

        /// <summary>
        /// Returns the elemental damage bonus modifier, ie. Spirit Drinker / Loather
        /// </summary>
        public virtual float GetElementalDamageMod()
        {
            var elementalDamageMod = GetAdditiveMod(PropertyFloat.ElementalDamageMod);
            var elementalDamageAuraMod = GetAdditiveMod(PropertyFloat.WeaponAuraElemental);

            /*if (WorldObject is Creature && elementalDamageAuraMod != 0)
                return elementalDamageAuraMod;
            else
                return elementalDamageMod;*/

            return elementalDamageAuraMod + elementalDamageMod;
        }

        /// <summary>
        /// Returns the weapon damage variance modifier
        /// </summary>
        public virtual float GetVarianceMod()
        {
            return GetMultiplicativeMod(PropertyFloat.DamageVariance);
        }

        // ─────────────────────────────────────────────────────────────────────────────────────────────────────
        // Zone Control aug curves (owner 2026-10-02, ZoneAugCurves_Plan): the same totals with the cast-time
        // luminance-aug parts taken back OUT - a tier with aug_curves on applies its own curves instead.
        // ─────────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The protection multiplier for a damage type at each spell's BASE strength: the life-aug bonus a
        /// self-cast protection got at cast (GetLifeAugProtectRating(AugmentationLevelWhenCast)) added back.</summary>
        public float GetProtectionResistanceModNoAugs(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Multiplicative;
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)GetResistanceKey(damageType));
            var modifier = 1.0f;
            foreach (var enchantment in enchantments)
            {
                var value = enchantment.StatModValue;
                if (value < 1.0f && (enchantment.AugmentationLevelWhenCast ?? 0) > 0 && GotLifeAugBonus(enchantment))
                    value += GetLifeAugProtectRating(enchantment.AugmentationLevelWhenCast.Value);
                if (value < 1.0f)
                    modifier *= value;
            }
            return Math.Max(modifier, 0f);
        }

        /// <summary>Impenetrability etc. without the +1 armor level per item aug a self-cast buff got.</summary>
        public int GetArmorModNoAugs()
        {
            var modifier = 0;
            foreach (var enchantment in GetEnchantments_TopLayer(EnchantmentTypeFlags.Additive, (uint)PropertyInt.ArmorLevel)
                         .Where(e => (e.StatModType & EnchantmentTypeFlags.Skill) == 0))
            {
                var value = enchantment.StatModValue;
                if (value > 0 && (enchantment.AugmentationLevelWhenCast ?? 0) > 0)
                    value = Math.Max(0f, value - enchantment.AugmentationLevelWhenCast.Value);
                modifier += (int)value;
            }
            return modifier;
        }

        /// <summary>Banes without the +0.01 per item aug a self-cast bane got.</summary>
        public float GetArmorModVsTypeNoAugs(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Additive;
            var modifier = 0.0f;
            foreach (var enchantment in GetEnchantments_TopLayer(typeFlags, (uint)GetImpenBaneKey(damageType)))
            {
                var value = enchantment.StatModValue;
                if (value > 0 && (enchantment.AugmentationLevelWhenCast ?? 0) > 0)
                    value = Math.Max(0f, value - enchantment.AugmentationLevelWhenCast.Value * 0.01f);
                modifier += value;
            }
            return modifier;
        }

        /// <summary>Armor Self etc. without the +1 per life aug a self-cast buff got (debuffs stay as they are).</summary>
        public int GetBodyArmorModNoAugs()
        {
            var modifier = 0;
            foreach (var enchantment in GetEnchantments_TopLayer(EnchantmentTypeFlags.BodyArmorValue))
            {
                var value = enchantment.StatModValue;
                if (value > 0 && (enchantment.AugmentationLevelWhenCast ?? 0) > 0 && GotLifeAugBonus(enchantment))
                    value = Math.Max(0f, value - enchantment.AugmentationLevelWhenCast.Value);
                modifier += (int)value;
            }
            return modifier;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> SelfBuffSpells = new();

        /// <summary>BuildEntry stamps a Life spell's entry with the caster's life augs every time, but ADDS the aug bonus to its
        /// value only for a beneficial self-targeted buff - an "Other" buff from another player carries the stamp without the
        /// bonus, so there is nothing to back out (review 2026-10-04: Armor Other was erased, Protection Other weakened).</summary>
        private static bool GotLifeAugBonus(PropertiesEnchantmentRegistry e)
            => SelfBuffSpells.GetOrAdd(e.SpellId, id =>
            {
                var spell = new Spell((uint)id);
                return !spell.NotFound && spell.IsBeneficial && spell.IsSelfTargeted;
            });

        /// <summary>
        /// Returns the additive armor level modifier, ie. Impenetrability
        /// </summary>
        public virtual int GetArmorMod()
        {
            return GetAdditiveMod(PropertyInt.ArmorLevel);
        }

        /// <summary>
        /// Gets the additive armor level vs type modifier, ie. banes
        /// </summary>
        public virtual float GetArmorModVsType(DamageType damageType)
        {
            var typeFlags = EnchantmentTypeFlags.Float | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Additive;
            var key = GetImpenBaneKey(damageType);
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)key);

            // additive
            var modifier = 0.0f;
            foreach (var enchantment in enchantments)
                modifier += enchantment.StatModValue;

            return modifier;
        }

        /// <summary>
        /// Returns the defense skill debuffs for Dirty Fighting
        /// </summary>
        public int GetDefenseDebuffMod()
        {
            var typeFlags = EnchantmentTypeFlags.Skill | EnchantmentTypeFlags.Additive | EnchantmentTypeFlags.DefenseSkills;
            var enchantments = GetEnchantments_TopLayer(typeFlags, 0);

            // additive
            return (int)Math.Round(GetAdditiveMod(enchantments));
        }

        /// <summary>
        /// Returns the attack skill debuffs for Dirty Fighting
        /// </summary>
        public int GetAttackDebuffMod()
        {
            var typeFlags = EnchantmentTypeFlags.Skill | EnchantmentTypeFlags.Additive | EnchantmentTypeFlags.AttackSkills;
            var enchantments = GetEnchantments_TopLayer(typeFlags, 0);

            // additive
            return (int)Math.Round(GetAdditiveMod(enchantments));
        }

        /// <summary>
        /// Returns the ResistLockpick enchantment additives, ie. Strengthen/Weaken Lock
        /// </summary>
        /// <returns></returns>
        public virtual int GetResistLockpick()
        {
            return GetAdditiveMod(PropertyInt.ResistLockpick);
        }


        /// <summary>
        /// Returns a rating enchantment modifier
        /// </summary>
        /// <param name="property">The rating to return an enchantment modifier</param>
        public virtual int GetRating(PropertyInt property)
        {
            var typeFlags = EnchantmentTypeFlags.Int | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Additive;
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)property);

            return (int)Math.Round(GetAdditiveMod(enchantments));
        }

        public virtual int GetNetherDotDamageRating()
        {
            var type = EnchantmentTypeFlags.Int | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Additive;
            var netherDots = GetEnchantments_TopLayer(type, (uint)PropertyInt.NetherOverTime);

            // this function produces a similar value to the original ACE function,
            // but is using the actual retail calculation method
            var totalBaseDamage = 0.0f;
            foreach (var netherDot in netherDots)
            {
                // normally we could just use netherDot.StatModValue here,
                // but in case WorldObject has a non-default HeartbeatInterval,
                // we want this value to still be based on the damage per default heartbeat interval
                totalBaseDamage += GetDamagePerTick(netherDot, 5.0);
            }
            var rating = (int)Math.Round(totalBaseDamage / 8.0f);   // thanks to Xenocide for this formula!
            //Console.WriteLine($"{WorldObject.Name}.NetherDotDamageRating: {rating}");
            long maxVoidRating = ServerConfig.max_nether_dot_damage_rating.Value;
            if (rating > maxVoidRating)
                rating = (int)maxVoidRating;
            return rating;
        }

        /// <summary>
        ///  Returns the damage over time (DoT) enchantment mod
        /// </summary>
        public float GetDamageOverTimeMod()
        {
            var typeFlags = EnchantmentTypeFlags.Int | EnchantmentTypeFlags.SingleStat | EnchantmentTypeFlags.Additive;
            var enchantments = GetEnchantments_TopLayer(typeFlags, (uint)PropertyInt.DamageOverTime);

            // additive float
            return GetAdditiveMod(enchantments);
        }

        public static ushort SpellCategory_Cooldown = 0x8000;

        /// <summary>
        /// Adds 0x8000 to the sharedCooldownID
        /// </summary>
        public uint GetCooldownSpellID(int sharedCooldownID)
        {
            return (uint)(SpellCategory_Cooldown | sharedCooldownID);
        }

        /// <summary>
        /// Returns the seconds until this item's cooldown expires
        /// </summary>
        public float GetCooldown(int sharedCooldownID)
        {
            var cooldownSpellID = GetCooldownSpellID(sharedCooldownID);

            var cooldown = GetEnchantment(cooldownSpellID);

            if (cooldown != null)
                return (float)(cooldown.Duration - Math.Abs(cooldown.StartTime));
            else
                return 0.0f;
        }

        /// <summary>
        /// Returns TRUE if this item can be activated at this time
        /// </summary>
        public bool CheckCooldown(int? sharedCooldownID)
        {
            if (sharedCooldownID == null)
                return true;

            return GetCooldown(sharedCooldownID.Value) == 0.0f;
        }

        /// <summary>
        /// Called every ~5 seconds for active object
        /// </summary>
        public void HeartBeat(double heartbeatInterval)
        {
            var topLayerEnchantments = WorldObject.Biota.PropertiesEnchantmentRegistry.GetEnchantmentsTopLayer(WorldObject.BiotaDatabaseLock, SpellSet.SetSpells);

            // a T11+ monster on the DoT ticker (dot_tick_seconds < 5) takes its damage ticks there; heals over time stay here.
            // Starting it from here covers DoTs that never went through BuildEntry (loaded, refreshed, setting changed).
            var creature = WorldObject as Creature;
            var onTicker = creature != null && creature.UsesDotTicker;
            HeartBeat_DamageOverTime(topLayerEnchantments, includeDamage: !onTicker);
            if (onTicker && Creature.HasDamageDot(topLayerEnchantments))
                creature.EnsureDotTickerOnOwnThread();

            var expired = WorldObject.Biota.PropertiesEnchantmentRegistry.HeartBeatEnchantmentsAndReturnExpired(heartbeatInterval, WorldObject.BiotaDatabaseLock);

            // The elapsed time lives in each enchantment's StartTime, which the heartbeat lowers without raising ChangesDetected. A
            // persisted non-creature (a ground item, a chest) would otherwise reload with the time that elapsed since its last
            // other change given back, now that a bulk save no longer leaves every once-dirtied object flagged for good.
            // Skipped for what a player carries or wears and for enchantments that never run out (their StartTime does not matter).
            // The player save writes only items already marked changed, so a carried item's elapsed spell time is saved only when
            // something else marks the item (as before this change); flagging every buffed piece here would rewrite all of a player's
            // gear on each player save.
            if (WorldObject is not Creature && !IsHeldByPlayer(WorldObject) && HasTimedEnchantment())
                WorldObject.ChangesDetected = true;

            foreach (var enchantment in expired)
                Remove(enchantment);
        }

        private static bool IsHeldByPlayer(WorldObject wo)
        {
            if (wo.Wielder is Player)
                return true;

            // the item itself, or the pack it sits in, may be the player's
            var holder = wo.Container;
            for (var depth = 0; holder != null && depth < 4; depth++)
            {
                if (holder is Player)
                    return true;
                holder = holder.Container;
            }

            return false;
        }

        private bool HasTimedEnchantment()
        {
            var registry = WorldObject.Biota.PropertiesEnchantmentRegistry;
            if (registry == null)
                return false;

            WorldObject.BiotaDatabaseLock.EnterReadLock();
            try
            {
                foreach (var enchantment in registry)
                    if (enchantment.Duration >= 0)
                        return true;

                return false;
            }
            finally
            {
                WorldObject.BiotaDatabaseLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Applies damage from DoTs every ~5 seconds
        /// </summary>
        /// <param name="enchantments">A list of active enchantments at the top layers</param>
        public void HeartBeat_DamageOverTime(List<PropertiesEnchantmentRegistry> enchantments, bool includeDamage = true, bool includeHeals = true, float tickScale = 1f)
        {
            if (includeDamage && WorldObject is Creature voidTarget)
                enchantments = IndependentVoidDots.Select(voidTarget, enchantments);
            var dots = new List<PropertiesEnchantmentRegistry>();
            var netherDots = new List<PropertiesEnchantmentRegistry>();
            var aetheriaDots = new List<PropertiesEnchantmentRegistry>();
            var heals = new List<PropertiesEnchantmentRegistry>();

            foreach (var enchantment in enchantments)
            {
                // combine DoTs from multiple sources
                if (enchantment.StatModKey == (int)PropertyInt.DamageOverTime)
                {
                    if (enchantment.SpellCategory == SpellCategory.AetheriaProcDamageOverTimeRaising)
                        aetheriaDots.Add(enchantment);
                    else
                        dots.Add(enchantment);
                }
                else if (enchantment.StatModKey == (int)PropertyInt.NetherOverTime)
                    netherDots.Add(enchantment);

                else if (enchantment.StatModKey == (int)PropertyInt.HealOverTime)
                    heals.Add(enchantment);
            }

            // apply damage over time (DoTs)
            if (includeDamage && dots.Count > 0)
                ApplyDamageTick(dots, DamageType.Undef, false, tickScale);

            if (includeDamage && netherDots.Count > 0)
                ApplyDamageTick(netherDots, DamageType.Nether, false, tickScale);

            if (includeDamage && aetheriaDots.Count > 0)
                ApplyDamageTick(aetheriaDots, DamageType.Undef, true, tickScale);

            // apply healing over time (HoTs)
            if (includeHeals && heals.Count > 0)
                ApplyHealingTick(heals);
        }

        public void ApplyHealingTick(List<PropertiesEnchantmentRegistry> enchantments)
        {
            var creature = WorldObject as Creature;
            if (creature == null || creature.IsDead) return;

            // get the total tick amount
            var tickAmountTotal = 0.0f;
            foreach (var enchantment in enchantments)
            {
                //var totalAmount = enchantment.StatModValue;
                //var totalTicks = GetNumTicks(enchantment);
                var tickAmount = enchantment.StatModValue;

                tickAmountTotal += tickAmount;
            }

            // apply healing ratings?
            tickAmountTotal *= creature.GetHealingRatingMod();

            // do healing
            var healAmount = creature.UpdateVitalDelta(creature.Health, (int)Math.Round(tickAmountTotal));
            creature.DamageHistory.OnHeal((uint)healAmount);

            // 0-point ticks (full HP) are pure spam - say nothing (owner 2026-08-23)
            if (healAmount > 0 && creature is Player player)
                player.SendMessage($"You receive {healAmount} points of periodic healing.", ServerConfig.aetheria_heal_color.Value ? ChatMessageType.Broadcast : ChatMessageType.Combat);
        }

        /// <summary>
        /// Applies 1 tick of damage from a DoT spell
        /// </summary>
        /// <param name="enchantments">The damage over time (DoT) spells</param>
        public void ApplyDamageTick(List<PropertiesEnchantmentRegistry> enchantments, DamageType damageType, bool aetheria = false, float tickScale = 1f, bool landing = false)
        {
            var creature = WorldObject as Creature;
            if (creature == null || creature.IsDead) return;

            bool isDead = false;
            var damagers = new Dictionary<WorldObject, float>();
            var fractureBefore = creature.Health.Current;
            var fractureContributions = new Dictionary<WorldObject, ulong>();
            var fractureBatch = enchantments.Count > 0 && enchantments.All(e => Creature.IsVoidDotSpell((uint)e.SpellId));

            var targetPlayer = WorldObject as Player;

            // DAMAGE TAKEN multiplier (owner 2026-10-05): every DoT tick on a Zone Control monster - the same for each tick below
            var dotTakenMult = targetPlayer == null ? ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(creature) : 1f;
            // ... and a PLAYER's void DoT also takes the void setting (per attack type, owner 2026-10-12)
            var voidTakenMult = targetPlayer == null ? ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(creature,
                ACE.Server.Managers.ZoneControl.ZoneControlManager.ZcAttackKind.Void) : 1f;

            // [PetTrace] one record per tick; the parts list is only built when the trace is on.
            var traceParts = PetTrace.Enabled ? new List<PetTrace.DotPart>() : null;
            var traceBefore = traceParts != null ? (creature.Health?.Current ?? 0) : 0u;

            // PANDEMIC charm: the marked DoTs that ticked here (never on the landing tick), spread after the damage
            List<(PropertiesEnchantmentRegistry Entry, Player Caster, Creature.ZcDotSnapshot Snap)> pandemic = null;
            // ... and the marked DoTs the leash takes off this monster (caster gone, or this monster off the caster's radar)
            List<PropertiesEnchantmentRegistry> leashed = null;

            // nearby health: the health reports DamageHistory.Add makes below come BEFORE this tick's damage lands - hold them;
            // NearbyHealthAfterDamageOverTime reports once, after it (review 2026-10-20)
            creature.NearbyHealthDotTickBegin();

            // get the total tick amount
            var tickAmountTotal = 0.0f;
            foreach (var enchantment in enchantments)
            {
                //var totalAmount = enchantment.StatModValue;
                //var totalTicks = GetNumTicks(enchantment);
                var tickAmount = enchantment.StatModValue * tickScale;   // tickScale < 1 on the faster DoT ticker (dot_tick_seconds)
                var traceBase = tickAmount;

                // run tick amount through damage calculation functions?
                // it appears retail might have done an initial damage calc,
                // and then applied that to the enchantment StatModVal beforehand
                // for each damage tick, this pre-calc would then be multiplied
                // against the realtime resistances

                var damager = WorldObject.CurrentLandblock?.GetObject(enchantment.CasterObjectId);
                if (damager == null)
                {
                    //Console.WriteLine($"{WorldObject.Name}.ApplyDamageTick() - couldn't find damager {enchantment.CasterObjectId:X8}");
                    // PANDEMIC leash: a marked DoT whose caster is not even in this or a neighbouring landblock is off the radar
                    if (!landing && creature.ZcDotSnapshotFor(enchantment)?.PandemicLevel > 0 && creature.ZcPandemicLeashClears(null, null))
                        (leashed ??= new List<PropertiesEnchantmentRegistry>()).Add(enchantment);
                    continue;
                }

                // the ticks are summed and applied with no source, so a caster the target refuses (OnlyCombatPetsCanDamage)
                // has to be dropped here
                if (!creature.CanBeDamagedBy(damager))
                    continue;

                var resistanceMod = creature.GetResistanceMod(damageType, damager, null);

                // Spell Armor (owner 2026-10-04): a player's DoT on a T11+ monster (Creature_SpellArmor.cs). The tick cannot tell a
                // proc'd DoT from a cast one, so both are cut.
                // NETHER DoTs (owner 2026-10-04): a PLAYER's DoT on a T11+ monster - DOT ARMOR replaces Spell Armor here and the
                // Damage Resist / DoT Resist / nether resist ratings below (together they cut the tick to ~0.01 pct)
                var zcDotTick = creature.ZcDebuffCompressed && damager is Player && targetPlayer == null && !(creature is CombatPet);
                resistanceMod *= zcDotTick ? creature.GetZcDotArmorMod((uint)enchantment.SpellId) : creature.GetZcSpellArmorMod(damager);

                var sourcePlayer = damager as Player;

                if (sourcePlayer != null && targetPlayer != null)
                {
                    // if a PKType with Enduring Enchantment has died, ensure they don't continue to take DoT from PK sources
                    if (!targetPlayer.IsPKType)
                        continue;

                    // void spell projectile direct damage was modified to apply this pvp modifier *on top of* the player's natural resistance to nether,
                    // which supposedly brings the direct damage from void spells in pvp closer to retail

                    // however, dots were already supposedly on par, so we replace resistanceMod with void_pvp_modifier for dots,
                    // instead of applying it on top like direct damage

                    if (damageType == DamageType.Nether)
                        resistanceMod = (float)ServerConfig.void_pvp_modifier.Value;
                }

                // with the halvening, this actually seems like the fairest balance currently..
                var useNetherDotDamageRating = targetPlayer != null;

                var damageResistRatingMod = creature.GetDamageResistRatingMod(CombatType.Magic, useNetherDotDamageRating, damageType);   // df? + proof set vs this element

                if (sourcePlayer != null && targetPlayer != null)
                {
                    var pkDamageResistRatingMod = Creature.GetNegativeRatingMod(targetPlayer.GetPKDamageResistRating());

                    damageResistRatingMod = Creature.AdditiveCombine(damageResistRatingMod, pkDamageResistRatingMod);
                }

                var dotResistRatingMod = Creature.GetNegativeRatingMod(creature.GetDotResistanceRating());  // should this be here, or somewhere else?
                                                                                                            // should this affect NetherDotDamageRating?

                // apply nether resist rating for nether DoTs
                var netherResistRatingMod = 1.0f;
                if (damageType == DamageType.Nether)
                    netherResistRatingMod = creature.GetNetherResistRatingMod();

                //Console.WriteLine("DR: " + Creature.ModToRating(damageRatingMod));
                //Console.WriteLine("DRR: " + Creature.NegativeModToRating(damageResistRatingMod));
                //Console.WriteLine("NRR: " + Creature.NegativeModToRating(netherResistRatingMod));

                if (zcDotTick)
                {
                    damageResistRatingMod = 1.0f;
                    dotResistRatingMod = 1.0f;
                    netherResistRatingMod = 1.0f;
                }

                // NEW MATH (owner 2026-10-12): a player's void DoT with a cast-time snapshot ticks as a spell hit - Slayer, Rend,
                // Spell Armor Rend, Spell Armor, the rating rows and a crit rolled per tick (Creature_DotHit.cs). No snapshot =
                // the path above, untouched.
                var zcSnap = zcDotTick && damageType == DamageType.Nether ? creature.ZcDotSnapshotFor(enchantment) : null;

                // PANDEMIC leash, clear: a marked DoT on a monster off its caster's radar comes off before this tick deals anything
                if (!landing && zcSnap != null && zcSnap.PandemicLevel > 0 && sourcePlayer != null && creature.ZcPandemicLeashClears(sourcePlayer, zcSnap))
                {
                    (leashed ??= new List<PropertiesEnchantmentRegistry>()).Add(enchantment);
                    continue;
                }

                var tickCrit = false;   // DoT SPELL LINES count the crits
                if (zcSnap != null)
                {
                    tickCrit = ThreadSafeRandom.Next(0.0f, 1.0f) < zcSnap.EffectiveCritChance;
                    tickAmount = creature.ZcDotTickAmount(zcSnap, damager, damageType, tickScale, tickCrit);
                }
                else
                    tickAmount *= resistanceMod * damageResistRatingMod * dotResistRatingMod * netherResistRatingMod;

                // per-monster DAMAGE MULTIPLIER (owner 2026-10-03: "cover harm, drain and DoTs too"): a monster's DoT tick on a
                // player (the caster is looked up above; a caster that is gone deals no tick at all, as before)
                if (targetPlayer != null && damager is Creature dotCaster)
                    tickAmount *= ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(dotCaster, targetPlayer, CombatType.Magic);

                // a DoT put on by a melee / missile weapon's Cast on Strike takes that weapon's dial, as its other procs do
                // ("tie it to the weapon", owner 2026-10-12; the kind is fixed at the cast - review 2026-10-20)
                if (targetPlayer == null && zcSnap != null && zcSnap.AttackKind != ACE.Server.Managers.ZoneControl.ZoneControlManager.ZcAttackKind.Void)
                    tickAmount *= ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(creature, zcSnap.AttackKind);
                else
                    tickAmount *= damageType == DamageType.Nether && damager is Player ? voidTakenMult : dotTakenMult;

                // make sure the target's current health is not exceeded
                if (tickAmountTotal + tickAmount >= creature.Health.Current)
                {
                    tickAmount = creature.Health.Current - tickAmountTotal;
                    isDead = true;
                }

                if (damagers.ContainsKey(damager))
                    damagers[damager] += tickAmount;
                else
                    damagers.Add(damager, tickAmount);

                creature.DamageHistory.Add(damager, damageType, (uint)Math.Round(tickAmount));
                if (fractureBatch && tickAmount > 0)
                    fractureContributions[damager] = fractureContributions.GetValueOrDefault(damager) + (uint)Math.Round(tickAmount);

                // DoT SPELL LINES (Creature_DotSpellLines.cs): a player's tick, kept per spell for the line that names it
                if (damageType == DamageType.Nether && targetPlayer == null && !creature.Invincible && Creature.DotSpellLinesFor(sourcePlayer))
                    creature.DotSpellLineAdd(sourcePlayer, (uint)enchantment.SpellId, tickAmount, tickCrit);

                tickAmountTotal += tickAmount;

                // a landing tick spreads only for the CAST DoT (generation 0) with spreadonland on (owner 2026-10-17: "Cast DoT
                // only"); a copy spreads from its next tick
                var spreadsNow = !landing || zcSnap != null && zcSnap.Generation == 0 && CharmSettingsManager.Pandemic.On("spreadonland");
                if (spreadsNow && zcSnap != null && zcSnap.PandemicLevel > 0 && sourcePlayer != null)
                    (pandemic ??= new List<(PropertiesEnchantmentRegistry, Player, Creature.ZcDotSnapshot)>()).Add((enchantment, sourcePlayer, zcSnap));

                traceParts?.Add(new PetTrace.DotPart
                {
                    Damager = damager, SpellId = enchantment.SpellId, Base = traceBase, ResistMod = resistanceMod,
                    DrrMod = damageResistRatingMod, DotResistMod = dotResistRatingMod, NetherMod = netherResistRatingMod, Amount = tickAmount,
                });

                if (isDead) break;
            }

            if (leashed != null)
                foreach (var entry in leashed)
                    Remove(entry, false);

            creature.TakeDamageOverTime(tickAmountTotal, damageType);
            if (fractureBatch && creature.Health.Current < fractureBefore)
            {
                var parts = fractureContributions.ToArray();
                var allocation = NetherFractureMath.Allocate(fractureBefore - creature.Health.Current,
                    parts.Select(p => (p.Key.Guid.Full, p.Value)).ToArray());
                for (var i = 0; i < parts.Length; i++)
                    if (parts[i].Key is Player fractureCaster)
                        NetherFractureManager.Credit(fractureCaster, creature, allocation[i]);
            }

            creature.DotSpellLineFlushSafe(force: isDead || !creature.IsAlive);

            // health readings (selected and /nearbyhealth): the tick's damage landed without a health report (the ones from
            // DamageHistory.Add came before it and were held), so one goes out now with the new value - a tick that kills
            // sends its zero at once; a tick that changed nothing sends nothing
            creature.NearbyHealthAfterDamageOverTime(tickAmountTotal > 0);

            // (also on the tick that kills: the monster passes it on as it dies)
            if (pandemic != null)
                foreach (var (entry, caster, snap) in pandemic)
                    creature.ZcPandemicOnTick(entry, caster, snap);

            if (traceParts != null)
                PetTrace.CombatDot(creature, damageType, aetheria, tickAmountTotal, traceBefore, traceParts);

            if (!creature.IsAlive) return;

            // ReceiveDamage emotes roll once per heartbeat interval on the faster ticker, for every damager of that tick (review
            // 2026-10-04: per 1 s tick they fired ~5x as often as on retail); the retail heartbeat (tickScale 1) always rolls
            var emotesDue = tickScale >= 1f || creature.DotEmotesDue();

            foreach (var kvp in damagers)
            {
                var damager = kvp.Key;
                var amount = kvp.Value;

                if (creature.Invincible || creature is Player { ZcDamageImmune: true })   // incl. Zone Control Cheat Death window
                    amount = 0;

                var damageSourcePlayer = damager as Player;
                if (damageSourcePlayer != null)
                {
                    // the faster DoT ticker (tickScale < 1) sends no DoT chat line at all - periodic, nether or Surge (owner
                    // 2026-10-04: at 1 s it was 5x the retail spam); damage and kill credit are unchanged, and the hit sound is
                    // throttled to once per heartbeat in TakeDamageOverTime
                    // (a player with /ilt dotlines on gets the per-spell lines for their nether DoT damage instead)
                    if (tickScale >= 1f && !(damageType == DamageType.Nether && targetPlayer == null && !creature.Invincible && Creature.DotSpellLinesFor(damageSourcePlayer)))
                        creature.TakeDamageOverTime_NotifySource(damageSourcePlayer, damageType, amount, aetheria);

                    if (emotesDue && creature.IsAlive)
                        creature.EmoteManager.OnDamage(damageSourcePlayer, damageType);
                }
            }
        }


        /// <summary>
        /// Writes the EnchantmentRegistry to the network stream
        /// </summary>
        public void SendRegistry(BinaryWriter writer)
        {
            if (Player == null) return;
            var enchantmentRegistry = new EnchantmentRegistry(Player);
            writer.Write(enchantmentRegistry);
        }

        /// <summary>
        /// Writes UpdateEnchantment vitae to the network stream
        /// </summary>
        public void SendUpdateVitae()
        {
            if (Player == null) return;
            var vitae = new Enchantment(Player, GetVitae());
            Player.Session.Network.EnqueueSend(new GameEventMagicUpdateEnchantment(Player.Session, vitae));
        }

        /// <summary>
        /// Returns the number of ticks for a DoT enchantment
        /// </summary>
        public int GetNumTicks(PropertiesEnchantmentRegistry enchantment, double? heartbeatInterval = null)
        {
            // assumed to be DoT enchantment

            heartbeatInterval ??= WorldObject.HeartbeatInterval ?? 5.0;

            // it's possible retail had a separate ticking mechanism for these,
            // that ensured ticks every 5s, instead of heartbeat intervals
            return (int)Math.Ceiling(enchantment.Duration / heartbeatInterval.Value);
        }

        /// <summary>
        /// Returns the total damage for a DoT enchantment
        /// </summary>
        public float GetTotalDamage(PropertiesEnchantmentRegistry enchantment)
        {
            // assumed to be DoT enchantment
            return enchantment.StatModValue * GetNumTicks(enchantment);
        }

        public float GetDamagePerTick(PropertiesEnchantmentRegistry enchantment, double? heartbeatInterval = null)
        {
            // assumed to be DoT enchantment

            var creatureHeartbeatInterval = WorldObject.HeartbeatInterval ?? 5.0;

            heartbeatInterval ??= creatureHeartbeatInterval;

            if (heartbeatInterval == creatureHeartbeatInterval)
                return enchantment.StatModValue;

            // calculate the total damage w/ creature heartbeat interval
            var totalDamage = GetTotalDamage(enchantment);

            // divide totalDamage by the requested tick interval
            var numTicks = GetNumTicks(enchantment, heartbeatInterval);

            return totalDamage / numTicks;
        }
    }
}
