using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.World;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Factories.Entity;
using ACE.Server.Factories.Enum;
using ACE.Server.Factories.Tables;
using ACE.Server.Factories.Tables.Wcids;
using ACE.Server.WorldObjects;

namespace ACE.Server.Factories
{
    public static partial class LootGenerationFactory
    {
        // =====================================================================================
        // Structured tier-11+ loot set ("T11" endgame loot)
        //
        // Every kill from a tier-11+ treasure profile drops one weapon per FAMILY (subtype/skill
        // randomized inside the pick) plus a fixed gear allotment (armor / jewelry / cloak). All
        // pieces roll BLANK (isMagical = false -> no legacy spell sets); useful cantrips/spells/
        // procs come from the Zone Control post-roll mutation layer (ZoneLootMutator).
        // Quality/tier come from the (QB-scaled) treasure profile passed in.
        //
        // This set is the DEFAULT behaviour of a tier-11+ profile and does NOT require Zone
        // Control: the T11 profiles carry zero item/magic/mundane chances of their own, so this
        // generator is what makes them drop anything at all. Drops are PER-SLOT (owner decision
        // 2026-07-20, "no set enabler"): every equip slot has its own count, defaulting to 1 at
        // tier 11+ and 0 below. A resolved zone profile overrides individual slot counts via the
        // loot_slot_* stats; setting a slot to 0 turns just that slot off, and there is no
        // separate enable flag. With Zone Control absent, tier-11+ mobs drop one of everything.
        //
        // Design doc: C:\AI\ZoneControl\ACE_Loot_Systems_DeepDive_2026-07-17.md §12-13
        // =====================================================================================

        /// <summary>
        /// Lowest treasure tier that drops the structured set by default (no Zone Control needed).
        /// </summary>
        public const int ZoneLootSetMinTier = 11;

        /// <summary>Death-treasure profile handed to a creature that dies inside a governed v11+ zone with NO
        /// table of its own (owner 2026-08-23, zone loot floor): 73001 = the Tou Tou T11 profile.</summary>
        public const uint ZoneLootFallbackProfile = 73001;

        /// <summary>
        /// Per-slot drop counts for one kill. Weapons = drops PER FAMILY (9 families). Each armor
        /// slot counts pieces whose coverage includes that slot; a multi-slot piece (coat) credits
        /// every slot it covers, so covered slots don't roll again.
        /// </summary>
        public class ZoneLootSetCounts
        {
            public int Weapons;
            public int Helm, Chest, Shoulder, Bracer, Glove, Girth, UpperLeg, LowerLeg, Boot;
            public int Shield;
            public int Amulet, Ring, Bracelet, Trinket;
            public int Cloak;
            public int Clothing;   // shirts / pants (undergarment coverage) from the retail clothing table (2026-10-06)

            /// <summary>BUDGET MODE only: the exact weapons to create, one each - a family plus the group variant it
            /// was drawn for. Null in legacy mode, where Weapons is instead a MULTIPLIER over every family (1 = all nine).</summary>
            public List<ZoneSetWeaponPick> WeaponPicks;

            public bool Any =>
                (WeaponPicks != null && WeaponPicks.Count > 0) ||
                Weapons > 0 || Helm > 0 || Chest > 0 || Shoulder > 0 || Bracer > 0 || Glove > 0 ||
                Girth > 0 || UpperLeg > 0 || LowerLeg > 0 || Boot > 0 || Shield > 0 ||
                Amulet > 0 || Ring > 0 || Bracelet > 0 || Trinket > 0 || Cloak > 0 || Clothing > 0;

            /// <summary>Tier default: one of everything at tier 11+, nothing below.</summary>
            public static ZoneLootSetCounts TierDefault(int tier)
            {
                var n = tier >= ZoneLootSetMinTier ? 1 : 0;
                return new ZoneLootSetCounts
                {
                    Weapons = n,
                    Helm = n, Chest = n, Shoulder = n, Bracer = n, Glove = n,
                    Girth = n, UpperLeg = n, LowerLeg = n, Boot = n,
                    Shield = n, Amulet = n, Ring = n, Bracelet = n, Trinket = n, Cloak = n, Clothing = n,
                };
            }
        }

        // Jewelry pools by equip slot. Crowns/coronets are deliberately excluded: they roll down
        // the armor path (they have an armor level) and would duplicate the Head slot.
        private static readonly WeenieClassName[] zoneSetNeckWcids =
            { WeenieClassName.amulet, WeenieClassName.gorget, WeenieClassName.necklace, WeenieClassName.necklaceheavy };

        private static readonly WeenieClassName[] zoneSetWristWcids =
            { WeenieClassName.bracelet, WeenieClassName.braceletheavy };

        private static readonly WeenieClassName[] zoneSetFingerWcids =
            { WeenieClassName.ring, WeenieClassName.ringjeweled };

        private static readonly WeenieClassName[] zoneSetTrinketWcids =
        {
            WeenieClassName.ace41483_compass, WeenieClassName.ace41484_goggles,
            WeenieClassName.ace41487_mechanicalscarab, WeenieClassName.ace41486_puzzlebox,
            WeenieClassName.ace41485_pocketwatch, WeenieClassName.ace41488_top,
        };

        // wcid -> ClothingPriority, read from the cached weenie so candidate pieces can be
        // accepted/rejected by slot WITHOUT instantiating a WorldObject for each attempt.
        private static readonly ConcurrentDictionary<WeenieClassName, ACE.Entity.Enum.CoverageMask> zoneSetCoverage = new();

        /// <summary>Clothing that fills an ARMOR slot (owner 2026-10-06: "they would fall into the armor bucket"): a cap / cowl / hat
        /// (head only), gloves (hands only) or shoes (feet only) from the retail clothing table - drawn into the helm / glove / boot
        /// slots and priced and resolved as T11 armor. Robes and every other multi-area piece are not (a T11 robe would be one
        /// piece doing the work of five, owner to rule).</summary>
        public static bool IsArmorSlotClothing(WorldObject wo)
            => wo != null && wo.ItemType == ACE.Entity.Enum.ItemType.Clothing && IsArmorSlotCoverage((uint)(wo.ClothingPriority ?? 0));

        private static bool IsArmorSlotCoverage(uint coverage)
            => (coverage & ~(uint)ACE.Entity.Enum.CoverageMaskHelper.Extremities) == 0 && System.Numerics.BitOperations.IsPow2(coverage);   // exactly one of head / hands / feet

        private static ACE.Entity.Enum.CoverageMask GetZoneSetCoverage(WeenieClassName wcid)
        {
            return zoneSetCoverage.GetOrAdd(wcid, w =>
            {
                var weenie = DatabaseManager.World.GetCachedWeenie((uint)w);
                return (ACE.Entity.Enum.CoverageMask)(weenie?.GetProperty(PropertyInt.ClothingPriority) ?? 0);
            });
        }

        /// <summary>Item augmentations required to wield any tier-11+ drop (owner 2026-07-20).</summary>
        public const int ZoneLootSetWieldItemAugs = 2000;

        /// <summary>The Item augmentations a tier's gear asks (StampTierGates): the row's MinWieldAugs, or the 2,000 floor when the
        /// row has none (a stored 0). /testchar preset reads the same number, so a preset can always wear its own suit.</summary>
        public static int WieldItemAugs(ACE.Server.Managers.WeaponScaling.WeaponScalingTier row)
            => row != null && row.MinWieldAugs > 0 ? row.MinWieldAugs : ZoneLootSetWieldItemAugs;

        /// <summary>Chance that one HELM / GLOVE / BOOT draw ATTEMPT uses the retail CLOTHING table (owner 2026-10-06: cowls, caps,
        /// shoes and gloves belong to the armor slots they cover; robes take none - IsArmorSlotClothing). The share of drops that
        /// end up clothing also depends on how often each table yields that slot (rejected attempts re-roll).</summary>
        private const float ZoneSetClothingInArmorShare = 0.25f;

        /// <summary>The clothing slot's default budget weight (loot_weight_clothing): retail T10 drops clothing ~13 pct, about half
        /// of armor's 24 (TreasureItemTypeChances).</summary>
        public const double ZoneLootClothingWeightDefault = 0.5;

        /// <summary>
        /// The budget-mode weapon GROUP weights (2026-10-30, the loot_weight_melee_1h / _melee_2h / _missile / _war / _void
        /// zone stats). Each weapon pick draws a group by these weights, then a family inside it. Defaults: the four
        /// "one weapon covers you" groups at 1, Void at 1/7 - a War mage needs a caster per element (7), a Void mage one, so
        /// Void at War / 7 gives both the same drops per weapon needed. That is also exactly the share today's caster table
        /// gives nether (3 of 24 equally weighted entries). Bad values (NaN, negative, infinite) count as 0: an infinite
        /// weight would pass every `&gt; 0` check, make the total infinite and push every pick onto the last group.
        /// </summary>
        public readonly record struct WeaponGroupWeights
        {
            public double Melee1H { get; }
            public double Melee2H { get; }
            public double Missile { get; }
            public double War { get; }
            public double Void { get; }

            public WeaponGroupWeights(double melee1H, double melee2H, double missile, double war, double @void)
            {
                Melee1H = Clean(melee1H);
                Melee2H = Clean(melee2H);
                Missile = Clean(missile);
                War = Clean(war);
                Void = Clean(@void);
            }

            public double Total => Melee1H + Melee2H + Missile + War + Void;

            public static WeaponGroupWeights Default { get; } =
                new(ZoneLootWeaponGroupWeightDefault, ZoneLootWeaponGroupWeightDefault, ZoneLootWeaponGroupWeightDefault,
                    ZoneLootWeaponGroupWeightDefault, ZoneLootVoidWeightDefault);

            private static double Clean(double w) => double.IsFinite(w) && w > 0 ? w : 0.0;
        }

        /// <summary>Default weight of the 1H melee, 2H melee, missile and War weapon groups.</summary>
        public const double ZoneLootWeaponGroupWeightDefault = 1.0;

        /// <summary>Default weight of the Void weapon group: War / 7 (see <see cref="WeaponGroupWeights"/>).</summary>
        public const double ZoneLootVoidWeightDefault = 1.0 / 7.0;

        /// <summary>Which group a weapon pick was drawn for. Any = no constraint: today's roll inside the family (legacy
        /// per-slot mode and the `/zcrare weapon|melee|caster` dev mint). Heavy / Light / Finesse force a one-handed melee
        /// skill, Bow / Crossbow / Thrown force a missile kind (rare exchange commissions, 2026-12-11). Append only.</summary>
        public enum ZoneSetWeaponVariant { Any, OneHanded, TwoHanded, War, Void, Heavy, Light, Finesse, Bow, Crossbow, Thrown }

        /// <summary>One weapon to create: an index into the private family list plus the group variant.</summary>
        public readonly record struct ZoneSetWeaponPick(int Family, ZoneSetWeaponVariant Variant);

        /// <summary>
        /// The tier-11+ wield gates (StampTierGates: Item / Creature / Life augs at every tier since the 2026-11-22 Triune retire), replacing
        /// every requirement StripWieldRequirements removed. Validated server-side by the
        /// WieldRequirement.Int64Stat case. The client cannot render this requirement type, so
        /// the LongDesc block carries the lines instead (non-weapons; weapons show them in Property Details).
        ///
        /// PER-TIER (T11 weapon relevance plan §7.10): the floor comes from the weaponscaling_data
        /// tier table (minWieldAugs — the market-segmentation gate: minWield(Tn) = cap(Tn-1)),
        /// editable live in the plugin's Weapons panel; a missing tier row or a 0 value falls back
        /// to the legacy 2000 constant, preserving pre-plan behavior. Applies to ALL T11+ drops
        /// (weapons, armor, jewelry) — the gate is the tier's, not the weapon system's.
        /// </summary>
        public static void ApplyZoneWieldRequirement(WorldObject wo, int tier = 0)
        {
            if (wo == null)
                return;

            var isWeapon = wo is MeleeWeapon || wo is MissileLauncher || wo is Caster;
            StampTierGates(wo, tier);

            // The client cannot render Int64Stat requirements. WEAPONS show the gate in the
            // Property Details section instead (AppraiseInfo, pinned bottom - owner 2026-08-01);
            // armor/jewelry have no such section, so they keep this LongDesc line.
            if (!isWeapon)
                AppendLongDescLine(wo, WieldLineFor(wo));
        }

