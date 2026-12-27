using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Models;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Entity
{
    /// <summary>
    /// The result of adding an enchantment,
    /// and where it fits into the current stack
    /// </summary>
    public class AddEnchantmentResult
    {
        /// <summary>
        ///  The resulting enchantment that was added or refreshed
        ///  This is set in EnchantmentManager.Add()
        /// </summary>
        public PropertiesEnchantmentRegistry Enchantment;

        /// <summary>
        /// Determines how this enchantment relates
        /// to the most powerful spell in this category
        /// for the surpassing / refreshing / surpassed by message
        /// </summary>
        public StackType StackType;

        /// <summary>
        /// A list of existing enchantments in this stack 
        /// </summary>
        public List<PropertiesEnchantmentRegistry> Surpass;
        public List<PropertiesEnchantmentRegistry> Refresh;
        public List<PropertiesEnchantmentRegistry> Surpassed;

        /// <summary>
        /// The most powerful spells in this stack,
        /// for each stack type
        /// </summary>
        public Spell SurpassSpell;
        public Spell RefreshSpell;
        public Spell SurpassedSpell;

        /// <summary>
        /// This handles situations where the same spell can come
        /// from both a creature and item source
        /// </summary>
        public PropertiesEnchantmentRegistry RefreshCaster { get; set; }

        public ushort TopLayerId { get; set; }

        public ushort NextLayerId => (ushort)(TopLayerId + 1);

        public void BuildStack(List<PropertiesEnchantmentRegistry> entries, Spell spell, WorldObject caster, bool equip = false, WorldObject target = null)
        {
            Surpass = [];
            Refresh = [];
            Surpassed = [];

            long augmentLevel = 0;
            if (caster is Creature creature)
            {
                switch (spell.School)
                {
                    case ACE.Entity.Enum.MagicSchool.WarMagic:
                        augmentLevel = creature.EffectiveWarAugCount;
                        break;
                    case ACE.Entity.Enum.MagicSchool.LifeMagic:
                        augmentLevel = creature.EffectiveLifeAugCount;
                        break;
                    case ACE.Entity.Enum.MagicSchool.ItemEnchantment:
                        augmentLevel = creature.EffectiveItemAugCount;
                        break;
                    case ACE.Entity.Enum.MagicSchool.CreatureEnchantment:
                        augmentLevel = creature.EffectiveCreatureAugCount;
                        break;
                    case ACE.Entity.Enum.MagicSchool.VoidMagic:
                        augmentLevel = creature.EffectiveVoidAugCount;
                        break;
                    case ACE.Entity.Enum.MagicSchool.None:
                    default:
                        break;
                }
            }
            else if (EnchantmentManager.ProcDebuffAugLevel(spell, caster, target) is long procAugs)
            {
                // an item caster's harmful Life spell on a T11+ monster carries its wielder's life augs (EnchantmentManager.BuildEntry
                // stamps the same value), so the comparison below sees the same level as the entry it would refresh
                augmentLevel = procAugs;
            }

            var powerLevel = spell.Power;

            foreach (var entry in entries.OrderByDescending(i => i.PowerLevel + (i.AugmentationLevelWhenCast ?? 0)))
            {
                var powerOrder = ComparePower(powerLevel, augmentLevel, (int)spell.Id, IsItemOrCreatureSchool(spell), entry);
                if (powerOrder > 0)
                {
                    // surpassing existing spell
                    Surpass.Add(entry);
                }
                else if (powerOrder == 0)
                {
                    // refreshing existing spell
                    if (spell.Id == entry.SpellId)
                    {
                        Refresh.Add(entry);

                        // this could be valid
                        // consider the case: i equip an item that casts strength 6 on me
                        // then i cast strength 6 on myself
                        // the self-cast would find the existing spell from the item, but it wouldn't refresh that one
                        // it should cast to its own layer?

                        //if (Refresh.Count > 1)
                            //Console.WriteLine($"AddEnchantmentResult.BuildStack(): multiple refresh entries");
                    }
                    else
                    {
                        // handle special case to prevent message: Pumpkin Shield casts Web of Defense on you, refreshing Aura of Defense
                        var spellDuration = equip ? double.PositiveInfinity : spell.Duration;

                        if (!equip && caster is Player player && ((player.AugmentationIncreasedSpellDuration + player.LuminanceAugmentSpellDurationCount ?? 0) > 0 || player.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) > 0))
                        {
                            spellDuration *= 1.0f + (player.AugmentationIncreasedSpellDuration * 0.2f)
                                + (player.GetZoneModifierBonus(ACE.Server.Managers.ZoneControl.ZoneModifiers.SpellDurationLevels) * 0.2f);
                            spellDuration += (((caster as Player).LuminanceAugmentSpellDurationCount ?? 0) * 0.05f);
                        }
                        var entryDuration = entry.Duration == -1 ? double.PositiveInfinity : entry.Duration;

                        if (spellDuration > entryDuration || spellDuration == entryDuration && !SpellSet.SetSpells.Contains(entry.SpellId))
                            Surpass.Add(entry);
                        else if (spellDuration < entryDuration)
                            Surpassed.Add(entry);
                        else
                        {
                            // fallback on spell id, for overlapping set spells in multiple sets, where the different 'level' names each have the same spellLevel and powerLevel?
                            // ie. for Gauntlet Damage Boost I and II
                            // this bug still exists in acclient visual enchantment display, unknown whether this bug existed on retail server
                            if (spell.Id > entry.SpellId)
                                Surpass.Add(entry);
                            else
                                Surpassed.Add(entry);
                        }
                    }
                }
                else if (powerOrder < 0)
                {
                    // surpassed by existing spell
                    Surpassed.Add(entry);
                }

                if (entry.LayerId > TopLayerId)
                    TopLayerId = entry.LayerId;
            }

            SetStackType();
            SetSpell();

            if (Refresh.Count > 0)
                SetRefreshCaster(caster);
        }

        /// <summary>
        /// How a new cast's power ranks against one stored enchantment: positive = surpasses it, 0 = same power, negative =
        /// surpassed by it. The new cast's power includes the caster's aug level, and the stored entry's includes its
        /// AugmentationLevelWhenCast.
        /// One exception: an ITEM or CREATURE enchantment stored without an aug stamp (a bane cast on an item, a buff cast on another player), recast as the same spell.
        /// It was built without the caster's augs, so the recast ranks as a zero-aug caster's would and refreshes. Before, the
        /// caster's augs made every recast surpass it and add a layer (prod: 1,000+ layers of one bane on one piece of armor).
        /// Every other school and every other spell compares exactly as before.
        /// </summary>
        internal static int ComparePower(long spellPower, long casterAugmentLevel, int spellId, bool itemOrCreatureSchool, PropertiesEnchantmentRegistry entry)
        {
            var ignoreCasterAugs = itemOrCreatureSchool && entry.SpellId == spellId && !entry.AugmentationLevelWhenCast.HasValue;
            var auggedPowerLevel = spellPower + (ignoreCasterAugs ? 0 : casterAugmentLevel);
            var entryAuggedPowerLevel = entry.PowerLevel + (entry.AugmentationLevelWhenCast ?? 0);

            return auggedPowerLevel.CompareTo(entryAuggedPowerLevel);
        }

        /// <summary>The Item and Creature enchantment schools: the only ones whose stacking and refresh the unstamped-layer rule covers.</summary>
        internal static bool IsItemOrCreatureSchool(Spell spell)
            => spell.School == ACE.Entity.Enum.MagicSchool.ItemEnchantment || spell.School == ACE.Entity.Enum.MagicSchool.CreatureEnchantment;

        public void SetStackType()
        {
            if (Surpassed.Count > 0)
                StackType = StackType.Surpassed;
            else if (Refresh.Count > 0)
                StackType = StackType.Refresh;
            else if (Surpass.Count > 0)
                StackType = StackType.Surpass;
        }

        public void SetSpell()
        {
            if (Surpass.Count > 0)
                SurpassSpell = new Spell(Surpass[0].SpellId, false);

            if (Refresh.Count > 0)
                RefreshSpell = new Spell(Refresh[0].SpellId, false);

            if (Surpassed.Count > 0)
                SurpassedSpell = new Spell(Surpassed[0].SpellId, false);
        }

        public void SetRefreshCaster(WorldObject caster)
        {
            // the same spells from different casters should definitely be written to separate layers,
            // but it's questionable if retail sent 'refreshing' or 'surpassing' here
            // these messages were seen in retail pcaps:

            // - Acid Tachi cast Aura of Incantation of Blood Drinker Self on you, surpassing Aura of Incantation of Blood Drinker Self
            // - Scalemail Leggings cast Minor Light Weapon Aptitude on you, surpassing Minor Light Weapon Aptitude
            // - Little Thor cast Aura of Incantation of Spirit Drinker Other on you, surpassing Aura of Incantation of Spirit Drinker Other

            // which seems to indicate the surpass verb was tied directly to whether or not a new layer was added
            // however, at the same time, i would expect to see a ton of references in the pcaps for multiple monsters casting the same spells,
            // such as 'Monster cast Imperil VI on you, surpassing Imperil VI' when 2 monsters have both cast imperil
            // i am seeing a total of 0 references for this monster scenario

            // no caster (QB Deeds: the target's own permanent buffs) refreshes nothing - it writes its own layer
            if (caster == null)
                return;

            RefreshCaster = PickRefresh(Refresh, caster.Guid.Full) ?? RefreshCaster;
        }

        /// <summary>
        /// Among the same-power layers by one caster, the one a recast refreshes: the HIGHEST LayerId, so it is the newest layer.
        /// (An old unstamped layer and a newer stamped one from the same caster can both be here; refreshing the old one lets
        /// TryRemoveEnchantment, which removes the first spell+caster match, drop the fresh one when the stamped layer expires.)
        /// </summary>
        internal static PropertiesEnchantmentRegistry PickRefresh(IEnumerable<PropertiesEnchantmentRegistry> candidates, uint casterObjectId)
        {
            PropertiesEnchantmentRegistry pick = null;

            foreach (var refresh in candidates)
            {
                if (refresh.CasterObjectId == casterObjectId && (pick == null || refresh.LayerId >= pick.LayerId))
                    pick = refresh;
            }

            return pick;
        }
    }
}
