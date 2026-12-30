using System;
using System.Globalization;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Network;
using ACE.Server.WorldObjects;

namespace ACE.Server.Command.Handlers
{
    /// <summary>
    /// /tierdip (owner 2026-10-24): any player's view of the tier dip where they stand - their own tier, the tier of the
    /// zone they are in, and the share of a kill's credit they keep here. See TierRewardScale. Since 2026-11-01 it also shows
    /// the Prestige Coin falloff in force here, and since 2026-11-17 where the player is in their coin hour.
    /// </summary>
    public static class TierDipCommands
    {
        /// <summary>/tierdip: the player's own tier, the zone's tier, the credit a kill here gives them, and the Prestige Coin
        /// falloff in force here.</summary>
        [CommandHandler("tierdip", AccessLevel.Player, CommandHandlerFlag.RequiresWorld,
            "Shows your own tier, the tier of the zone you stand in, how much credit a kill here gives you, and your Prestige Coin falloff.",
            "/tierdip")]
        public static void HandleTierDip(Session session, params string[] parameters)
        {
            var player = session?.Player;
            if (player == null)
                return;

            ZoneControlManager.EnsureLoaded();

            void Msg(string line) => CommandHandlerHelper.WriteOutputInfo(session, line);

            var playerTier = TierHitGate.PlayerTier(player);
            var rewardTier = TierHitGate.RewardTier(player);
            var huntTier = TierRewardScale.OwnTier(player);
            // the dip reads the pay tier: the player's own earned gems count as used (owner 2026-12-05)
            var payTier = TierRewardScale.PayTier(player);

            Msg($"Your tier: {TierText(playerTier)} (the highest tier whose monsters you can hit).");
            // 2026-11-29: rewards also ask each tier's Enlightenment (the envoys' numbers)
            if (rewardTier < playerTier)
                Msg($"Rewards count you at {TierText(rewardTier)}: T{rewardTier + 1} also asks Enlightenment {TierHitGate.MinEnlightenment(rewardTier + 1):N0} (you have {player.Enlightenment:N0}).");
            if (huntTier != rewardTier)
                Msg($"Your own tier for rewards: {TierText(huntTier)} (the highest tier at or below yours that has a zone).");
            var gemsLine = AugGems.PayTierLine(huntTier, payTier);
            if (gemsLine != null)
                Msg(gemsLine);
            // kill luminance per zone (LumBankRule, 2026-12-28): what this player banks from kills where they stand now
            if (rewardTier >= TierRewardScale.MinTier)
            {
                var lumBlockTier = LumBankRule.BlockTierAt(player);
                if (Managers.TieredDungeons.TieredDungeonRegistry.TierAt(player.Location) != 0)
                    Msg("Luminance: kills in the Tiered Colosseum pay none.");
                else if (LumBankRule.Blocks(rewardTier, lumBlockTier))
                    Msg($"Luminance: this zone pays none for kills to players with the augs and Enlightenment for T{lumBlockTier}, so you bank none here. Fellows without them still get their usual share. Quests, items, vassals and kills in zones that pay you Luminance are banked as normal.");
                else if (lumBlockTier > 0)
                    Msg($"Luminance: you bank it here as normal. Once you have the augs and Enlightenment for T{lumBlockTier}, kills in this zone pay you none.");
                else
                    Msg("Luminance: kills here are banked as normal.");
            }

            var here = ZoneControlManager.GetEffectiveVariation(player);
            var inZone = here >= TierRewardScale.MinTier && here <= ZoneRare.MaxTier && ZoneControlManager.ResolveZoneDefaultForPlayer(player) != null;
            if (!inZone)
            {
                var t10Here = ServerConfig.zc_t10_dip_enabled.Value && TierRewardScale.IsT10Location(player.Location);
                var t10 = t10Here
                    ? TierRewardScale.BelowZoneCredit(payTier, ServerConfig.zc_t10_dip_step.Value, ServerConfig.zc_t10_dip_max_tier.Value)
                    : 1.0;
                // is the cut doing anything at all (a step of 0 or a max tier below 11 leaves every tier at full credit)
                var t10Active = TierRewardScale.BelowZoneCredit((int)Math.Clamp(ServerConfig.zc_t10_dip_max_tier.Value, 0, int.MaxValue),
                    ServerConfig.zc_t10_dip_step.Value, ServerConfig.zc_t10_dip_max_tier.Value) < 1.0;
                if (!t10Here || !t10Active)
                    Msg("You are not in a T11+ zone: kills here give their normal rewards.");
                else if (payTier < TierRewardScale.MinTier)
                    Msg("You are in T10 content: your own kills here give full XP and luminance, but a fellowship share of a T11+ member's kill is cut by that member's tier.");
                else
                {
                    var keep = (t10 * 100).ToString("0.#", CultureInfo.InvariantCulture);
                    Msg($"You are in T10 content: as a {TierText(payTier)} player you keep {keep} pct of the XP and luminance from kills here, fellowship shares included.");
                }
                return;
            }

            Msg($"This zone: T{here}.");

            if (!ServerConfig.zc_tier_dip_enabled.Value)
                Msg("The tier dip is off: every kill gives full credit.");
            else
                ShowTierDip(payTier, here, Msg);

            ShowFalloff(player, here, Msg);
        }

