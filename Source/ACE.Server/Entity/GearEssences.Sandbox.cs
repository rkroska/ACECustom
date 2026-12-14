using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Factories;
using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// The portal's Salvage Bag sandbox (#/t11, Salvage bags tab, "Try it"): a player picks a T11+ item and uses bags on it,
    /// one at a time, to learn what each bag does. It runs THIS class's own code - the same item checks, the same planner
    /// (every roll) and the same executor a bag in game runs - on an item that lives only in memory. Nothing here touches a
    /// player, an inventory or the database, so the page can never drift from the game and can never change a real item.
    ///
    /// The item is a real T11+ drop made by the same sweep a kill runs (Creature.ApplyZoneDropSweep), then kept only as a
    /// cloned Biota; every use works on a fresh WorldObject built from a clone, so an earlier state is never changed (the
    /// page's undo goes back to it).
    /// </summary>
    public static partial class GearEssences
    {
        /// <summary>The item kinds the sandbox can make, with the player's words for them. The keys are the kinds
        /// <see cref="LootGenerationFactory.ZoneSetWeaponPickFor"/> knows, plus the armour, jewelry and clothing slots.</summary>
        internal static readonly (string Kind, string Label)[] SandboxKinds =
        {
            ("melee", "Melee weapon"),
            ("missile", "Bow or crossbow"),
            ("caster", "Wand"),
            ("armor", "Armour piece"),
            ("shield", "Shield"),
            ("jewelry", "Jewelry"),
            ("clothing", "Clothing"),
            ("cloak", "Cloak"),
        };

        /// <summary>A new T11+ drop of <paramref name="kind"/> at <paramref name="tier"/>, rolled exactly as a kill rolls one
        /// against the tier Default (no zone, no monster, never a rare). Null when the generator made none (or no such kind).
        /// The caller keeps only a clone of the Biota and must <see cref="WorldObject.Destroy"/> the object it gets.</summary>
        internal static WorldObject SandboxDrop(string kind, int tier)
        {
            if (!SandboxKinds.Any(k => k.Kind == kind))
                return null;

            var one = new LootGenerationFactory.ZoneLootSetCounts();
            switch (kind)
            {
                case "shield": one.Shield = 1; break;
                case "cloak": one.Cloak = 1; break;
                case "clothing": one.Clothing = 1; break;
                case "jewelry":
                    switch (ACE.Common.ThreadSafeRandom.Next(0, 3))
                    {
                        case 0: one.Amulet = 1; break;
                        case 1: one.Ring = 1; break;
                        case 2: one.Bracelet = 1; break;
                        default: one.Trinket = 1; break;
                    }
                    break;
                case "armor":
                    switch (ACE.Common.ThreadSafeRandom.Next(0, 8))
                    {
                        case 0: one.Helm = 1; break;
                        case 1: one.Chest = 1; break;
                        case 2: one.Shoulder = 1; break;
                        case 3: one.Bracer = 1; break;
                        case 4: one.Glove = 1; break;
                        case 5: one.Girth = 1; break;
                        case 6: one.UpperLeg = 1; break;
                        case 7: one.LowerLeg = 1; break;
                        default: one.Boot = 1; break;
                    }
                    break;
                default:
                    var pick = LootGenerationFactory.ZoneSetWeaponPickFor(kind);
                    if (pick == null)
                        return null;
                    one.WeaponPicks = new List<LootGenerationFactory.ZoneSetWeaponPick> { pick.Value };
                    break;
            }

            // the same steps as the /zcrare mint (WeaponScalingCommands), for an ordinary piece
            var p = ZoneControlManager.EvaluateTierDefault(tier);
            if (p == null)
                return null;
            var treasure = Creature.ZoneFallbackTreasureAt(tier);
            var dropFloor = ZoneStatResolver.GradeFloorOf(p);
            List<WorldObject> made;
            using (ZoneStatResolver.ScopeDropFloor(dropFloor))
                made = LootGenerationFactory.CreateZoneLootSet(treasure, one);

            var wo = made.FirstOrDefault(m => m != null);
            foreach (var extra in made)
                if (extra != null && !ReferenceEquals(extra, wo))
                    extra.Destroy();
            if (wo == null)
                return null;

            // the sweep stamps the tier (and everything else a drop gets), so the tier check comes after it
            try
            {
                Creature.ApplyZoneDropSweep(wo, p, null, tier, false, null, dropFloor);
            }
            catch
            {
                wo.Destroy();   // the caller never sees it, so nothing else would give its guid back
                throw;
            }
            if (ZoneStatResolver.TierOf(wo) < LootGenerationFactory.ZoneLootSetMinTier)
            {
                wo.Destroy();
                return null;
            }
            return wo;
        }

        /// <summary>A stand-in bag for the planner: only its weenie and, for a Bag of Vengeance, the monster type it remembers
        /// are read. Never placed anywhere.</summary>
        internal static WorldObject SandboxBag(uint wcid, CreatureType? species)
        {
            var weenie = ACE.Database.DatabaseManager.World.GetCachedWeenie(wcid);
            if (weenie == null)
                return null;
            var bag = WorldObjectFactory.CreateWorldObject(weenie, new ACE.Entity.ObjectGuid(0));
            if (bag != null && species.HasValue && KindOf(wcid) == EssenceKind.Hunt)
                bag.SetProperty(PropertyInt.GearEssenceHuntCreatureType, (int)species.Value);
            return bag;
        }

        /// <summary>Would <paramref name="essence"/> work on <paramref name="target"/>? The checks a bag makes before its
        /// confirmation popup, and the popup's own text. Rolls a plan (as the game's dry run does) but changes nothing.</summary>
        internal static (string Refusal, string Prompt) SandboxCheck(WorldObject essence, WorldObject target)
        {
            var refusal = VerifyItem(essence, target);
            if (refusal == null)
                BuildPlan(essence, target, out refusal);
            return refusal != null ? (refusal, null) : (null, ConfirmText(essence, target));
        }

        /// <summary>Use <paramref name="essence"/> on <paramref name="target"/> as a "Yes" on the popup does: the checks, a
        /// fresh plan, then the change. <paramref name="target"/> is changed in place; Result is the chat line.</summary>
        internal static (string Refusal, string Result) SandboxUse(WorldObject essence, WorldObject target)
        {
            var refusal = VerifyItem(essence, target);
            var plan = refusal == null ? BuildPlan(essence, target, out refusal) : null;
            if (refusal != null)
                return (refusal, null);

            var result = Execute(target, plan);
            if (ZoneRare.IsRare(target))   // the same item-side counter a real use advances, so the sandbox cannot outrun the cap
                target.SetProperty(PropertyInt.ZcRareBagUses, (target.GetProperty(PropertyInt.ZcRareBagUses) ?? 0) + 1);
            if (plan.Kind != EssenceKind.Edge)
                target.SetProperty(PropertyBool.GearEssenceWorked, true);
            return (null, $"Your {essence.Name} {result}");
        }

        /// <summary>One property on the sandbox item. Role: key, filler, bane (a Jinx), fixed (counted, never touched by a bag)
        /// or built-in (no slot). Grade is 0..1000 within the tier's band (past 1000 after a Bag of Madness), null for a trait
        /// or a fixed property, which have no rolled value.</summary>
        internal sealed record SandboxProperty(int? Key, string Text, string Role, int? Grade, bool Locked, bool Removable, bool Rerollable, bool CountsToLimit);

        /// <summary>Everything a player needs to read off the item: what a bag sees and what it can do with each one.</summary>
        internal static List<SandboxProperty> SandboxProperties(WorldObject wo)
        {
            var list = new List<SandboxProperty>();
            var locked = LockedKey(wo);
            var removable = RemovableUnits(wo).Select(u => u.Key).ToHashSet();
            var graded = GradedUnits(wo).Select(u => u.Key).ToHashSet();
            var weapon = IsWeapon(wo);

            foreach (var u in AllUnits(wo))
            {
                string role;
                if (u.Trait != null)
                    role = u.Trait.IsBane ? "bane" : "filler";
                else if (u.Card != null)
                    role = u.Card.Role.ToString().ToLowerInvariant();
                else
                    role = IsChase(u.Def) ? "key" : "filler";
                int? grade = u.Trait == null ? GradeOf(wo, u.Key) : null;
                var text = Describe(wo, u.Key, u.Def, u.Card, grade ?? 0);
                if (weapon)
                    text = WeaponPanelText(wo, u.Trait, text, u.Key);
                list.Add(new SandboxProperty(u.Key, text, role, grade, u.Key == locked, removable.Contains(u.Key), graded.Contains(u.Key), true));
            }

            if (weapon)
            {
                var keys = ZoneStatResolver.Read(wo).Select(r => r.Key).ToHashSet();
                foreach (var f in FixedWeaponProperties)
                    if (f.On(wo, keys))
                        list.Add(new SandboxProperty(f.CardKey, FixedPanelText(wo, f.Name), "fixed", null, false, false, false, true));
                // the identify panel sorts a weapon's property lines (ordinal, as "- text"); list them the same way
                list = list.OrderBy(x => "- " + x.Text, StringComparer.Ordinal).ToList();
            }
            else
            {
                // the lines no bag sees: the Always Rolled resists, the slot special and Reinforced. Reinforced uses a slot
                // (LineCount) unless the piece is a rare; the others never do.
                var seen = list.Where(x => x.Key.HasValue).Select(x => x.Key.Value).ToHashSet();
                var resolved = ZoneStatResolver.Compute(wo);
                if (resolved != null)
                    foreach (var line in resolved.Lines)
                    {
                        if (line.Def == null || seen.Contains(line.Record.Key))
                            continue;
                        list.Add(new SandboxProperty(line.Record.Key, TrailingBand.Replace(line.Text, ""), UsesASlot(line.Def) ? "fixed" : "built-in",
                            null, false, false, false, UsesASlot(line.Def)));
                    }
                // Reinforced: an ordinary drop can carry the rank without a record row, yet it fills a slot (LineCount): show it
                var rank = wo.GetProperty((PropertyInt)ZoneModifiers.ReinforcedRank) ?? 0;
                if (rank > 0 && !seen.Contains(ZoneModifiers.ReinforcedKey) && ZoneModifiers.TryGet(ZoneModifiers.ReinforcedKey, out var reinforcedDef))
                {
                    var slot = ZoneRare.ReinforcedUsesASlot(ZoneRare.TierOfRare(wo));
                    list.Add(new SandboxProperty(null, $"{reinforcedDef.Name} +{rank}", slot ? "fixed" : "built-in", null, false, false, false, slot));
                }
            }
            return list;
        }

        /// <summary>A weapon property as the identify panel words it: "Fire Rending: +150% Dmg" (the chat line and the Describe
        /// text read "Fire Rending (+150% Dmg)"); a trait is the panel's own "Jinx, Unlucky: ..." line.</summary>
        private static string WeaponPanelText(WorldObject wo, WeaponTrait trait, string described, int key)
        {
            // Armor Rend: the panel says "Armor Rending: 16.3% Ignored" (one decimal), the card text "Armor Rend (16% Armor Ignored)"
            if (trait == null && key == ZoneStatResolver.SpecArmorRend.Key)
            {
                var ov = wo.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ArmorRendOverridePropId);
                if (ov.HasValue)
                    return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}: {1:P1} Ignored",
                        ImbuedEffectType.ArmorRending.DisplayName(), Math.Clamp(ov.Value, 0.0, 1.0)).Replace(" %", "%");   // P1 exactly as the panel rounds it, minus the invariant culture's space
            }
            // Slayer: the panel names the species ("Olthoi Slayer: 1.94x Damage"), which also decides where the line sorts
            if (trait == null && key == ZoneStatResolver.SpecSlayer.Key && described.StartsWith("Slayer", StringComparison.Ordinal))
            {
                var all = wo.GetProperty(PropertyBool.SlayerAllCreatures) == true;
                var species = all ? "All Creatures"
                    : wo.SlayerCreatureType.HasValue ? System.Text.RegularExpressions.Regex.Replace(wo.SlayerCreatureType.ToString(), @"(\B[A-Z])", " $1") : null;
                if (species != null)
                    described = species + " " + described;
            }
            if (trait != null)
            {
                var line = WeaponTraits.AppraisalLines(wo, false)
                    .FirstOrDefault(l => l.StartsWith("- " + (trait.IsBane ? "Jinx, " + trait.Name : trait.Name) + ":", StringComparison.Ordinal));
                return line != null ? line.Substring(2) : described;
            }
            var open = described.IndexOf(" (", StringComparison.Ordinal);
            if (open <= 0 || !described.EndsWith(")", StringComparison.Ordinal))
                return described;
            return described.Substring(0, open) + ": " + described.Substring(open + 2, described.Length - open - 3);
        }

        /// <summary>The panel's wording for a Fixed weapon property: Cast on Strike reads "Cast on Strike: Force Arc (5% proc chance)".</summary>
        private static string FixedPanelText(WorldObject wo, string name)
        {
            var arc = name == "Cast on Strike (Arc)";
            if (arc || name == "Cast on Strike (Ring)")
            {
                var spell = arc ? wo.ProcSpell : wo.ProcSpell2;
                var rate = (arc ? wo.ProcSpellRate : wo.ProcSpellRate2) ?? 0f;
                if (spell.HasValue && ACE.Server.Managers.ZoneControl.ZoneLootMutator.TryGetProcDisplayName(spell.Value, out var spellName))
                    return string.Format(System.Globalization.CultureInfo.InvariantCulture, "Cast on Strike: {0} ({1:0.#}% proc chance)", spellName, rate * 100f);
            }
            return name;
        }

        /// <summary>The item's header facts for the sandbox: tier, the "Properties: X of Y" pair, lock, taint, and on a weapon
        /// its damage type and Weapon Grade.</summary>
        internal static (int Tier, bool Weapon, int Count, int? Cap, int StepCount, bool Tainted, string DamageType, string WeaponGrade, string Slayer) SandboxFacts(WorldObject wo)
        {
            var tier = ZoneStatResolver.TierOf(wo);
            var weapon = IsWeapon(wo);
            var count = ShownCount(wo);
            var cap = CapAt(TierDefaultProfile(tier), weapon ? ZoneStat.WeaponModifierCap : ZoneStat.ArmorModifierCap, tier);
            var quality = wo.GetProperty(PropertyInt.WeaponAugScaleQuality);
            return (tier, weapon, count, cap == int.MaxValue ? null : cap, StepCount(wo), IsTainted(wo),
                weapon && wo.W_DamageType != DamageType.Undef ? DamageTypeName(wo.W_DamageType) : null,
                weapon && quality.HasValue ? WeaponScalingManager.GetQualitySubGrade(quality.Value) : null,
                weapon && wo.SlayerCreatureType.HasValue && wo.SlayerCreatureType != CreatureType.Invalid ? SpeciesName(wo.SlayerCreatureType.Value) : null);
        }

        /// <summary>"Slashing / Piercing" for a weapon that deals more than one type.</summary>
        private static string DamageTypeName(DamageType dt)
        {
            var names = TransmutationTypes.Where(t => (dt & t) != 0).Select(ElementName).ToList();
            return names.Count > 0 ? string.Join(" / ", names) : dt.ToString();
        }
    }
}
