using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The guide's gear half (#/t11 "What drops", "Charms", "Bounties"): what can roll on a T11+ weapon and armour piece at each
    /// tier, the levelled charms and where to buy them, and the bounties that can drop. All read live: the tier Default rows
    /// through ZoneControlManager.EvaluateDefaultForDisplay and the same band functions the drop code calls
    /// (ZoneStatResolver.WeaponDropBand, ZoneModifiers.CatalogBandAt, ZoneLootMutator.RangeBandAt / BoundAt / CouldWinT), the
    /// charm settings (CharmSettingsManager.LeveledBlocks) and the world DB (vendors, bounty weenies, reward tables).
    ///
    /// Shown: what can roll, how often per drop, how big. Not shown: bounty drop weights and the per-kill bounty drop chance,
    /// reward-table weights, rare odds - the same staff-only line as the rest of the guide.
    /// </summary>
    public partial class TierGuideController
    {
        private static readonly object GearLock = new object();
        private static object gearCache;                       // the last good answer, kept while a newer one builds
        private static DateTime gearCachedAt = DateTime.MinValue;
        private static Task gearBuild;                         // the one shared background build, null when none runs
        private static DateTime gearFailedAt = DateTime.MinValue;

        /// <summary>A world-DB read per call (vendors, bounty weenies), so the answer is kept for a minute.</summary>
        private static readonly TimeSpan GearCacheFor = TimeSpan.FromMinutes(1);

        /// <summary>The oldest answer still served while rebuilds keep failing; past this the page gets a 503 rather than old numbers.</summary>
        private static readonly TimeSpan GearStaleFor = TimeSpan.FromMinutes(5);

        /// <summary>After a failed build, no new one starts for this long (a stale answer is served, or a 503).</summary>
        private static readonly TimeSpan GearRetryAfter = TimeSpan.FromSeconds(15);

        /// <summary>How long a request with no answer to serve yet waits for the first build.</summary>
        private static readonly TimeSpan GearFirstBuildWait = TimeSpan.FromSeconds(20);

        private static readonly log4net.ILog GearLog = log4net.LogManager.GetLogger(typeof(TierGuideController));

        /// <summary>The build, run once at a time off the request threads; a throw is logged and kept out of the cache.</summary>
        private static Task StartGearBuild() => Task.Run(() =>
        {
            try
            {
                ZoneControlManager.EnsureLoaded();
                var built = new { weapons = WeaponBlock(), armor = ArmorBlock(), charms = CharmBlock(), bounties = BountyBlock(), salvage = SalvageBlock() };
                lock (GearLock) { gearCache = built; gearCachedAt = DateTime.UtcNow; gearFailedAt = DateTime.MinValue; }
            }
            catch (Exception ex)
            {
                GearLog.Error($"[T11 guide] gear build failed: {ex}");
                lock (GearLock) gearFailedAt = DateTime.UtcNow;
            }
            finally
            {
                lock (GearLock) gearBuild = null;
            }
        });

        [HttpGet("gear")]
        [AllowAnonymous]
        public async Task<IActionResult> Gear()
        {
            Task waitFor = null;
            lock (GearLock)
            {
                var fresh = gearCache != null && DateTime.UtcNow - gearCachedAt <= GearCacheFor;
                if (fresh)
                    return Ok(gearCache);
                var coolingDown = DateTime.UtcNow - gearFailedAt < GearRetryAfter;
                if (gearBuild == null && !coolingDown)
                    gearBuild = StartGearBuild();
                if (gearCache != null && DateTime.UtcNow - gearCachedAt <= GearStaleFor)
                    return Ok(gearCache);          // stale beats waiting: the refresh lands for the next request
                waitFor = gearBuild;
            }

            // nothing built yet: wait (bounded) for the first build, never holding a lock
            if (waitFor != null)
                await Task.WhenAny(waitFor, Task.Delay(GearFirstBuildWait));
            lock (GearLock)
            {
                if (gearCache != null && DateTime.UtcNow - gearCachedAt <= GearStaleFor)
                    return Ok(gearCache);
            }
            return StatusCode(503, new { message = "The guide's numbers are not ready yet. Try again in a moment." });
        }

        // ---- weapons and armour ------------------------------------------------------------------------------------------

        /// <summary>The tiers with a Default row, and each one's evaluated profile (what a drop at that tier reads).</summary>
        private static List<(int Tier, EvaluatedProfile P)> TierProfiles()
        {
            var list = new List<(int, EvaluatedProfile)>();
            for (var t = TierHitGate.MinGatedVariation; t <= ZoneRare.MaxTier; t++)
            {
                var p = ZoneControlManager.EvaluateDefaultForDisplay(t, ZcRank.None);
                if (p != null)
                    list.Add((t, p));
            }
            return list;
        }

        private static double? Round(double v, int digits = 3) => double.IsFinite(v) ? Math.Round(v, digits) : null;

        /// <summary>The value unchanged, or null when it is NaN or Infinity (JSON cannot carry those: one bad number would fail every request).</summary>
        private static double? Finite(double v) => double.IsFinite(v) ? v : null;

        /// <summary>A card's chance at each tier, 0 where it is off or unauthored (the drop code's CouldWinT test).</summary>
        private static List<double?> ChanceRow(List<(int Tier, EvaluatedProfile P)> tiers, string chanceStat)
            => tiers.Select(x => ZoneLootMutator.CouldWinT(x.P, chanceStat, x.Tier)
                // not rounded: a tiny chase chance must not read as never
                ? Finite(Math.Clamp(x.P.GetT(chanceStat, 0.0, x.Tier), 0.0, 1.0)) : 0.0).ToList();

        private static object Card(List<(int Tier, EvaluatedProfile P)> tiers, string key, string name, string on, string unit,
            string chanceStat, Func<EvaluatedProfile, int, (double Lo, double Hi)> band, string what, List<string> whatByTier = null)
        {
            var bands = tiers.Select(x => band(x.P, x.Tier)).ToList();
            return new
            {
                key,
                name,
                on,      // which weapons can roll it: "all", "melee", "missile", "melee+missile", "caster"
                unit,    // how the page shows the value: pct (0..1 as %), x (multiplier), vuln (1 + v as x damage taken), count, num
                what,
                whatByTier, // matching tiers, when the description differs between them
                chance = ChanceRow(tiers, chanceStat),
                min = bands.Select(b => Round(b.Lo)).ToList(),
                max = bands.Select(b => Round(b.Hi)).ToList(),
            };
        }

        private static string SlayerText(bool usesPool) => usesPool
            ? "Extra damage against the kind of creature that dropped it, or sometimes another kind from the same zone (rares always keep the one that dropped them)."
            : "Extra damage against the kind of creature that dropped it.";

        private static object WeaponBlock()
        {
            var tiers = TierProfiles();
            Func<EvaluatedProfile, int, (double, double)> Spec(ZoneStatResolver.WeaponSpecial ws) => (p, t) => ZoneStatResolver.WeaponDropBand(p, ws, t);
            Func<EvaluatedProfile, int, (double, double)> Range(string minStat, string maxStat) => (p, t) =>
            {
                var (lo, hi) = ZoneLootMutator.CleaveSplitBandAt(t);
                var (a, b) = ZoneLootMutator.RangeBandAt(p, minStat, maxStat, lo, hi, 1, 10, t);
                return (Math.Round(a), Math.Round(b)); // whole targets, rounded as the drop rounds its roll
            };
            Func<EvaluatedProfile, int, (double, double)> Rate(string rateStat) => (p, t) =>
            {
                var r = Math.Clamp(p.GetT(rateStat, 0.05, t), 0.0, 1.0);
                return (r, r);
            };

            var cards = new List<object>
            {
                Card(tiers, "rend", "Rending (element)", "all", "vuln", ZoneStat.WeaponImbueChance, Spec(ZoneStatResolver.SpecRendPower),
                    "Monsters take more damage from the weapon's element."),
                Card(tiers, "slayer", "Slayer", "all", "x", ZoneStat.WeaponSlayerChance, Spec(ZoneStatResolver.SpecSlayer),
                    SlayerText(false), tiers.Select(x => SlayerText(x.P.GetT(ZoneStat.SlayerPoolShare, 0.0, x.Tier) > 0)).ToList()),
                Card(tiers, "armorRend", "Armor Rend", "melee+missile", "pct", ZoneStat.WeaponArmorRendChance, Spec(ZoneStatResolver.SpecArmorRend),
                    "Ignores this share of the monster's armour."),
                Card(tiers, "spellArmorRend", "Spell Armor Rend", "caster", "pct", ZoneStat.WeaponSpellArmorRendChance, Spec(ZoneStatResolver.SpecSpellArmorRend),
                    "Your spells ignore this share of the monster's Spell Armor."),
                Card(tiers, "bite", "Biting Strike", "all", "pct", ZoneStat.WeaponBiteChance, Spec(ZoneStatResolver.SpecBite),
                    "Critical hit chance."),
                Card(tiers, "crush", "Crushing Blow", "all", "x", ZoneStat.WeaponCrushChance, Spec(ZoneStatResolver.SpecCrush),
                    "Critical hit damage multiplier."),
                Card(tiers, "shieldCleave", "Shield Cleave", "melee+missile", "pct", ZoneStat.WeaponShieldCleaveChance, Spec(ZoneStatResolver.SpecShieldCleave),
                    "Ignores this share of a monster's shield."),
                Card(tiers, "cleave", "Cleave", "melee", "count", ZoneStat.WeaponCleaveChance, Range(ZoneStat.WeaponCleaveMin, ZoneStat.WeaponCleaveMax),
                    "Each swing also hits this many extra monsters. A weapon that already cleaves always gets at least one more than it had."),
                Card(tiers, "split", "Split Arrows", "missile", "count", ZoneStat.WeaponSplitChance, Range(ZoneStat.WeaponSplitMin, ZoneStat.WeaponSplitMax),
                    "Each shot splits to hit this many extra monsters."),
                // the proc's base damage is a token 1-2 (ZoneModifiers.WeaponProcArcDamage): its real damage is the wielder's
                // War / Void augs, so the guide shows how often it fires (the rate the drop stamps, 0.05 when unset)
                Card(tiers, "procArc", "Cast on Strike (arc)", "all", "pct", ZoneStat.WeaponProcArcChance, Rate(ZoneStat.WeaponProcArcRate),
                    "Casts an arc of the weapon's element on this share of hits. Its damage comes from your War / Void augs."),
                Card(tiers, "procRing", "Cast on Strike (ring)", "all", "pct", ZoneStat.WeaponProcRingChance, Rate(ZoneStat.WeaponProcRingRate),
                    "Casts a ring of the weapon's element on this share of hits. Its damage comes from your War / Void augs."),
            };

            List<int?> Bound(string stat) => tiers.Select(x => ZoneLootMutator.BoundAt(x.P, stat, x.Tier)).ToList();

            // weapon groups: the same reads Creature_Death makes for the budget drop (unset = the default weight)
            var groups = tiers.Select(x =>
            {
                var g = new Factories.LootGenerationFactory.WeaponGroupWeights(
                    x.P.Get(ZoneStat.LootWeightMelee1H, Factories.LootGenerationFactory.ZoneLootWeaponGroupWeightDefault),
                    x.P.Get(ZoneStat.LootWeightMelee2H, Factories.LootGenerationFactory.ZoneLootWeaponGroupWeightDefault),
                    x.P.Get(ZoneStat.LootWeightMissile, Factories.LootGenerationFactory.ZoneLootWeaponGroupWeightDefault),
                    x.P.Get(ZoneStat.LootWeightWar, Factories.LootGenerationFactory.ZoneLootWeaponGroupWeightDefault),
                    x.P.Get(ZoneStat.LootWeightVoid, Factories.LootGenerationFactory.ZoneLootVoidWeightDefault));
                var total = g.Total;
                double? Share(double w) => total > 0 ? Round(w / total) : 0.0;
                return new { melee1H = Share(g.Melee1H), melee2H = Share(g.Melee2H), missile = Share(g.Missile), war = Share(g.War), @void = Share(g.Void) };
            }).ToList();

            return new
            {
                tiers = tiers.Select(x => x.Tier).ToList(),
                cards,
                cap = Bound(ZoneStat.WeaponModifierCap),
                floor = Bound(ZoneStat.WeaponModifierMin),
                groups,
                attuned = tiers.Select(x => x.P.Get(ZoneStat.WeaponAttuned) != 0).ToList(),
                bonded = tiers.Select(x => x.P.Get(ZoneStat.WeaponBonded) != 0).ToList(),
            };
        }

        private static string SlotName(ZoneModifiers.SlotMask m)
        {
            if (m == ZoneModifiers.SlotMask.Any) return "any";
            var parts = new List<string>();
            if (m.HasFlag(ZoneModifiers.SlotMask.Armor)) parts.Add("armour");
            if (m.HasFlag(ZoneModifiers.SlotMask.Shield)) parts.Add("shield");
            if (m.HasFlag(ZoneModifiers.SlotMask.Jewelry)) parts.Add("jewellery");
            if (m.HasFlag(ZoneModifiers.SlotMask.Clothing)) parts.Add("clothing");
            if (m.HasFlag(ZoneModifiers.SlotMask.Cloak)) parts.Add("cloak");
            return string.Join(", ", parts);
        }

        private static object ArmorBlock()
        {
            var tiers = TierProfiles();
            var lines = ZoneModifiers.AllDefs
                .Where(d => d != null && d.Class != ZoneModifiers.ModifierClass.None && !d.SlotSpecial)
                .Select(d =>
                {
                    var chanceStat = ZoneModifiers.LineChanceStat(d.Key);
                    var chance = ChanceRow(tiers, chanceStat);
                    var bands = tiers.Select(x => x.P.ModifierBands != null && x.P.ModifierBands.TryGetValue(d.Key, out var b)
                        ? (b.Min, b.Max) : ZoneModifiers.CatalogBandAt(d, x.Tier)).ToList();
                    return new
                    {
                        key = d.Key,
                        name = d.Name,
                        format = d.ValFmt,
                        // per tier: a tier Default can move a line to other slots
                        slots = tiers.Select(x => SlotName(ZoneModifiers.EffectiveSlotMask(d, x.P.ModifierSlots))).ToList(),
                        // Always lines roll on their own, outside the line count; the others share the count below
                        always = d.Class == ZoneModifiers.ModifierClass.Always,
                        chance,
                        min = bands.Select(b => Finite(Math.Min(b.Item1, b.Item2))).ToList(),
                        max = bands.Select(b => Finite(Math.Max(b.Item1, b.Item2))).ToList(),
                    };
                })
                .Where(l => l.chance.Any(c => c > 0))
                .OrderBy(l => l.always ? 0 : 1).ThenBy(l => l.name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new
            {
                tiers = tiers.Select(x => x.Tier).ToList(),
                lines,
                cap = tiers.Select(x => ZoneLootMutator.BoundAt(x.P, ZoneStat.ArmorModifierCap, x.Tier)).ToList(),
                floor = tiers.Select(x => ZoneLootMutator.BoundAt(x.P, ZoneStat.ArmorModifierMin, x.Tier)).ToList(),
            };
        }

        // ---- charms ------------------------------------------------------------------------------------------------------

        private static readonly int[] CharmLevelsShown = { 1, 10, 25, 50, 75, 100 };

        /// <summary>The sample charm levels the guide lists: only those up to the live max level, and always the max level itself.</summary>
        internal static List<int> CharmLevelsFor(int maxLevel) =>
            CharmLevelsShown.Where(l => l <= maxLevel).Append(maxLevel).Where(l => l >= 1).Distinct().OrderBy(l => l).ToList();

        private static object CharmBlock()
        {
            var charms = CharmSettingsManager.LeveledBlocks.Values.Select(b =>
            {
                var wcids = CharmAbilityRegistry.WcidsFor(CharmSettingsManager.LeveledAbilityId(b.Name)).ToList();
                return new
                {
                    name = b.DisplayName,
                    summary = b.Summary,
                    enabled = b.Enabled,
                    levels = CharmLevelsFor(CharmSettingsManager.LeveledCharmBlock.MaxLevel).Select(l => new { level = l, text = b.PlayerText(l), coins = b.CoinsToReach(l) }).ToList(),
                    maxCoins = b.MaxCoins,
                    soldBy = SellersOf(wcids),
                };
            }).ToList();

            // Charm Infusion Gems: every item whose CharmInfusionCoins is set, smallest first
            List<(uint Wcid, long Coins)> gemIds;
            using (var ctx = new ACE.Database.Models.World.WorldDbContext())
                gemIds = ctx.WeeniePropertiesInt.Where(p => p.Type == (ushort)PropertyInt.CharmInfusionCoins && p.Value > 0)
                    .Select(p => new { p.ObjectId, p.Value }).ToList()
                    .Select(x => (x.ObjectId, (long)x.Value)).OrderBy(x => x.Item2).ToList();
            var gems = gemIds.Select(g => new { name = RoomAssignManager.ItemName(g.Wcid), coins = g.Coins, soldBy = SellersOf(new[] { g.Wcid }) }).ToList();

            return new
            {
                minTier = CharmAbilityRegistry.MinCharmTier,
                maxLevel = CharmSettingsManager.LeveledCharmBlock.MaxLevel,
                levelCaps = Enumerable.Range(CharmAbilityRegistry.MinCharmTier, ZoneRare.MaxTier - CharmAbilityRegistry.MinCharmTier + 1)
                    .Select(t => new { tier = t, cap = CharmAbilityRegistry.TierCharmLevelCap(t) }).ToList(),
                charms,
                gems,
            };
        }

        /// <summary>The vendors that stock any of these items, with the price and currency, as Vendor.SellCostFor charges it.</summary>
        private static List<object> SellersOf(IEnumerable<uint> itemWcids)
        {
            var ids = itemWcids.Distinct().ToList();
            if (ids.Count == 0)
                return new List<object>();
            List<(uint Vendor, uint Item)> rows;
            using (var ctx = new ACE.Database.Models.World.WorldDbContext())
                rows = ctx.WeeniePropertiesCreateList
                    .Where(c => ids.Contains(c.WeenieClassId) && c.DestinationType == (sbyte)DestinationType.Shop)
                    .Select(c => new { c.ObjectId, c.WeenieClassId }).ToList()
                    .Select(c => (c.ObjectId, c.WeenieClassId)).Distinct().ToList();

            var result = new List<object>();
            foreach (var (vendorWcid, itemWcid) in rows)
            {
                var vendor = DatabaseManager.World.GetCachedWeenie(vendorWcid);
                var item = DatabaseManager.World.GetCachedWeenie(itemWcid);
                if (vendor == null || item == null)
                    continue;
                var currencyWcid = vendor.GetProperty(PropertyDataId.AlternateCurrency);
                result.Add(new
                {
                    vendor = vendor.GetProperty(PropertyString.Name),
                    price = Vendor.SellCostFor(vendor.GetProperty(PropertyFloat.SellPrice), item.GetValue(), item.GetItemType()),
                    currency = currencyWcid.HasValue && currencyWcid.Value != 0 ? RoomAssignManager.ItemName(currencyWcid.Value) : "Pyreals",
                });
            }
            return result;
        }

        // ---- salvage bags -------------------------------------------------------------------------------------------------

        /// <summary>What each bag does, in a player's words. The numbers in it are filled from the live settings.</summary>
        private static readonly Dictionary<uint, string> BagText = new()
        {
            { GearEssences.LossWcid, "Removes one random property a bag can change. Never the last one, never a key property." },
            { GearEssences.GainWcid, "Adds one random property. On a weapon it can be a Jinx (see below)." },
            { GearEssences.ChangeWcid, "Rerolls the item's lowest property within its range. It can go up or down." },
            { GearEssences.EdgeWcid, "Moves a weapon's grade one step: {up} up, {stay} no change, {down} down. Never above {top}." },
            { GearEssences.FortuneWcid, "Rerolls one random property, keeping the old value if the new roll is no better." },
            { GearEssences.RenewalWcid, "Rerolls every property (a locked one stays)." },
            { GearEssences.KeepingWcid, "Locks one random property so other bags skip it. One lock per item; another Bag of Locking moves it." },
            { GearEssences.HuntWcid, "Sets a weapon's Slayer to the kind of monster that dropped the bag. The only bag that gives a Slayer. Only monsters with a creature type drop it." },
            { GearEssences.ChaosWcid, "A gamble: {nothing} nothing, {over} one property pushed past its max, {shift} every property shifted up or down, {remove} one property removed. The item can never take another bag." },
            { GearEssences.TransmutationWcid, "Changes a weapon's damage type to a new random one; its Rending and Cast on Strike follow." },
            { GearEssences.EmptinessWcid, "Removes every property a bag can change (locked and key properties stay)." },
            { GearEssences.TradeWcid, "Removes one random property and adds a different one." },
            { GearEssences.GenesisWcid, "Adds one property to an item with none a bag can change." },
            { GearEssences.AugmentationWcid, "Adds one property to an item with exactly one a bag can change." },
            { GearEssences.AlterationWcid, "On an item with one or two changeable properties: removes them and adds one new one." },
            { GearEssences.ReforgingWcid, "Replaces every changeable property with new random ones, keeping the count where the item's limit and the available properties allow." },
            { GearEssences.SunderingWcid, "Adds a weapon's armor rend (Armor Rend, or Spell Armor Rend on a wand). The only bag that gives one." },
        };

        private static readonly ZcRank[] RankOrder = { ZcRank.Regular, ZcRank.Leader, ZcRank.Boss, ZcRank.None };

        private static string RankLabel(ZcRank rank) => rank switch
        {
            ZcRank.Regular => "Regular monsters",
            ZcRank.Leader => "Leaders",
            ZcRank.Boss => "Bosses",
            _ => "Other monsters",
        };

        private static string P(double fraction) => fraction > 0 && fraction < 0.001 ? "under 0.1%" : $"{Math.Round(fraction * 100, 1)}%";

        /// <summary>A <see cref="BagText"/> line with the tier's live numbers in place of its {placeholders}.</summary>
        private static string FillBagText(string text, EvaluatedProfile p, int t)
        {
            var (up, down, topIndex) = GearEssences.TemperingSettings(p, t);
            var mad = GearEssences.MadnessScaled(GearEssences.MadnessSettingsFrom(p, t));
            var madTotal = mad.Nothing + mad.OverMax + mad.Shift + mad.Remove;
            double Share(double part) => madTotal > 0 ? part / madTotal : 0.0;   // all four weights 0: no NaN%
            return text
                .Replace("{up}", P(up)).Replace("{down}", P(down)).Replace("{stay}", P(Math.Max(0.0, 1 - up - down)))
                .Replace("{top}", WeaponScalingManager.SubGradeBands[Math.Clamp(topIndex, 0, WeaponScalingManager.SubGradeBands.Length - 1)].Grade)
                .Replace("{nothing}", P(Share(mad.Nothing))).Replace("{over}", P(Share(mad.OverMax)))
                .Replace("{shift}", P(Share(mad.Shift))).Replace("{remove}", P(Share(mad.Remove)));
        }

        private static object SalvageBlock()
        {
            var tiers = TierProfiles().Select(x =>
            {
                var p = x.P;
                var t = x.Tier;
                string Fill(string text) => FillBagText(text, p, t);

                // the per-kill bag roll: 1 in bag_odds, unset or below 1 = bags never drop (GearEssences.TryRollDrop). Both the odds
                // and the bag weights are read from the killed monster's rank row, so each rank is worked out on its own; ranks with
                // the same bags share one table, and a rank that drops none is left out.
                var byRank = new List<(string Rank, int OneIn)>();
                var tables = new List<(List<string> Ranks, string Key, List<object> Bags)>();
                foreach (var rank in RankOrder)
                {
                    var rp = rank == ZcRank.None ? p : ZoneControlManager.EvaluateDefaultForDisplay(t, rank);
                    var ro = rp == null ? 0 : ZoneStatResolver.OddsToInt(rp.Get(ZoneStat.BagOdds, 0.0));
                    if (ro <= 0) continue;
                    var all = GearEssences.BagWeights(rp, true)
                        .Select(b => (b.Wcid, W: double.IsFinite(b.Weight) ? Math.Max(0.0, b.Weight) : 0.0))
                        .Where(b => b.W > 0).ToList();
                    // a bag whose item is missing from the world database can never be made: it is not listed, and the rolls that
                    // pick it drop nothing, which makes the real odds longer
                    var made = all.Where(b => DatabaseManager.World.GetCachedWeenie(b.Wcid) != null).ToList();
                    var total = made.Sum(b => b.W);
                    if (total <= 0) continue;
                    byRank.Add((RankLabel(rank), (int)Math.Min(int.MaxValue, Math.Round(ro * all.Sum(b => b.W) / total))));
                    var key = string.Join(",", made.Select(b => $"{b.Wcid}:{b.W / total:R}"));
                    var same = tables.FindIndex(x => x.Key == key);
                    if (same >= 0) { tables[same].Ranks.Add(RankLabel(rank)); continue; }
                    tables.Add((new List<string> { RankLabel(rank) }, key, made.Select(b => (object)new
                    {
                        name = RoomAssignManager.ItemName(b.Wcid),
                        share = b.W / total,
                        what = BagText.TryGetValue(b.Wcid, out var text) ? Fill(text) : "See the bag's own description in game.",
                    }).ToList()));
                }

                // what an adding bag can put on a weapon: the bag-only traits (by their pick weight) and the banes (by the bane chance).
                // Players see a bane as a "Jinx": "bane" reads as the item spells (Blade Bane and the rest)
                var settings = WeaponTraits.SettingsFrom(p, t);
                var baneChance = GearEssences.BaneChance(p, t);
                var traits = WeaponTraits.All
                    .Where(tr => tr.Role == ZoneStatResolver.BagRole.Bane ? baneChance > 0 : GearEssences.FillerWeight(p, tr, t) > 0)
                    .Select(tr => new
                    {
                        name = tr.Name,
                        bane = tr.Role == ZoneStatResolver.BagRole.Bane,
                        effect = tr == WeaponTraits.Chronicler ? "counts your kills with it" : WeaponTraits.Effect(tr, settings),
                    }).ToList();

                return new
                {
                    tier = t,
                    oneIn = byRank.Count > 0 ? byRank.Min(r => r.OneIn) : (int?)null,
                    byRank = byRank.Select(r => new { rank = r.Rank, oneIn = r.OneIn }).ToList(),
                    tables = tables.Select(x => new { ranks = x.Ranks, bags = x.Bags }).ToList(),
                    baneChance = Round(baneChance),
                    traits,
                };
            }).ToList();

            return new { tiers };
        }

        // ---- bounties ----------------------------------------------------------------------------------------------------

        private static object BountyBlock()
        {
            var table = ItemBounties.DropTable();
            var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
            var bounties = new List<object>();
            // the drop roll's own gates: a region with no item bounty odds, or a tier where no rank has bounty odds, drops none
            var dropping = ItemBounties.AllPlaces.Where(p => ItemBounties.TryPlaceTier(p, out var t)
                ? ZoneControlManager.TierBountyCanDrop(t)
                : ZoneControlManager.RegionItemBountyOdds(p) > 0).ToList();
            foreach (var e in table)
            {
                sets.TryGetValue(e.Wcid, out var set);
                if (set?.Off == true)
                    continue;
                // where it can drop right now: a place it can work in with a weight above zero there (the drop pool's rule)
                var places = dropping.Where(p => ItemBounties.CanDropAt(e, p) && ItemBounties.WeightAt(e, p, set) > 0).ToList();
                if (places.Count == 0)
                    continue;
                var w = DatabaseManager.World.GetCachedWeenie(e.Wcid);
                if (w == null)
                    continue;

                var kind = w.GetProperty(PropertyInt.ItemBountyKind) ?? ItemBounties.KindSweep;
                var target = w.GetProperty(PropertyInt.ItemBountyTarget) ?? 0;
                var mystery = w.GetProperty(PropertyInt.ItemBountyMystery) ?? 0;
                var kills = w.GetProperty(PropertyInt.ItemBountyKills) ?? 0;
                var min = w.GetProperty(PropertyInt.ItemBountyKillsMin) ?? 0;
                var max = w.GetProperty(PropertyInt.ItemBountyKillsMax) ?? 0;
                var hasRange = min > 0 || max > 0;
                // the range as the roll holds it (ItemBounties.RollKills): ends swapped if backwards, 1..MaxKills
                var a = min > 0 ? min : max;
                var b = max > 0 ? max : min;
                if (a > b) (a, b) = (b, a);
                var lo = Math.Clamp(a, 1, BountyManager.MaxKills);
                var hi = Math.Clamp(b, lo, BountyManager.MaxKills);
                // a mystery count is rolled when the bounty starts; any other range is rolled when the item drops (OnNewItem)
                var atStart = kills <= 0 && !hasRange || (mystery & ItemBounties.MysteryKills) != 0;
                var fixedCount = !atStart && !hasRange;
                // a mystery range with one possible value would give the hidden count away
                var showRange = hasRange && !(atStart && lo == hi);
                var rewardHidden = (mystery & ItemBounties.MysteryReward) != 0;
                var rewardWcid = (uint)Math.Max(0, w.GetProperty(PropertyInt.ItemBountyRewardWcid) ?? 0);
                var rewardAmount = Math.Max(1, w.GetProperty(PropertyInt.ItemBountyRewardAmount) ?? 1);

                var tiersAt = places.Select(p => ItemBounties.TryPlaceTier(p, out var t) ? t : 0).Where(t => t > 0).OrderBy(t => t).ToList();
                bounties.Add(new
                {
                    name = e.Name,
                    tiers = tiersAt,
                    regions = places.Where(p => !ItemBounties.TryPlaceTier(p, out _)).Select(ItemBounties.PlaceLabel).ToList(),
                    // the region's key, which names its own reward table ("mystery.vod")
                    regionKey = places.FirstOrDefault(p => !ItemBounties.TryPlaceTier(p, out _)),
                    // a bounty with no tier of its own takes the tier it dropped in
                    tierOfDrop = !e.FixedTier && string.IsNullOrEmpty(e.Region),
                    target = kind == ItemBounties.KindSpecies
                        ? (w.GetProperty(PropertyString.ItemBountyTargetName) ?? Entity.GearEssences.SpeciesName((CreatureType)target))
                        : null,
                    kills = fixedCount ? kills : (int?)null,
                    killsMin = showRange ? lo : (int?)null,
                    killsMax = showRange ? hi : (int?)null,
                    killsAtStart = atStart,
                    reward = rewardHidden || rewardWcid == 0 ? null : (rewardAmount > 1 ? $"{rewardAmount:N0} {RoomAssignManager.ItemName(rewardWcid)}" : RoomAssignManager.ItemName(rewardWcid)),
                    rewardTable = rewardHidden ? (w.GetProperty(PropertyString.ItemBountyRewardTable) ?? "").Trim().ToLowerInvariant() : null,
                });
            }

            // the mystery reward lists: what each can pay, never the weights. Only items the game would hand over, so a
            // place list with none drops out and the page falls back to the base list, as the roll does
            var tables = ZoneControlManager.ListBountyRewardTables().Select(t => new
            {
                name = t.Name,
                items = t.Table.Valid
                    .Where(x => BountyManager.IsGivableItem(x.Wcid))
                    .GroupBy(x => (x.Wcid, x.Amount))
                    .Select(g => g.Key.Amount > 1 ? $"{g.Key.Amount:N0} {RoomAssignManager.ItemName(g.Key.Wcid)}" : RoomAssignManager.ItemName(g.Key.Wcid))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            }).Where(t => t.items.Count > 0).ToList();

            return new
            {
                enabled = ServerConfig.item_bounty_enabled.Value,
                ledger = ItemBounties.LedgersOn,
                list = bounties,
                tables,
            };
        }
    }
}