        /// <summary>LIVE re-stamp of a recorded piece's wield gates from the current tier row (owner 2026-08-23:
        /// "change live and for existing pieces"). Called from ZoneStatResolver.Apply so every equip / login /
        /// ladder apply refreshes slots 1, 3 and 4 (StampTierGates: item / Creature / Life augs at every tier since 2026-11-22)
        /// - weapons too since 2026-10-05 - and, for non-weapons, rewrites the LongDesc gate block. Returns the
        /// number of properties changed.</summary>
        public static int RefreshWieldGate(WorldObject wo, int tier)
        {
            if (wo == null)
                return 0;

            // WIELD GATES IGNORE zonecontrol_enabled ON PURPOSE (owner 2026-08-23). Clearing them off the
            // switch was built, then removed: a wield requirement is checked ONLY at the moment of equipping
            // (Player_Inventory.DoHandleActionGetAndWieldItem -> CheckWieldRequirements) and never again -
            // there is no login revalidation and no periodic sweep. An ungated window is therefore permanent
            // for anyone who equips during it: switch off -> gate gone -> a 0-aug character equips a T25
            // piece -> switch on -> the piece re-resolves to full ladder stats while the restored gate is
            // never rechecked, because they are already wearing it. They keep it until they choose to
            // unequip. Keeping the gate costs only cosmetics (a T25 piece asks its full aug gate while its stats
            // read T10 in fallback); clearing it costs a hole. DO NOT re-add the clearing branch.
            // T11+ RARES, Ascendant (owner 2026-10-09): the gates are those of the tier the item DROPPED in, not of its own
            // (higher) tier. Resolved here as well as inside StampTierGates so the "is there a row" test below asks about
            // the row that will actually be stamped. A no-op for every item without a stored gate tier.
            tier = ACE.Server.Managers.ZoneControl.ZoneRare.GateTierOf(wo, tier);

            // no weaponscaling row for this tier (deleted, or an empty config): the gates on the piece stay as they are - the
            // T11-T15 fallback in StampTierGates is for NEW drops only, never a re-stamp that would lower a T16+ gate
            if (ACE.Server.Managers.WeaponScaling.WeaponScalingManager.GetTier(tier) == null)
                return 0;
            var changed = StampTierGates(wo, tier);

            // weapons show their gates in Property Details (built live in the appraisal) - no LongDesc block to keep in step
            if (wo is MeleeWeapon || wo is MissileLauncher || wo is Caster)
                return changed;

            // rewrite the LongDesc gate block so the appraisal matches the live gate, each requirement on its own line (owner
            // 2026-08-23). The WHOLE gate block is compared: a substring test missed a stale extra line ("4,000 Item Augmentations" above
            // the T16+ Triune line it already contained)
            var want = WieldLineFor(wo);
            var lines = (wo.LongDesc ?? string.Empty).Split('\n').ToList();
            bool IsGateLine(string l) => l.StartsWith("Wield requires:", System.StringComparison.Ordinal);
            var curBlock = string.Join("\n", lines.Where(IsGateLine));
            if (curBlock != want)
            {
                var at = lines.FindIndex(IsGateLine);
                if (at >= 0)
                {
                    // replaced IN PLACE: whatever follows the old block (the provenance paragraph, which stays last) keeps its spot
                    lines.RemoveAll(IsGateLine);
                    if (want.Length > 0)
                        lines.InsertRange(at, want.Split('\n'));
                    var text = string.Join("\n", lines).Trim('\n');
                    while (text.Contains("\n\n\n")) text = text.Replace("\n\n\n", "\n\n");
                    wo.LongDesc = text.Length > 0 ? text : null;
                }
                else
                {
                    // no block yet (a piece from before the gate lines): it goes in its own paragraph at the end
                    var head = string.Join("\n", lines).Trim('\n');
                    wo.LongDesc = head.Length > 0 ? head + "\n\n" + want : want;
                }
                changed++;
            }
            return changed;
        }

        /// <summary>The "Wield requires:" block: one line per tier gate, in the portal gem's order (Creature, Item, Life) -
        /// armour / jewelry carry it in LongDesc, weapons in Property Details.</summary>
        public static string WieldLineFor(WorldObject wo)
        {
            var lines = new List<string>();
            foreach (var (req, skill, diff) in Gates(wo).OrderBy(g => GateOrder(g.Skill)))
                if (req == ACE.Entity.Enum.WieldRequirement.Int64Stat && (diff ?? 0) > 0 && GateName(skill) is string name)
                    lines.Add("Wield requires: " + (diff ?? 0).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " " + name);
            return string.Join("\n", lines);
        }

        /// <summary>True when the item carries any tier gate (the weapon Property Details line keys on this).</summary>
        public static bool HasTierGate(WorldObject wo)
            => Gates(wo).Any(g => g.Req == ACE.Entity.Enum.WieldRequirement.Int64Stat && GateName(g.Skill) != null);

        private static IEnumerable<(ACE.Entity.Enum.WieldRequirement Req, int? Skill, int? Diff)> Gates(WorldObject wo)
        {
            yield return (wo.WieldRequirements, wo.WieldSkillType, wo.WieldDifficulty);
            yield return (wo.WieldRequirements3, wo.WieldSkillType3, wo.WieldDifficulty3);
            yield return (wo.WieldRequirements4, wo.WieldSkillType4, wo.WieldDifficulty4);
        }

        private static string GateName(int? skill) => skill switch
        {
            (int)PropertyInt64.LumAugCreatureCount => "Creature Augmentations",
            (int)PropertyInt64.LumAugItemCount => "Item Augmentations",
            (int)PropertyInt64.LumAugLifeCount => "Life Augmentations",
            // retired 2026-11-22 (Triune retire): an old gate that still names one of these reads the augmentations past the
            // T15 caps (Creature.GetInt64ForGate) and is re-stamped to Creature / Item / Life on the next equip or login
            (int)PropertyInt64.TriuneWeaveCount => "Creature, Item and Life Augmentations past T15",
            (int)PropertyInt64.CrashingSteelCharmCount => "Melee Augmentations past 4,000",
            (int)PropertyInt64.TrueShotCharmCount => "Missile Augmentations past 4,000",
            (int)PropertyInt64.BattlemagesWrathCharmCount => "War Augmentations past 4,000",
            (int)PropertyInt64.NetherVeilCharmCount => "Void Augmentations past 4,000",
            _ => null,
        };

        private static int GateOrder(int? skill) => skill switch
        {
            (int)PropertyInt64.LumAugCreatureCount => 0,
            (int)PropertyInt64.LumAugItemCount => 1,
            (int)PropertyInt64.LumAugLifeCount => 2,
            (int)PropertyInt64.TriuneWeaveCount => 3,
            _ => 4,
        };

        /// <summary>
        /// THE tier gate rule (owner 2026-10-05), shared by new drops and the live re-stamp of existing gear:
        ///   Every tier (one rule since 2026-11-22): Item augs (slot 1) + Creature augs (slot 3) + Life augs (slot 4) - the same
        ///           numbers as the tier's portal gem, from the weaponscaling tier row (minwield / minwieldcreature / minwieldlife).
        ///           (Until 2026-11-22 T16+ asked Triune Weave only, in slot 3.)
        /// Slot 2 is never touched (the forge's training requirement lives there). Setting a gate takes its slot whatever it held
        /// (the tier gate must never be missing); CLEARING a slot only removes one of OUR gates, never an unrelated requirement.
        /// Returns the number of slots that changed.
        ///
        /// THE ONE DOOR (T11+ rares, 2026-10-09). This is the only method that writes a tier gate (SetGate is private and has
        /// no other caller), and every path that stamps or re-stamps one - the drop sweep and the forges through
        /// ApplyZoneWieldRequirement, and the live re-stamps before a wield check, on appraise, on re-resolve and after a
        /// Salvage Bag through RefreshWieldGate - ends here. So the Ascendant rule lives here and nowhere else: an item that
        /// stores the tier it dropped in (ZoneRare.GateTierOf) gets THAT tier's gates, whatever tier the caller passes. With
        /// the row swapped first, a T18 item found in T15 gets the T15 aug gates and a T25 item found in T22 the T22 ones.
        /// Every other item has no stored gate tier and is untouched.
        /// </summary>
        public static int StampTierGates(WorldObject wo, int tier)
        {
            if (wo == null) return 0;
            tier = ACE.Server.Managers.ZoneControl.ZoneRare.GateTierOf(wo, tier);
            var row = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.GetTier(tier);
            // ONE rule at every tier since the Triune retire (owner 2026-11-22): Item, Creature and Life augs at the row's numbers.
            // An item stamped with the old T16+ Triune gate (slot 3) is re-stamped here on its next wield check or appraise.
            var changed = 0;
            var item = WieldItemAugs(row);
            changed += SetGate(wo, 1, PropertyInt64.LumAugItemCount, item);
            changed += SetGate(wo, 3, PropertyInt64.LumAugCreatureCount, row?.MinWieldCreature ?? 0);
            changed += SetGate(wo, 4, PropertyInt64.LumAugLifeCount, row?.MinWieldLife ?? 0);
            return changed;
        }

        /// <summary>Set (or clear, when stat is null or value 0) one of our Int64Stat gates in slot 1 / 3 / 4.</summary>
        private static int SetGate(WorldObject wo, int slot, PropertyInt64? stat, int value)
        {
            var (req, skill, diff) = slot == 1 ? (wo.WieldRequirements, wo.WieldSkillType, wo.WieldDifficulty)
                                   : slot == 3 ? (wo.WieldRequirements3, wo.WieldSkillType3, wo.WieldDifficulty3)
                                   :             (wo.WieldRequirements4, wo.WieldSkillType4, wo.WieldDifficulty4);
            if (stat == null || value <= 0)
            {
                // clear only our own gate
                if (req != ACE.Entity.Enum.WieldRequirement.Int64Stat || GateName(skill) == null) return 0;
                switch (slot)
                {
                    case 1: wo.WieldRequirements = ACE.Entity.Enum.WieldRequirement.Invalid; wo.WieldSkillType = null; wo.WieldDifficulty = null; break;
                    case 3: wo.WieldRequirements3 = ACE.Entity.Enum.WieldRequirement.Invalid; wo.WieldSkillType3 = null; wo.WieldDifficulty3 = null; break;
                    default: wo.WieldRequirements4 = ACE.Entity.Enum.WieldRequirement.Invalid; wo.WieldSkillType4 = null; wo.WieldDifficulty4 = null; break;
                }
                return 1;
            }
            if (req == ACE.Entity.Enum.WieldRequirement.Int64Stat && skill == (int)stat.Value && diff == value) return 0;
            switch (slot)
            {
                case 1: wo.WieldRequirements = ACE.Entity.Enum.WieldRequirement.Int64Stat; wo.WieldSkillType = (int)stat.Value; wo.WieldDifficulty = value; break;
                case 3: wo.WieldRequirements3 = ACE.Entity.Enum.WieldRequirement.Int64Stat; wo.WieldSkillType3 = (int)stat.Value; wo.WieldDifficulty3 = value; break;
                default: wo.WieldRequirements4 = ACE.Entity.Enum.WieldRequirement.Int64Stat; wo.WieldSkillType4 = (int)stat.Value; wo.WieldDifficulty4 = value; break;
            }
            return 1;
        }

