using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

using ACE.Common;
using ACE.Database;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.Factories.Entity;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Structure;
using ACE.Server.Managers;
using ACE.Server.Entity.Actions;
using ACE.Server.Physics;
using ACE.Server.Physics.Extensions;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.WorldObjects
{
    partial class WorldObject
    {
        /// <summary>
        /// Instantly casts a spell for a WorldObject (ie. spell traps)
        /// </summary>
        public void TryCastSpell(Spell spell, WorldObject target, WorldObject itemCaster = null, WorldObject weapon = null, bool isWeaponSpell = false, bool fromProc = false, bool tryResist = true)
        {
            // TODO: look into further normalizing this / caster / weapon

            // verify spell exists in database
            if (spell._spell == null)
            {
                if (target is Player targetPlayer)
                    targetPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat($"{spell.Name} spell not implemented, yet!", ChatMessageType.System));

                return;
            }

            if (spell.Flags.HasFlag(SpellFlags.FellowshipSpell))
            {
                if (target is not Player targetPlayer || targetPlayer.Fellowship == null)
                    return;

                // an area fellowship: the target's landblock and layer only (Fellowship.SpellTargets, owner 2026-11-06)
                foreach (var fellow in targetPlayer.Fellowship.SpellTargets(targetPlayer))
                    TryCastSpell_Inner(spell, fellow, itemCaster, weapon, isWeaponSpell, fromProc, tryResist);
            }
            else
                TryCastSpell_Inner(spell, target, itemCaster, weapon, isWeaponSpell, fromProc, tryResist);
        }

        public void TryCastSpell_Inner(Spell spell, WorldObject target, WorldObject itemCaster = null, WorldObject weapon = null, bool isWeaponSpell = false, bool fromProc = false, bool tryResist = true)
        {
            // verify before resist, still consumes source item
            if (spell.MetaSpellType == SpellType.Dispel && !VerifyDispelPKStatus(itemCaster, target))
                return;

            if (spell.IsHarmful && this is Creature creatureCaster
                && target is Creature targetCreature && targetCreature != creatureCaster
                && !creatureCaster.CanDamage(targetCreature))
                return;

            // T11+ LOW-TIER PROC RESIST (owner 2026-10-06: "the PROCs from those items get resisted, not all damage and spells"):
            // a weapon / jewelry / cloak PROC from gear below T11 is always resisted by a governed v11+ monster - regardless of
            // tryResist (cloaks skip it). Hand-casts and gems are never touched. Projectile procs are judged where they land
            // (SpellProjectile.CalculateDamage, ApplyRingSpellAreaDamage).
            if (fromProc && spell.NumProjectiles == 0
                && ACE.Server.Managers.ZoneControl.TierHitGate.BlockLowTierCast(this, target, spell, itemCaster ?? weapon))
                return;

            // perform resistance check, if applicable
            if (tryResist && TryResistSpell(target, spell, itemCaster))
                return;

            // if not resisted, cast spell
            HandleCastSpell(spell, target, itemCaster, weapon, isWeaponSpell, fromProc);
        }

        /// <summary>
        /// Instantly casts a spell for a WorldObject, with optional redirects for item enchantments
        /// </summary>
        public bool TryCastSpell_WithRedirects(Spell spell, WorldObject target, WorldObject itemCaster = null, WorldObject weapon = null, bool isWeaponSpell = false, bool fromProc = false, bool tryResist = true)
        {
            if (target is Creature creatureTarget)
            {
                var targets = GetNonComponentTargetTypes(spell, creatureTarget);

                if (targets != null)
                {
                    foreach (var itemTarget in targets)
                        TryCastSpell(spell, itemTarget, itemCaster, weapon, isWeaponSpell, fromProc, tryResist);

                    return targets.Count > 0;
                }
            }

            TryCastSpell(spell, target, itemCaster, weapon, isWeaponSpell, fromProc, tryResist);

            return true;
        }

        /// <summary>
        /// Determines whether a spell will be resisted,
        /// based upon the caster's magic skill vs target's magic defense skill
        /// </summary>
        /// <returns>TRUE if spell is resisted</returns>
        public static bool MagicDefenseCheck(uint casterMagicSkill, uint targetMagicDefenseSkill, out float resistChance)
        {
            // uses regular 0.03 factor, and not magic casting 0.07 factor
            var chance = SkillCheck.GetSkillChance((int)casterMagicSkill, (int)targetMagicDefenseSkill);
            var rng = ThreadSafeRandom.Next(0.0f, 1.0f);

            resistChance = (float)(1.0f - chance);

            return chance <= rng;
        }

        /// <summary>
        /// If this spell has a chance to be resisted, rolls for a chance
        /// Returns TRUE if spell is resistable and was resisted for this attempt
        /// </summary>
        public bool TryResistSpell(WorldObject target, Spell spell, WorldObject itemCaster = null, bool projectileHit = false)
        {
            // fix hermetic void?
            if (!spell.IsResistable && spell.Category != SpellCategory.ManaConversionModLowering || spell.IsSelfTargeted)
                //if (!spell.IsResistable || spell.IsSelfTargeted)
                return false;

            if (spell.MetaSpellType == SpellType.Dispel && spell.Align == DispelType.Negative && !ServerConfig.allow_negative_dispel_resist.Value)
                return false;

            if (spell.NumProjectiles > 0 && !projectileHit)
                return false;

            if (itemCaster != null && Cloak.IsCloak(itemCaster))
                return false;

            uint magicSkill = 0;

            var caster = itemCaster ?? this;

            var casterCreature = caster as Creature;

            if (casterCreature != null)
            {
                // Zone Scaler (2026-08-31): an authored profile sets the monster's OFFENSIVE magic
                // skill absolutely, exactly like attack_skill does for melee/missile in
                // Creature_Combat.GetEffectiveAttackSkill. ResolveForCreature returns null for
                // players, exempt creatures and unauthored zones, so this falls through to the normal
                // skill everywhere else. Without it, zone-authored spell damage lands on a mob's
                // retail-level War Magic and players resist essentially every cast.
                var zoneMagic = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(casterCreature);
                if (zoneMagic != null && zoneMagic.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.MagicSkill))
                    // floor at 0: a negative authored value would wrap through the uint cast
                    magicSkill = (uint)Math.Round(Math.Max(0.0, zoneMagic.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.MagicSkill)));
                else
                    // Retrieve caster's skill level in the Magic School
                    magicSkill = casterCreature.GetCreatureSkill(spell.School).Current;
            }
            else if (caster.ItemSpellcraft != null)
            {
                // Retrieve casting item's spellcraft
                magicSkill = (uint)caster.ItemSpellcraft;
            }
            else if (caster.Wielder is Creature wielder)
            {
                // Receive wielder's skill level in the Magic School?
                magicSkill = wielder.GetCreatureSkill(spell.School).Current;
            }

            //Console.WriteLine($"Magic skill: {magicSkill}");

            // only creatures can resist spells?
            if (target is not Creature targetCreature)
                return false;

            // Retrieve target's Magic Defense Skill
            var difficulty = targetCreature.GetEffectiveMagicDefense();

            //Console.WriteLine($"{target.Name}.ResistSpell({Name}, {spell.Name}): magicSkill: {magicSkill}, difficulty: {difficulty}");
            bool resisted = MagicDefenseCheck(magicSkill, difficulty, out float resistChance);

            // T11+ HIT GATE (owner 2026-08-31): an under-augmented player's spells are resisted
            // outright by a tier-11+ monster, whatever the skill check said. Same all-or-nothing
            // rule as melee/missile in DamageEvent.
            if (!resisted && this is Creature gateCaster
                && !ACE.Server.Managers.ZoneControl.TierHitGate.CanHitOrTell(gateCaster, targetCreature))
                resisted = true;

            var player = this as Player;
            var targetPlayer = target as Player;

            if (targetPlayer != null)
            {
                if (targetPlayer.Invincible)
                    resisted = true;

                if (targetPlayer.UnderLifestoneProtection)
                {
                    targetPlayer.HandleLifestoneProtection();
                    resisted = true;
                }
            }

            if (caster == target)
                resisted = false;

            if (resisted)
            {
                if (player != null)
                {
                    player.SendChatMessage(targetCreature, $"{targetCreature.Name} resists your spell", ChatMessageType.Magic);

                    player.Session.Network.EnqueueSend(new GameMessageSound(player.Guid, Sound.ResistSpell, 1.0f));
                }

                if (targetPlayer != null)
                {
                    targetPlayer.SendChatMessage(this, $"You resist the spell cast by {Name}", ChatMessageType.Magic);

                    targetPlayer.Session.Network.EnqueueSend(new GameMessageSound(targetPlayer.Guid, Sound.ResistSpell, 1.0f));

                    if (casterCreature != null)
                        targetPlayer.SetCurrentAttacker(casterCreature);

                    Proficiency.OnSuccessUse(targetPlayer, targetPlayer.GetCreatureSkill(Skill.MagicDefense), magicSkill);
                }

                if (this is Creature creature)
                    targetCreature.EmoteManager.OnResistSpell(creature);
            }

            if (player != null && player.DebugDamage.HasFlag(Creature.DebugDamageType.Attacker))
            {
                ShowResistInfo(player, this, target, spell, magicSkill, difficulty, resistChance, resisted);
            }
            if (targetCreature != null && targetCreature.DebugDamage.HasFlag(Creature.DebugDamageType.Defender))
            {
                ShowResistInfo(targetCreature, this, target, spell, magicSkill, difficulty, resistChance, resisted);
            }

            // Server-log spell-resist visibility - same flags as damage_event_debug_server_log
            // (incoming spells on Players/CombatPets; logs BOTH outcomes so resisted casts are visible).
            if (ServerConfig.damage_event_debug_server_log.Value
                && (target is Player || target is CombatPet)
                && (!ServerConfig.damage_event_debug_only_nonplayer_attackers.Value || caster is not Player))
            {
                log.Info($"[SpellResist] attacker={Name} ({Guid}) wcid={WeenieClassId} spell={spell.Name} ({spell.Id}) " +
                         $"school={spell.School} castSkill={magicSkill} vs magicDef={difficulty} chance={resistChance:F4} " +
                         $"resisted={resisted} defender={targetCreature.Name} ({targetCreature.Guid}) " +
                         $"hp={targetCreature.Health.Current}/{targetCreature.Health.MaxValue}");
            }

            return resisted;
        }

        public static void ShowResistInfo(Creature observed, WorldObject attacker, WorldObject defender, Spell spell, uint attackSkill, uint defenseSkill, float resistChance, bool resisted)
        {
            var targetInfo = PlayerManager.GetOnlinePlayer(observed.DebugDamageTarget);

            if (targetInfo == null)
            {
                observed.DebugDamage = Creature.DebugDamageType.None;
                return;
            }

            // initial info / resist chance
            var info = $"Attacker: {attacker.Name} ({attacker.Guid})\n";
            info += $"Defender: {defender.Name} ({defender.Guid})\n";

            info += $"CombatType: Magic\n";

            info += $"Spell: {spell.Name} ({spell.Id})\n";

            info += $"EffectiveAttackSkill: {attackSkill}\n";
            info += $"EffectiveDefenseSkill: {defenseSkill}\n";

            info += $"ResistChance: {resistChance}\n";

            info += $"Resisted: {resisted}";

            if (resisted || spell.NumProjectiles == 0)
                targetInfo.Session.Network.EnqueueSend(new GameMessageSystemChat(info, ChatMessageType.Broadcast));
            else
                targetInfo.DebugDamageBuffer = $"{info}\n";
        }

        /// <summary>DIRECT DoT (owner 2026-10-13: "change corro and corru to work like Destructive curse"): a player's own
        /// hand-cast Corrosion or Corruption at a Zone Control monster is delivered as a direct enchantment, not a bolt.
        /// Never a proc, a weapon's built-in spell or an item's cast; never on a retail monster or a player.</summary>
        public bool ZcDirectDot(Spell spell, WorldObject target, WorldObject itemCaster, bool isWeaponSpell, bool fromProc = false)
            => this is Player && !fromProc && !isWeaponSpell && itemCaster == null
                && spell != null && spell.MetaSpellType == SpellType.EnchantmentProjectile
                && (Creature.IsCorrosionSpell(spell.Id) || Creature.IsCorruptionSpell(spell.Id))
                && target is Creature zcTarget && !(target is Player) && zcTarget.ZcDebuffCompressed
                && ServerConfig.zc_dot_direct.Value;

        /// <summary>
        /// Creates a spell based on MetaSpellType
        /// </summary>
        protected bool HandleCastSpell(Spell spell, WorldObject target, WorldObject itemCaster = null, WorldObject weapon = null, bool isWeaponSpell = false, bool fromProc = false, bool equip = false)
        {
            var targetCreature = !spell.IsSelfTargeted || spell.IsFellowshipSpell ? target as Creature : this as Creature;

            if (this is Gem || this is Food || this is Hook)
                targetCreature = target as Creature;

            if (spell.School == MagicSchool.LifeMagic || spell.MetaSpellType == SpellType.Dispel)
            {
                // NonComponentTargetType should be 0 for untargeted spells.
                // Return if the spell type is targeted with no target defined or the target is already dead.
                if ((targetCreature == null || !targetCreature.IsAlive) && spell.NonComponentTargetType != ItemType.None
                    && spell.DispelSchool != MagicSchool.ItemEnchantment)
                {
                    return false;
                }
            }

            if (spell.IsHarmful && this is Creature creatureCaster && targetCreature != null && targetCreature != creatureCaster && !creatureCaster.CanDamage(targetCreature))
            {
                return false;
            }

            var directDot = spell.MetaSpellType == SpellType.EnchantmentProjectile
                && ZcDirectDot(spell, targetCreature, itemCaster, isWeaponSpell, fromProc);

            switch (spell.MetaSpellType)
            {
                case SpellType.Enchantment:
                case SpellType.FellowEnchantment:
                case SpellType.EnchantmentProjectile when directDot:

                    // TODO: replace with some kind of 'rootOwner unless equip' concept?
                    if (itemCaster != null && (equip || itemCaster is Gem || itemCaster is Food))
                        CreateEnchantment(targetCreature ?? target, itemCaster, itemCaster, spell, equip);
                    else
                        CreateEnchantment(targetCreature ?? target, this, weapon, spell, equip,
                            zcHandCast: !fromProc && !isWeaponSpell && itemCaster == null);

                    break;

                case SpellType.Boost:
                case SpellType.FellowBoost:

                    HandleCastSpell_Boost(spell, targetCreature);
                    break;

                case SpellType.Transfer:

                    HandleCastSpell_Transfer(spell, targetCreature);
                    break;

                case SpellType.Projectile:
                case SpellType.LifeProjectile:
                case SpellType.EnchantmentProjectile:

                    HandleCastSpell_Projectile(spell, targetCreature, itemCaster, weapon, isWeaponSpell, fromProc);
                    break;

                case SpellType.PortalLink:

                    HandleCastSpell_PortalLink(spell, target);
                    break;

                case SpellType.PortalRecall:

                    HandleCastSpell_PortalRecall(spell, targetCreature);
                    break;

                case SpellType.PortalSummon:

                    HandleCastSpell_PortalSummon(spell, targetCreature, itemCaster);
                    break;

                case SpellType.PortalSending:

                    HandleCastSpell_PortalSending(spell, targetCreature, itemCaster);
                    break;

                case SpellType.FellowPortalSending:

                    HandleCastSpell_FellowPortalSending(spell, targetCreature, itemCaster);
                    break;

                case SpellType.Dispel:
                case SpellType.FellowDispel:

                    HandleCastSpell_Dispel(spell, targetCreature ?? target);
                    break;

                default:

                    if (this is Player player)
                        player.Session.Network.EnqueueSend(new GameMessageSystemChat("Spell not implemented, yet!", ChatMessageType.Magic));

                    return false;
            }

            // play spell effects
            DoSpellEffects(spell, this, target);

            // A direct DoT is still a bolt spell (IsProjectile), so the call above plays only the cast effect - the
            // target effect waits for a bolt hit that never comes. Play the hit on the monster here, as the bolt did.
            if (directDot)
                DoSpellEffects(spell, this, target, projectileHit: true);

            return true;
        }

        /// <summary>
        /// Plays the caster/target effects for a spell
        /// </summary>
        protected static void DoSpellEffects(Spell spell, WorldObject caster, WorldObject target, bool projectileHit = false)
        {
            if (spell.CasterEffect != 0 && (!spell.IsProjectile || !projectileHit))
                caster.EnqueueBroadcast(new GameMessageScript(caster.Guid, spell.CasterEffect, spell.Formula.Scale));

            if (spell.TargetEffect != 0 && (!spell.IsProjectile || projectileHit))
            {
                var targetBroadcaster = target.Wielder ?? target;

                targetBroadcaster.EnqueueBroadcast(new GameMessageScript(target.Guid, spell.TargetEffect, spell.Formula.Scale));
            }
        }

        /// <summary>
        /// Handles casting SpellType.Enchantment / FellowEnchantment spells
        /// this is also called if SpellType.EnchantmentProjectile successfully hits
        /// </summary>
        /// <param name="zcHandCast">True only from the paths that know this is the player's own hand cast (not a proc, not a
        /// weapon's or item's built-in spell): the Pandemic charm marks only those (review 2026-10-20 round 2 - an
        /// Enchantment-type proc such as a Destructive Curse gem proc never passed fromProc here and was marked).</param>
        /// <param name="zcRealProc">True when the caller knows the spell came from a proc although its fromProc / zcHandCast
        /// say otherwise (a retail proc RING: fromProc there is true only for a Zone Control proc). Read only for the
        /// Crushing Blow bonus of a void DoT (EnchantmentManager.ZcDotFromProc); the Pandemic mark keeps its own rule.</param>
        public void CreateEnchantment(WorldObject target, WorldObject caster, WorldObject weapon, Spell spell, bool equip = false, bool fromProc = false, bool zcHandCast = false, bool zcRealProc = false)
        {
            // weird itemCaster -> caster collapsing going on here -- fixme

            var player = this as Player;

            var aetheriaProc = false;
            var cloakProc = false;

            // technically unsafe, should be using fromProc
            if (caster.ProcSpell == spell.Id)
            {
                if (caster is Gem && Aetheria.IsAetheria(caster.WeenieClassId))
                {
                    caster = this;
                    aetheriaProc = true;
                }
                else if (Cloak.IsCloak(caster))
                {
                    caster = this;
                    cloakProc = true;
                }
            }
            else if (fromProc)
            {
                // fromProc is assumed to be cloakProc currently
                // todo: change fromProc from bool to WorldObject
                // do we need separate concepts for itemCaster and fromProc objects?
                caster = this;
                cloakProc = true;
            }

            // create enchantment
            // Crushing Blow bonus: a void DoT's snapshot is made inside Add and computes its crit mirror as a hand cast, so
            // the real status goes with the cast - anything but the player's own hand cast keeps the wand's card as its
            // crit multiplier and gets no bonus (Creature.ZcStoreDotSnapshot). Set and cleared around the one call.
            ACE.Server.WorldObjects.Managers.EnchantmentManager.ZcDotFromProc = !zcHandCast || fromProc || aetheriaProc || cloakProc || zcRealProc;
            AddEnchantmentResult addResult;
            try
            {
                addResult = target.EnchantmentManager.Add(spell, caster, weapon, equip);
            }
            finally
            {
                ACE.Server.WorldObjects.Managers.EnchantmentManager.ZcDotFromProc = false;
            }

            // PANDEMIC charm (owner 2026-10-13): a player's HAND-CAST void DoT is marked to spread while the charm is active
            // (never a proc's - the tick itself cannot tell them apart, so it is decided here, at the cast). Called for every
            // hand cast, charm on or off: the arm first clears what a refreshed DoT carried over, and marks it only when the
            // charm is on (review 2026-10-20 round 2: with the charm off a recast kept spreading and kept the crit bonus).
            if (zcHandCast && !fromProc && !aetheriaProc && !cloakProc && player != null && target is Creature pandemicTarget)
            {
                pandemicTarget.ZcPandemicArm(player, spell, addResult.Enchantment);
                if (addResult.Enchantment != null && Creature.IsVoidDotSpell(spell.Id))
                    NetherFractureManager.Applied(player, pandemicTarget);
            }

            // build message
            var suffix = "";
            switch (addResult.StackType)
            {
                case StackType.Surpass:
                    suffix = $", surpassing {addResult.SurpassSpell.Name}";
                    break;
                case StackType.Refresh:
                    suffix = $", refreshing {addResult.RefreshSpell.Name}";
                    break;
                case StackType.Surpassed:
                    suffix = $", but it is surpassed by {addResult.SurpassedSpell.Name}";
                    break;
            }

            if (aetheriaProc)
            {
                var message = new GameMessageSystemChat($"Aetheria surges on {target.Name} with the power of {spell.Name}!", ChatMessageType.Spellcasting);

                EnqueueBroadcast(message, LocalBroadcastRange, ChatMessageType.Spellcasting);
            }
            else if (player != null && !cloakProc)
            {
                // TODO: replace with some kind of 'rootOwner unless equip' concept?
                // for item casters where the message should be 'You cast', we still need pass the caster as item
                // down this far, to prevent using player's AugmentationIncreasedSpellDuration
                var casterCheck = caster == this || caster is Gem || caster is Food;

                if (casterCheck || target == this || caster != target)
                {
                    var casterName = casterCheck ? "You" : caster.Name;
                    var targetName = target.Name;
                    if (target == this)
                        targetName = casterCheck ? "yourself" : "you";

                    player.SendChatMessage(player, $"{casterName} cast {spell.Name} on {targetName}{suffix}", ChatMessageType.Magic);
                }
            }

            var playerTarget = target as Player;

            if (playerTarget != null)
            {
                if (addResult.StackType != StackType.Surpassed || caster is Player)
                    playerTarget.Session.Network.EnqueueSend(new GameEventMagicUpdateEnchantment(playerTarget.Session, new Enchantment(playerTarget, addResult.Enchantment)));

                playerTarget.HandleSpellHooks(spell);

                if (!spell.IsBeneficial && this is Creature creatureCaster)
                    playerTarget.SetCurrentAttacker(creatureCaster);
            }

            if (playerTarget == null && target.Wielder is Player wielder)
                playerTarget = wielder;

            if (playerTarget != null && playerTarget != this && !cloakProc)
            {
                var targetName = target == playerTarget ? "you" : $"your {target.Name}";

                playerTarget.SendChatMessage(this, $"{caster.Name} cast {spell.Name} on {targetName}{suffix}", ChatMessageType.Magic);
            }
        }

        /// <summary>
        /// Handles casting SpellType.Boost / FellowBoost spells
        /// typically for Life Magic, ie. Heal, Harm
        /// </summary>
        private void HandleCastSpell_Boost(Spell spell, Creature targetCreature)
        {
            var player = this as Player;
            var creature = this as Creature;

            // prevent double deaths from indirect casts
            // caster is already checked in player/monster, and re-checking caster here would break death emotes such as bunny smite
            if (targetCreature != null && targetCreature.IsDead)
                return;

            // handle negatives?
            int minBoostValue = Math.Min(spell.Boost, spell.MaxBoost);
            int maxBoostValue = Math.Max(spell.Boost, spell.MaxBoost);

            var resistanceType = minBoostValue > 0 ? GetBoostResistanceType(spell.VitalDamageType) : GetDrainResistanceType(spell.VitalDamageType);

            int tryBoost = ThreadSafeRandom.Next(minBoostValue, maxBoostValue);

            // QB Deeds T12 (owner 2026-10-25): the Deeds Breath of Renewal heals deeds_breath_heal_mult of the spell's roll and adds
            // only deeds_breath_life_aug_mult of the life augs below. The Paragon armor gem's Breath of Renewal is a separate cast.
            var deedsBreath = player != null && player.DeedsBreathCasting && tryBoost > 0;
            if (deedsBreath)
                tryBoost = (int)Math.Round(tryBoost * Math.Max(0.0, ServerConfig.deeds_breath_heal_mult.Value));

            // HARM CAP - Fixed damage for Harm life magic spells (reuses PropertyBool.UseDamageCap = 9039)
            // Normally, Harm spells apply the target's HealthDrain resistance modifier, which reduces
            // damage based on Life Magic Defense skill and any resistance buffs on the target.
            // When UseDamageCap is set on the equipped wand, we skip this modifier entirely so the
            // damage is a fixed random roll between the spell's raw Boost/MaxBoost values — no matter
            // how buffed or resistant the target is. This mirrors the melee UseDamageCap behavior
            // in DamageEvent.cs, which bypasses all damage modifiers for weapons with this property.
            var equippedWand = (this as Creature)?.GetEquippedWand();
            var useHarmCap = minBoostValue < 0
                && spell.VitalDamageType == DamageType.Health
                && equippedWand?.GetProperty(PropertyBool.UseDamageCap) == true;

            // Always calculate resistanceMod so it can be logged, but only apply it when useHarmCap is false.
            var rawRoll = tryBoost; // captured before any multiplier, so the debug log shows the true raw roll

            if (useHarmCap)
            {
                // equippedWand is guaranteed non-null here — useHarmCap requires equippedWand?.GetProperty(UseDamageCap) == true
                var rawCapMultiplier = equippedWand.GetProperty(PropertyFloat.DamageCapMultiplier) ?? 1.0;
                var damageCapMultiplier = (float)(rawCapMultiplier > 0 && !double.IsNaN(rawCapMultiplier) && !double.IsInfinity(rawCapMultiplier) ? rawCapMultiplier : 1.0);
                tryBoost = (int)Math.Round(tryBoost * damageCapMultiplier);
            }

            // MONSTER ARCHETYPES (owner 2026-10-20, "harms, drains"): a magic archetype's Harm on a player deals the zone's
            // spell_damage like its bolts (the retail Boost range is a few hundred points at most); its spell True Damage is
            // added after the Mana Barrier below, the way the projectile path adds it.
            var zcHarmTrue = 0f;
            Player zcHarmed = null;
            if (!useHarmCap && tryBoost < 0 && spell.VitalDamageType == DamageType.Health && player == null && creature != null
                && targetCreature is Player zcTarget && Creature.ZcArchetypeSpellDamage(creature, zcTarget, spell, out var zcBase, out var zcTrue))
            {
                tryBoost = -(int)Math.Round(zcBase);
                zcHarmTrue = zcTrue;
                zcHarmed = zcTarget;
            }

            var resistanceMod = targetCreature.GetResistanceMod(resistanceType);

            if (!useHarmCap)
                tryBoost = (int)Math.Round(tryBoost * resistanceMod);

            // per-monster DAMAGE MULTIPLIER (owner 2026-10-03: "cover harm, drain and DoTs too"): a monster's Harm on a
            // player - health damage only, like True Damage
            if (tryBoost < 0 && spell.VitalDamageType == DamageType.Health && player == null && creature != null && targetCreature is Player harmedPlayer)
            {
                var harmMult = ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(creature, harmedPlayer, creature.ZcOwnCastKind(spell));
                if (harmMult != 1f)
                    tryBoost = (int)Math.Round(tryBoost * (double)harmMult);
            }
            // DAMAGE TAKEN multiplier (owner 2026-10-05): any Harm on a Zone Control monster - not the capture wand's fixed cap
            // (useHarmCap), which stays unmodified like the melee UseDamageCap path. The life-aug bonus below is scaled by it too.
            var harmTakenMult = 1f;
            if (!(tryBoost < 0 && spell.VitalDamageType == DamageType.Health && player == null && creature != null && targetCreature is Player)
                && tryBoost < 0 && spell.VitalDamageType == DamageType.Health && !useHarmCap && !(targetCreature is Player))
            {
                harmTakenMult = ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(targetCreature);
                if (harmTakenMult != 1f)
                    tryBoost = (int)Math.Round(tryBoost * (double)harmTakenMult);
            }

            var traceAfterResist = tryBoost;

            if (player != null && minBoostValue < 0 && spell.VitalDamageType == DamageType.Health)
                log.Debug($"[HARM_CAP] {player.Name} cast {spell.Name} | range: {minBoostValue} to {maxBoostValue} | roll: {rawRoll} | resistanceMod: {resistanceMod:F4} ({resistanceType}) | useHarmCap: {useHarmCap} | tryBoost: {tryBoost}");

            int boost = tryBoost;

            // handle cloak damage proc for harm other
            var equippedCloak = targetCreature?.EquippedCloak;

            // the magic archetype's spell True Damage, scaled now (it is added after the barrier, below) so the T11+ cloak proc
            // sees the whole hit
            var zcHarmTrueFinal = zcHarmTrue > 0 && zcHarmed != null
                ? (float)Math.Round(zcHarmTrue * (double)ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(creature, zcHarmed, creature.ZcOwnCastKind(spell)))
                : 0f;

            // T11+ cloak procs (owner 2026-10-28): both parts of the Harm, before the barrier. Smoke Screen / Artful Dodger act
            // here; Calming Breeze / Asheron's Grace after it lands (below). PreHit is also this path's Grace / Cheat Death guard.
            // The caster's life-aug damage term is added further down; it is part of the hit the cloak acts on (review 2026-10-29), so
            // PreHit sees it too. Only when the proc changed the hit is the aug term taken from here - otherwise the code below adds
            // it exactly as before.
            var zcCloakProc = ZcCloakProc.None;
            var zcHarmAugIncluded = false;
            if (targetCreature != this && targetCreature is Player zcHarmTarget && spell.VitalDamageType == DamageType.Health
                && (tryBoost < 0 || zcHarmTrueFinal > 0))
            {
                var zcHarmAug = !useHarmCap && player != null && tryBoost < 0
                    ? (int)Math.Round(player.EffectiveLifeAugCount * (double)harmTakenMult) : 0;
                float zcHarmNormal = (tryBoost < 0 ? -tryBoost : 0) + zcHarmAug;
                var zcHarmNormalBefore = zcHarmNormal;
                var zcHarmBefore = zcHarmNormal + zcHarmTrueFinal;
                zcCloakProc = ZcCloakProcs.PreHit(zcHarmTarget, this, ref zcHarmNormal, ref zcHarmTrueFinal);

                // taken whole (Smoke Screen, a spent Artful Dodger charge, the Grace / Cheat Death window): nothing reaches health,
                // so stop here as the spell-bolt and melee paths do - no barrier, no "drains 0 points" lines (review 2026-10-29).
                // The proc printed its own message; keep the caster as the player's current attacker.
                var zcHarmAfter = zcHarmNormal + zcHarmTrueFinal;
                if (zcHarmAfter != zcHarmBefore && zcHarmAfter < 0.5f)
                {
                    if (creature != null)
                        zcHarmTarget.SetCurrentAttacker(creature);
                    return;
                }

                if (zcHarmNormal != zcHarmNormalBefore)
                {
                    tryBoost = boost = -(int)Math.Round(zcHarmNormal);
                    zcHarmAugIncluded = true;
                }
            }

            if (targetCreature != this && spell.VitalDamageType == DamageType.Health && tryBoost < 0)
            {
                var percent = (float)-tryBoost / targetCreature.Health.MaxValue;

                if (equippedCloak != null && Cloak.HasDamageProc(equippedCloak) && Cloak.RollProc(equippedCloak, percent))
                {
                    var reduced = -Cloak.GetReducedAmount(this, -tryBoost);

                    Cloak.ShowMessage(targetCreature, this, -tryBoost, -reduced);

                    tryBoost = boost = reduced;
                }
            }
            // Normally, life augs (gem count + Triune Weave) add a flat bonus to all Boost spell damage/healing.
            // When useHarmCap is active, we skip this so the damage stays within the spell's fixed raw range.
            // (a Deeds Breath qualifies on its original roll, so deeds_breath_heal_mult 0 still adds the life aug share)
            if (!useHarmCap && player != null && (tryBoost > 0 || deedsBreath))
            {
                tryBoost += deedsBreath
                    ? (int)Math.Round(player.EffectiveLifeAugCount * Math.Max(0.0, ServerConfig.deeds_breath_life_aug_mult.Value))
                    : (int)player.EffectiveLifeAugCount;

                // Scale heal proportionally to pet max health so player heals remain effective on 3000+ HP pets
                if (spell.VitalDamageType == DamageType.Health && targetCreature is CombatPet targetPet && targetPet.IsInMotelOrEncounter())
                {
                    var casterHp = player.Health?.MaxValue ?? 0;
                    var petHp = targetPet.Health?.MaxValue ?? 0;
                    if (casterHp > 0 && petHp > casterHp)
                    {
                        var scale = Math.Clamp((float)petHp / casterHp, 1.0f, 8.0f);
                        tryBoost = (int)Math.Round(tryBoost * scale);
                    }
                }
            }
            if (!useHarmCap && player != null && tryBoost < 0 && !zcHarmAugIncluded)   // a T11+ cloak proc already took it in (above)
            {
                // scaled by the zone's damage-taken multiplier like the rest of the Harm (1.0 everywhere else)
                tryBoost -= (int)Math.Round(player.EffectiveLifeAugCount * (double)harmTakenMult);
            }

            string srcVital;

            // Capture tryBoost after LuminanceAugment for debug (may have changed above)
            var tryBoostAfterAugment = tryBoost;

            // ── Mana Barrier (Harm-type spells) ──────────────────────────────────────────────────
            var mbResult = new ManaBarrierResult();
            if (spell.VitalDamageType == DamageType.Health && tryBoost < 0)
            {
                float fDamage = -tryBoost;
                if (targetCreature is Player targetPlayerMB)
                    mbResult = targetPlayerMB.TryAbsorbWithManaBarrier(ref fDamage, DamageType.Health);
                else if (targetCreature.HasManaBarrier)
                    mbResult = targetCreature.TryAbsorbWithManaBarrier(ref fDamage, DamageType.Health);
                tryBoost = -(int)Math.Round(fDamage);
            }
            // ─────────────────────────────────────────────────────────────────────

            // the magic archetype's spell True Damage (computed above), past the barrier, scaled like the rest of its hit (and
            // after the T11+ cloak proc, which can cancel or redirect it)
            if (zcHarmTrueFinal > 0)
                tryBoost -= (int)Math.Round(zcHarmTrueFinal);

            // A creature that refuses damage from this caster takes no harm/drain (heals still apply).
            if (tryBoost < 0 && !targetCreature.CanBeDamagedBy(this))
            {
                tryBoost = 0;
                (this as Player)?.NotifyPetsOnlyTarget(targetCreature);
            }

            var traceBefore = PetTrace.Enabled ? PetTrace.VitalCurrent(targetCreature, spell.VitalDamageType) : 0u;

            switch (spell.VitalDamageType)
            {
                case DamageType.Mana:
                    boost = targetCreature.UpdateVitalDelta(targetCreature.Mana, tryBoost);
                    srcVital = "mana";
                    break;
                case DamageType.Stamina:
                    boost = targetCreature.UpdateVitalDelta(targetCreature.Stamina, tryBoost);
                    srcVital = "stamina";
                    break;
                default:   // Health
                    boost = targetCreature.UpdateVitalDelta(targetCreature.Health, tryBoost);
                    srcVital = "health";

                    if (boost >= 0)
                        targetCreature.DamageHistory.OnHeal((uint)boost);
                    else
                        targetCreature.DamageHistory.Add(this, DamageType.Health, (uint)-boost);

                    // tiered dungeons: healing another player in a tier copy room counts as taking part in it
                    if (boost > 0 && player != null)
                        ACE.Server.Managers.TieredDungeons.TieredDungeonRuns.OnPlayerHealed(player, targetCreature, boost);

                    //if (targetPlayer != null && targetPlayer.Fellowship != null)
                    //targetPlayer.Fellowship.OnVitalUpdate(targetPlayer);

                    break;
            }

            if (PetTrace.Enabled)
                PetTrace.CombatBoost(this, targetCreature, spell, minBoostValue, maxBoostValue, rawRoll, resistanceType, resistanceMod, useHarmCap,
                    traceAfterResist, tryBoostAfterAugment, tryBoost, boost, mbResult.AmountAbsorbed, traceBefore);

            // Beneficial boost self-cast: apply healing that did not fit on the player (e.g. at full HP) to their active combat pet.
            if (ServerConfig.pet_self_boost_overflow_to_combat_pet.Value
                && player != null
                && ReferenceEquals(player, targetCreature)
                && spell.IsBeneficial
                && minBoostValue > 0
                && player.CurrentActivePet is CombatPet overflowPet
                && overflowPet.IsAlive
                && overflowPet.P_PetOwner == player)
            {
                var overflow = tryBoost - boost;
                if (overflow > 0)
                {
                    int petApplied = 0;
                    switch (spell.VitalDamageType)
                    {
                        case DamageType.Mana:
                            petApplied = overflowPet.UpdateVitalDelta(overflowPet.Mana, overflow);
                            break;
                        case DamageType.Stamina:
                            petApplied = overflowPet.UpdateVitalDelta(overflowPet.Stamina, overflow);
                            break;
                        default:
                            petApplied = overflowPet.UpdateVitalDelta(overflowPet.Health, overflow);
                            if (petApplied >= 0)
                                overflowPet.DamageHistory.OnHeal((uint)petApplied);
                            break;
                    }
                    if (petApplied > 0)
                    {
                        var vitalLabel = spell.VitalDamageType switch
                        {
                            DamageType.Mana => "mana",
                            DamageType.Stamina => "stamina",
                            _ => "healing",
                        };
                        player.SendChatMessage(player, $"{overflowPet.Name} receives {petApplied} excess {vitalLabel} from {spell.Name}.", ChatMessageType.Magic);
                    }
                    if (PetTrace.Enabled)
                        PetTrace.CombatBoostOverflow(player, overflowPet, spell, overflow, petApplied);
                }
            }

            if (player != null && minBoostValue < 0 && spell.VitalDamageType == DamageType.Health)
            {
                var lumBonus = !useHarmCap ? (int)player.EffectiveLifeAugCount : 0;
                log.Debug($"[HARM_CAP] {player.Name} -> {targetCreature.Name} | spell: {spell.Name} | lumBonus: {lumBonus} | tryBoost: {tryBoostAfterAugment} | finalBoost: {boost} | targetHP: {targetCreature.Health.Current}/{targetCreature.Health.MaxValue}");
            }

            if (player != null)
            {
                string casterMessage;

                if (player != targetCreature)
                {
                    if (spell.IsBeneficial)
                        casterMessage = $"With {spell.Name} you restore {boost} points of {srcVital} to {targetCreature.Name}.";
                    else
                    {
                        // Show actual damage landed after absorption; mbSuffix describes what the barrier blocked.
                        var displayHarm = Math.Abs(boost);
                        var mbSuffix = targetCreature is Player tP ? tP.GetManaBarrierSuffix(mbResult) : targetCreature.GetManaShieldSuffix(mbResult);
                        casterMessage = $"With {spell.Name} you drain {displayHarm} points of {srcVital} from {targetCreature.Name}.{mbSuffix}";
                    }
                }
                else
                {
                    var verb = spell.IsBeneficial ? "restore" : "drain";

                    casterMessage = $"You cast {spell.Name} and {verb} {Math.Abs(boost)} points of your {srcVital}.";
                }

                player.SendChatMessage(player, casterMessage, ChatMessageType.Magic);
            }

            if (targetCreature is Player targetPlayer && player != targetPlayer)
            {
                string targetMessage;

                if (spell.IsBeneficial)
                    targetMessage = $"{Name} casts {spell.Name} and restores {boost} points of your {srcVital}.";
                else
                {
                    // Show actual damage landed after absorption; mbSuffix describes what the barrier blocked.
                    var displayHarm = Math.Abs(boost);
                    var mbSuffix = targetPlayer.GetManaBarrierSuffix(mbResult);
                    targetMessage = $"{Name} casts {spell.Name} and drains {displayHarm} points of your {srcVital}.{mbSuffix}";

                    if (creature != null)
                        targetPlayer.SetCurrentAttacker(creature);
                }

                targetPlayer.SendChatMessage(player, targetMessage, ChatMessageType.Magic);
            }

            // T11+ cloak procs: Calming Breeze / Asheron's Grace, now that the Harm has landed
            if (zcCloakProc != ZcCloakProc.None && targetCreature is Player zcHarmed2)
                ZcCloakProcs.PostHit(zcHarmed2, zcCloakProc);

            if (targetCreature != this && boost < 0)
            {
                if (spell.VitalDamageType == DamageType.Health && targetCreature.IsAlive)
                {
                    if (equippedCloak != null && Cloak.HasProcSpell(equippedCloak))
                    {
                        var pct = (float)-boost / targetCreature.Health.MaxValue;

                        var actionChain = new ActionChain();
                        actionChain.AddDelayForOneTick();
                        actionChain.AddAction(this, ActionType.WorldObjectMagic_TryProcCloakSpell, () => Cloak.TryProcSpell(targetCreature, this, equippedCloak, pct));
                        actionChain.EnqueueChain();
                    }
                }

                var emoteChain = new ActionChain();
                emoteChain.AddDelayForOneTick();
                emoteChain.AddAction(targetCreature, ActionType.EmoteManager_OnDamage, () => targetCreature.EmoteManager.OnDamage(creature, spell.VitalDamageType));
                emoteChain.EnqueueChain();
            }

            HandleBoostTransferDeath(creature, targetCreature);
        }

        /// <summary>
        /// Returns the boost resistance for a damage type
        /// </summary>
        private static ResistanceType GetBoostResistanceType(DamageType damageType)
        {
            switch (damageType)
            {
                case DamageType.Health:
                    return ResistanceType.HealthBoost;
                case DamageType.Stamina:
                    return ResistanceType.StaminaBoost;
                case DamageType.Mana:
                    return ResistanceType.ManaBoost;
                default:
                    return ResistanceType.Undef;
            }
        }

        /// <summary>
        /// Returns the drain resistance for a damage type
        /// </summary>
        private static ResistanceType GetDrainResistanceType(DamageType damageType)
        {
            switch (damageType)
            {
                case DamageType.Health:
                    return ResistanceType.HealthDrain;
                case DamageType.Stamina:
                    return ResistanceType.StaminaDrain;
                case DamageType.Mana:
                    return ResistanceType.ManaDrain;
                default:
                    return ResistanceType.Undef;
            }
        }

        /// <summary>
        /// Returns the boost resistance type for a vital
        /// </summary>
        private static ResistanceType GetBoostResistanceType(PropertyAttribute2nd vital)
        {
            switch (vital)
            {
                case PropertyAttribute2nd.Health:
                    return ResistanceType.HealthBoost;
                case PropertyAttribute2nd.Stamina:
                    return ResistanceType.StaminaBoost;
                case PropertyAttribute2nd.Mana:
                    return ResistanceType.ManaBoost;
                default:
                    return ResistanceType.Undef;
            }
        }

        /// <summary>
        /// Returns the drain resistance type for a vital
        /// </summary>
        private static ResistanceType GetDrainResistanceType(PropertyAttribute2nd vital)
        {
            switch (vital)
            {
                case PropertyAttribute2nd.Health:
                    return ResistanceType.HealthDrain;
                case PropertyAttribute2nd.Stamina:
                    return ResistanceType.StaminaDrain;
                case PropertyAttribute2nd.Mana:
                    return ResistanceType.ManaDrain;
                default:
                    return ResistanceType.Undef;
            }
        }

        /// <summary>
        /// Checks for death from a boost / transfer spell
        /// </summary>
        private static void HandleBoostTransferDeath(Creature caster, Creature target)
        {
            if (caster != null && caster.IsDead)
            {
                caster.OnDeath(caster.DamageHistory.LastDamager, DamageType.Health, false);
                caster.Die();
            }

            if (target != null && target.IsDead && target != caster)
            {
                target.OnDeath(target.DamageHistory.LastDamager, DamageType.Health, false);
                target.Die();
            }
        }

        /// <summary>
        /// Handles casting SpellType.Transfer spells
        /// usually for Life Magic, ie. Stamina to Mana, Drain
        /// </summary>
        private void HandleCastSpell_Transfer(Spell spell, Creature targetCreature)
        {
            var player = this as Player;
            var creature = this as Creature;

            // prevent double deaths from indirect casts
            // caster is already checked in player/monster, and re-checking caster here would break death emotes such as bunny smite
            if (targetCreature != null && targetCreature.IsDead)
                return;

            // source and destination can be the same creature, or different creatures
            var caster = this as Creature;
            var transferSource = spell.TransferFlags.HasFlag(TransferFlags.CasterSource) ? caster : targetCreature;
            var destination = spell.TransferFlags.HasFlag(TransferFlags.CasterDestination) ? caster : targetCreature;

            // Calculate vital changes
            uint srcVitalChange, destVitalChange;

            // Drain Resistances - allows one to partially resist drain health/stamina/mana and harm attacks (not including other life transfer spells).
            var isDrain = spell.TransferFlags.HasFlag(TransferFlags.TargetSource | TransferFlags.CasterDestination);

            // A drain takes from a source that must accept damage from this caster - a mating guardian only
            // from its parent pets. Harm spells get the same rule in HandleCastSpell_Boost; a drain changes
            // vitals directly and never passes TakeDamage, so without this a bystander could drain a guardian
            // to death. Non-drain transfers are unaffected.
            if (isDrain && !transferSource.CanBeDamagedBy(this))
            {
                (this as Player)?.NotifyPetsOnlyTarget(transferSource);
                return;
            }

            var drainMod = isDrain ? (float)transferSource.GetResistanceMod(GetDrainResistanceType(spell.Source)) : 1.0f;

            srcVitalChange = (uint)Math.Round(transferSource.GetCreatureVital(spell.Source).Current * spell.Proportion * drainMod);

            // TransferCap caps both srcVitalChange and destVitalChange
            // https://asheron.fandom.com/wiki/Announcements_-_2003/01_-_The_Slumbering_Giant#Letter_to_the_Players

            if (spell.TransferCap != 0 && srcVitalChange > spell.TransferCap)
                srcVitalChange = (uint)spell.TransferCap;

            // MONSTER ARCHETYPES (owner 2026-10-20, "harms, drains"): a magic archetype's Drain Health on a player takes the
            // zone's spell_damage (+ spell True Damage) instead of a share of the player's current health, and is NOT shrunk
            // to what the caster is missing below - a full-health monster would otherwise drain about nothing.
            var zcDrain = false;
            var zcDrainTrueLeft = 0f;
            if (isDrain && spell.Source == PropertyAttribute2nd.Health && transferSource is Player zcDrained && creature != null
                && Creature.ZcArchetypeSpellDamage(creature, zcDrained, spell, out var zcDrainBase, out var zcDrainTrue))
            {
                // True Damage stays apart and lands after the Mana Barrier and the cloak, as on the projectile path
                srcVitalChange = (uint)Math.Clamp(Math.Round(zcDrainBase * drainMod), 0, zcDrained.Health.Current);
                zcDrainTrueLeft = zcDrainTrue;
                zcDrain = true;
            }

            var drainTakenMult = 1f;

            // per-monster DAMAGE MULTIPLIER (owner 2026-10-03: "cover harm, drain and DoTs too"): a monster's Drain Health on a
            // player, after the spell's cap, never more than the player has
            if (isDrain && spell.Source == PropertyAttribute2nd.Health && srcVitalChange > 0 && transferSource is Player drainedPlayer && this is Creature drainer)
            {
                var drainMult = ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(drainer, drainedPlayer, (drainer as Creature)?.ZcOwnCastKind(spell));
                if (drainMult != 1f)
                    srcVitalChange = (uint)Math.Min(Math.Round(srcVitalChange * (double)drainMult), drainedPlayer.Health.Current);
            }
            // DAMAGE TAKEN multiplier (owner 2026-10-05): any Drain Health on a Zone Control monster (the life-aug bonus added to
            // the drain below is scaled by it too)
            else if (isDrain && spell.Source == PropertyAttribute2nd.Health && srcVitalChange > 0 && !(transferSource is Player))
            {
                drainTakenMult = ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(transferSource);
                if (drainTakenMult != 1f)
                    srcVitalChange = (uint)Math.Min(Math.Round(srcVitalChange * (double)drainTakenMult), transferSource.Health.Current);
                // the spell's TransferCap still caps the drain (and with it the heal below)
                if (spell.TransferCap != 0 && srcVitalChange > spell.TransferCap)
                    srcVitalChange = (uint)spell.TransferCap;
            }

            // should healing resistances be applied here?
            var boostMod = isDrain ? (float)destination.GetResistanceMod(GetBoostResistanceType(spell.Destination)) : 1.0f;

            destVitalChange = (uint)Math.Round(srcVitalChange * (1.0f - spell.LossPercent) * boostMod);

            // the magic archetype's spell True Damage, scaled now (it is added after the barrier and the cloak, below) so the
            // T11+ cloak proc sees the whole drain
            var zcDrainTrueFinal = zcDrain && zcDrainTrueLeft > 0 && transferSource is Player zcDrainTrueTarget && creature != null
                ? (float)Math.Round(zcDrainTrueLeft * (double)ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(creature, zcDrainTrueTarget, creature.ZcOwnCastKind(spell)))
                : 0f;

            // T11+ cloak procs (owner 2026-10-28): both parts of the drain, before the barrier as on every other path. Smoke Screen
            // and waiting Artful Dodger charges act here; the rest after the drain lands (below). PreHit is also this path's Grace /
            // Cheat Death guard. The caster's gain is re-derived from what is left; the heal cap below still applies.
            // The caster's life-aug term, added to the drain further down, is part of the hit too (review 2026-10-29: as for Harm);
            // when the proc changed the hit, the share of it that is left is added below in its place, otherwise it is added below
            // exactly as before.
            var zcCloakProc = ZcCloakProc.None;
            var zcDrainAugIncluded = false;
            uint zcDrainAugLeft = 0;
            if (isDrain && spell.Source == PropertyAttribute2nd.Health && transferSource != this && transferSource is Player zcDrainTarget)
            {
                var zcDrainAug = player != null && srcVitalChange > 0
                    ? (uint)Math.Round(player.EffectiveLifeAugCount * (double)drainTakenMult) : 0u;
                float zcDrainNormal = srcVitalChange + zcDrainAug;
                var zcDrainNormalBefore = zcDrainNormal;
                var zcDrainBefore = zcDrainNormal + zcDrainTrueFinal;
                zcCloakProc = ZcCloakProcs.PreHit(zcDrainTarget, this, ref zcDrainNormal, ref zcDrainTrueFinal);

                // taken whole (Smoke Screen, a spent Artful Dodger charge, the Grace / Cheat Death window): nothing is drained and
                // the caster gains nothing, so stop here as the other paths do - no "lose 0 / gain 0 points" lines (review
                // 2026-10-29). The proc printed its own message; keep the caster as the player's current attacker.
                var zcDrainAfter = zcDrainNormal + zcDrainTrueFinal;
                if (zcDrainAfter != zcDrainBefore && zcDrainAfter < 0.5f)
                {
                    if (destination is Creature zcDrainAttacker)
                        zcDrainTarget.SetCurrentAttacker(zcDrainAttacker);
                    return;
                }

                // a partial Artful Dodger payment: TakeOnStamina scaled both parts of the hit by the share stamina could not pay
                // for. That share is split back over the base drain and the caster's life-aug term, so the rest of the path runs
                // as it does for an unredirected drain: the barrier and the caster's gain see the base drain only, and the aug
                // term's share is added where the aug term always is (review 2026-10-29: the gain was taken from the augmented
                // hit, so a small stamina payment could heal the caster more than the same drain with no proc).
                // What is left is rounded ONCE and split in whole points, so no point is lost to rounding each part (review
                // 2026-10-29). The aug term takes its share rounded down, the base drain the rest - at least 1 point of a hit that
                // has any left, since the aug term is only added to a drain that moves something below - and never more than the
                // base drain was.
                if (zcDrainNormal != zcDrainNormalBefore)
                {
                    var zcDrainLeft = zcDrainNormalBefore > 0 ? zcDrainNormal / zcDrainNormalBefore : 0f;
                    var zcDrainLeftTotal = (uint)Math.Round(zcDrainNormal);
                    var zcDrainAugShare = Math.Min(zcDrainLeftTotal, (uint)Math.Floor(zcDrainAug * zcDrainLeft));
                    var zcDrainBaseShare = Math.Min(srcVitalChange, zcDrainLeftTotal - zcDrainAugShare);
                    if (zcDrainBaseShare == 0 && zcDrainLeftTotal > 0)
                        zcDrainBaseShare = Math.Min(1u, srcVitalChange);
                    srcVitalChange = zcDrainBaseShare;
                    destVitalChange = (uint)Math.Round(srcVitalChange * (1.0f - spell.LossPercent) * boostMod);
                    zcDrainAugLeft = zcDrainLeftTotal - zcDrainBaseShare;
                    zcDrainAugIncluded = true;
                }
            }

            // ── Mana Barrier (Drain-type spells) ──────────────────────────────────────────────────
            var mbResult = new ManaBarrierResult();
            if (isDrain && spell.Source == PropertyAttribute2nd.Health && srcVitalChange > 0)
            {
                float fDamage = srcVitalChange;
                mbResult = transferSource.TryAbsorbWithManaBarrier(ref fDamage, DamageType.Health);
                srcVitalChange = (uint)Math.Round(fDamage);

                // Re-calculate destination gain based on actual health drained.
                // If Mana Barrier absorbed it all, the caster gains nothing.
                destVitalChange = (uint)Math.Round(srcVitalChange * (1.0f - spell.LossPercent) * boostMod);
            }
            // ─────────────────────────────────────────────────────────────────────

            // scale srcVitalChange to destVitalChange?
            var missingDest = destination.GetCreatureVital(spell.Destination).Missing;

            var maxDestVitalChange = missingDest;
            if (spell.TransferCap != 0 && maxDestVitalChange > spell.TransferCap)
                maxDestVitalChange = (uint)spell.TransferCap;

            if (zcDrain && destVitalChange > maxDestVitalChange)
                destVitalChange = maxDestVitalChange;      // the archetype drain keeps its damage; only the heal is capped
            else if (destVitalChange > maxDestVitalChange)
            {
                var scalar = (float)maxDestVitalChange / destVitalChange;

                srcVitalChange = (uint)Math.Round(srcVitalChange * scalar);
                destVitalChange = maxDestVitalChange;
            }

            // handle cloak damage procs for drain health other
            var equippedCloak = targetCreature?.EquippedCloak;

            if (isDrain && spell.Source == PropertyAttribute2nd.Health)
            {
                var percent = (float)srcVitalChange / targetCreature.Health.MaxValue;

                if (equippedCloak != null && Cloak.HasDamageProc(equippedCloak) && Cloak.RollProc(equippedCloak, percent))
                {
                    var reduced = Cloak.GetReducedAmount(this, srcVitalChange);

                    Cloak.ShowMessage(targetCreature, this, srcVitalChange, reduced);

                    srcVitalChange = reduced;
                    destVitalChange = (uint)Math.Round(srcVitalChange * (1.0f - spell.LossPercent) * boostMod);
                    if (zcDrain && destVitalChange > maxDestVitalChange)
                        destVitalChange = maxDestVitalChange;
                }
            }

            // the magic archetype's spell True Damage (computed above), past the barrier and the cloak, scaled like the
            // rest of its drain, never more than the player has
            if (zcDrainTrueFinal > 0 && transferSource is Player zcTrueTarget)
            {
                var add = Math.Round((double)zcDrainTrueFinal);
                srcVitalChange = (uint)Math.Clamp(srcVitalChange + add, 0, zcTrueTarget.Health.Current);
            }

            if (player != null)
            {
                // Only boost a transfer that is actually moving something. These are unsigned
                // magnitudes, so subtracting from a zero change wraps to ~uint.MaxValue.
                // (a T11+ cloak proc that changed the drain: only the share of the aug term it left, worked out above)
                if (srcVitalChange > 0)
                    srcVitalChange += zcDrainAugIncluded
                        ? zcDrainAugLeft
                        : (uint)Math.Round(player.EffectiveLifeAugCount * (double)drainTakenMult);   // 1.0 off Zone Control monsters

                if (destVitalChange > 0)
                    destVitalChange += (uint)player.EffectiveLifeAugCount;
            }

            string srcVital, destVital;

            // [PetTrace] requested amounts and the vitals before the transfer lands.
            var traceSrcRequested = srcVitalChange;
            var traceDstRequested = destVitalChange;
            uint traceSrcBefore = 0, traceDstBefore = 0;
            if (PetTrace.Enabled)
            {
                traceSrcBefore = transferSource.GetCreatureVital(spell.Source)?.Current ?? 0;
                traceDstBefore = destination.GetCreatureVital(spell.Destination)?.Current ?? 0;
            }

            // Apply the change in vitals to the source
            switch (spell.Source)
            {
                case PropertyAttribute2nd.Mana:
                    srcVital = "mana";
                    srcVitalChange = (uint)-transferSource.UpdateVitalDelta(transferSource.Mana, -(int)srcVitalChange);
                    break;
                case PropertyAttribute2nd.Stamina:
                    srcVital = "stamina";
                    srcVitalChange = (uint)-transferSource.UpdateVitalDelta(transferSource.Stamina, -(int)srcVitalChange);
                    break;
                default:   // Health
                    srcVital = "health";
                    srcVitalChange = (uint)-transferSource.UpdateVitalDelta(transferSource.Health, -(int)srcVitalChange);

                    transferSource.DamageHistory.Add(this, DamageType.Health, srcVitalChange);

                    //var sourcePlayer = source as Player;
                    //if (sourcePlayer != null && sourcePlayer.Fellowship != null)
                    //sourcePlayer.Fellowship.OnVitalUpdate(sourcePlayer);

                    break;
            }

            // Apply the scaled change in vitals to the caster
            switch (spell.Destination)
            {
                case PropertyAttribute2nd.Mana:
                    destVital = "mana";
                    destVitalChange = (uint)destination.UpdateVitalDelta(destination.Mana, destVitalChange);
                    break;
                case PropertyAttribute2nd.Stamina:
                    destVital = "stamina";
                    destVitalChange = (uint)destination.UpdateVitalDelta(destination.Stamina, destVitalChange);
                    break;
                default:   // Health
                    destVital = "health";
                    destVitalChange = (uint)destination.UpdateVitalDelta(destination.Health, destVitalChange);

                    destination.DamageHistory.OnHeal(destVitalChange);

                    // tiered dungeons: a transfer that heals ANOTHER player in a tier copy room counts as taking part
                    // (a drain onto the caster itself does not - OnPlayerHealed skips self-heals)
                    if (destVitalChange > 0 && player != null)
                        ACE.Server.Managers.TieredDungeons.TieredDungeonRuns.OnPlayerHealed(player, destination, destVitalChange);

                    //var destPlayer = destination as Player;
                    //if (destPlayer != null && destPlayer.Fellowship != null)
                    //destPlayer.Fellowship.OnVitalUpdate(destPlayer);

                    break;
            }

            if (PetTrace.Enabled)
                PetTrace.CombatTransfer(this, targetCreature, spell, transferSource, destination, isDrain, drainMod, boostMod,
                    traceSrcRequested, traceDstRequested, mbResult.AmountAbsorbed, srcVitalChange, destVitalChange,
                    traceSrcBefore, traceDstBefore,
                    transferSource.GetCreatureVital(spell.Source)?.Current ?? 0, destination.GetCreatureVital(spell.Destination)?.Current ?? 0);

            // You gain 52 points of health due to casting Drain Health Other I on Olthoi Warrior
            // You lose 22 points of mana due to casting Incantation of Infuse Mana Other on High-Voltage VI
            // You lose 12 points of mana due to Zofrit Zefir casting Drain Mana Other II on you

            // You cast Stamina to Mana Self I on yourself and lose 50 points of stamina and also gain 45 points of mana
            // You cast Stamina to Health Self VI on yourself and fail to affect your  stamina and also gain 1 point of health

            // unverified:
            // You gain X points of vital due to caster casting spell on you
            // You lose X points of vital due to caster casting spell on you

            var playerSource = transferSource as Player;
            var playerDestination = destination as Player;

            string sourceMsg = null, targetMsg = null;

            if (playerSource != null && playerDestination != null && transferSource.Guid == destination.Guid)
            {
                sourceMsg = $"You cast {spell.Name} on yourself and lose {srcVitalChange} points of {srcVital} and also gain {destVitalChange} points of {destVital}";
            }
            else
            {
                if (playerSource != null)
                {
                    if (transferSource == this)
                        sourceMsg = $"You lose {srcVitalChange} points of {srcVital} due to casting {spell.Name} on {targetCreature.Name}";
                    else
                        targetMsg = $"You lose {srcVitalChange} points of {srcVital} due to {caster.Name} casting {spell.Name} on you";

                    if (destination is Creature creatureDestination)
                        playerSource.SetCurrentAttacker(creatureDestination);
                }

                if (playerDestination != null)
                {
                    if (destination == this)
                        sourceMsg = $"You gain {destVitalChange} points of {destVital} due to casting {spell.Name} on {targetCreature.Name}";
                    else
                        targetMsg = $"You gain {destVitalChange} points of {destVital} due to {caster.Name} casting {spell.Name} on you";
                }
            }

            if (player != null && sourceMsg != null)
            {
                var mbSuffix = isDrain && transferSource != player ? (transferSource is Player tP ? tP.GetManaBarrierSuffix(mbResult) : transferSource.GetManaShieldSuffix(mbResult)) : "";
                player.SendChatMessage(player, sourceMsg + mbSuffix, ChatMessageType.Magic);
            }

            if (targetCreature is Player targetPlayer && targetMsg != null)
            {
                var mbSuffix = isDrain && transferSource == targetPlayer ? targetPlayer.GetManaBarrierSuffix(mbResult) : "";
                targetPlayer.SendChatMessage(caster, targetMsg + mbSuffix, ChatMessageType.Magic);
            }

            // T11+ cloak procs: Calming Breeze / Asheron's Grace, now that the drain has landed
            if (zcCloakProc != ZcCloakProc.None && transferSource is Player zcDrainHit)
                ZcCloakProcs.PostHit(zcDrainHit, zcCloakProc);

            if (isDrain && srcVitalChange > 0)
            {
                if (spell.Source == PropertyAttribute2nd.Health && targetCreature.IsAlive)
                {
                    if (equippedCloak != null && Cloak.HasProcSpell(equippedCloak))
                    {
                        var pct = (float)srcVitalChange / targetCreature.Health.MaxValue;

                        var actionChain = new ActionChain();
                        actionChain.AddDelayForOneTick();
                        actionChain.AddAction(this, ActionType.WorldObjectMagic_TryProcCloakSpell, () => Cloak.TryProcSpell(targetCreature, this, equippedCloak, pct));
                        actionChain.EnqueueChain();
                    }
                }

                var drainDamageType = spell.Source switch
                {
                    PropertyAttribute2nd.Stamina => DamageType.Stamina,
                    PropertyAttribute2nd.Mana => DamageType.Mana,
                    _ => DamageType.Health
                };

                var emoteChain = new ActionChain();
                emoteChain.AddDelayForOneTick();
                emoteChain.AddAction(targetCreature, ActionType.EmoteManager_OnDamage, () => targetCreature.EmoteManager.OnDamage(creature, drainDamageType));
                emoteChain.EnqueueChain();
            }

            HandleBoostTransferDeath(creature, targetCreature);
        }

        /// <summary>
        /// Handles casting SpellType.Projectile / LifeProjectile / EnchantmentProjectile spells
        /// </summary>
        private void HandleCastSpell_Projectile(Spell spell, WorldObject target, WorldObject itemCaster, WorldObject weapon, bool isWeaponSpell, bool fromProc)
        {
            uint damage = 0;
            var caster = this as Creature;
            var damageType = DamageType.Undef;

            if (spell.School == MagicSchool.LifeMagic)
            {
                if (spell.Name.Contains("Blight"))
                {
                    var traceBefore = PetTrace.Enabled ? caster.Mana.Current : 0u;
                    var tryDamage = (int)Math.Round(caster.GetCreatureVital(PropertyAttribute2nd.Mana).Current * spell.DrainPercentage);
                    damage = (uint)-caster.UpdateVitalDelta(caster.Mana, -tryDamage);
                    damageType = DamageType.Mana;
                    if (PetTrace.Enabled) PetTrace.CombatLifeCost(caster, spell, DamageType.Mana, tryDamage, damage, traceBefore);
                }
                else if (spell.Name.Contains("Tenacity"))
                {
                    var traceBefore = PetTrace.Enabled ? caster.Stamina.Current : 0u;
                    var tryDamage = (int)Math.Round(caster.GetCreatureVital(PropertyAttribute2nd.Stamina).Current * spell.DrainPercentage);
                    damage = (uint)-caster.UpdateVitalDelta(caster.Stamina, -tryDamage);
                    damageType = DamageType.Stamina;
                    if (PetTrace.Enabled) PetTrace.CombatLifeCost(caster, spell, DamageType.Stamina, tryDamage, damage, traceBefore);
                }
                else
                {
                    var traceBefore = PetTrace.Enabled ? caster.Health.Current : 0u;
                    var tryDamage = (int)Math.Round(caster.GetCreatureVital(PropertyAttribute2nd.Health).Current * spell.DrainPercentage);
                    damage = (uint)-caster.UpdateVitalDelta(caster.Health, -tryDamage);
                    caster.DamageHistory.Add(this, DamageType.Health, damage);
                    damageType = DamageType.Health;
                    if (PetTrace.Enabled) PetTrace.CombatLifeCost(caster, spell, DamageType.Health, tryDamage, damage, traceBefore);

                    //if (player != null && player.Fellowship != null)
                    //player.Fellowship.OnVitalUpdate(player);
                }
            }

            CreateSpellProjectiles(spell, target, weapon, isWeaponSpell, fromProc, damage);

            // For ring spells cast by a player, apply guaranteed radius-based area damage
            // unless the player has opted into Classic mode (physics collision / multi-hit).
            // `damage` is the vital drained above for LifeProjectile spells (0 otherwise) — it must be
            // forwarded, since those spells derive their damage from the drain and not from Min/Max.
            if (SpellProjectile.GetProjectileSpellType(spell.Id) == ProjectileSpellType.Ring
                && this is Player ringPlayer
                && !(ringPlayer.GetProperty(PropertyBool.ClassicRingAoe) ?? false))
            {
                // Carry the proc flag and the authored ring band through - a ring's damage AND its
                // combat message are both produced inside that method, never on the projectile path.
                // GATED 2026-09-10 (review). The authored ring band was read with no toggle check, so
                // with zonecontrol_enabled OFF a ZC-stamped weapon still REPLACED the base with its
                // band (~9,440) while the crit term fell back to the spell's own retail derivation
                // (Spell.MaxDamage * 0.5f, ~42) - a hit that cannot meaningfully crit. Ruling 1 says
                // ZC powers go fully inert when the toggle is off, and ZcPowerSuppressed already
                // encodes exactly that (plus the weapon zone lock), so the band now vanishes with the
                // rest of the weapon's ZC power instead of being left stranded.
                // 🔴 ONE GATE FOR THE WHOLE ZC-PROC HANDOFF (2026-09-10, second parity sweep).
                // Baseline called this method as `ApplyRingSpellAreaDamage(spell, lifeProjectileDamage: damage)`
                // - fromProc took its DEFAULT false, so the proccing item never reached the method at all.
                // The series began passing fromProc/procWeapon/procBaseDamage/procVariance unconditionally,
                // which is right for ZC Cast-on-Strike and wrong for the ~11,700 retail Ring Glyph crafts.
                // `zcProc` is that handoff: true only for a ZC-stamped proc, and everything below keys off it
                // so the four arguments can never disagree with each other again.
                var zcProc = fromProc
                    && ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApplyToPlayerGear(weapon)
                    && !ZcProcSuppressed(weapon, ringPlayer);   // jewelry: the worn lock (2026-10-06), as in TryProcItem

                var zcRingB = zcProc
                    ? (weapon?.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcRingDamagePropId) ?? 0)
                    : 0;
                // WHY EACH ARGUMENT KEYS OFF zcProc AND NOT fromProc:
                //
                // procWeapon - the method resolves `weapon = procWeapon ?? GetEquippedWand()`. Baseline
                //   used the WAND SLOT only, null on a melee/missile character, so every weapon-derived
                //   term took its default. Ungated, a retail Ring Glyph inherited the PROCCING weapon's
                //   stats: crit chance 0.05 -> up to 0.50 (Critical Strike), crit damage mod 1.0 -> up
                //   to 6.0 (Crippling Blow), plus rending (to x2.5), slayer and heritage baseline never
                //   applied. That was the "players critting insanely hard" report.
                //
                // fromProc - baseline let this DEFAULT to false on the ring path, and three consumers
                //   read it: Player_Magic.cs:1827 gates the Smart Ring multi-proc loop (baseline ran the
                //   damage loop 1-3x, forcing true pins it at 1), :2218 fires the equipped cloak's proc
                //   per hit target, and :2229 awards the War/Void Proficiency tick. Forcing it true was
                //   three silent LOSSES for retail proc rings - the opposite direction to procWeapon,
                //   which is exactly why both need the same gate rather than separate judgement.
                //
                // The underlying change is RIGHT for ZC Cast-on-Strike - a proc ring comes off a dagger
                // or bow, not the wand slot, and rend was silently vanishing - so it is kept for
                // ZC-stamped gear and reverted to baseline for retail, per the 100% restore.
                ringPlayer.ApplyRingSpellAreaDamage(spell, lifeProjectileDamage: damage,
                    fromProc: zcProc, procBaseDamage: zcRingB, procWeapon: zcProc ? weapon : null,
                    procVariance: zcProc
                        ? (weapon?.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcRingVariancePropId) ?? 0)
                        : 0,
                    // A proc ring always lands on the creature whose hit triggered it (melee can hit
                    // through doors by design), even when ring line of sight is on. Proc rings are
                    // untargeted (target is null), so fall back to the trigger TryProcOneSpell recorded.
                    // No exemption when the proc came off a non-projectile cast, which never had to reach
                    // its target (a vuln through a wall), see RingProcTriggerUnreached.
                    losExempt: fromProc && !ringPlayer.RingProcTriggerUnreached ? (target ?? ringPlayer.RingProcTrigger) : null,
                    // T11+ low-tier PROC resist (owner 2026-10-06): PROCS only - the real proccing item, separate from procWeapon,
                    // which stays null for a retail proc ring by design (see zcProc above). A hand-cast ring is never gated.
                    lowTierItem: fromProc ? weapon : null);
            }

            if (spell.School == MagicSchool.LifeMagic)
            {
                if (caster.Health.Current <= 0)
                {
                    // should this be possible?
                    var lastDamager = caster != null ? new DamageHistoryInfo(caster) : null;

                    caster.OnDeath(lastDamager, damageType, false);
                    caster.Die();
                }
            }
        }

        /// <summary>
        /// Handles casting SpellType.PortalLink spells
        /// </summary>
        private void HandleCastSpell_PortalLink(Spell spell, WorldObject target)
        {
            if (this is not Player player) return;

            if (player.IsOlthoiPlayer)
            {
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.OlthoiCanOnlyRecallToLifestone));
                return;
            }

            switch ((SpellId)spell.Id)
            {
                case SpellId.LifestoneTie1:  // Lifestone Tie

                    if (target.WeenieType == WeenieType.LifeStone)
                    {
                        // Personal Lifestone (2026-11-14): only its owner may tie to it, and only while it stands
                        if (target is Lifestone lifestone && !lifestone.CheckPersonalLifestoneAccess(player))
                            break;   // it already told the player why

                        player.SendChatMessage(this, "You have successfully linked with the life stone.", ChatMessageType.Magic);
                        player.LinkedLifestone = target.Location;
                        if (target is Lifestone tied && tied.IsPersonalLifestone)
                            player.RecordPersonalLifestoneSpot(PositionType.LinkedLifestone, player.LinkedLifestone);   // for /plstone audit
                    }
                    else
                        player.SendChatMessage(this, "You cannot link that.", ChatMessageType.Magic);

                    break;

                case SpellId.PortalTie1:    // Primary Portal Tie
                case SpellId.PortalTie2:    // Secondary Portal Tie

                    if (target.WeenieType != WeenieType.Portal)
                    {
                        player.SendChatMessage(this, "You cannot link that.", ChatMessageType.Magic);
                        break;
                    }

                    var targetPortal = target as Portal;

                    var summoned = targetPortal.OriginalPortal != null;

                    var targetDID = summoned ? targetPortal.OriginalPortal : targetPortal.WeenieClassId;

                    var tiePortal = GetPortal(targetDID.Value);

                    if (tiePortal == null)
                    {
                        player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouCannotLinkToThatPortal));
                        break;
                    }

                    var result = tiePortal.CheckUseRequirements(player);

                    if (!result.Success && result.Message != null)
                        player.Session.Network.EnqueueSend(result.Message);

                    if (tiePortal.NoTie || !result.Success)
                    {
                        player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouCannotLinkToThatPortal));
                        break;
                    }

                    var isPrimary = spell.Id == (int)SpellId.PortalTie1;

                    if (isPrimary)
                    {
                        player.LinkedPortalOneDID = targetDID;
                        player.SetProperty(PropertyBool.LinkedPortalOneSummon, summoned);
                    }
                    else
                    {
                        player.LinkedPortalTwoDID = targetDID;
                        player.SetProperty(PropertyBool.LinkedPortalTwoSummon, summoned);
                    }

                    player.SendChatMessage(this, "You have successfully linked with the portal.", ChatMessageType.Magic);
                    break;
            }
        }

        /// <summary>
        /// Returns a Portal object for a WCID
        /// </summary>
        private static Portal GetPortal(uint wcid)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(wcid);

            return WorldObjectFactory.CreateWorldObject(weenie, new ObjectGuid(wcid)) as Portal;
        }

        /// <summary>
        /// Handles casting SpellType.PortalRecall spells
        /// </summary>
        private void HandleCastSpell_PortalRecall(Spell spell, Creature targetCreature)
        {
            var player = this as Player;

            if (player != null && player.IsOlthoiPlayer)
            {
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.OlthoiCanOnlyRecallToLifestone));
                return;
            }

            var creature = this as Creature;

            var targetPlayer = targetCreature as Player;

            if (player != null && player.PKTimerActive)
            {
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouHaveBeenInPKBattleTooRecently));
                return;
            }

            PositionType recall = PositionType.Undef;
            uint? recallDID = null;

            // verify pre-requirements for recalls

            switch ((SpellId)spell.Id)
            {
                case SpellId.PortalRecall:       // portal recall

                    if (targetPlayer.LastPortalDID == null)
                    {
                        // You must link to a portal to recall it!
                        targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieError(targetPlayer.Session, WeenieError.YouMustLinkToPortalToRecall));
                    }
                    else
                    {
                        recall = PositionType.LastPortal;
                        recallDID = targetPlayer.LastPortalDID;
                    }
                    break;

                case SpellId.LifestoneRecall1:   // lifestone recall

                    if (targetPlayer.GetPosition(PositionType.LinkedLifestone) == null)
                    {
                        // You must link to a lifestone to recall it!
                        targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieError(targetPlayer.Session, WeenieError.YouMustLinkToLifestoneToRecall));
                    }
                    else
                        recall = PositionType.LinkedLifestone;
                    break;

                case SpellId.LifestoneSending1:

                    if (player != null && player.GetPosition(PositionType.Sanctuary) != null)
                        recall = PositionType.Sanctuary;
                    else if (targetPlayer != null && targetPlayer.GetPosition(PositionType.Sanctuary) != null)
                        recall = PositionType.Sanctuary;

                    break;

                case SpellId.PortalTieRecall1:   // primary portal tie recall

                    if (targetPlayer.LinkedPortalOneDID == null)
                    {
                        // You must link to a portal to recall it!
                        targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieError(targetPlayer.Session, WeenieError.YouMustLinkToPortalToRecall));
                    }
                    else
                    {
                        recall = PositionType.LinkedPortalOne;
                        recallDID = targetPlayer.LinkedPortalOneDID;
                    }
                    break;

                case SpellId.PortalTieRecall2:   // secondary portal tie recall

                    if (targetPlayer.LinkedPortalTwoDID == null)
                    {
                        // You must link to a portal to recall it!
                        targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieError(targetPlayer.Session, WeenieError.YouMustLinkToPortalToRecall));
                    }
                    else
                    {
                        recall = PositionType.LinkedPortalTwo;
                        recallDID = targetPlayer.LinkedPortalTwoDID;
                    }
                    break;
            }

            if (recall != PositionType.Undef)
            {
                if (recallDID == null)
                {
                    // lifestone recall
                    ActionChain lifestoneRecall = new ActionChain();
                    lifestoneRecall.AddAction(targetPlayer, ActionType.PlayerLocation_DoPreTeleportHide, () => targetPlayer.DoPreTeleportHide());
                    lifestoneRecall.AddDelaySeconds(2.0f);  // 2 second delay
                    lifestoneRecall.AddAction(targetPlayer, ActionType.PlayerLocation_TeleToPosition, () => targetPlayer.TeleToPosition(recall));
                    lifestoneRecall.EnqueueChain();
                }
                else
                {
                    // portal recall
                    var portal = GetPortal(recallDID.Value);
                    if (portal == null || portal.NoRecall)
                    {
                        // You cannot recall that portal!
                        player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouCannotRecallPortal));
                        return;
                    }

                    // Room Assign portal (2026-09-16): refuse the recall before its 2 s delay when every room is taken, and
                    // RESERVE the room now (pending), so no one can take the last room during the delay. Before the use
                    // requirements, which stamp the portal's quest - a full dungeon must not spend it.
                    if (!RoomAssignManager.CheckPortalHasRoom(targetPlayer, portal.RoomSourceWcid, portal.Destination, throttle: false, reserve: true))
                        return;

                    var result = portal.CheckUseRequirements(targetPlayer);
                    if (!result.Success)
                    {
                        RoomAssignManager.CancelPendingReservation(targetPlayer);

                        if (result.Message != null)
                            targetPlayer.Session.Network.EnqueueSend(result.Message);

                        return;
                    }

                    ActionChain portalRecall = new ActionChain();
                    portalRecall.AddAction(targetPlayer, ActionType.PlayerLocation_DoPreTeleportHide, () => targetPlayer.DoPreTeleportHide());
                    portalRecall.AddDelaySeconds(2.0f);  // 2 second delay
                    portalRecall.AddAction(targetPlayer, ActionType.WorldObjectMagic_AdjustDungeonAndTeleportPlayer, () =>
                    {
                        var teleportDest = new Position(portal.Destination);

                        // Room Assign portal (2026-09-16): Portal Recall and Primary/Secondary Portal Recall land straight
                        // in a room too - the one reserved at cast, confirmed here - or are REFUSED: no teleport, the player
                        // stays where they cast it.
                        var assign = RoomAssignManager.AssignPortalRoom(targetPlayer, portal.RoomSourceWcid, teleportDest, out var roomDest, out var arrivalLine);
                        if (assign == RoomAssignManager.PortalAssign.Refused)
                        {
                            // The pre-teleport hide already played: show them again where they stand.
                            targetPlayer.PlayParticleEffect(PlayScript.UnHide, targetPlayer.Guid);
                            return;
                        }

                        if (assign == RoomAssignManager.PortalAssign.Assigned)
                            teleportDest = roomDest;   // already corrected by AdjustDungeon
                        else
                            AdjustDungeon(teleportDest);

                        targetPlayer.Teleport(teleportDest);

                        if (arrivalLine != null)
                            targetPlayer.Session?.Network.EnqueueSend(new GameMessageSystemChat(arrivalLine, ChatMessageType.Broadcast));
                    });
                    portalRecall.EnqueueChain();
                }
            }
        }

        /// <summary>
        /// Handles casting SpellType.PortalSummon spells
        /// </summary>
        private void HandleCastSpell_PortalSummon(Spell spell, Creature targetCreature, WorldObject itemCaster)
        {
            var player = this as Player;

            if (player != null && player.IsOlthoiPlayer)
            {
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.OlthoiCanOnlyRecallToLifestone));
                return;
            }

            if (player != null && player.PKTimerActive)
            {
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouHaveBeenInPKBattleTooRecently));
                return;
            }

            var source = player ?? itemCaster;

            uint portalId = 0;
            bool linkSummoned;

            // spell.link = 1 = LinkedPortalOneDID
            // spell.link = 2 = LinkedPortalTwoDID

            if (spell.Link <= 1)
            {
                portalId = source.LinkedPortalOneDID ?? 0;
                linkSummoned = source.GetProperty(PropertyBool.LinkedPortalOneSummon) ?? false;
            }
            else
            {
                portalId = source.LinkedPortalTwoDID ?? 0;
                linkSummoned = source.GetProperty(PropertyBool.LinkedPortalTwoSummon) ?? false;
            }

            Position summonLoc = null;

            if (player != null)
            {
                if (portalId == 0)
                {
                    // You must link to a portal to summon it!
                    player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouMustLinkToPortalToSummonIt));
                    return;
                }

                var summonPortal = GetPortal(portalId);
                if (summonPortal == null || summonPortal.NoSummon || (linkSummoned && !ServerConfig.gateway_ties_summonable.Value))
                {
                    // You cannot summon that portal!
                    player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouCannotSummonPortal));
                    return;
                }

                var result = summonPortal.CheckUseRequirements(player);
                if (!result.Success)
                {
                    if (result.Message != null)
                        player.Session.Network.EnqueueSend(result.Message);

                    return;
                }

                summonLoc = player.Location.InFrontOf(3.0f);
            }
            else if (itemCaster != null)
            {
                if (itemCaster.PortalSummonLoc != null)
                    summonLoc = new Position(PortalSummonLoc);
                else
                {
                    if (itemCaster.Location != null)
                        summonLoc = itemCaster.Location.InFrontOf(3.0f);
                    else if (targetCreature != null && targetCreature.Location != null)
                        summonLoc = targetCreature.Location.InFrontOf(3.0f);
                }
            }

            if (summonLoc != null)
                summonLoc.LandblockId = new LandblockId(summonLoc.GetCell());

            var success = SummonPortal(portalId, summonLoc, spell.PortalLifetime);

            if (!success && player != null)
                player.Session.Network.EnqueueSend(new GameEventWeenieError(player.Session, WeenieError.YouFailToSummonPortal));
        }

        /// <summary>
        /// Spawns a portal for SpellType.PortalSummon spells
        /// </summary>
        protected static bool SummonPortal(uint portalId, Position location, double portalLifetime)
        {
            var portal = GetPortal(portalId);

            if (portal == null || location == null)
                return false;

            if (WorldObjectFactory.CreateNewWorldObject("portalgateway") is not Portal gateway)
                return false;

            gateway.Location = new Position(location);
            gateway.OriginalPortal = portalId;


            gateway.UpdatePortalDestination(new Position(portal.Destination));
            //Console.WriteLine($"SummonPortal: {location}");
            gateway.TimeToRot = portalLifetime;

            gateway.MinLevel = portal.MinLevel;
            gateway.MaxLevel = portal.MaxLevel;
            gateway.PortalRestrictions = portal.PortalRestrictions;
            gateway.AccountRequirements = portal.AccountRequirements;
            gateway.AdvocateQuest = portal.AdvocateQuest;

            gateway.Quest = portal.Quest;
            gateway.QuestRestriction = portal.QuestRestriction;

            gateway.Biota.PropertiesEmote = portal.Biota.PropertiesEmote;

            gateway.PortalRestrictions |= PortalBitmask.NoSummon; // all gateways are marked NoSummon but by default ruleset, the OriginalPortal is the one that is checked against

            gateway.PortalReqType = portal.PortalReqType;
            gateway.PortalReqValue = portal.PortalReqValue;
            gateway.PortalReqMaxValue = portal.PortalReqMaxValue;

            // Gates 2-5 too (2026-10-02: gate 2 was never copied, so a summoned gateway skipped it)
            foreach (var prop in new[] { PropertyInt.PortalReqType2, PropertyInt.PortalReqValue2, PropertyInt.PortalReqMaxValue2,
                                         PropertyInt.PortalReqType3, PropertyInt.PortalReqValue3, PropertyInt.PortalReqMaxValue3,
                                         PropertyInt.PortalReqType4, PropertyInt.PortalReqValue4, PropertyInt.PortalReqMaxValue4,
                                         PropertyInt.PortalReqType5, PropertyInt.PortalReqValue5, PropertyInt.PortalReqMaxValue5 })
            {
                var v = portal.GetProperty(prop);
                if (v.HasValue) gateway.SetProperty(prop, v.Value);
            }

            gateway.EnterWorld();

            return true;
        }

        /// <summary>
        /// Handles casting SpellType.PortalSending spells
        /// </summary>
        private static void HandleCastSpell_PortalSending(Spell spell, Creature targetCreature, WorldObject itemCaster)
        {
            if (targetCreature is Player targetPlayer)
            {
                if (targetPlayer.PKTimerActive)
                {
                    targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieError(targetPlayer.Session, WeenieError.YouHaveBeenInPKBattleTooRecently));
                    return;
                }

                ActionChain portalSendingChain = new ActionChain();
                //portalSendingChain.AddDelaySeconds(2.0f);  // 2 second delay
                portalSendingChain.AddAction(targetPlayer, ActionType.PlayerLocation_DoPreTeleportHide, () => targetPlayer.DoPreTeleportHide());
                portalSendingChain.AddAction(targetPlayer, ActionType.WorldObjectMagic_AdjustDungeonAndTeleportPlayer, () =>
                {
                    var teleportDest = new Position(spell.Position);
                    // tiered dungeons: the arena teleporter and the hourly boot are spells, and a spell's destination
                    // has no variation - keep a player who is inside a tier copy in that tier. Refused when that tier's
                    // copy has been closed meanwhile (the boot still works: a closed copy's lobby is the retail lobby).
                    if (!ACE.Server.Managers.TieredDungeons.TieredDungeonRegistry.KeepTier(targetPlayer.Location, teleportDest))
                    {
                        // the pre-teleport hide already played: show them again where they stand
                        targetPlayer.PlayParticleEffect(PlayScript.UnHide, targetPlayer.Guid);
                        targetPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat("This arena is closed at the moment.", ChatMessageType.Broadcast));
                        return;
                    }
                    AdjustDungeon(teleportDest);

                    targetPlayer.Teleport(teleportDest);

                    targetPlayer.SendTeleportedViaMagicMessage(itemCaster, spell);
                });
                portalSendingChain.EnqueueChain();
            }
            else if (targetCreature != null)
            {
                // monsters can cast some portal spells on themselves too, possibly?
                // under certain circumstances, such as ensuring the destination is the same landblock
                var teleportDest = new Position(spell.Position);
                if (ACE.Server.Managers.TieredDungeons.TieredDungeonRegistry.KeepTier(targetCreature.Location, teleportDest))
                    targetCreature.DoTeleport(teleportDest);
            }
        }

        /// <summary>
        /// Handles casting SpellType.FellowPortalSending spells
        /// </summary>
        private bool HandleCastSpell_FellowPortalSending(Spell spell, Creature targetCreature, WorldObject itemCaster)
        {
            var creature = this as Creature;

            var targetPlayer = targetCreature as Player;

            if (targetPlayer == null || targetPlayer.Fellowship == null)
                return false;

            if (targetPlayer.PKTimerActive)
            {
                targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieError(targetPlayer.Session, WeenieError.YouHaveBeenInPKBattleTooRecently));
                return false;
            }

            var distanceToTarget = creature.GetDistance(targetPlayer);
            var skill = creature.GetCreatureSkill(spell.School);
            var magicSkill = skill.InitLevel + skill.Ranks;     // synced with acclient DetermineSpellRange -> InqSkillLevel

            var maxRange = spell.BaseRangeConstant + magicSkill * spell.BaseRangeMod;
            if (maxRange == 0.0f)
                maxRange = float.PositiveInfinity;

            if (distanceToTarget > maxRange)
                return false;

            var portalSendingChain = new ActionChain();
            portalSendingChain.AddAction(targetPlayer, ActionType.PlayerLocation_DoPreTeleportHide, () => targetPlayer.DoPreTeleportHide());
            portalSendingChain.AddAction(targetPlayer, ActionType.WorldObjectMagic_AdjustDungeonAndTeleportPlayer, () =>
            {
                var teleportDest = new Position(spell.Position);
                // tiered dungeons: see HandleCastSpell_PortalSending
                if (!ACE.Server.Managers.TieredDungeons.TieredDungeonRegistry.KeepTier(targetPlayer.Location, teleportDest))
                {
                    targetPlayer.PlayParticleEffect(PlayScript.UnHide, targetPlayer.Guid);
                    targetPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat("This arena is closed at the moment.", ChatMessageType.Broadcast));
                    return;
                }
                AdjustDungeon(teleportDest);

                targetPlayer.Teleport(teleportDest);

                targetPlayer.SendTeleportedViaMagicMessage(itemCaster, spell);
            });
            portalSendingChain.EnqueueChain();

            return true;
        }

        /// <summary>
        /// Handles casting SpellType.Dispel / FellowDispel spells
        /// </summary>
        private void HandleCastSpell_Dispel(Spell spell, WorldObject target)
        {
            var player = this as Player;
            var creature = this as Creature;

            var removeSpells = target.EnchantmentManager.SelectDispel(spell);

            // dispel on server and client
            target.EnchantmentManager.Dispel(removeSpells.Select(s => s.Enchantment).ToList());

            // QB Deeds: a monster / trap / other player took a buff off a player - /rebuff waits 120 s
            if (target is Player dispelledPlayer && target != this && removeSpells.Any(s => s.Spell.IsBeneficial))
                dispelledPlayer.OnHostileDispel();

            var spellList = BuildSpellList(removeSpells);
            var suffix = "";
            if (removeSpells.Count > 0)
                suffix = $" and dispel: {spellList}.";
            else
                suffix = ", but the dispel fails.";

            if (player != null)
            {
                string casterMsg;

                if (player == target)
                    casterMsg = $"You cast {spell.Name} on yourself{suffix}";
                else
                    casterMsg = $"You cast {spell.Name} on {target.Name}{suffix}";

                player.SendChatMessage(player, casterMsg, ChatMessageType.Magic);
            }

            if (target is Player targetPlayer && targetPlayer != player)
            {
                var targetMsg = $"{Name} casts {spell.Name} on you{suffix.Replace("and dispel", "and dispels")}";

                targetPlayer.SendChatMessage(this, targetMsg, ChatMessageType.Magic);

                // all dispels appear to be listed as non-beneficial, even the ones that only dispel negative spells
                // we filter here to positive or all
                if (creature != null && spell.Align != DispelType.Negative)
                    targetPlayer.SetCurrentAttacker(creature);
            }
        }

        public static bool VerifyDispelPKStatus(WorldObject caster, WorldObject target)
        {
            // https://asheron.fandom.com/wiki/Announcements_-_2004/04_-_A_New_Threat
            // https://asheron.fandom.com/wiki/Dispel_Spells

            // Dispel spells and potions have been revised. All dispels are also now tied to the PK/L timer.

            // The feedback on the suggested dispel timer for PK/L was very mixed. There was no clear majority either for or against.
            // With that in mind, we've gone ahead with the changes that we feel best improve majority of PK/L combat:
            // we've decided to implement the PK/L timer on dispels.

            // If you have been in a PK/L action within the last 20 seconds, you will not be able to:

            // - Use a dispel gem.
            // - Use a dispel potion.
            // - Use the Awakener or Attenuated Awakener on someone else.
            // - Cast any dispel spell on yourself.
            // - Cast any dispel spell on someone else.

            var casterPlayer = caster as Player;

            if (casterPlayer != null && casterPlayer.PKTimerActive)
            {
                casterPlayer.SendWeenieError(WeenieError.YouHaveBeenInPKBattleTooRecently);
                return false;
            }

            if ((target.Wielder ?? target) is Player targetPlayer && targetPlayer.PKTimerActive)
            {
                if (/* casterPlayer != null || */ caster is Gem || caster is Food)
                {
                    if (casterPlayer != null)
                        casterPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat($"{targetPlayer.Name} has been involved in a player killer battle too recently to do that!", ChatMessageType.Magic));
                    else
                        targetPlayer.SendWeenieError(WeenieError.YouHaveBeenInPKBattleTooRecently);

                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Returns a string with the spell list format as:
        /// Spell Name 1, Spell Name 2, and Spell Name 3
        /// </summary>
        private static string BuildSpellList(List<SpellEnchantment> spells)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < spells.Count; i++)
            {
                var spell = spells[i];

                if (i > 0)
                {
                    sb.Append(", ");
                    if (i == spells.Count - 1)
                        sb.Append("and ");
                }

                sb.Append(spell.Spell.Name);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Creates and launches the projectiles for a spell
        /// </summary>
        public List<SpellProjectile> CreateSpellProjectiles(Spell spell, WorldObject target, WorldObject weapon, bool isWeaponSpell = false, bool fromProc = false, uint lifeProjectileDamage = 0, WorldObject originOverride = null)
        {
            if (spell.NumProjectiles == 0)
            {
                log.Error($"{Name} ({Guid}).CreateSpellProjectiles({spell.Id} - {spell.Name}) - spell.NumProjectiles == 0");
                return new List<SpellProjectile>();
            }

            var spellType = SpellProjectile.GetProjectileSpellType(spell.Id);

            // Split Cast Charm Interception
            // originOverride != null means this is a fork/chain projectile being spawned from a hit target —
            // SplitCast should NOT intercept these or it will hijack the origin and multiply fork bolts.
            if (this is Player player && player.HasSplitCast && CharmSettingsManager.SplitCast.Enabled && target != null &&
                target.Location != null &&   // guard: target may have been removed from world before projectile launch
                originOverride == null &&    // don't intercept fork/chain projectiles
                !player.LeveledCharmReplacesForkAndSplit(spell, weapon) &&   // Chain / Pandemic replace Split Cast (owner 2026-10-21)
                (spellType == ProjectileSpellType.Streak || spellType == ProjectileSpellType.Arc || spellType == ProjectileSpellType.Bolt))
            {
                var spellProjectiles = new List<SpellProjectile>();

                // 1. Gather all creatures in primary target's landblock + adjacent landblocks
                var allObjects = new List<WorldObject>();
                var landblock = target.CurrentLandblock;
                if (landblock != null)
                {
                    allObjects.AddRange(landblock.GetWorldObjectsForPhysicsHandling());
                    if (landblock.Adjacents != null)
                    {
                        foreach (var adj in landblock.Adjacents)
                            if (adj != null) allObjects.AddRange(adj.GetWorldObjectsForPhysicsHandling());
                    }
                }

                // 2. Collect all eligible candidates within 10 meters of the primary target,
                //    sort by distance ascending, and take the 4 closest.
                //    No left/right alternation — proximity is the only selection criterion.
                var allCandidates = new List<(Creature creature, float dist)>();

                var targetGlobal = target.Location.ToGlobal(false);

                // Deduplicate by Guid across landblock + adjacents
                var seen = new HashSet<ObjectGuid>();
                foreach (var obj in allObjects)
                {
                    if (!seen.Add(obj.Guid)) continue;   // deduplicate across landblock + adjacents
                    if (obj is not Creature creature || creature == player || creature == target) continue;
                    if (!creature.IsAlive) continue;
                    if (creature.Location == null || creature.PhysicsObj == null) continue;

                    var creatureGlobal = creature.Location.ToGlobal(false);
                    var dist = Vector3.Distance(targetGlobal, creatureGlobal);
                    if (dist > CharmSettingsManager.SplitCast.Range) continue;

                    if (!player.CanDamage(creature)) continue;

                    var pkError = player.CheckPKStatusVsTarget(creature, spell);
                    if (pkError != null) continue;

                    allCandidates.Add((creature, dist));
                }

                allCandidates.Sort((a, b) => a.dist.CompareTo(b.dist));

                // 3. Take the N closest (tunable via /charm splitcast targets <n>) — fire them in distance order (closest first).
                var extraTargets = allCandidates.Take(CharmSettingsManager.SplitCast.Targets).Select(c => c.creature).ToList();


                // 4. Launch spells at all selected targets
                // Primary target first
                var origins = CalculateProjectileOrigins(spell, spellType, target);
                if (origins == null || origins.Count == 0)
                    return new List<SpellProjectile>();
                var velocity = CalculateProjectileVelocity(spell, target, spellType, origins[0]);
                var primaryProjectiles = LaunchSpellProjectiles(spell, target, spellType, weapon, isWeaponSpell, fromProc, origins, velocity, lifeProjectileDamage);
                if (primaryProjectiles != null)
                    spellProjectiles.AddRange(primaryProjectiles);

                // Extra targets next
                foreach (var extraTarget in extraTargets)
                {
                    var extraOrigins = CalculateProjectileOrigins(spell, spellType, extraTarget);
                    if (extraOrigins == null || extraOrigins.Count == 0)
                        continue;
                    var extraVelocity = CalculateProjectileVelocity(spell, extraTarget, spellType, extraOrigins[0]);
                    var extraProjectiles = LaunchSpellProjectiles(spell, extraTarget, spellType, weapon, isWeaponSpell, fromProc, extraOrigins, extraVelocity, lifeProjectileDamage,
                        splitCastExtra: true);   // the Chain charm starts only from the main projectile (owner 2026-10-20)
                    if (extraProjectiles != null)
                        spellProjectiles.AddRange(extraProjectiles);
                }

                return spellProjectiles;
            }

            var defaultOrigins = CalculateProjectileOrigins(spell, spellType, target, originOverride);
            if (defaultOrigins == null || defaultOrigins.Count == 0)
                return new List<SpellProjectile>();

            var defaultVelocity = CalculateProjectileVelocity(spell, target, spellType, defaultOrigins[0], originOverride);

            return LaunchSpellProjectiles(spell, target, spellType, weapon, isWeaponSpell, fromProc, defaultOrigins, defaultVelocity, lifeProjectileDamage, originOverride, directionOverride: originOverride);
        }

        public static readonly float ProjHeight = 2.0f / 3.0f;

        public Vector3 CalculatePreOffset(Spell spell, ProjectileSpellType spellType, WorldObject target, WorldObject originOverride = null)
        {
            var origin = originOverride ?? this;
            var startFactor = spellType == ProjectileSpellType.Arc ? 1.0f : ProjHeight;

            var preOffset = new Vector3(0, 0, origin.Height * startFactor);

            if (target == null)
                return preOffset;

            var startPos = origin.Location != null ? origin.Location.PhysPosition() : new Physics.Common.Position(origin.PhysicsObj.Position);
            startPos.Frame.Origin.Z += origin.Height * startFactor;

            var endFactor = spellType == ProjectileSpellType.Arc ? ProjHeightArc : ProjHeight;

            var endPos = target.Location != null ? target.Location.PhysPosition() : new Physics.Common.Position(target.PhysicsObj.Position);
            endPos.Frame.Origin.Z += target.Height * endFactor;

            var globOffset = startPos.GetOffset(endPos);

            // align in x
            var rotate = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.Atan2(globOffset.X, globOffset.Y));

            var offset = Vector3.Transform(globOffset, rotate);

            var localDir = Vector3.Normalize(offset);

            var radsum = origin.PhysicsObj.GetPhysicsRadius() + GetProjectileRadius(spell);

            var defaultSpawnPos = Vector3.UnitY * radsum;

            var spawnPos = localDir * radsum;

            var spawnOffset = spawnPos - defaultSpawnPos;

            return preOffset + spawnOffset;
        }

        /// <summary>
        /// Returns a list of positions to spawn projectiles for a spell,
        /// in local space relative to the caster
        /// </summary>
        public List<Vector3> CalculateProjectileOrigins(Spell spell, ProjectileSpellType spellType, WorldObject target, WorldObject originOverride = null)
        {
            var origin = originOverride ?? this;
            var origins = new List<Vector3>();

            var radius = GetProjectileRadius(spell);
            //Console.WriteLine($"Radius: {radius}");

            var vRadius = Vector3.One * radius;

            var baseOffset = spell.CreateOffset;

            var radsum = origin.PhysicsObj.GetPhysicsRadius() * 2.0f + radius * 2.0f;

            var heightOffset = CalculatePreOffset(spell, spellType, target, originOverride);

            if (target != null)
            {
                var cylDist = origin.GetCylinderDistance(target);
                //Console.WriteLine($"CylDist: {cylDist}");
                if (cylDist < 0.6f)
                    radsum = origin.PhysicsObj.GetPhysicsRadius() + radius;
            }

            if (spell.SpreadAngle == 360)
                radsum *= 0.8f;

            baseOffset.Y += radsum;

            baseOffset += heightOffset;

            var anglePerStep = GetSpreadAnglePerStep(spell);

            // TODO: normalize data
            var dims = new Vector3(spell._spell.DimsOriginX ?? spell.NumProjectiles, spell._spell.DimsOriginY ?? 1, spell._spell.DimsOriginZ ?? 1);

            var i = 0;
            for (var z = 0; z < dims.Z; z++)
            {
                for (var y = 0; y < dims.Y; y++)
                {
                    var oddRow = (int)Math.Min(dims.X, spell.NumProjectiles - i) % 2 == 1;

                    for (var x = 0; x < dims.X; x++)
                    {
                        if (i >= spell.NumProjectiles)
                            break;

                        var curOffset = baseOffset;

                        if (spell.Peturbation != Vector3.Zero)
                        {
                            var rng = new Vector3((float)ThreadSafeRandom.Next(-1.0f, 1.0f), (float)ThreadSafeRandom.Next(-1.0f, 1.0f), (float)ThreadSafeRandom.Next(-1.0f, 1.0f));

                            curOffset += rng * spell.Peturbation * spell.Padding;
                        }

                        if (!oddRow && spell.SpreadAngle == 0)
                            curOffset.X += spell.Padding.X * 0.5f + radius;

                        var xFactor = spell.SpreadAngle == 0 ? oddRow ? (float)Math.Ceiling(x * 0.5f) : (float)Math.Floor(x * 0.5f) : 0;

                        var originPos = curOffset + (vRadius * 2.0f + spell.Padding) * new Vector3(xFactor, y, z);

                        if (spell.SpreadAngle == 0)
                        {
                            if (x % 2 == (oddRow ? 1 : 0))
                                originPos.X *= -1.0f;
                        }
                        else
                        {
                            // get the rotation matrix to apply to x
                            var numSteps = (x + 1) / 2;
                            if (x % 2 == 0)
                                numSteps *= -1;

                            //Console.WriteLine($"NumSteps: {numSteps}");

                            var curAngle = anglePerStep * numSteps;
                            var rads = curAngle.ToRadians();

                            var rot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rads);
                            originPos = Vector3.Transform(originPos, rot);
                        }

                        origins.Add(originPos);
                        i++;
                    }

                    if (i >= spell.NumProjectiles)
                        break;
                }

                if (i >= spell.NumProjectiles)
                    break;
            }

            /*foreach (var originPos in origins)
                Console.WriteLine(originPos);*/

            return origins;
        }

        /// <summary>
        /// Returns the angle in degrees between projectiles
        /// for spells with SpreadAngle
        /// </summary>
        public static float GetSpreadAnglePerStep(Spell spell)
        {
            if (spell.SpreadAngle == 0.0f || spell.NumProjectiles == 1)
                return 0.0f;

            var numProjectiles = spell.NumProjectiles;

            if (numProjectiles % 2 == 1)
                numProjectiles--;

            return spell.SpreadAngle / numProjectiles;
        }

        public static readonly Quaternion OneEighty = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.PI);

        public static readonly float ProjHeightArc = 5.0f / 6.0f;

        /// <summary>
        /// Calculates the spell projectile velocity in global space
        /// </summary>
        public Vector3 CalculateProjectileVelocity(Spell spell, WorldObject target, ProjectileSpellType spellType, Vector3 originPos, WorldObject originOverride = null)
        {
            var origin = originOverride ?? this;
            var casterLoc = origin.Location ?? origin.PhysicsObj.Position.ACEPosition();

            var speed = GetProjectileSpeed(spell);

            if (target == null && origin is Creature creature && origin is not Player)
                target = creature.AttackTarget;

            if (target == null)
            {
                // launch along forward vector
                return Vector3.Transform(Vector3.UnitY, casterLoc.Rotation) * speed;
            }

            var targetLoc = target.Location ?? target.PhysicsObj.Position.ACEPosition();

            var strikeSpell = spellType == ProjectileSpellType.Strike;

            var crossLandblock = !strikeSpell && casterLoc.Landblock != targetLoc.Landblock;

            // When originOverride is set, use stable Location.ToGlobal() for qDir to match the
            // directionOverride path in LaunchSpellProjectiles and avoid PhysicsObj drift on dead targets.
            Vector3 qDir;
            if (originOverride?.Location != null && target.Location != null)
            {
                var fromGlobal = originOverride.Location.ToGlobal(false);
                var toGlobal   = target.Location.ToGlobal(false);
                qDir = new Vector3(toGlobal.X - fromGlobal.X, toGlobal.Y - fromGlobal.Y, toGlobal.Z - fromGlobal.Z);
            }
            else
            {
                qDir = origin.PhysicsObj.Position.GetOffset(target.PhysicsObj.Position);
            }
            var rotate = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.Atan2(-qDir.X, qDir.Y));

            var startPos = strikeSpell ? targetLoc.Pos : crossLandblock ? casterLoc.ToGlobal(false) : casterLoc.Pos;
            startPos += Vector3.Transform(originPos, strikeSpell ? rotate * OneEighty : rotate);

            var endPos = crossLandblock ? targetLoc.ToGlobal(false) : targetLoc.Pos;

            endPos.Z += target.Height * (spellType == ProjectileSpellType.Arc ? ProjHeightArc : ProjHeight);

            var dir = Vector3.Normalize(endPos - startPos);

            var targetVelocity = spell.IsTracking ? target.PhysicsObj.CachedVelocity : Vector3.Zero;

            var useGravity = spellType == ProjectileSpellType.Arc;

            var velocity = Vector3.Zero;

            if (useGravity || targetVelocity != Vector3.Zero)
            {
                var gravity = useGravity ? PhysicsGlobals.Gravity : 0.0f;

                if (!ServerConfig.trajectory_alt_solver.Value)
                    Trajectory.solve_ballistic_arc_lateral(startPos, speed, endPos, targetVelocity, gravity, out velocity, out var time, out var impactPoint);
                else
                    velocity = Trajectory2.CalculateTrajectory(startPos, endPos, targetVelocity, speed, useGravity);

                if (velocity == Vector3.Zero && useGravity && targetVelocity != Vector3.Zero)
                {
                    // intractable?
                    // try to solve w/ zero velocity
                    if (!ServerConfig.trajectory_alt_solver.Value)
                        Trajectory.solve_ballistic_arc_lateral(startPos, speed, endPos, Vector3.Zero, gravity, out velocity, out var time, out var impactPoint);
                    else
                        velocity = Trajectory2.CalculateTrajectory(startPos, endPos, Vector3.Zero, speed, useGravity);
                }
                if (velocity != Vector3.Zero)
                    return velocity;
            }

            return dir * speed;
        }

        public List<SpellProjectile> LaunchSpellProjectiles(Spell spell, WorldObject target, ProjectileSpellType spellType, WorldObject weapon, bool isWeaponSpell, bool fromProc, List<Vector3> origins, Vector3 velocity, uint lifeProjectileDamage = 0, WorldObject originOverride = null, WorldObject directionOverride = null, bool isForkProjectile = false, float forkDamageMult = 1.0f, bool handCastFork = false, SpellChain chain = null, bool splitCastExtra = false)
        {
            var useGravity = spellType == ProjectileSpellType.Arc;

            var strikeSpell = target != null && spellType == ProjectileSpellType.Strike;

            var spellProjectiles = new List<SpellProjectile>();

            // originOverride: use a different WorldObject's position as the ring/projectile spawn point.
            // ProjectileSource is still set to 'this' below, so non-ClassicRingAoe suppression works correctly.
            var spawnOrigin = originOverride ?? this;
            var casterLoc = spawnOrigin.Location ?? spawnOrigin.PhysicsObj.Position.ACEPosition();
            var targetLoc = target != null ? (target.Location ?? target.PhysicsObj.Position.ACEPosition()) : null;

            for (var i = 0; i < origins.Count; i++)
            {
                var origin = origins[i];

                if (WorldObjectFactory.CreateNewWorldObject(spell.Wcid) is not SpellProjectile sp)
                {
                    log.Error($"{Name} ({Guid}).LaunchSpellProjectiles({spell.Id} - {spell.Name}) - failed to create spell projectile from wcid {spell.Wcid}");
                    break;
                }

                sp.Setup(spell, spellType, casterLoc.Variation);

                var rotate = casterLoc.Rotation;
                if (target != null)
                {
                    Vector3 qDir;
                    if (directionOverride != null && directionOverride.Location != null && target.Location != null)
                    {
                        // Use stable Location.ToGlobal() coordinates — PhysicsObj.Position
                        // can drift for dead creatures (death animation moves the physics body),
                        // causing the direction to resolve back to the player's position.
                        var fromGlobal = directionOverride.Location.ToGlobal(false);
                        var toGlobal   = target.Location.ToGlobal(false);
                        qDir = new Vector3(toGlobal.X - fromGlobal.X, toGlobal.Y - fromGlobal.Y, toGlobal.Z - fromGlobal.Z);
                    }
                    else
                    {
                        qDir = spawnOrigin.PhysicsObj.Position.GetOffset(target.PhysicsObj.Position);
                    }
                    rotate = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.Atan2(-qDir.X, qDir.Y));
                }

                sp.Location = strikeSpell ? new Position(targetLoc) : new Position(casterLoc);
                sp.Location.Pos += Vector3.Transform(origin, strikeSpell ? rotate * OneEighty : rotate);

                sp.PhysicsObj.Velocity = velocity;

                if (spell.SpreadAngle > 0)
                {
                    var n = Vector3.Normalize(origin);
                    var angle = Math.Atan2(-n.X, n.Y);
                    var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)angle);
                    sp.PhysicsObj.Velocity = Vector3.Transform(velocity, q);
                }

                // set orientation
                var dir = Vector3.Normalize(sp.Velocity);
                sp.PhysicsObj.Position.Frame.set_vector_heading(dir);
                sp.Location.Rotation = sp.PhysicsObj.Position.Frame.Orientation;

                sp.ProjectileSource = this;
                sp.FromProc = fromProc;
                sp.CapturePlayerRingVisualOnlyMode();

                // Ring visuals cast by a player in New AOE mode are visual-only — damage is handled
                // server-side. Make them non-collidable so players can never get stuck on the ring.
                // Monster ring spells and Classic mode rings retain normal physics collision for damage.
                if (sp.IsPlayerRingVisualOnly)
                {
                    sp.Ethereal = true;
                    sp.IgnoreCollisions = true;
                    sp.ReportCollisions = false;
                }

                // side projectiles always untargeted?
                if (i == 0)
                    sp.ProjectileTarget = target;

                sp.ProjectileLauncher = weapon;
                sp.IsWeaponSpell = isWeaponSpell;
                sp.SetProjectilePhysicsState(sp.ProjectileTarget, useGravity);
                sp.SpawnPos = new Position(sp.Location);

                sp.LifeProjectileDamage = lifeProjectileDamage;
                // Fork state — set before AddObject so IsProjectileVisible-killed bolts have correct flags.
                sp.IsForkProjectile = isForkProjectile;
                sp.ForkDamageMult   = forkDamageMult;
                sp.HandCastFork     = handCastFork;   // a projectile can collide inside AddObject, so the low-tier gate needs it now
                sp.Chain            = chain;          // Chain charm: the jump's state, set before it can collide
                sp.IsSplitCastExtra = splitCastExtra; // a Split Cast extra never starts a chain (set before it can collide)

                if (!LandblockManager.AddObject(sp))
                {
                    sp.Destroy();
                    continue;
                }

                if (sp.WorldEntryCollision)
                    continue;

                sp.EnqueueBroadcast(new GameMessageScript(sp.Guid, PlayScript.Launch, sp.GetProjectileScriptIntensity(spellType)));

                // (a chain jump leaves a MONSTER, and the chain has traced its own line from that monster to the next:
                // the caster's own view of the spawn point does not decide it)
                if (chain == null && !IsProjectileVisible(sp))
                {
                    sp.OnCollideEnvironment();
                    continue;
                }

                if (sp.IsPlayerRingVisualOnly)
                    sp.SchedulePlayerRingVisualLifetimeCap();

                spellProjectiles.Add(sp);
            }

            return spellProjectiles;
        }

        public static void ClearSpellCache()
        {
            ProjectileRadiusCache.Clear();
            ProjectileSpeedCache.Clear();
        }

        public static readonly ConcurrentDictionary<uint, float> ProjectileRadiusCache = new ConcurrentDictionary<uint, float>();

        private float GetProjectileRadius(Spell spell)
        {
            var projectileWcid = spell.WeenieClassId;

            if (ProjectileRadiusCache.TryGetValue(projectileWcid, out var radius))
                return radius;

            var weenie = DatabaseManager.World.GetCachedWeenie(projectileWcid);

            if (weenie == null)
            {
                log.Error($"{Name} ({Guid}).GetSetupRadius({spell.Id} - {spell.Name}): couldn't find weenie {projectileWcid}");
                return 0.0f;
            }

            if (!weenie.PropertiesDID.TryGetValue(PropertyDataId.Setup, out var setupId))
            {
                log.Error($"{Name} ({Guid}).GetSetupRadius({spell.Id} - {spell.Name}): couldn't find setup ID for {weenie.WeenieClassId} - {weenie.ClassName}");
                return 0.0f;
            }

            var setup = DatManager.PortalDat.ReadFromDat<SetupModel>(setupId);

            if (!weenie.PropertiesFloat.TryGetValue(PropertyFloat.DefaultScale, out var scale))
                scale = 1.0f;

            var result = (float)(setup.Spheres[0].Radius * scale);

            ProjectileRadiusCache.TryAdd(projectileWcid, result);

            return result;
        }

        /// <summary>
        /// This is a temporary structure
        /// GetSpellProjectileSpeed() can easily be moved to SpellProjectile.CalculateSpeed()
        /// however the current calling pattern for Rings and Walls needs some work still..
        /// </summary>
        private static readonly ConcurrentDictionary<uint, float> ProjectileSpeedCache = new ConcurrentDictionary<uint, float>();

        /// <summary>
        /// Gets the speed of a projectile based on the distance to the target.
        /// </summary>
        private float GetProjectileSpeed(Spell spell, float? distance = null)
        {
            var projectileWcid = spell.WeenieClassId;

            if (!ProjectileSpeedCache.TryGetValue(projectileWcid, out var baseSpeed))
            {
                var weenie = DatabaseManager.World.GetCachedWeenie(projectileWcid);

                if (weenie == null)
                {
                    log.Error($"{Name} ({Guid}).GetSpellProjectileSpeed({spell.Id} - {spell.Name}, {distance}): couldn't find weenie {projectileWcid}");
                    return 0.0f;
                }

                if (!weenie.PropertiesFloat.TryGetValue(PropertyFloat.MaximumVelocity, out var maxVelocity))
                {
                    log.Error($"{Name} ({Guid}).GetSpellProjectileSpeed({spell.Id} - {spell.Name}, {distance}): couldn't find MaxVelocity for {weenie.WeenieClassId} - {weenie.ClassName}");
                    return 0.0f;
                }

                baseSpeed = (float)maxVelocity;

                ProjectileSpeedCache.TryAdd(projectileWcid, baseSpeed);
            }

            // TODO:
            // Speed seems to increase when target is moving away from the caster and decrease when
            // the target is moving toward the caster. This still needs more research.
            if (distance == null)
                return baseSpeed;

            var speed = (float)((baseSpeed * .9998363f) - (baseSpeed * .62034f) / distance +
                                   (baseSpeed * .44868f) / Math.Pow(distance.Value, 2f) - (baseSpeed * .25256f)
                                   / Math.Pow(distance.Value, 3f));

            speed = Math.Clamp(speed, 1, 50);

            return speed;
        }

        /// <summary>
        /// Returns the epic cantrips from this item's spellbook
        /// </summary>
        public Dictionary<int, float /* probability */> EpicCantrips => Biota.GetMatchingSpells(LootTables.EpicCantrips, BiotaDatabaseLock);

        /// <summary>
        /// Returns the legendary cantrips from this item's spellbook
        /// </summary>
        public Dictionary<int, float /* probability */> LegendaryCantrips => Biota.GetMatchingSpells(LootTables.LegendaryCantrips, BiotaDatabaseLock);

        private int? _maxSpellLevel;

        public int GetMaxSpellLevel()
        {
            _maxSpellLevel ??= Biota.PropertiesSpellBook != null && Biota.PropertiesSpellBook.Count > 0 ?
                    Biota.PropertiesSpellBook.Keys.Max(i => SpellLevelCache.GetSpellLevel(i)) : 0;
            return _maxSpellLevel.Value;
        }

        /// <summary>
        /// Calculates the StatModVal x buffs to enter into the enchantment registry
        /// </summary>
        /// <param name="spell">A spell with a DotDuration</param>
        public float CalculateDotEnchantment_StatModValue(Spell spell, WorldObject target, WorldObject weapon, float statModVal)
        {
            // here are all the dots with current content:

            // - 3 void dots (2 projectiles, 1 direct enchantment)
            // - surge of affliction (target loses health over time)
            // - surge of regeneration (caster gains health over time)
            // - dirty fighting bleed

            //calculate in the luminance advanced augments for schools
            var player = this as Player;
            var lumAug = 0f;
            if (player != null)
            {
                if (spell.School == MagicSchool.VoidMagic)
                {
                    lumAug += player.EffectiveVoidAugCount;
                }
                if (spell.School == MagicSchool.WarMagic)
                {
                    lumAug += player.EffectiveWarAugCount;
                }
                if (spell.School == MagicSchool.LifeMagic)
                {
                    lumAug += player.EffectiveLifeAugCount;
                }
                lumAug *= 0.01f;
            }

            if (spell.DotDuration == 0)
                return statModVal + lumAug;

            var enchantment_statModVal = statModVal + lumAug;

            var creatureTarget = target as Creature;

            if (spell.Category == SpellCategory.AetheriaProcHealthOverTimeRaising)
            {
                // no healing boost rating modifier found in retail pcaps on apply,
                // could there have been one on tick?
                //if (creatureTarget != null)
                //enchantment_statModVal *= creatureTarget.GetHealingRatingMod();

                return enchantment_statModVal;
            }

            if (spell.Category == SpellCategory.AetheriaProcDamageOverTimeRaising)
            {
                // no mods found in retail pcaps
                return enchantment_statModVal;
            }


            var creatureSource = this as Creature;

            var damageRatingMod = 1.0f;

            if (creatureSource != null)
            {
                // damage rating mod
                // + Adept's set on the nether spell DoTs only; a Dirty Fighting bleed is a melee/missile effect, not a spell
                var damageRating = spell.Category == SpellCategory.DFBleedDamage
                    ? creatureSource.GetDamageRating()
                    : creatureSource.GetDamageRating(CombatType.Magic);

                if (player != null)
                {
                    // TODO: merge this with damage rating
                    var equippedWeapon = player.GetEquippedWeapon() ?? player.GetEquippedWand();
                    if (player.GetHeritageBonus(equippedWeapon))
                        damageRating += 5;

                    if (target is Player)
                        damageRating += player.GetPKDamageRating();
                }
                damageRatingMod = Creature.GetPositiveRatingMod(damageRating);
            }

            if (spell.Category == SpellCategory.DFBleedDamage)
            {
                // retail pcaps have modifiers in the range of 1.1x - 1.7x
                return enchantment_statModVal * damageRatingMod;
            }

            if (spell.Category != SpellCategory.NetherDamageOverTimeRaising && spell.Category != SpellCategory.NetherDamageOverTimeRaising2 && spell.Category != SpellCategory.NetherDamageOverTimeRaising3)
            {
                log.Error($"{Name}.CalculateDamageOverTimeBase({spell.Id} - {spell.Name}, {target?.Name}) - unknown dot spell category {spell.Category}");
                return enchantment_statModVal;
            }

            // factors:
            // - damage rating
            // - heritage bonus (universal masteries at end of retail, TODO: merge this with damage rating)
            // - caster damage type bonus (pvm, half for pvp)
            // - skill in magic school vs. spell difficulty (for projectiles)

            // thanks to Xenocide for figuring this part out!

            var elementalDamageMod = 1.0f;
            var skillMod = 1.0f;

            if (creatureSource != null)
            {
                // elemental damage mod
                elementalDamageMod = GetCasterElementalDamageModifier(weapon, creatureSource, creatureTarget, spell.DamageType);

                // skillMod only applied to projectiles -- no destructive curse
                if (player != null && spell.NumProjectiles > 0)
                {
                    // from SpellProjectile, slightly modified
                    // convert this to common function
                    var magicSkill = player.GetCreatureSkill(spell.School).Current;

                    if (magicSkill > spell.Power)
                    {
                        var percentageBonus = (magicSkill - spell.Power) / 1000.0f;

                        skillMod = 1.0f + percentageBonus;
                    }
                }
            }
            // Zone Control (owner 2026-10-12): a player's void DoT on a Zone Control monster ticks as a spell hit - the caster's
            // side is fixed here, at the cast (Creature_DotHit.cs). The stored value below stays what it always was.
            if (player != null && creatureTarget != null && spell.School == MagicSchool.VoidMagic)
                creatureTarget.ZcStoreDotSnapshot(player, weapon, spell, statModVal);

            enchantment_statModVal *= skillMod * elementalDamageMod * damageRatingMod;

            // QB Deeds (3k-15k QB): the separate damage step (x1.02-x1.10) on the player's void DoTs on monsters, as on void projectiles
            enchantment_statModVal *= Player.GetDeedsDamageMod(player, creatureTarget);

            return enchantment_statModVal;
        }

        public void TryCastItemEnchantment_WithRedirects(Spell spell, WorldObject target, WorldObject itemCaster = null)
        {
            var caster = itemCaster ?? this;

            var creature = this as Creature;
            var player = this as Player;

            var targetCreature = target as Creature;
            var targetPlayer = target as Player;

            // if negative item spell, can be resisted by the wielder
            if (spell.IsHarmful)
            {
                var targetResist = targetCreature;

                if (targetResist == null && target?.WielderId != null)
                    targetResist = CurrentLandblock?.GetObject(target.WielderId.Value) as Creature;

                // skip TryResistSpell() for non-player casters, they already performed it previously
                if (player != null && targetResist != null)
                {
                    if (TryResistSpell(targetResist, spell, caster))
                        return;
                }
                // should this be set if the spell is invalid / 'fails to affect' below?
                if (creature != null && targetResist is Player playerTargetResist)
                    playerTargetResist.SetCurrentAttacker(creature);
            }

            if (spell.IsImpenBaneType)
            {
                // impen / bane / brittlemail / lure

                // a lot of these will already be filtered out by IsInvalidTarget()
                if (targetCreature == null)
                {
                    // targeting an individual item / wo
                    HandleCastSpell(spell, target);
                }
                else
                {
                    // targeting a creature
                    if (targetPlayer == this)
                    {
                        // targeting self
                        if (creature != null)
                        {
                            var items = creature.EquippedObjects.Values.Where(i => (i.WeenieType == WeenieType.Clothing || i.IsShield) && i.IsEnchantable).ToList();

                            foreach (var item in items)
                                HandleCastSpell(spell, item);

                            if (items.Count > 0)
                                DoSpellEffects(spell, this, creature);
                        }
                    }
                    else
                    {
                        // targeting another player or monster
                        var item = targetCreature.EquippedObjects.Values.FirstOrDefault(i => i.IsShield && i.IsEnchantable);

                        if (item != null)
                        {
                            HandleCastSpell(spell, item);
                        }
                        else
                        {
                            // 'fails to affect'?
                            if (player != null && targetCreature != null)
                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You fail to affect {targetCreature.Name} with {spell.Name}", ChatMessageType.Magic));

                            if (targetPlayer != null && !targetPlayer.SquelchManager.Squelches.Contains(this, ChatMessageType.Magic))
                                targetPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} fails to affect you with {spell.Name}", ChatMessageType.Magic));
                        }
                    }
                }
            }
            else if (spell.IsOtherNegativeRedirectable || spell.IsItemRedirectableType)
            {
                // blood loather, spirit loather, lure blade, turn blade, leaden weapon, hermetic void
                if (targetCreature == null)
                {
                    // targeting an individual item / wo
                    HandleCastSpell(spell, target);
                }
                else
                {
                    // targeting a creature, try to redirect to primary weapon
                    var weapon = spell.NonComponentTargetType switch
                    {
                        ItemType.Weapon => targetCreature.GetEquippedWeapon(),
                        ItemType.Caster => targetCreature.GetEquippedWand(),
                        ItemType.WeaponOrCaster => targetCreature.GetEquippedWeapon() ?? targetCreature.GetEquippedWand(),
                        ItemType.MeleeWeapon => targetCreature.GetEquippedMeleeWeapon(),
                        ItemType.MissileWeapon => targetCreature.GetEquippedMissileWeapon(),
                        _ => null
                    };

                    if (weapon != null && weapon.IsEnchantable)
                    {
                        HandleCastSpell(spell, weapon);
                    }
                    else
                    {
                        // 'fails to affect'?
                        player?.Session.Network.EnqueueSend(new GameMessageSystemChat($"You fail to affect {targetCreature.Name} with {spell.Name}", ChatMessageType.Magic));

                        if (targetPlayer != null && !targetPlayer.SquelchManager.Squelches.Contains(this, ChatMessageType.Magic))
                            targetPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} fails to affect you with {spell.Name}", ChatMessageType.Magic));
                    }
                }
            }
            else
            {
                // all other item spells, cast directly on target
                HandleCastSpell(spell, target);
            }
        }

        public float ItemManaRateAccumulator { get; set; }

        public bool ItemManaDepletionMessage { get; set; }

        public void OnSpellsActivated()
        {
            IsAffecting = true;
            ItemManaRateAccumulator = 0;
            ItemManaDepletionMessage = false;
        }

        public void OnSpellsDeactivated()
        {
            IsAffecting = false;
        }

        private static readonly double defaultIgnoreSomeMagicProjectileDamage = 0.25;

        public double? GetAbsorbMagicDamage()
        {
            var absorbMagicDamage = AbsorbMagicDamage;

            if (absorbMagicDamage == null && HasImbuedEffect(ImbuedEffectType.IgnoreSomeMagicProjectileDamage))
                absorbMagicDamage = defaultIgnoreSomeMagicProjectileDamage;

            return absorbMagicDamage;
        }

        /// <summary>
        /// For spells with NonComponentTargetType, returns the list of equipped items matching the target type
        /// </summary>
        private static List<WorldObject> GetNonComponentTargetTypes(Spell spell, Creature target)
        {
            switch (spell.NonComponentTargetType)
            {
                case ItemType.Vestements:               // impen / bane
                case ItemType.Weapon:                   // blood drinker
                case ItemType.LockableMagicTarget:      // strengthen lock
                case ItemType.Caster:                   // hermetic void
                case ItemType.WeaponOrCaster:           // lure blade, defender cantrip, hermetic link cantrip, mukkir sense
                case ItemType.Item:                     // essence lull

                    return target.EquippedObjects.Values.Where(i => (i.ItemType & spell.NonComponentTargetType) != 0 && (i.ValidLocations & EquipMask.Selectable) != 0 && i.IsEnchantable).ToList();
            }
            return null;
        }
    }
}
