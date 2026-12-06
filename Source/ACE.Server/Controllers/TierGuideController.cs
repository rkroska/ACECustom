using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Database;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.Web.Controllers;
using ACE.Server.WorldObjects;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// Public data for the T11+ player guide (#/t11). The page hardcodes no numbers: every value comes from the live server.
    /// That means ServerConfig (effective values, so shard overrides apply), the Zone Control tier table
    /// (WeaponScalingManager), the hunting-aug pace store (TriuneEarning), and the same rule functions the game code calls
    /// (TierHitGate.MinEnlightenment, TierRewardScale.Credit / ZoneValue / FalloffBands). A change made in game
    /// (@modify*, /zonecontrol, /weaponscale) shows on the next page load; the gear half is cached for up to one minute.
    ///
    /// Only what a player needs to plan is exposed. Monster stat scaling, bounty drop weights, reward-table weights and
    /// kill-rate data stay staff-only. Rare odds are given as on/off plus the tier rule, not as the raw 1-in-N number. The
    /// gear half (weapon and armour rolls, charms, bounties) is in TierGuideController.Gear.cs.
    /// </summary>
    [ApiController]
    [Route("api/t11-guide")]
    public partial class TierGuideController : BaseController
    {
        /// <summary>How many tiers below your own the dip table lists (it stops early once the floor is reached).</summary>
        private const int DipTableTiers = 8;

        [HttpGet]
        [AllowAnonymous]
        public IActionResult Get()
        {
            ZoneControlManager.EnsureLoaded();
            var triune = TriuneEarning.Current;
            var scaleRows = WeaponScalingManager.Current?.Tiers ?? new List<WeaponScalingTier>();
            var zoneTiers = new HashSet<int>(ZoneControlManager.EnabledZoneTiers ?? Array.Empty<int>());

            var dipOn = ServerConfig.zc_tier_dip_enabled.Value;
            var dipStep = ServerConfig.zc_tier_dip_step.Value;
            var dipFloor = ServerConfig.zc_tier_dip_floor.Value;

            // The tier ladder exactly as TierHitGate.HighestTier climbs it: T11 upward, stopping at the first gap.
            var tiers = new List<object>();
            var expected = TierHitGate.MinGatedVariation;
            foreach (var row in scaleRows.Where(r => r != null && r.Tier >= TierHitGate.MinGatedVariation && r.Tier <= ZoneRare.MaxTier).OrderBy(r => r.Tier))
            {
                if (row.Tier != expected)
                    break;
                expected++;

                var coins = TierRewardScale.ZoneValue(row.Tier);
                tiers.Add(new
                {
                    tier = row.Tier,
                    creature = row.MinWieldCreature,
                    item = row.MinWieldAugs,
                    life = row.MinWieldLife,
                    enlightenment = TierHitGate.MinEnlightenment(row.Tier),
                    hasZone = zoneTiers.Contains(row.Tier),
                    coinsPerKill = coins,
                    killLum = KillLum(row.Tier),
                    augs = AugTier(triune, row.Tier),
                });
            }

            // Credit for a kill 0..N tiers below your own tier. Credit() only looks at the gap, so any own tier gives the same row.
            var dip = new List<object>();
            for (var below = 0; below <= DipTableTiers; below++)
            {
                var own = ZoneRare.MaxTier;
                var credit = dipOn ? TierRewardScale.Credit(own, own - below, dipStep, dipFloor) : 1.0;
                dip.Add(new { tiersBelow = below, credit });
                if (below > 0 && credit <= Math.Max(0, dipFloor))
                    break;
            }

            var falloff = TierRewardScale.ServerFalloff();
            var bands = TierRewardScale.FalloffBands(falloff)
                .Select(b => new { upTo = double.IsPositiveInfinity(b.UpTo) ? (double?)null : b.UpTo, share = b.Rate })
                .ToList();

            var resetZone = TriuneEarning.ResetZone(triune);

            return Ok(new
            {
                generatedUtc = DateTime.UtcNow,
                features = new
                {
                    hitGate = ServerConfig.zc_tier_hit_gate_enabled.Value,
                    tierDip = dipOn,
                    tierDipXp = dipOn && ServerConfig.zc_tier_dip_xp_enabled.Value,
                    killTaskDecimals = ServerConfig.zc_kt_decimal_credit_enabled.Value,
                    enlightenmentGateFee = ServerConfig.enl_gate_fee_enabled.Value,
                    itemBounties = ServerConfig.item_bounty_enabled.Value,
                    rares = ServerConfig.zc_rare_pristine_odds.Value > 0 || ServerConfig.zc_rare_ascendant_odds.Value > 0,
                    weaponZoneLock = ServerConfig.zc_weapon_zone_lock.Value,
                    armorZoneLock = ServerConfig.zc_armor_zone_lock.Value,
                    t10Dip = ServerConfig.zc_t10_dip_enabled.Value,
                },
                firstTier = TierHitGate.MinGatedVariation,
                maxTier = ZoneRare.MaxTier,
                tiers,
                tierDip = new
                {
                    step = dipStep,
                    floor = dipFloor,
                    table = dip,
                },
                prestigeCoins = new
                {
                    baseAtFirstTier = ServerConfig.zc_pcoin_kill_base.Value,
                    tierStep = ServerConfig.zc_pcoin_kill_tier_step.Value,
                    coinHourMinutes = TierRewardScale.CoinHourSeconds / 60.0,
                    falloff = new
                    {
                        on = falloff.On,
                        start = falloff.Start,
                        interval = falloff.Interval,
                        reduction = falloff.Reduction,
                        max = falloff.Max,
                        bands,
                    },
                },
                augs = new
                {
                    poolOn = triune.DripEnabled,
                    huntingOn = triune.Enabled,
                    schoolGemsOn = triune.GemsEnabled,
                    gemsAsLoot = triune.GemsAsLoot,
                    attackShare = triune.RollAttackShare,
                    rollMaxPerHour = triune.RollMaxPerHour,
                    skillsStopWeekly = triune.SkillsStopWeekly,
                    poolFirstTier = TriuneEarning.DripMinTier,
                    poolLastTier = TriuneEarning.DripMaxTier,
                    weekReset = new
                    {
                        day = ((DayOfWeek)triune.ResetDay).ToString(),
                        hour = triune.ResetHour,
                        timeZone = resetZone.StandardName,
                        nextUtc = TriuneEarning.NextWeekStartUtc(triune, DateTime.UtcNow),
                    },
                },
                enlightenmentGates = new[]
                {
                    new
                    {
                        enlightenment = 150,
                        skippedBy = "50th Paragon",
                        pyreals = ServerConfig.enl_gate_150_pyreals.Value,
                        enlightenedCoins = ServerConfig.enl_gate_150_enlightened_coins.Value,
                        prestigeCoins = ServerConfig.enl_gate_150_prestige_coins.Value,
                    },
                    new
                    {
                        enlightenment = 300,
                        skippedBy = "50th Armor Paragon",
                        pyreals = ServerConfig.enl_gate_300_pyreals.Value,
                        enlightenedCoins = ServerConfig.enl_gate_300_enlightened_coins.Value,
                        prestigeCoins = ServerConfig.enl_gate_300_prestige_coins.Value,
                    },
                },
                bounties = new
                {
                    startingSlots = ServerConfig.item_bounty_max_active.Value,
                    ledgerGrowth = ParseSteps(ServerConfig.item_bounty_ledger_growth.Value),
                    confirmSeconds = ServerConfig.item_bounty_confirm_seconds.Value,
                },
                loot = new
                {
                    setPieceChance = ServerConfig.zc_set_piece_chance.Value,
                    essenceChance = ServerConfig.zc_kill_extra_essence_chance.Value,
                    mundaneChance = ServerConfig.zc_kill_extra_mundane_chance.Value,
                    aetheria = ServerConfig.zc_kill_extra_aetheria_enabled.Value,
                    rares = new
                    {
                        pristine = ServerConfig.zc_rare_pristine_odds.Value > 0,
                        ascendant = ServerConfig.zc_rare_ascendant_odds.Value > 0,
                        ascendantTierBonus = ServerConfig.zc_rare_ascendant_tier_bonus.Value,
                        oneTierBelowShare = ServerConfig.zc_rare_odds_one_tier_below.Value,
                        twoTiersBelowShare = ServerConfig.zc_rare_odds_two_tiers_below.Value,
                    },
                },
                t10Dip = new
                {
                    step = ServerConfig.zc_t10_dip_step.Value,
                    maxTier = ServerConfig.zc_t10_dip_max_tier.Value,
                    // Share of T10 kill XP / luminance kept per own tier, from the same function the kill code calls.
                    table = Enumerable.Range(TierHitGate.MinGatedVariation, ZoneRare.MaxTier - TierHitGate.MinGatedVariation + 1)
                        .Select(t => new { tier = t, keep = TierRewardScale.BelowZoneCredit(t, ServerConfig.zc_t10_dip_step.Value, ServerConfig.zc_t10_dip_max_tier.Value) })
                        .ToList(),
                },
            });
        }

        /// <summary>
        /// The guide's tier checker: given a character's Creature / Item / Life augs and Enlightenment (as typed from /aug),
        /// the tiers the game would give them, through the same functions the game uses (TierHitGate.HighestTier,
        /// ZoneRare.OwnTier), and what is still short for the next tier.
        /// </summary>
        [HttpGet("check")]
        [AllowAnonymous]
        public IActionResult Check(long creature = 0, long item = 0, long life = 0, int enlightenment = 0)
            => Ok(CheckCore(creature, item, life, enlightenment));

        /// <summary>
        /// The signed-in account's characters with their own counts and the tier checker's answer for each - the drop-down on
        /// the guide. Online characters are read live; offline ones from their saved properties, through the same
        /// Creature.EffectiveCilCounts rule. Needs a portal login (BaseController is [Authorize]).
        /// </summary>
        [HttpGet("mine")]
        public IActionResult Mine()
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            var list = new List<object>();
            foreach (var c in DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false).OrderBy(c => c.Name))
            {
                long cre, itm, lif;
                int enl;
                // one lookup: a character logging in between two separate ones would be missed by both
                var found = PlayerManager.FindByGuid(c.Id, out var isOnline);
                var online = isOnline ? found as Player : null;
                if (online != null)
                {
                    (cre, itm, lif) = (online.EffectiveCreatureAugCount, online.EffectiveItemAugCount, online.EffectiveLifeAugCount);
                    enl = online.Enlightenment;
                }
                else if (found is OfflinePlayer off)
                {
                    (cre, itm, lif) = Creature.EffectiveCilCounts(off.GetProperty);
                    enl = off.GetProperty(PropertyInt.Enlightenment) ?? 0;
                }
                else
                    continue;

                list.Add(new
                {
                    guid = c.Id,
                    name = c.Name,
                    online = online != null,
                    creature = cre,
                    item = itm,
                    life = lif,
                    enlightenment = enl,
                    result = CheckCore(cre, itm, lif, enl),
                });
            }
            return Ok(list);
        }

        /// <summary>
        /// The luminance one kill is worth at a tier, by monster rank, as the kill code reads it (Creature_Death: the zone's lum_award
        /// replaces the monster's own value, 0 pays nothing). These are the TIER DEFAULT numbers (a zone or monster override can change the payout). Null where the default has no positive number, so the page can
        /// leave it out. This is the whole pot before damage shares, the tier dip and a player's own bonuses.
        /// </summary>
        private static object KillLum(int tier)
        {
            double? Of(ZcRank rank)
            {
                var p = ZoneControlManager.EvaluateDefaultForDisplay(tier, rank);
                if (p == null || !p.Has(ZoneStat.LumAward))
                    return null;
                var v = Math.Round(p.Get(ZoneStat.LumAward));
                return double.IsFinite(v) && v > 0 ? v : (double?)null;
            }

            return new { regular = Of(ZcRank.Regular), leader = Of(ZcRank.Leader), boss = Of(ZcRank.Boss) };
        }

        private static object CheckCore(long creature, long item, long life, int enlightenment)
        {
            ZoneControlManager.EnsureLoaded();
            var rows = WeaponScalingManager.Current?.Tiers ?? new List<WeaponScalingTier>();
            creature = Math.Max(0, creature);
            item = Math.Max(0, item);
            life = Math.Max(0, life);
            enlightenment = Math.Max(0, enlightenment);

            var hit = TierHitGate.HighestTier(creature, item, life, rows);
            var reward = TierHitGate.HighestTier(creature, item, life, rows, enlightenment);
            var own = ZoneRare.OwnTier(reward, ZoneControlManager.EnabledZoneTiers ?? Array.Empty<int>());

            object Short(int tier)
            {
                var row = rows.FirstOrDefault(r => r != null && r.Tier == tier);
                if (row == null)
                    return null;
                return new
                {
                    tier,
                    creature = Math.Max(0, row.MinWieldCreature - creature),
                    item = Math.Max(0, row.MinWieldAugs - item),
                    life = Math.Max(0, row.MinWieldLife - life),
                    enlightenment = Math.Max(0, TierHitGate.MinEnlightenment(tier) - enlightenment),
                };
            }

            return new
            {
                hitTier = hit,
                rewardTier = reward,
                ownTier = own,
                // What the next tier up still asks (augs for the hit tier, plus Enlightenment for the reward tier).
                nextHit = hit < ZoneRare.MaxTier ? Short(Math.Max(hit, TierHitGate.MinGatedVariation - 1) + 1) : null,
                // When Enlightenment holds the reward tier below the hit tier: what the next reward tier asks.
                nextReward = reward < hit ? Short(Math.Max(reward, TierHitGate.MinGatedVariation - 1) + 1) : null,
            };
        }

        /// <summary>
        /// How one tier grows the augs while hunting it, read the way TriuneEarning / AugRoll / AugPool read it. Modes:
        /// "off" (rewards off on that tier), "roll" (each own-tier kill rolls 1 in rollOdds for +1 to one aug; T15+ inside the
        /// two weekly bands), "pool" (T11-T14 weekly-band aug pool), "bands" (T15+ weekly Creature / Item / Life rewards, plus
        /// school gems when they are on), "gems" (T15+ school gems only).
        /// </summary>
        internal static object AugTier(TriuneEarning.Config cfg, int tier)
        {
            var row = cfg?.Tiers?.FirstOrDefault(r => r != null && r.Tier == tier);
            var pool = TriuneEarning.IsDripTier(tier);
            var mode = AugMode(cfg, row, tier);
            if (mode == "off")
                return new { mode, pool };

            var roll = mode == "roll";
            return new
            {
                mode,
                pool,
                rollOdds = roll ? row.RollOdds : 0,
                // T11-T14 rolls have no weekly bands; T15+ rolls switch to the second odds past band 1.
                rollOdds2 = roll && !pool && row.RollOdds2 >= 1 ? row.RollOdds2 : 0,
                weeklyBands = !(roll && pool),
                band1Kills = TriuneEarning.Band1Kills(row),
                band2Kills = TriuneEarning.Band2Kills(row),
                floorKph = row.FloorKph,
                ceilingKph = row.CeilingKph,
                slowWeeks = row.SlowWeeks,
                fastWeeks = row.FastWeeks,
                // T15+ Creature / Item / Life on a weekly pace of their own beside the roll (cilpace).
                cilOwnPace = TriuneEarning.CilOnBands(row),
                killsPerReward1 = TriuneEarning.KillsPerReward(TriuneEarning.Rate1(row)),
                killsPerReward2 = TriuneEarning.KillsPerReward(TriuneEarning.Rate2(row)),
            };
        }

        /// <summary>The mode of <see cref="AugTier"/> for one tier row (null row = off). Pure, for tests.</summary>
        internal static string AugMode(TriuneEarning.Config cfg, TriuneTierRow row, int tier)
        {
            // a tier with no points earns nothing (TriuneEarning.OnCreatureKilled)
            if (cfg == null || row == null || row.Points <= 0)
                return "off";
            var pool = TriuneEarning.IsDripTier(tier);
            var roll = AugRoll.IsOn(row);
            // T15+ kills still count while only the school gems are on (TriuneEarning.OnCreatureKilled: Enabled || GemsEnabled).
            // (a roll value left on the row does nothing while the rewards are off)
            var gemsOnly = !pool && !cfg.Enabled && cfg.GemsEnabled;
            if (!TriuneEarning.RewardsOn(cfg, tier))
                return gemsOnly ? "gems" : "off";
            return roll ? "roll" : pool ? "pool" : "bands";
        }

        /// <summary>"100,500,1500" -> [100, 500, 1500]; anything not a positive whole number is skipped.</summary>
        internal static List<long> ParseSteps(string csv)
        {
            var steps = new List<long>();
            foreach (var part in (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0)
                    steps.Add(v);
            return steps;
        }
    }
}