        /// <summary>Standard weapon mods (owner 2026-08-15): every T10+ weapon and wand leaves
        /// the loot/forge pipeline with EXACTLY +20 pct attack mod and +20 pct melee defense
        /// (wands additionally 20 pct mana conversion), replacing the rolled values — so tier
        /// difficulty can be tuned against KNOWN player mods ("predictable hit or not hit
        /// levers"). New drops/forges only; existing items keep what they rolled.</summary>
        public static void ApplyStandardWeaponMods(WorldObject wo, int tier)
        {
            if (wo == null || tier < 10)
                return;
            if (!(wo is MeleeWeapon || wo is MissileLauncher || wo is Caster))
                return;

            wo.WeaponOffense = 1.20;
            wo.WeaponDefense = 1.20;
            if (wo is Caster)
                wo.ManaConversionMod = 0.20;
        }

        /// <summary>Append one line to an item's LongDesc (the LIVE description path - the
        /// provenance line from ZoneLootMutator lands the same way). Idempotent per line text.</summary>
        private static void AppendLongDescLine(WorldObject wo, string line)
        {
            if (wo == null || string.IsNullOrWhiteSpace(line))
                return;
            var cur = wo.LongDesc;
            if (!string.IsNullOrEmpty(cur) && cur.Contains(line))
                return;
            wo.LongDesc = string.IsNullOrEmpty(cur) ? line : cur + "\n" + line;
        }

