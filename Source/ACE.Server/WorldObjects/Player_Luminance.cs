using System;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        /// <summary>
        /// Applies luminance modifiers before adding luminance
        /// </summary>
        public void EarnLuminance(long amount, XpType xpType, ShareType shareType = ShareType.All, int monsterTier = 0, int killTier = 0)
        {
            if (IsOlthoiPlayer || IsMule)
                return;

            // luminance bank cap (zc_lum_bank_max_tier): a quest reward from an NPC is not banked above the cap. Only here, not in
            // AddLuminance: the Paragon Collector pays for a handed-over item with XpType.Quest through GrantLuminance, and a sale stays paid.
            if (xpType == XpType.Quest && ACE.Server.Managers.ZoneControl.LumBankRule.BlocksBanking(this))
            {
                Session?.Network.EnqueueSend(new GameMessageSystemChat($"Luminance is not banked above {ACE.Server.Managers.ZoneControl.LumBankRule.CapText()}, so this quest's Luminance was not banked.", ChatMessageType.Broadcast));
                return;
            }

            // following the same model as Player_Xp
            var questModifier = ServerConfig.quest_lum_modifier.Value;
            var modifier = ServerConfig.luminance_modifier.Value;
            if (xpType == XpType.Quest)
                modifier *= questModifier;
            var quest = GetQuestCountXPBonus();
            var hardCoreMult = 1 + ServerConfig.hardcore_xp_multiplier.Value;

            var enlightenment = GetEnglightenmentXPBonus();
            // should this be passed upstream to fellowship?
            var enchantment = GetXPAndLuminanceModifier(xpType);
            long m_amount = 0;
            if (IsVPHardcore && HasVitae)
            {
                m_amount = (long)Math.Round(amount * modifier * hardCoreMult);
            }
            else if (IsVPHardcore)
            {
                m_amount = (long)Math.Round(amount * quest * enlightenment * enchantment * modifier * hardCoreMult);
            }
            else
            {
                m_amount = (long)Math.Round(amount * quest * enlightenment * enchantment * modifier);
            }           

            GrantLuminance(m_amount, xpType, shareType, monsterTier, killTier);
        }

        /// <summary>
        /// Directly grants luminance to the player, without any additional luminance modifiers
        /// </summary>
        /// <param name="killTier">Tier rewards: the T11+ Zone Control tier of the kill, 0 for any other luminance (see TierRewardScale.ScaleXp)</param>
        public void GrantLuminance(long amount, XpType xpType, ShareType shareType = ShareType.All, int monsterTier = 0, int killTier = 0)
        {
            if (IsOlthoiPlayer)
                return;

            // Zone Share (owner 2026-09-23): kill luminance inside a Zone Share area goes to everyone standing in it, as one
            // fellowship, in place of the player's own fellowship.
            if (xpType == XpType.Kill && shareType.HasFlag(ShareType.Fellowship))
            {
                var zoneMembers = ZoneShareManager.MembersFor(this);
                if (zoneMembers != null)
                {
                    ACE.Server.Entity.Fellowship.ShareLuminanceAmong(zoneMembers, (ulong)amount, xpType, shareType & ~ShareType.Fellowship, this, monsterTier, killTier);
                    return;
                }
            }

            if (Fellowship != null && Fellowship.ShareXP && shareType.HasFlag(ShareType.Fellowship))
            {
                // this will divy up the luminance, and re-call this function
                // with ShareType.Fellowship removed
                Fellowship.SplitLuminance((ulong)amount, xpType, shareType, this, monsterTier, killTier);
            }
            else
            {
                long rewardAdjusted = amount;
                if (xpType == XpType.Kill && monsterTier > 0)
                    rewardAdjusted = (long)Math.Round(amount * PrestigeManager.GetXPRewardModifier(monsterTier));

                var finalAmount = rewardAdjusted;
                if (xpType == XpType.Kill && monsterTier > 0)
                {
                    var playerTier = GetProperty(PropertyInt.PrestigeLevel) ?? 0;
                    finalAmount = (long)Math.Round(rewardAdjusted * PrestigeManager.GetXPPenaltyMultiplier(playerTier, monsterTier));
                }

                // tier dip (off unless zc_tier_dip_xp_enabled): this player's own share of a T11+ Zone Control kill
                if (xpType == XpType.Kill)
                    finalAmount = ACE.Server.Managers.ZoneControl.TierRewardScale.ScaleXp(finalAmount, this, killTier);

                AddLuminance(finalAmount, xpType, shareType);
            }
        }

        private void AddLuminance(long amount, XpType xpType, ShareType shareType)
        {
            // luminance bank cap (zc_lum_bank_max_tier, owner 2026-12-06): above the cap a player's share of kill luminance - their own
            // kill or a fellow's - is not banked and passes nothing up. The fellowship split already ran, so every fellow got their usual
            // share; only this player's share stops here.
            if ((xpType == XpType.Kill || xpType == XpType.Fellowship) && ACE.Server.Managers.ZoneControl.LumBankRule.BlocksBanking(this))
            {
                if (xpType == XpType.Kill && amount > 0)
                {
                    var cap = ACE.Server.Managers.ZoneControl.LumBankRule.CapText();
                    var fellows = Fellowship != null ? $" Fellows at {cap} and below still bank their share." : "";
                    Session?.Network.EnqueueSend(new GameMessageSystemChat($"Luminance is not banked above {cap}, so {amount:N0} Luminance was not banked.{fellows}", ChatMessageType.Broadcast));
                }
                return;
            }

            // bank lock (/banklock): every award is banked, and a locked bank takes nothing in - so nothing is paid, and where a
            // paid award would say "You've banked", the player is told it was not. The allegiance's share still goes up: that
            // is not this character's bank.
            if (IsBankLocked)
            {
                if (xpType == XpType.Quest || xpType == XpType.Kill)
                    Session?.Network.EnqueueSend(new GameMessageSystemChat($"Your bank is locked, so {amount:N0} Luminance was not banked.", ChatMessageType.Broadcast));
                if (shareType.HasFlag(ShareType.Allegiance))
                    UpdateLumAllegiance(amount);
                return;
            }

            if (!BankedLuminance.HasValue)
            {
                BankedLuminance = 0;
            }

            // economy ledger: a share granted on another thread arrives with no scope open, so label it by its type
            using (EconomyLedger.BeginLuminance(xpType))
                BankedLuminance += amount;

            // the player's own luminance per hour (portal dashboard): only what was just banked from a kill or a fellow's kill
            if (xpType == XpType.Kill || xpType == XpType.Fellowship)
                ACE.Server.Managers.ZoneControl.LumRateTracker.Record(Guid.Full, amount);

            if (xpType == XpType.Quest || xpType == XpType.Kill)
                Session.Network.EnqueueSend(new GameMessageSystemChat($"You've banked {amount:N0} Luminance.", ChatMessageType.Broadcast));

            if (shareType.HasFlag(ShareType.Allegiance))
                UpdateLumAllegiance(amount);

            // 20250203 - Don't spam the client with properties it doesn't use
            //UpdateLuminance();
        }

        /// <summary>
        /// Returns the total luminance for the character, the sum of available and banked.
        /// </summary>
        public long GetTotalLuminance()
        {
            return AvailableLuminance.GetValueOrDefault() + BankedLuminance.GetValueOrDefault();
        }

        /// <summary>
        /// Spends the amount of luminance specified, deducting it from available luminance
        /// </summary>
        public bool SpendLuminance(long amount)
        {
            if (amount == 0) return true;
            if (!BankedLuminance.HasValue) { BankedLuminance = 0; }
            if (!AvailableLuminance.HasValue) { AvailableLuminance = 0; }

            if (AvailableLuminance > 0 && AvailableLuminance >= amount)
            {
                AvailableLuminance = AvailableLuminance - amount;
                UpdateLuminance();
                return true;
            }

            if (BankedLuminance > 0 && BankedLuminance >= amount)
            {
                BankedLuminance = BankedLuminance - amount;
                UpdateLuminance();
                return true;
            }                        

            return false;
        }

        private void UpdateLumAllegiance(long amount)
        {
            if (!HasAllegiance)
            {
                return;
            }
            if (amount <= 0)
            {
                return;
            }

            AllegianceManager.PassXP(AllegianceNode, (ulong)amount, true, true);
        }

        /// <summary>
        /// Sends network message to update luminance
        /// </summary>
        private void UpdateLuminance()
        {
            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(this, PropertyInt64.AvailableLuminance, AvailableLuminance ?? 0));
            //Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(this, PropertyInt64.BankedLuminance, BankedLuminance ?? 0));
        }
    }
}