        /// <summary>The share of a kill's credit kept here, and which rewards the dip reaches.</summary>
        private static void ShowTierDip(int ownTier, int here, Action<string> Msg)
        {
            var credit = TierRewardScale.Credit(ownTier, here);
            var pct = (credit * 100).ToString("0.#", CultureInfo.InvariantCulture);

            if (ownTier < TierRewardScale.MinTier || here >= ownTier)
                Msg($"Kills here give you full credit ({pct} pct).");
            else
            {
                var below = ownTier - here;
                Msg($"Kills here give you {pct} pct credit: {below} tier{(below == 1 ? "" : "s")} below your own tier.");
            }

            var step = (ServerConfig.zc_tier_dip_step.Value * 100).ToString("0.#", CultureInfo.InvariantCulture);
            var floor = (ServerConfig.zc_tier_dip_floor.Value * 100).ToString("0.#", CultureInfo.InvariantCulture);
            // only the rewards the dip actually reaches right now
            var rewards = new System.Collections.Generic.List<string>();
            if (ServerConfig.zc_pcoin_kill_base.Value > 0)
                rewards.Add("Prestige Coins");
            if (ServerConfig.zc_kt_decimal_credit_enabled.Value)
                rewards.Add("kill task credit");
            rewards.Add("bounty credit");   // always: BountyManager follows zc_tier_dip_enabled alone
            if (ServerConfig.zc_tier_dip_xp_enabled.Value)
                rewards.Add("XP and luminance");

            if (rewards.Count == 0)
                Msg("No kill reward is reduced by the tier dip right now.");
            else
            {
                var list = rewards.Count == 1 ? rewards[0] : string.Join(", ", rewards.GetRange(0, rewards.Count - 1)) + " and " + rewards[^1];
                Msg($"Each tier below your own costs {step} pct of a kill's {list} (never below {floor} pct).");
            }
        }

        /// <summary>
        /// The Prestige Coin falloff where the player stands (2026-11-01; bands per coin hour 2026-11-17): the schedule in force
        /// here, with this zone's limits, and where they are in their coin hour. Read only - nothing is written.
        /// </summary>
        private static void ShowFalloff(Player player, int here, Action<string> Msg)
        {
            if (!(ServerConfig.zc_pcoin_kill_base.Value > 0))
                return;   // no coins per kill at all

            var dials = TierRewardScale.FalloffFor(ZoneControlManager.ResolveZoneDefaultForPlayer(player));
            if (!dials.On || TierRewardScale.FalloffBands(dials).Count == 1)   // off, or every kill pays in full anyway
            {
                Msg("Prestige Coins from kills here have no hourly falloff.");
                return;
            }

            Msg($"Prestige Coins from kills here, per coin hour: {TierRewardScale.DescribeFalloff(dials)}.");

            var now = ACE.Common.Time.GetUnixTime();
            var (share, start, fresh) = TierRewardScale.FalloffHour(
                player.GetProperty(PropertyFloat.PrestigeCoinHourShare), player.GetProperty(PropertyFloat.PrestigeCoinHourStart), now);
            var count = TierRewardScale.FalloffCountFromSaved(share, dials);

            if (fresh)
            {
                Msg("Your next coin kill starts a new coin hour (60 minutes).");
                return;
            }

            var minutes = (int)Math.Max(1, Math.Ceiling((start + TierRewardScale.CoinHourSeconds - now) / 60.0));
            // what the next kill here actually pays, at the player's tier-dip credit for this zone (a kill that straddles a step
            // pays a blend), not just the share of the step it starts in
            var nextShare = TierRewardScale.FalloffNextShare(count, TierRewardScale.CreditFor(player, here), dials);
            // in this zone's kills: a zone with its own start counts the same hour against its stretched schedule
            Msg($"Your coin hour so far counts as {TierRewardScale.Kills(count * dials.Scale)} kills here and ends in {minutes} minute{(minutes == 1 ? "" : "s")}: your next kill here pays {TierRewardScale.Pct(nextShare)} pct of its coins.");
        }

        /// <summary>"T15", or "below T11" for a tier under the endgame.</summary>
        private static string TierText(int tier) => tier >= TierRewardScale.MinTier ? "T" + tier : "below T11";
    }
}