        /// <summary>
        /// Stamp the aug-scaling identity on a tier-11+ WEAPON drop: a QUALITY percentile roll
        /// (0-1000) and the loot TIER. That is ALL the item ever carries — k ranges, tier caps and
        /// kc live in the weaponscaling_data config and resolve at swing time, so plugin edits
        /// re-price every stamped weapon retroactively (plan §9.1). Stamped even while the master
        /// switch is OFF (inert data; flipping Enabled later activates existing drops). Casters
        /// are stamped too — inert until the caster wire-in.
        /// </summary>
        public static void ApplyWeaponAugScaleStamp(WorldObject wo, int tier, ACE.Server.Managers.ZoneScaling.EvaluatedProfile p = null)
        {
            if (wo == null || tier < ZoneLootSetMinTier)
                return;
            if (!(wo is MeleeWeapon || wo is MissileLauncher || wo is Caster))
                return;

            // Weighted grade roll (owner 2026-08-02): grade from the config weights table
            // (S ~1-in-1000, A 5 / B 10 / C 15 / D 25 / F 44.9 seeds), uniform within the band.
            // rank loot (owner 2026-09-29): the kill's rank row can lift the floor and set its own S odds
            var quality = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.RollQuality(
                ACE.Server.Managers.ZoneControl.ZoneStatResolver.GradeFloorOf(p),
                p == null ? 0 : ACE.Server.Managers.ZoneControl.ZoneStatResolver.OddsToInt(p.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.GradeSOdds, 0.0)));
            wo.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleQuality, quality);
            wo.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleTier, tier);

            // Visible identity line (the sectioned composer with the original line is dead code -
            // this is the live LongDesc path, same as the wield gate + provenance lines). Grade
            // first for the at-a-glance read; the percent says how close to a perfect roll this
            // copy came (owner 2026-08-01: the raw 0-1000 fraction confused even the owner).
            // The grade line lives in the Property Details section (AppraiseInfo, pinned top -
            // owner 2026-08-01), computed live from the quality prop; nothing baked here.
        }

        /// <summary>Final pass over a T11+ drop's description (owner 2026-08-01): drop the inherited
        /// weenie flavor text (e.g. a bare "Claw" line), keep our known lines in stamp order, and
        /// move the ZoneLootMutator provenance ("Dropped by ...") to the very bottom. Runs LAST in
        /// the Creature_Death presentation sweep. Whitelist-based: a future line-adder must either
        /// run after this or register its prefix here.</summary>
        public static void FinalizeZoneLongDesc(WorldObject wo)
        {
            var ld = wo?.LongDesc;
            if (string.IsNullOrWhiteSpace(ld))
                return;

            var keep = new System.Text.StringBuilder();
            var provenance = new System.Text.StringBuilder();
            foreach (var raw in ld.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                    continue;
                if (line.StartsWith("Dropped by") || line.StartsWith("Dropped in ") || line.StartsWith("Location:"))
                    provenance.Append(provenance.Length > 0 ? "\n" : "").Append(line);
                // A "Creature Augmentation:" line used to be regenerated here from prop 50213.
                // The fixed base that stamped it was deleted 2026-08-22 - Creature Augs is now a
                // plain banded cantrip (key 35) and stamps "Zone Cantrip: Creature Augs" like the
                // other six augs. Legacy drops still carrying the old line fall through to the
                // discard below, which is what we want: the line is stale by definition.
                else if (line.StartsWith("Wield requires:") || line.StartsWith("Weapon Grade:") || line.StartsWith("Aug Scaling")
                      || line.StartsWith("Zone Cantrip:"))
                    keep.Append(keep.Length > 0 ? "\n" : "").Append(line);
                // anything else = inherited weenie flavor text - discarded by design
            }

            if (provenance.Length > 0)
                keep.Append(keep.Length > 0 ? "\n\n" : "").Append(provenance);
            wo.LongDesc = keep.Length > 0 ? keep.ToString() : null;
        }

        /// <summary>
        /// Removes ALL wield requirements from a tier-11+ drop (owner 2026-07-20: level reqs first,
        /// then ALL reqs -- an item-augmentation wield requirement will replace them later).
        ///
        /// This is a final sweep rather than a fix at each producer, because a requirement can
        /// arrive from three independent places: a mutation script, factory code (e.g.
        /// MutateCloak's ItemMaxLevel -> WieldDifficulty, SetWieldT10's MeleeDefense gate), or the
        /// BASE WEENIE itself -- cloaks in particular ship with WieldRequirements = Level already
        /// set, which no mutation ever clears. Patching producers one at a time misses that.
        /// </summary>
        public static void StripWieldRequirements(WorldObject wo)
        {
            if (wo == null)
                return;

            if (wo.WieldRequirements != ACE.Entity.Enum.WieldRequirement.Invalid)
            {
                wo.WieldRequirements = ACE.Entity.Enum.WieldRequirement.Invalid;
                wo.WieldSkillType = null;
                wo.WieldDifficulty = null;
            }

            if (wo.WieldRequirements2 != ACE.Entity.Enum.WieldRequirement.Invalid)
            {
                wo.WieldRequirements2 = ACE.Entity.Enum.WieldRequirement.Invalid;
                wo.WieldSkillType2 = null;
                wo.WieldDifficulty2 = null;
            }
        }

        private static readonly ACE.Entity.Enum.Properties.PropertyFloat[] armorModVsProps =
        {
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsSlash,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsPierce,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsBludgeon,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsFire,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsCold,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsAcid,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsElectric,
            ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsNether,
        };

        /// <summary>
        /// Tier-11+ deterministic gear budget (owner plan 2026-08-20/21): every non-weapon
        /// piece of zone-set loot and /asforge gear carries the same fixed per-slot stats,
        /// doubling per tier - "fixed base, variable extras", all drop variance lives in
        /// cantrips so damage-taken tuning works against a known floor. C# is the DEFAULT
        /// layer only; the cantrip stamps run AFTER this and layer on top (the armor_al_* zone knobs were removed 2026-08-23).
        /// Shared by Creature_Death (loot sweep) and TestCharacterCommands (/asforge) so
        /// premades match drops exactly. Classifier is ItemType: Armor=2 covers body armor
        /// AND shields; Clothing=4 is shirt/pants/cloak (never authored AL) - except a cap / glove / shoe drawn into an armor
        /// slot, priced as armor (IsArmorSlotClothing, 2026-10-06); Jewelry=8
        /// contributes no AL by engine rule (only WeenieType.Clothing is an armor layer).
        /// </summary>
        /// <param name="alwaysRolledFollows">The caller stamps the Always Rolled resists itself right after this (the /testchar
        /// forge), so the T10 resist rolls go even though no zone profile is passed.</param>
        public static void ApplyZoneGearStats(WorldObject wo, int tier,
            ACE.Server.Managers.ZoneScaling.EvaluatedProfile p = null, bool alwaysRolledFollows = false)
        {
            if (wo == null || tier < ZoneLootSetMinTier)
                return;

            // THE ANCHORED LINEAR LADDER (owner 2026-08-21, supersedes the rejected doubling): armor
            // steps a flat +100/tier from 1100 at T11.
            //
            // The guaranteed "core four" resists this method used to roll were RETIRED 2026-09-14 (owner):
            // Damage Resist / Crit Damage Resist / Crit Resist / Nether Resist are catalog lines 50-53 in the
            // ALWAYS ROLLED class, rolled by ZoneLootMutator.TryExtraModifier on their own chance and band,
            // outside the modifier min / cap. The core_anchor_dr / core_anchor_cdr knobs went with them.

            // Live stat resolution (owner 2026-08-22): a piece is authored from scratch here, so any
            // pre-existing record is cleared first.
            ACE.Server.Managers.ZoneControl.ZoneStatResolver.Write(wo, null);

            switch (wo.ItemType)
            {
                case ACE.Entity.Enum.ItemType.Armor:
                    // RESOLVE-stage stat: armor_base_level on the tier Default, else 1100 + 100 x (tier-11).
                    // This same call runs again inside ZoneStatResolver.Compute on every equip / login, so
                    // re-authoring it re-prices EXISTING pieces - unlike the two protection knobs below.
                    wo.ArmorLevel = ACE.Server.Managers.ZoneControl.ZoneStatResolver.BaseArmorLevel(tier);

                    // Every element authored explicitly: ArmorModVs* defaults to 0.0 and
                    // MULTIPLIES the piece AL - an absent prop is literally zero protection
                    // for that element. Fill absent with armor_prot_base (default 1.0 = the
                    // Average band), then equalize unless armor_prot_equalize is switched off.
                    //
                    // DROP-stage stats, BOTH of them: these are stamped onto the piece here and never read
                    // again. Changing either moves NEW DROPS ONLY; nothing already in a backpack shifts.
                    // (Armor_Base_Values_Plan_2026-08-24.md sections 2.2 / 2.3.)
                    var protBase = ACE.Server.Managers.ZoneControl.ZoneStatResolver.ArmorProtBase(tier, p);
                    foreach (var prop in armorModVsProps)
                        if (!wo.GetProperty(prop).HasValue)
                            wo.SetProperty(prop, protBase);
                    EqualizeZoneArmorResists(wo, tier, p);
                    break;

                case ACE.Entity.Enum.ItemType.Clothing:
                    // a cap / glove / shoe drawn into an armor slot is priced as armor (IsArmorSlotClothing); shirts, pants and
                    // cloaks keep no AL
                    if (IsArmorSlotClothing(wo))
                        goto case ACE.Entity.Enum.ItemType.Armor;
                    break;

                case ACE.Entity.Enum.ItemType.Jewelry:
                    break;

                default:
                    // weapons / casters / ammo: the weapon-scaling system owns their STATS - but the
                    // TIER is stamped here anyway as of 2026-08-25 (owner: "stamp ZcTier on weapons too").
                    //
                    // WHY. ZoneCraftGate.TierOf is max(ZcTier, WeaponAugScaleTier), and the entire T11+
                    // crafting gate returns immediately when that reads 0. Weapons carried ONLY
                    // WeaponAugScaleTier, so if that one stamp fails to land the gate is silently OFF for
                    // every weapon on the shard - which is how an unguarded SetValue recipe (the Bag of
                    // Abyssal-Touched Gems, recipe 527870098) can overwrite a rolled Biting Strike down to
                    // 0.33 with nothing refusing it. On 2026-08-25 exactly 2 items on the shard carried
                    // WeaponAugScaleTier and both were hand-made, so that was the live state, not a theory.
                    //
                    // The old rule "a weapon must not carry ZcTier" was a CONVENTION that documented
                    // itself as a constraint. It is not one: both TierOf implementations take a plain max
                    // and never branch on WHICH property is present, and the only code that decides "is
                    // this armour" is ZoneStatResolver.Compute, which keys on ItemType + ArmorLevel and
                    // not on ZcTier. So a weapon carrying ZcTier resolves its tier identically and cannot
                    // accidentally acquire an ArmorLevel.
                    //
                    // Tested on ItemType, deliberately NOT on the runtime `wo is MeleeWeapon ||
                    // MissileLauncher || Caster` that ApplyWeaponAugScaleStamp uses. Two INDEPENDENT
                    // signals for the same fact: if a weapon somehow fails one test it still gets a tier
                    // from the other. Belt and braces on purpose - the gate being live matters more than
                    // tidiness about which property carries the row.
                    //
                    // Only the tier. No StampIdentity, no ZcResolvedVersion: the resolve stamp has to be
                    // written AFTER the weapon's grades are recorded, and that happens later, in
                    // ZoneLootMutator (StampWeaponResolve). Stamping a version here would mark the weapon
                    // resolved before its record existed.
                    if ((wo.ItemType & ACE.Entity.Enum.ItemType.WeaponOrCaster) != 0)
                        wo.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.ZcTier, tier);
                    return;
            }

            // identity FIRST: tier + current ladder version, so StampGraded's key-25 path (TierOf) and
            // Compute see the tier before any line lands
            ACE.Server.Managers.ZoneControl.ZoneStatResolver.StampIdentity(wo, tier);

            // Damage / Max Health left the fixed base (random pool now). REMOVE rather than skip:
            // TryMutateGearRatingT10's coin-flip rolls would otherwise leak onto T11 drops.
            // 2026-08-23: the same mutator also coin-flips Healing Boost (jewelry) and Crit
            // Damage (armor) - a T11 bracelet shipped with Healing Boost 100 (the T10 rating) and
            // no key-31 line. Strip every line-produced Gear* it can stamp; the ZcModifiers record is
            // the only source of truth on T11+.
            wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearDamage);
            wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearMaxHealth);
            wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearHealingBoost);
            wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearCritDamage);
            // 2026-09-14: the four resists are Always Rolled lines now (keys 50-53). Strip the T10 rolls
            // (TryMutateGearRatingT10 always writes Nether Resist plus one of each coin-flip pair) so a
            // piece whose line chance is unset carries none, rather than a leaked 6-10 - but ONLY when the lines
            // that replace them can land: a zone profile is there to roll them (ZoneLootMutator), or the caller
            // stamps them itself (review 2026-09-24, CodeRabbit #533). A T11+ drop with no matching profile gets
            // no Always Rolled lines at all, so stripping its T10 rolls would leave it with no resists whatsoever.
            if (p != null || alwaysRolledFollows)
            {
                wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearDamageResist);
                wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearCritDamageResist);
                wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearCritResist);
                wo.RemoveProperty(ACE.Entity.Enum.Properties.PropertyInt.GearNetherResist);
            }

            // Gear Creature Augs used to get a fixed 30/20/12 x scale base here, written straight
            // into prop 50213 alongside its own "Creature Augmentation:" LongDesc line. DELETED
            // 2026-08-22 (owner): it pre-dated the 08-21 band pass and was never removed, so
            // Creature Augs was the ONLY aug carrying a guaranteed floor on top of its banded
            // cantrip. All seven aug keys (34 Item, 35 Creature, 36 Life, 37 War, 38 Void,
            // 39 Melee, 40 Missile) now come from the cantrip roll alone, on the same [14-69]
            // T11 band, so the set totals land on the authored 2500-at-T25 ladder instead of
            // overshooting it into the gear_cap_line clamp.
        }

        /// <summary>
        /// Equalizes a tier-11+ armor piece's eight resistance multipliers to their mean (owner 2026-07-20: one uniform protection
        /// value instead of eight per-element spreads) - budget-neutral: the mean of the rolled mods, on every mod the piece has.
        /// Gated on armor_prot_equalize since 2026-08-24 (default ON = the historical behaviour). OFF means
        /// the elements keep whatever they rolled, so Poor and Unparalleled both survive instead of being
        /// averaged toward the middle - that averaging, not any explicit exclusion, is why every T11+ piece
        /// read as "Average" (plan section 1a).
        ///
        /// DROP-stage: this runs while a piece is being created and never afterwards, so flipping the stat
        /// changes NEW DROPS ONLY. Existing gear keeps its stamped protections through every equip, login
        /// and Apply Ladder. (Only armor_base_level is re-read at resolve time.)
        ///
        /// tier / p are OPTIONAL so the presentation-sweep call sites keep compiling unchanged: tier &lt;= 0
        /// falls back to the piece's own stamped ZcTier, which by then is set, so the tier Default is still
        /// honoured. A call with no profile cannot see a ZONE-level override - the tier Default layer is the
        /// authoritative surface for this key.
        /// </summary>
        public static void EqualizeZoneArmorResists(WorldObject wo, int tier = 0,
            ACE.Server.Managers.ZoneScaling.EvaluatedProfile p = null)
        {
            if (wo == null || (wo.ArmorLevel ?? 0) == 0)
                return;

            if (tier <= 0)
                tier = ACE.Server.Managers.ZoneControl.ZoneStatResolver.TierOf(wo);
            if (!ACE.Server.Managers.ZoneControl.ZoneStatResolver.ArmorProtEqualize(tier, p))
                return;

            var present = new List<ACE.Entity.Enum.Properties.PropertyFloat>();
            var sum = 0.0;

            foreach (var prop in armorModVsProps)
            {
                var val = wo.GetProperty(prop);
                if (val.HasValue)
                {
                    present.Add(prop);
                    sum += val.Value;
                }
            }

            if (present.Count == 0)
                return;

            var mean = sum / present.Count;

            foreach (var prop in present)
                wo.SetProperty(prop, mean);
        }

        private enum ZoneSetFamily
        {
            Axe,        // skill: Heavy/Light/Finesse/TwoHanded
            Dagger,     // skill: Heavy/Light/Finesse; MS or non-MS
            Mace,       // skill: Heavy/Light/Finesse/TwoHanded; Mace or MaceJitte on 1H
            Spear,      // skill: Heavy/Light/Finesse/TwoHanded
            Staff,      // skill: Heavy/Light/Finesse
            Sword,      // skill: Heavy/Light/Finesse/TwoHanded; MS or non-MS on 1H
            Unarmed,    // skill: Heavy/Light/Finesse
            Missile,    // bow / crossbow / atlatl
            Caster,     // wand / orb / staff
        }

        private static readonly ZoneSetFamily[] zoneSetFamilies = (ZoneSetFamily[])System.Enum.GetValues(typeof(ZoneSetFamily));

        /// <summary>Index of the two RANGED lanes inside <see cref="zoneSetFamilies"/>. Everything
        /// else in that array is a MELEE family. Derived, not hardcoded, so reordering or extending
        /// the enum cannot silently mis-lane the draw.</summary>
        private static readonly int zoneSetMissileFamily = System.Array.IndexOf(zoneSetFamilies, ZoneSetFamily.Missile);
        private static readonly int zoneSetCasterFamily = System.Array.IndexOf(zoneSetFamilies, ZoneSetFamily.Caster);

        /// <summary>
        /// One weapon family index, drawn uniformly from the lanes asked for (the `/zcrare` dev mint, 2026-10-08: "one melee
        /// weapon", "one caster"). The family enum is private to this class, so a caller outside it cannot name a lane any
        /// other way. -1 when no lane is asked for.
        /// </summary>
        internal static int RollZoneSetWeaponFamily(bool melee, bool missile, bool caster)
        {
            var lanes = new List<int>();
            for (var i = 0; i < zoneSetFamilies.Length; i++)
            {
                var isMissile = i == zoneSetMissileFamily;
                var isCaster = i == zoneSetCasterFamily;
                if (isMissile ? missile : isCaster ? caster : melee)
                    lanes.Add(i);
            }
            return lanes.Count == 0 ? -1 : lanes[ThreadSafeRandom.Next(0, lanes.Count - 1)];
        }

        /// <summary>
        /// The one weapon pick a `/zcrare` kind names: weapon / melee / missile / caster roll as before (variant Any), and the
        /// weapon groups (2026-10-30) 1h / 2h / war / void force that group. Null for a kind that is not a weapon.
        /// </summary>
        internal static ZoneSetWeaponPick? ZoneSetWeaponPickFor(string kind)
        {
            switch (kind)
            {
                case "weapon": return new ZoneSetWeaponPick(RollZoneSetWeaponFamily(true, true, true), ZoneSetWeaponVariant.Any);
                case "melee": return new ZoneSetWeaponPick(RollZoneSetWeaponFamily(true, false, false), ZoneSetWeaponVariant.Any);
                case "missile": return new ZoneSetWeaponPick(zoneSetMissileFamily, ZoneSetWeaponVariant.Any);
                case "caster": return new ZoneSetWeaponPick(zoneSetCasterFamily, ZoneSetWeaponVariant.Any);
                case "1h": return new ZoneSetWeaponPick(RollZoneSetWeaponFamily(true, false, false), ZoneSetWeaponVariant.OneHanded);
                case "2h": return new ZoneSetWeaponPick(zoneSetTwoHandedFamilies[ThreadSafeRandom.Next(0, zoneSetTwoHandedFamilies.Length - 1)], ZoneSetWeaponVariant.TwoHanded);
                case "war": return new ZoneSetWeaponPick(zoneSetCasterFamily, ZoneSetWeaponVariant.War);
                case "void": return new ZoneSetWeaponPick(zoneSetCasterFamily, ZoneSetWeaponVariant.Void);
                case "heavy": return new ZoneSetWeaponPick(RollZoneSetWeaponFamily(true, false, false), ZoneSetWeaponVariant.Heavy);
                case "light": return new ZoneSetWeaponPick(RollZoneSetWeaponFamily(true, false, false), ZoneSetWeaponVariant.Light);
                case "finesse": return new ZoneSetWeaponPick(RollZoneSetWeaponFamily(true, false, false), ZoneSetWeaponVariant.Finesse);
                case "bow": return new ZoneSetWeaponPick(zoneSetMissileFamily, ZoneSetWeaponVariant.Bow);
                case "crossbow": return new ZoneSetWeaponPick(zoneSetMissileFamily, ZoneSetWeaponVariant.Crossbow);
                case "thrown": return new ZoneSetWeaponPick(zoneSetMissileFamily, ZoneSetWeaponVariant.Thrown);
                default: return null;
            }
        }

        /// <summary>The melee families that have a two-handed line (axe, mace, spear, sword), as family indices.</summary>
        private static readonly int[] zoneSetTwoHandedFamilies =
        {
            System.Array.IndexOf(zoneSetFamilies, ZoneSetFamily.Axe), System.Array.IndexOf(zoneSetFamilies, ZoneSetFamily.Mace),
            System.Array.IndexOf(zoneSetFamilies, ZoneSetFamily.Spear), System.Array.IndexOf(zoneSetFamilies, ZoneSetFamily.Sword),
        };

        private static bool CanTwoHand(ZoneSetFamily family) =>
            family == ZoneSetFamily.Axe || family == ZoneSetFamily.Mace || family == ZoneSetFamily.Spear || family == ZoneSetFamily.Sword;

        /// <summary>The group variant that keeps a melee piece's kind: a two-handed weapon stays two-handed, anything else
        /// stays one-handed (Ascendant re-roll, 2026-10-30 - before this a 2H could come back one-handed).</summary>
        internal static ZoneSetWeaponVariant MeleeVariantLike(ACE.Entity.Enum.WeaponType weaponType) =>
            weaponType == ACE.Entity.Enum.WeaponType.TwoHanded ? ZoneSetWeaponVariant.TwoHanded : ZoneSetWeaponVariant.OneHanded;

        /// <summary>The group variant that keeps a caster's kind: nether stays Void, anything else stays War. HasFlag, as the
        /// caster card code does (ZoneLootMutator), so a combined-flag weenie is still read as nether. Casters keep their
        /// damage type - only melee pieces have it rewritten (ZoneSlashRendDamageType).</summary>
        internal static ZoneSetWeaponVariant CasterVariantLike(ACE.Entity.Enum.DamageType damageType) =>
            damageType.HasFlag(ACE.Entity.Enum.DamageType.Nether) ? ZoneSetWeaponVariant.Void : ZoneSetWeaponVariant.War;

        /// <summary>
        /// The one-item slot counts that make CreateZoneLootSet produce a piece of the SAME KIND as this one: the same weapon
        /// family, the same armor slot, the same jewelry slot, a shield, a cloak or a shirt / pants piece. For the Ascendant
        /// rare (2026-10-09), which replaces the piece the kill rolled with one generated at a higher tier - the kind is kept,
        /// the exact weenie is rolled again (a one-handed sword stays a one-handed sword but may change weight class; a
        /// two-handed weapon that is not a spear re-rolls among the families that can be two-handed and stays two-handed; a
        /// Void caster stays Void and a War caster stays War - weapon groups, 2026-10-30). Null for anything that is not
        /// zone-set gear.
        /// </summary>
        internal static ZoneLootSetCounts ZoneSetCountsLike(WorldObject wo)
        {
            if (wo == null)
                return null;

            var one = new ZoneLootSetCounts();

            if (wo is Caster)
                one.WeaponPicks = new List<ZoneSetWeaponPick> { new(zoneSetCasterFamily, CasterVariantLike(wo.W_DamageType)) };
            else if (wo is MissileLauncher)
                one.WeaponPicks = new List<ZoneSetWeaponPick> { new(zoneSetMissileFamily, ZoneSetWeaponVariant.Any) };
            else if (wo is MeleeWeapon)
            {
                ZoneSetFamily family;
                switch (wo.W_WeaponType)
                {
                    case ACE.Entity.Enum.WeaponType.Axe: family = ZoneSetFamily.Axe; break;
                    case ACE.Entity.Enum.WeaponType.Dagger: family = ZoneSetFamily.Dagger; break;
                    case ACE.Entity.Enum.WeaponType.Mace: family = ZoneSetFamily.Mace; break;
                    case ACE.Entity.Enum.WeaponType.Spear: family = ZoneSetFamily.Spear; break;
                    case ACE.Entity.Enum.WeaponType.Staff: family = ZoneSetFamily.Staff; break;
                    case ACE.Entity.Enum.WeaponType.Sword: family = ZoneSetFamily.Sword; break;
                    case ACE.Entity.Enum.WeaponType.Unarmed: family = ZoneSetFamily.Unarmed; break;
                    case ACE.Entity.Enum.WeaponType.TwoHanded:
                        // the item no longer says which family rolled it; a thrusting one is the spear line
                        var thrust = ACE.Entity.Enum.AttackType.Thrust | ACE.Entity.Enum.AttackType.DoubleThrust | ACE.Entity.Enum.AttackType.TripleThrust;
                        if ((wo.W_AttackType & thrust) != 0)
                            family = ZoneSetFamily.Spear;
                        else
                            family = ThreadSafeRandom.Next(0, 2) switch { 0 => ZoneSetFamily.Axe, 1 => ZoneSetFamily.Mace, _ => ZoneSetFamily.Sword };
                        break;
                    default:
                        return null;
                }
                one.WeaponPicks = new List<ZoneSetWeaponPick> { new(System.Array.IndexOf(zoneSetFamilies, family), MeleeVariantLike(wo.W_WeaponType)) };
            }
            else if (wo.IsShield)
                one.Shield = 1;
            else if (wo.ItemType == ACE.Entity.Enum.ItemType.Jewelry)
            {
                var loc = wo.ValidLocations ?? ACE.Entity.Enum.EquipMask.None;
                if ((loc & ACE.Entity.Enum.EquipMask.NeckWear) != 0) one.Amulet = 1;
                else if ((loc & (ACE.Entity.Enum.EquipMask.FingerWearLeft | ACE.Entity.Enum.EquipMask.FingerWearRight)) != 0) one.Ring = 1;
                else if ((loc & (ACE.Entity.Enum.EquipMask.WristWearLeft | ACE.Entity.Enum.EquipMask.WristWearRight)) != 0) one.Bracelet = 1;
                else if ((loc & ACE.Entity.Enum.EquipMask.TrinketOne) != 0) one.Trinket = 1;
                else return null;
            }
            else if (wo.ItemType == ACE.Entity.Enum.ItemType.Clothing && (wo.ValidLocations ?? ACE.Entity.Enum.EquipMask.None).HasFlag(ACE.Entity.Enum.EquipMask.Cloak))
                one.Cloak = 1;
            else if (wo.ItemType == ACE.Entity.Enum.ItemType.Armor || wo.ItemType == ACE.Entity.Enum.ItemType.Clothing)
            {
                // top-down, the order AddZoneSetArmorSlots walks: a multi-slot piece asks for the first slot it covers
                var cov = wo.ClothingPriority ?? 0;
                if ((cov & ACE.Entity.Enum.CoverageMask.Head) != 0) one.Helm = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.OuterwearChest) != 0) one.Chest = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.OuterwearUpperArms) != 0) one.Shoulder = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.OuterwearLowerArms) != 0) one.Bracer = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.Hands) != 0) one.Glove = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.OuterwearAbdomen) != 0) one.Girth = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.OuterwearUpperLegs) != 0) one.UpperLeg = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.OuterwearLowerLegs) != 0) one.LowerLeg = 1;
                else if ((cov & ACE.Entity.Enum.CoverageMask.Feet) != 0) one.Boot = 1;
                else if (wo.ItemType == ACE.Entity.Enum.ItemType.Clothing) one.Clothing = 1;   // a shirt / pants piece
                else return null;
            }
            else
                return null;

            return one;
        }

        /// <summary>
        /// BUDGET MODE sampler (owner 2026-08-24). Turns a total item budget plus category weights into
        /// an ordinary ZoneLootSetCounts, so every existing creation path downstream is reused unchanged.
        ///
        /// For each of <paramref name="budget"/> items: weighted-pick a CATEGORY (weapon / armor /
        /// jewelry / cloak / clothing - shield rides armor), then weighted-pick a SLOT inside it using the
        /// per-slot weights carried on <paramref name="w"/>. Per-item sampling is what makes "on
        /// average 3 armor" true: the split varies kill to kill and converges on the weights.
        ///
        /// 🔴 WEAPONS ARE DRAWN GROUP-FIRST (2026-10-30, replacing the owner's equal-thirds lanes of
        /// 2026-08-31). Every weapon pick chooses a GROUP by <paramref name="groups"/> - 1H melee, 2H melee,
        /// missile, War, Void - THEN a family inside it. Inside a melee group the families are drawn
        /// WITHOUT REPLACEMENT until every one has dropped, then the list refills: a big boss budget can
        /// carry two swords, but never at the cost of the group's share. Missile and the casters are single
        /// families and repeat. See the block comment at the weapon case. Armor and jewelry allow repeats
        /// too - two rings is a legitimate roll.
        ///
        /// The budget is a CEILING, not a quota: armor coverage credit (one coat covering chest +
        /// abdomen + upper arms) can satisfy several sampled slots with a single item, so the corpse
        /// can land under budget. That is intended - the owner asked for "max drops".
        /// </summary>
        /// <param name="wClothing">The clothing (shirts / pants) category weight - loot_weight_clothing, default
        /// ZoneLootClothingWeightDefault. Required: a missing weight must never silently drop clothing.</param>
        /// <param name="groups">The weapon group weights - the loot_weight_melee_1h / _melee_2h / _missile / _war / _void
        /// zone stats, <see cref="WeaponGroupWeights.Default"/> when unset. All five at 0 turns weapons off.</param>
        public static ZoneLootSetCounts RollBudgetedCounts(
            ZoneLootSetCounts w, int budget,
            double wWeapon, double wArmor, double wJewelry, double wCloak, double wClothing,
            WeaponGroupWeights groups)
        {
            var result = new ZoneLootSetCounts { WeaponPicks = new List<ZoneSetWeaponPick>() };
            if (budget <= 0)
                return result;

            // slots per category, paired with their authored weight (0 = never)
            var armorSlots = new (int Slot, double Weight)[]
            {
                (0, w.Helm), (1, w.Chest), (2, w.Shoulder), (3, w.Bracer), (4, w.Glove),
                (5, w.Girth), (6, w.UpperLeg), (7, w.LowerLeg), (8, w.Boot), (9, w.Shield),
            };
            var jewelSlots = new (int Slot, double Weight)[]
            {
                (0, w.Amulet), (1, w.Ring), (2, w.Bracelet), (3, w.Trinket),
            };

            // weapon groups, paired with their weight (0 = never): 0 = 1H melee, 1 = 2H melee, 2 = missile, 3 = War, 4 = Void
            var weaponGroups = new (int Slot, double Weight)[]
            {
                (0, groups.Melee1H), (1, groups.Melee2H), (2, groups.Missile), (3, groups.War), (4, groups.Void),
            };
            var weaponGroupTotal = groups.Total;

            // free-lists for the two melee groups - missile and the casters are single families that repeat, so
            // they are never consumed and never need one
            var free1H = new List<int>();
            var free2H = new List<int>();

            static double Sum((int Slot, double Weight)[] a)
            {
                var t = 0.0;
                foreach (var e in a) if (e.Weight > 0) t += e.Weight;
                return t;
            }

            static int TakeRandom(List<int> free)
            {
                var fi = ACE.Common.ThreadSafeRandom.Next(0, free.Count - 1);
                var family = free[fi];
                free.RemoveAt(fi);
                return family;
            }

            static int PickSlot((int Slot, double Weight)[] a, double total)
            {
                var roll = ACE.Common.ThreadSafeRandom.Next(0.0f, (float)total);
                var run = 0.0;
                foreach (var e in a)
                {
                    if (e.Weight <= 0) continue;
                    run += e.Weight;
                    if (roll < run) return e.Slot;
                }
                for (var i = a.Length - 1; i >= 0; i--) if (a[i].Weight > 0) return a[i].Slot;
                return -1;
            }

            for (var n = 0; n < budget; n++)
            {
                // rebuild category availability each pick: a category whose every slot is weighted 0
                // must never be chosen
                var armorTotal = Sum(armorSlots);
                var jewelTotal = Sum(jewelSlots);
                var cats = new List<(int Cat, double Weight)>();
                // w.Weapons gates the category on/off exactly like every other slot ("a slot at 0 is
                // off"). Without this the weapon pool is always non-empty, so a sub-tier-11 profile -
                // where TierDefault zeroes every slot - would drop WEAPONS ONLY instead of nothing.
                // All five group weights at 0 is the same "off" - the pick goes to another category
                // instead of being lost. No free-list test: the melee lists refill and the other
                // groups repeat, so the weapon category never runs dry.
                if (wWeapon > 0 && w.Weapons > 0 && weaponGroupTotal > 0) cats.Add((0, wWeapon));
                if (wArmor > 0 && armorTotal > 0) cats.Add((1, wArmor));
                if (wJewelry > 0 && jewelTotal > 0) cats.Add((2, wJewelry));
                if (wCloak > 0 && w.Cloak > 0) cats.Add((3, wCloak));
                if (wClothing > 0 && w.Clothing > 0) cats.Add((4, wClothing));
                if (cats.Count == 0)
                    break;

                var catTotal = 0.0;
                foreach (var c in cats) catTotal += c.Weight;
                var catRoll = ACE.Common.ThreadSafeRandom.Next(0.0f, (float)catTotal);
                var picked = cats[cats.Count - 1].Cat;
                var acc = 0.0;
                foreach (var c in cats)
                {
                    acc += c.Weight;
                    if (catRoll < acc) { picked = c.Cat; break; }
                }

                switch (picked)
                {
                    case 0:   // weapon - GROUP first (weighted), then the family inside the group
                        //
                        // 🔴 WHY GROUPS (2026-10-30). The equal thirds before this (melee / missile / caster,
                        // owner 2026-08-31) were even per LANE but not per player: melee split its third
                        // four ways and Two-handed only existed as the 4th skill option in 4 of 7 families,
                        // so it got 4.8 pct of weapon drops against Missile's 33.3. Players treat Heavy /
                        // Light / Finesse as one bucket, so the groups are 1H melee, 2H melee, missile, War
                        // and Void, weighted by how many weapons each needs to be effective: a War mage needs
                        // a caster per element (7), a Void mage one, so Void defaults to War / 7.
                        //
                        // 🔴 WHY GROUP-FIRST AND NOT A WEIGHT ON THE FAMILY DRAW. A weight on a flat family pick
                        // is a fitted number that moves with how many weapons a corpse drops (measured for the
                        // thirds: the same weight gave melee 33.5 pct at the old budget and 44.1 at 10-14).
                        // Choosing the GROUP first makes each group's share STRUCTURAL - its weight over the
                        // total, flat across every budget and weapon weight.
                        //
                        // 🔴 EVERY GROUP MUST BE ABLE TO REPEAT. Capping one at one per corpse re-introduces
                        // the bias (measured for the thirds: missile capped = 37.2 / 25.5 / 37.4). Missile and
                        // the casters repeat as single families; the melee groups draw their families without
                        // replacement for variety and refill when empty, so a 15-item boss never loses a
                        // group's share - it can carry two swords instead.
                    {
                        switch (PickSlot(weaponGroups, weaponGroupTotal))
                        {
                            case 0:
                                if (free1H.Count == 0)
                                    for (var i = 0; i < zoneSetFamilies.Length; i++)
                                        if (i != zoneSetMissileFamily && i != zoneSetCasterFamily)
                                            free1H.Add(i);
                                result.WeaponPicks.Add(new ZoneSetWeaponPick(TakeRandom(free1H), ZoneSetWeaponVariant.OneHanded));
                                break;
                            case 1:
                                if (free2H.Count == 0)
                                    free2H.AddRange(zoneSetTwoHandedFamilies);
                                result.WeaponPicks.Add(new ZoneSetWeaponPick(TakeRandom(free2H), ZoneSetWeaponVariant.TwoHanded));
                                break;
                            case 2:
                                result.WeaponPicks.Add(new ZoneSetWeaponPick(zoneSetMissileFamily, ZoneSetWeaponVariant.Any));
                                break;
                            case 3:
                                result.WeaponPicks.Add(new ZoneSetWeaponPick(zoneSetCasterFamily, ZoneSetWeaponVariant.War));
                                break;
                            case 4:
                                result.WeaponPicks.Add(new ZoneSetWeaponPick(zoneSetCasterFamily, ZoneSetWeaponVariant.Void));
                                break;
                        }
                    }
                        break;

                    case 1:   // armor (shield included)
                        switch (PickSlot(armorSlots, armorTotal))
                        {
                            case 0: result.Helm++; break;
                            case 1: result.Chest++; break;
                            case 2: result.Shoulder++; break;
                            case 3: result.Bracer++; break;
                            case 4: result.Glove++; break;
                            case 5: result.Girth++; break;
                            case 6: result.UpperLeg++; break;
                            case 7: result.LowerLeg++; break;
                            case 8: result.Boot++; break;
                            case 9: result.Shield++; break;
                        }
                        break;

                    case 2:   // jewelry
                        switch (PickSlot(jewelSlots, jewelTotal))
                        {
                            case 0: result.Amulet++; break;
                            case 1: result.Ring++; break;
                            case 2: result.Bracelet++; break;
                            case 3: result.Trinket++; break;
                        }
                        break;

                    case 3:   // cloak
                        result.Cloak++;
                        break;

                    case 4:   // clothing (2026-10-06)
                        result.Clothing++;
                        break;
                }
            }

            return result;
        }

        /// <summary>
        /// Generates the full structured loot set for one kill, one category per configured slot,
        /// all mutated against <paramref name="profile"/>.
        /// </summary>
        public static List<WorldObject> CreateZoneLootSet(TreasureDeath profile, ZoneLootSetCounts counts)
        {
            var items = new List<WorldObject>();

            if (counts.WeaponPicks != null)
            {
                // budget mode: exactly the sampled picks, ONE weapon each
                foreach (var pick in counts.WeaponPicks)
                {
                    var family = (ZoneSetFamily)pick.Family;
                    var weapon = CreateZoneSetWeapon(profile, family, pick.Variant);
                    if (weapon != null)
                        items.Add(weapon);
                    else
                        log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to create {family} ({pick.Variant}) weapon");
                }
            }
            else
            {
                // legacy mode: the count is a MULTIPLIER over every family - 1 yields all nine
                for (var i = 0; i < counts.Weapons; i++)
                {
                    foreach (var family in zoneSetFamilies)
                    {
                        var weapon = CreateZoneSetWeapon(profile, family, ZoneSetWeaponVariant.Any);
                        if (weapon != null)
                            items.Add(weapon);
                        else
                            log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to create {family} weapon");
                    }
                }
            }

            AddZoneSetArmorSlots(items, profile, counts);

            for (var i = 0; i < counts.Shield; i++)
                AddZoneSetShield(items, profile);

            for (var i = 0; i < counts.Amulet; i++)
                AddZoneSetJewelryPiece(items, profile, zoneSetNeckWcids, "neck");
            for (var i = 0; i < counts.Bracelet; i++)
                AddZoneSetJewelryPiece(items, profile, zoneSetWristWcids, "wrist");
            for (var i = 0; i < counts.Ring; i++)
                AddZoneSetJewelryPiece(items, profile, zoneSetFingerWcids, "finger");
            for (var i = 0; i < counts.Trinket; i++)
                AddZoneSetJewelryPiece(items, profile, zoneSetTrinketWcids, "trinket");

            for (var i = 0; i < counts.Cloak; i++)
                AddZoneSetGearPiece(items, profile, TreasureItemType_Orig.Cloak);

            // clothing (owner 2026-10-05): the retail clothing table T10 drops from (ClothingWcids - shirts and pants here;
            // caps / cowls / shoes / gloves come through the armor slots), blank like every zone-set piece; the zone stats, lines,
            // item spells and gates layer on in Creature_Death
            for (var i = 0; i < counts.Clothing; i++)
                AddZoneSetClothingPiece(items, profile);

            return items;
        }

        /// <summary>
        /// Walks the nine armor equip slots top-down, dropping pieces until every slot has met its
        /// configured count. A multi-slot piece (an Amuli coat covers chest + abdomen + upper arms)
        /// CREDITS every slot it covers, so covered slots don't roll again (owner decision
        /// 2026-07-20) -- with all counts at 1 this yields one clean wearable set, 4-9 pieces.
        /// </summary>
        private static void AddZoneSetArmorSlots(List<WorldObject> items, TreasureDeath profile, ZoneLootSetCounts counts)
        {
            // top-down slot order; each entry pairs the CoverageMask bit with its configured count
            var slots = new (ACE.Entity.Enum.CoverageMask mask, int target)[]
            {
                (ACE.Entity.Enum.CoverageMask.Head,               counts.Helm),
                (ACE.Entity.Enum.CoverageMask.OuterwearChest,     counts.Chest),
                (ACE.Entity.Enum.CoverageMask.OuterwearUpperArms, counts.Shoulder),
                (ACE.Entity.Enum.CoverageMask.OuterwearLowerArms, counts.Bracer),
                (ACE.Entity.Enum.CoverageMask.Hands,              counts.Glove),
                (ACE.Entity.Enum.CoverageMask.OuterwearAbdomen,   counts.Girth),
                (ACE.Entity.Enum.CoverageMask.OuterwearUpperLegs, counts.UpperLeg),
                (ACE.Entity.Enum.CoverageMask.OuterwearLowerLegs, counts.LowerLeg),
                (ACE.Entity.Enum.CoverageMask.Feet,               counts.Boot),
            };

            var credit = new int[slots.Length];

            for (var s = 0; s < slots.Length; s++)
            {
                while (credit[s] < slots[s].target)
                {
                    // reject-sample the normal armor roll until it yields a piece covering this
                    // slot. Coverage comes from the cached weenie, so rejects cost no object
                    // creation.
                    var armorType = TreasureArmorType.Undef;
                    var wcid = WeenieClassName.undef;
                    var fromClothing = false;

                    for (var attempt = 0; attempt < ZoneSetRejectSampleAttempts; attempt++)
                    {
                        // owner 2026-10-06: cowls, caps, shoes and gloves from the retail clothing table "fall into the armor bucket" - a
                        // share of each slot's draws comes from that table, accepted only for the one slot it covers
                        var clothingDraw = ((uint)slots[s].mask & (uint)ACE.Entity.Enum.CoverageMaskHelper.Extremities) != 0
                                           && ThreadSafeRandom.Next(0.0f, 1.0f) < ZoneSetClothingInArmorShare;
                        var candidateType = TreasureArmorType.Undef;
                        WeenieClassName candidate;
                        if (clothingDraw)
                            candidate = ClothingWcids.Roll(profile);
                        else
                        {
                            // same two-step as the stock armor path (LootGenerationFactory.cs:1130-1131):
                            // roll the armor TYPE for the tier, then a wcid within it
                            candidateType = ArmorTypeChance.Roll(profile.Tier);
                            candidate = ArmorWcids.Roll(profile, ref candidateType);
                        }

                        if (candidate == WeenieClassName.undef)
                            continue;

                        var candidateCoverage = GetZoneSetCoverage(candidate);

                        if ((candidateCoverage & slots[s].mask) == 0)
                            continue;   // wrong slot (or a shield / non-clothing entry)
                        if (clothingDraw && !IsArmorSlotCoverage((uint)candidateCoverage))
                            continue;   // only a single head / hands / feet piece - never a robe (see IsArmorSlotClothing)

                        armorType = candidateType;
                        wcid = candidate;
                        fromClothing = clothingDraw;
                        break;
                    }

                    if (wcid == WeenieClassName.undef)
                    {
                        log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): no armor wcid found covering {slots[s].mask}");
                        break;
                    }

                    var roll = fromClothing
                        ? new TreasureRoll(TreasureItemType_Orig.Clothing) { Wcid = wcid }
                        : new TreasureRoll(TreasureItemType_Orig.Armor) { ArmorType = armorType, Wcid = wcid };
                    var wo = CreateAndMutateWcid(profile, roll, false);

                    if (wo == null)
                    {
                        log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to create {slots[s].mask} armor ({wcid})");
                        break;
                    }

                    items.Add(wo);

                    // ONE PICK = ONE PIECE (owner 2026-08-30). This used to credit EVERY slot the
                    // piece covered, so a coat satisfied chest + abdomen + upper arms with a single
                    // item and the corpse landed well under its armor budget - measured against T10
                    // that is the ONLY bucket that shrinks, because weapons / jewelry / cloak have no
                    // coverage overlap. Retail T10 rolls each armor item independently
                    // (ArmorWcids.Roll, no state between items - ten girths is a legal T10 corpse),
                    // and the owner ruled T11 must match: "if t10 rolls independant, we need to do
                    // the same for t11".
                    // This REVERSES the 07-20 spec decision ("a multi-slot piece fills every slot it
                    // covers -> one clean wearable set, no overlap"). Overlap is now expected and
                    // intended: two pieces covering the same slot is a normal corpse, as at T10.
                    // The slot WEIGHTS still steer which slot each pick asks for, so the Drop Table >
                    // Slots tab keeps its meaning - what changed is only that satisfying one slot no
                    // longer silently satisfies its neighbours.
                    credit[s]++;
                }
            }
        }

        /// <summary>
        /// Tries for the reject-sampling pickers below (shield, armor slot, clothing piece). Each try is a normal table roll
        /// kept only if it fits, so the relative odds of every item are exactly the stock tables'; the count only decides how
        /// often a picker runs out. At 50, a shield (~4.6% of an armor roll) was missed 0.954^50 = ~9.6% of the time - about
        /// 4,700 empty shield slots a day on prod (2026-11-23 log watch). At 500 a miss is ~6 in 100 billion; a hit still takes
        /// ~22 tries on average, and every try is a table roll plus a cached weenie lookup (no object is created).
        /// </summary>
        internal const int ZoneSetRejectSampleAttempts = 500;

        /// <summary>
        /// Shields carry no ClothingPriority, so they can never satisfy an armor slot and are
        /// rolled separately here.
        /// </summary>
        private static void AddZoneSetShield(List<WorldObject> items, TreasureDeath profile)
        {
            for (var attempt = 0; attempt < ZoneSetRejectSampleAttempts; attempt++)
            {
                var armorType = ArmorTypeChance.Roll(profile.Tier);
                var wcid = ArmorWcids.Roll(profile, ref armorType);

                if (wcid == WeenieClassName.undef)
                    continue;

                var weenie = DatabaseManager.World.GetCachedWeenie((uint)wcid);

                if ((weenie?.GetProperty(PropertyInt.CombatUse) ?? 0) != (int)ACE.Entity.Enum.CombatUse.Shield)
                    continue;

                var roll = new TreasureRoll(TreasureItemType_Orig.Armor) { ArmorType = armorType, Wcid = wcid };
                var wo = CreateAndMutateWcid(profile, roll, false);

                if (wo != null)
                {
                    items.Add(wo);
                    return;
                }
            }

            log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to roll a shield");
        }

        /// <summary>
        /// Corpse display order for tier-11+ loot (owner decision 2026-07-20): quest/create-list
        /// items are added to the corpse before treasure (see GenerateTreasure), and treasure
        /// itself sorts casters, then missile launchers, then unarmed, then sword, then the other
        /// melee families, then armor, shields, jewelry, cloaks. Lower = earlier. Stable-sorted,
        /// so generation order is preserved within a group.
        /// </summary>
        public static int GetZoneLootDisplayOrder(WorldObject wo)
        {
            if (wo is Caster)
                return 10;

            if (wo is MissileLauncher || wo is Missile)
                return 20;

            if (wo is MeleeWeapon)
            {
                return wo.W_WeaponType switch
                {
                    ACE.Entity.Enum.WeaponType.Unarmed => 30,
                    ACE.Entity.Enum.WeaponType.Sword => 40,
                    ACE.Entity.Enum.WeaponType.Axe => 50,
                    ACE.Entity.Enum.WeaponType.Dagger => 60,
                    ACE.Entity.Enum.WeaponType.Mace => 70,
                    ACE.Entity.Enum.WeaponType.Spear => 80,
                    ACE.Entity.Enum.WeaponType.Staff => 90,
                    _ => 95,
                };
            }

            if (wo.IsShield)
                return 110;

            if ((wo.ArmorLevel ?? 0) > 0)
                return 100;

            if (wo.ItemType == ACE.Entity.Enum.ItemType.Jewelry)
                return 120;

            if (ACE.Server.Entity.Cloak.IsCloak(wo))
                return 130;

            if (wo is Clothing)
                return 105;

            return 200;     // coins, gems, anything uncategorized -> last
        }

        /// <summary>
        /// Tints a tier-11+ weapon's name by its damage element (owner 2026-07-20, trial: "may
        /// revert"). UiEffects drives the client's name-text tint; DamageType bits map 1:1 onto
        /// UiEffects bits (Cold -> Frost, Electric -> Lightning, etc.). Weapons only; a weapon
        /// with no damage type (e.g. a plain caster) keeps whatever it had.
        /// </summary>
        public static void ApplyZoneElementTint(WorldObject wo)
        {
            if (wo == null || !(wo is MeleeWeapon || wo is MissileLauncher || wo is Caster))
                return;

            var dt = wo.W_DamageType;
            var fx = default(ACE.Entity.Enum.UiEffects);

            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Fire))     fx |= ACE.Entity.Enum.UiEffects.Fire;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Cold))     fx |= ACE.Entity.Enum.UiEffects.Frost;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Acid))     fx |= ACE.Entity.Enum.UiEffects.Acid;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Electric)) fx |= ACE.Entity.Enum.UiEffects.Lightning;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Nether))   fx |= ACE.Entity.Enum.UiEffects.Nether;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Slash))    fx |= ACE.Entity.Enum.UiEffects.Slashing;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Pierce))   fx |= ACE.Entity.Enum.UiEffects.Piercing;
            if (dt.HasFlag(ACE.Entity.Enum.DamageType.Bludgeon)) fx |= ACE.Entity.Enum.UiEffects.Bludgeoning;

            if (fx != 0)
                wo.UiEffects = fx;
        }

        /// <summary>
        /// The client's qualitative armor-protection labels, calibrated against observed client
        /// output (0.40 -> Below Average; 0.84..1.18 -> Average; 1.30 -> Above Average).
        /// </summary>
        public static string ProtectionLabel(double mod)
        {
            if (mod < 0.2) return "Poor";
            if (mod < 0.8) return "Below Average";
            if (mod < 1.2) return "Average";
            if (mod < 1.4) return "Above Average";
            if (mod < 1.6) return "Superior";
            if (mod < 1.8) return "Excellent";
            return "Unparalleled";
        }

        /// <summary>
        /// Splits a PascalCase enum name into words ("HeavyWeapons" -> "Heavy Weapons").
        /// </summary>
        private static string SpaceOutEnum(string name)
        {
            var sb = new System.Text.StringBuilder(name.Length + 4);
            foreach (var c in name)
            {
                if (char.IsUpper(c) && sb.Length > 0)
                    sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// CURRENTLY UNCALLED -- the full panel takeover was reverted (owner 2026-07-21): the
        /// client renders its stock examine panel and AppraiseInfo no longer suppresses anything.
        /// Kept as the skeleton for the planned replacement, which APPENDS a small block to the
        /// bottom of the default panel (LongDesc renders last) instead of replacing it -- the
        /// ratings-range, wield-requirement and provenance pieces here are the reuse candidates;
        /// the armor/weapon stat lines duplicate what the stock panel already shows and go away.
        /// ASCII only (old client cannot render anything else).
        /// </summary>
        public static void AppendRatingsAppraisalBlock(WorldObject wo, string droppedBy = null, int? variation = null, string zoneName = null)
        {
            if (wo == null)
                return;

            var sb = new System.Text.StringBuilder();

            // ---- 1. ratings, at the very top (finally possible now that we own the panel)
            var ratings = new List<(string label, int value)>();

            void Collect(string label, int? value)
            {
                if (value.HasValue && value.Value > 0)
                    ratings.Add((label, value.Value));
            }

            Collect("Damage", wo.GearDamage);
            Collect("Damage Resist", wo.GearDamageResist);
            Collect("Crit", wo.GearCrit);
            Collect("Crit Resist", wo.GearCritResist);
            Collect("Crit Damage", wo.GearCritDamage);
            Collect("Crit Damage Resist", wo.GearCritDamageResist);
            Collect("Nether Resist", wo.GearNetherResistRating);
            Collect("Healing Boost", wo.GearHealingBoost);
            Collect("Max Health", wo.GearMaxHealth);

            if (ratings.Count > 0)
            {
                // category determines which tier-11 table produced the rolls (mirrors the
                // category logic in GearRatingChance.RollT11 / TryMutateGearRatingT10)
                var category =
                    wo is MeleeWeapon || wo is MissileLauncher || wo is Caster ? Tables.GearRatingChance.GearRatingCategory.Weapon :
                    (wo.ArmorLevel ?? 0) > 0 || wo.IsShield ? Tables.GearRatingChance.GearRatingCategory.Armor :
                    wo.ItemType == ACE.Entity.Enum.ItemType.Jewelry ? Tables.GearRatingChance.GearRatingCategory.Jewelry :
                    Tables.GearRatingChance.GearRatingCategory.Clothing;

                var (min, max) = Tables.GearRatingChance.GetRangeT11(category);

                sb.Append("Ratings:");

                foreach (var (label, value) in ratings)
                {
                    // shield Max Health is a flat 100-200 roll, not a table roll
                    var (lo, hi) = label == "Max Health" && wo.IsShield ? (100, 200) : (min, max);

                    sb.Append($"\n* {label} {value} [{lo}-{hi}]");
                }

                sb.Append("\n\n");
            }

            // ---- 2. armor stats
            if ((wo.ArmorLevel ?? 0) > 0)
            {
                sb.Append($"Armor Level: {wo.ArmorLevel}\n");

                var mod = wo.GetProperty(ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsSlash);
                if (mod.HasValue)
                    sb.Append($"Protection: {ProtectionLabel(mod.Value)} ({(int)System.Math.Round(wo.ArmorLevel.Value * mod.Value)})\n");
            }

            // ---- 3. weapon stats (replaces the suppressed WeaponProfile section)
            if (wo is MeleeWeapon || wo is MissileLauncher || wo is Caster)
            {
                if (wo.WeaponSkill != ACE.Entity.Enum.Skill.None)
                    sb.Append($"Skill: {SpaceOutEnum(wo.WeaponSkill.ToString())}\n");

                if ((wo.Damage ?? 0) > 0)
                {
                    var variance = wo.DamageVariance ?? 0.0;
                    var maxDmg = wo.Damage.Value;
                    var minDmg = (int)System.Math.Round(maxDmg * (1.0 - variance));
                    sb.Append($"Damage: {minDmg} - {maxDmg}\n");
                }

                if ((wo.ElementalDamageBonus ?? 0) > 0)
                    sb.Append($"Elemental Damage Bonus: +{wo.ElementalDamageBonus}\n");

                if ((wo.DamageMod ?? 0) > 1.0)
                    sb.Append($"Damage Modifier: x{wo.DamageMod:0.00}\n");

                if ((wo.ElementalDamageMod ?? 0) > 1.0)
                    sb.Append($"Elemental Damage: +{(int)System.Math.Round((wo.ElementalDamageMod.Value - 1.0) * 100)}%\n");

                if ((wo.ManaConversionMod ?? 0) > 0)
                    sb.Append($"Mana Conversion: +{(int)System.Math.Round(wo.ManaConversionMod.Value * 100)}%\n");

                if ((wo.WeaponTime ?? 0) > 0)
                    sb.Append($"Speed: {wo.WeaponTime}\n");

                if ((wo.WeaponOffense ?? 0) > 1.0)
                    sb.Append($"Attack Bonus: +{(int)System.Math.Round((wo.WeaponOffense.Value - 1.0) * 100)}%\n");

                if ((wo.WeaponDefense ?? 0) > 1.0)
                    sb.Append($"Melee Defense Bonus: +{(int)System.Math.Round((wo.WeaponDefense.Value - 1.0) * 100)}%\n");
            }

            // ---- 4. general info
            // Value / Burden / "Covers" are NOT composed here: the client renders those three
            // lines unconditionally (Value/EncumbranceVal ints are kept in the appraisal profile;
            // Covers comes from the object description) -- adding them again would duplicate.
            // Workmanship is intentionally NOT shown on T11 drops (owner 2026-07-20); the
            // ItemWorkmanship property itself stays, so tinkering onto the gear still works.
            if ((wo.ItemMaxLevel ?? 0) > 0)
                sb.Append($"Item Levels: {wo.ItemMaxLevel}\n");

            // the item-aug wield gate (client cannot render Int64Stat requirements)
            if (HasTierGate(wo))
                sb.Append(WieldLineFor(wo)).Append('\n');

            // aug-scaling identity (the per-wielder damage term itself shows live in the weapon
            // panel via WeaponProfile; this line records the item's fixed roll)
            if (wo.GetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleQuality) is int wsq)
                sb.Append($"Aug Scaling Quality: {wsq:N0} / 1,000\n");

            // ---- 5. provenance, at the very bottom: what dropped it, at which variant, and the
            // Zone Control zone when one governed the kill (omitted otherwise)
            if (!string.IsNullOrWhiteSpace(droppedBy))
            {
                sb.Append($"\nDropped by: {droppedBy}\n");
                sb.Append($"Variant: {(variation.HasValue && variation.Value != 0 ? variation.Value.ToString() : "base")}");

                if (!string.IsNullOrWhiteSpace(zoneName))
                    sb.Append($"\nZone: {zoneName}");
            }

            wo.LongDesc = sb.ToString().TrimEnd('\n');
        }

        private static void AddZoneSetJewelryPiece(List<WorldObject> items, TreasureDeath profile, WeenieClassName[] pool, string slotName)
        {
            var wcid = pool[ThreadSafeRandom.Next(0, pool.Length - 1)];

            var roll = new TreasureRoll(TreasureItemType_Orig.Jewelry) { Wcid = wcid };
            var wo = CreateAndMutateWcid(profile, roll, false);

            if (wo != null)
                items.Add(wo);
            else
                log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to create {slotName} jewelry ({wcid})");
        }

        /// <summary>The Clothing slot (owner 2026-10-06): SHIRTS AND PANTS ONLY - the retail clothing table, reject-sampled down to
        /// pieces that cover only undergarment slots. Robes, cowls, caps, shoes and gloves "fall into the armor bucket as gloves,
        /// feet, chest, helm" - AddZoneSetArmorSlots draws them from the same table for the slot they cover.</summary>
        private static void AddZoneSetClothingPiece(List<WorldObject> items, TreasureDeath profile)
        {
            for (var attempt = 0; attempt < ZoneSetRejectSampleAttempts; attempt++)
            {
                var wcid = ClothingWcids.Roll(profile);
                if (wcid == WeenieClassName.undef)
                    continue;
                var cov = GetZoneSetCoverage(wcid);
                if (((uint)cov & (uint)ACE.Entity.Enum.CoverageMaskHelper.Outerwear) != 0 || ((uint)cov & (uint)ACE.Entity.Enum.CoverageMaskHelper.Underwear) == 0)
                    continue;   // a cowl / cap / shoe / glove (any outerwear) belongs to an armor slot
                var wo = CreateAndMutateWcid(profile, new TreasureRoll(TreasureItemType_Orig.Clothing) { Wcid = wcid }, false);
                if (wo != null)
                {
                    items.Add(wo);
                    return;
                }
            }
            log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to roll a shirt / pants piece");
        }

        private static void AddZoneSetGearPiece(List<WorldObject> items, TreasureDeath profile, TreasureItemType_Orig itemType)
        {
            // TreasureItemCategory.Item => isMagical = false throughout the mutation chain (blank gear)
            var wo = CreateRandomLootObjects_New(profile, TreasureItemCategory.Item, itemType);

            if (wo != null)
                items.Add(wo);
            else
                log.Warn($"[ZONELOOT] CreateZoneLootSet({profile.TreasureType}): failed to create {itemType} piece");
        }

        /// <summary>Tiers already warned about having no nether caster to roll, so the Void fallback logs once per tier
        /// instead of once per kill.</summary>
        private static readonly ConcurrentDictionary<int, bool> zoneSetVoidFallbackWarned = new();

        /// <summary>The missile kind to roll: 0 = bow, 1 = crossbow, 2 = atlatl. Bow / Crossbow / Thrown force one; anything
        /// else rolls the three evenly, as before.</summary>
        internal static int MissileKindFor(ZoneSetWeaponVariant variant) => variant switch
        {
            ZoneSetWeaponVariant.Bow => 0,
            ZoneSetWeaponVariant.Crossbow => 1,
            ZoneSetWeaponVariant.Thrown => 2,
            _ => ThreadSafeRandom.Next(0, 2),
        };

        private static WorldObject CreateZoneSetWeapon(TreasureDeath profile, ZoneSetFamily family, ZoneSetWeaponVariant variant)
        {
            var treasureRoll = new TreasureRoll(TreasureItemType_Orig.Weapon);

            switch (family)
            {
                case ZoneSetFamily.Missile:
                    switch (MissileKindFor(variant))
                    {
                        case 0:
                            treasureRoll.WeaponType = TreasureWeaponType.Bow;
                            switch (ThreadSafeRandom.Next(0, 2))
                            {
                                case 0: treasureRoll.Wcid = BowWcids_Aluvian.Roll(profile.Tier); break;
                                case 1: treasureRoll.Wcid = BowWcids_Gharundim.Roll(profile.Tier); break;
                                default: treasureRoll.Wcid = BowWcids_Sho.Roll(profile.Tier); break;
                            }
                            break;
                        case 1:
                            treasureRoll.WeaponType = TreasureWeaponType.Crossbow;
                            treasureRoll.Wcid = CrossbowWcids.Roll(profile.Tier);
                            break;
                        default:
                            treasureRoll.WeaponType = TreasureWeaponType.Atlatl;
                            treasureRoll.Wcid = AtlatlWcids.Roll(profile.Tier);
                            break;
                    }
                    break;

                case ZoneSetFamily.Caster:
                    treasureRoll.WeaponType = TreasureWeaponType.Caster;
                    if (variant == ZoneSetWeaponVariant.Void)
                    {
                        treasureRoll.Wcid = CasterWcids.RollFiltered(profile.Tier, nether: true);
                        // tier 1-2 rows carry no nether caster (only reachable when a zone turns the set on below
                        // tier 11): give a War caster rather than nothing
                        if (treasureRoll.Wcid == WeenieClassName.undef)
                        {
                            if (zoneSetVoidFallbackWarned.TryAdd(profile.Tier, true))
                                log.Warn($"[ZONELOOT] CreateZoneSetWeapon: tier {profile.Tier} has no nether caster; Void picks drop a War caster instead");
                            treasureRoll.Wcid = CasterWcids.RollFiltered(profile.Tier, nether: false);
                        }
                    }
                    else if (variant == ZoneSetWeaponVariant.War)
                        treasureRoll.Wcid = CasterWcids.RollFiltered(profile.Tier, nether: false);
                    else
                        treasureRoll.Wcid = CasterWcids.Roll(profile.Tier);
                    break;

                default:
                    RollZoneSetMeleeWeapon(family, variant, treasureRoll);
                    break;
            }

            if (treasureRoll.Wcid == WeenieClassName.undef)
                return null;

            // isMagical = false -> blank weapon (no spell sets); zone mutation layer adds the fun
            return CreateAndMutateWcid(profile, treasureRoll, false);
        }

        /// <summary>
        /// The melee skill to roll: 1 = Heavy, 2 = Light, 3 = Finesse, 4 = TwoHanded. OneHanded picks Heavy / Light /
        /// Finesse evenly (one bucket, 2026-10-30); TwoHanded is always 4 when the family has a two-handed line; Any is the
        /// pre-group roll - TwoHanded folded in as a 4th option where the family has one (legacy mode, `/zcrare melee`).
        /// </summary>
        internal static int RollZoneSetMeleeSkill(ZoneSetWeaponVariant variant, bool canTwoHand)
        {
            switch (variant)
            {
                case ZoneSetWeaponVariant.Heavy: return 1;
                case ZoneSetWeaponVariant.Light: return 2;
                case ZoneSetWeaponVariant.Finesse: return 3;
            }
            if (variant == ZoneSetWeaponVariant.TwoHanded && canTwoHand)
                return 4;
            if (variant == ZoneSetWeaponVariant.Any)
                return ThreadSafeRandom.Next(1, canTwoHand ? 4 : 3);
            return ThreadSafeRandom.Next(1, 3);
        }

        private static void RollZoneSetMeleeWeapon(ZoneSetFamily family, ZoneSetWeaponVariant variant, TreasureRoll treasureRoll)
        {
            var canTwoHand = CanTwoHand(family);

            if (variant == ZoneSetWeaponVariant.TwoHanded && !canTwoHand)
                log.Warn($"[ZONELOOT] RollZoneSetMeleeWeapon: {family} has no two-handed line; rolling it one-handed");

            var skill = RollZoneSetMeleeSkill(variant, canTwoHand);

            if (skill == 4)
            {
                var twoHandType = family switch
                {
                    ZoneSetFamily.Axe => TreasureWeaponType.TwoHandedAxe,
                    ZoneSetFamily.Mace => TreasureWeaponType.TwoHandedMace,
                    ZoneSetFamily.Spear => TreasureWeaponType.TwoHandedSpear,
                    _ => TreasureWeaponType.TwoHandedSword,
                };

                treasureRoll.WeaponType = twoHandType;
                treasureRoll.Wcid = TwoHandedWeaponWcids.RollForWeaponType(twoHandType);
                return;
            }

            // subtype inner rolls: MS-vs-non for sword/dagger, jitte for mace
            var subType = family switch
            {
                ZoneSetFamily.Axe => TreasureWeaponType.Axe,
                ZoneSetFamily.Dagger => ThreadSafeRandom.Next(0, 1) == 0 ? TreasureWeaponType.Dagger : TreasureWeaponType.DaggerMS,
                ZoneSetFamily.Mace => ThreadSafeRandom.Next(0, 1) == 0 ? TreasureWeaponType.Mace : TreasureWeaponType.MaceJitte,
                ZoneSetFamily.Spear => TreasureWeaponType.Spear,
                ZoneSetFamily.Staff => TreasureWeaponType.Staff,
                ZoneSetFamily.Sword => ThreadSafeRandom.Next(0, 1) == 0 ? TreasureWeaponType.Sword : TreasureWeaponType.SwordMS,
                _ => TreasureWeaponType.Unarmed,
            };

            var wcid = RollSkillTableForWeaponType(skill, subType);

            // not every skill table carries every variant (e.g. a skill without jitte/MS tables):
            // fall back to the family's base subtype, then to any skill that has it
            if (wcid == WeenieClassName.undef && (subType == TreasureWeaponType.DaggerMS || subType == TreasureWeaponType.SwordMS || subType == TreasureWeaponType.MaceJitte))
            {
                subType = family switch
                {
                    ZoneSetFamily.Dagger => TreasureWeaponType.Dagger,
                    ZoneSetFamily.Mace => TreasureWeaponType.Mace,
                    _ => TreasureWeaponType.Sword,
                };
                wcid = RollSkillTableForWeaponType(skill, subType);
            }

            if (wcid == WeenieClassName.undef)
            {
                for (var altSkill = 1; altSkill <= 3 && wcid == WeenieClassName.undef; altSkill++)
                {
                    if (altSkill == skill) continue;
                    wcid = RollSkillTableForWeaponType(altSkill, subType);
                }
            }

            treasureRoll.WeaponType = subType;
            treasureRoll.Wcid = wcid;
        }

        private static WeenieClassName RollSkillTableForWeaponType(int skill, TreasureWeaponType weaponType)
        {
            return skill switch
            {
                1 => HeavyWeaponWcids.RollForWeaponType(weaponType),
                2 => LightWeaponWcids.RollForWeaponType(weaponType),
                _ => FinesseWeaponWcids.RollForWeaponType(weaponType),
            };
        }
    }
}
