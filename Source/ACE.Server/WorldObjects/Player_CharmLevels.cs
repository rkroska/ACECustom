using System;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// Levelled charm coin ledger (owner 2026-10-24). For Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker and
    /// Shield Arc the PLAYER keeps the Prestige Coins put into each charm (PropertyInt64 51200-51205); the level (1-100)
    /// is worked out from them by the charm's live price curve (CharmSettingsManager: coinbase, coingrowth), so a retune
    /// re-levels everyone without touching what they spent. The charm item only shows the level - its PropertyInt.CharmLevel
    /// is a mirror, written whenever the level changes, at login and when the charm is switched on. Using the charm still
    /// switches it on / off. Charm effects use the whole level; the share of the way to the next one is shown, not used.
    ///
    /// Coins go in with Charm Infusion Gems, bought from Enephior 1:1 for Prestige Coins (the vendor takes pack or bank).
    /// A gem is used ON a levelled charm in the player's own possession: it asks first, refuses a gem that would take the
    /// charm past level 100, checks everything again on Yes, uses up one gem and adds its coins. One gem type works for
    /// every charm; its PropertyInt.CharmInfusionCoins is what one gem puts in. No refunds - coins put in stay put in.
    ///
    /// The Bounty Hunters Charm (2026-12-13) keeps its coins the same way (PropertyInt64 51206) and takes the same gems,
    /// on its own curve: level 0 at no coins, up to its live maxlevel (CharmSettingsManager.BountyHunters). Both kinds are
    /// a CharmSettingsManager.ICoinLevels, so everything below works for either.
    /// </summary>
    partial class Player
    {
        /// <summary>The player property that holds the coins put into a coin-levelled charm (a levelled combat charm, or the
        /// Bounty Hunters Charm); null for any other ability.</summary>
        public static PropertyInt64? CharmCoinsProperty(int abilityId) => abilityId switch
        {
            CharmAbilityRegistry.SplitArrowAbilityId => PropertyInt64.SplitArrowCharmCoins,
            CharmAbilityRegistry.ChainAbilityId => PropertyInt64.ChainCharmCoins,
            CharmAbilityRegistry.PandemicAbilityId => PropertyInt64.PandemicCharmCoins,
            CharmAbilityRegistry.ImprovedCleaveAbilityId => PropertyInt64.ImprovedCleaveCharmCoins,
            CharmAbilityRegistry.ArmorBreakerAbilityId => PropertyInt64.ArmorBreakerCharmCoins,
            CharmAbilityRegistry.ShieldArcAbilityId => PropertyInt64.ShieldArcCharmCoins,
            CharmAbilityRegistry.BountyHuntersAbilityId => PropertyInt64.BountyHuntersCharmCoins,
            _ => null,
        };

        /// <summary>Prestige Coins this player has put into a coin-levelled charm (0 for any other ability).</summary>
        public long GetCharmCoins(int abilityId)
        {
            var prop = CharmCoinsProperty(abilityId);
            return prop == null ? 0 : Math.Max(0, GetProperty(prop.Value) ?? 0);
        }

        /// <summary>The player's whole level of a coin-levelled charm, from the coins put in (1-100 for a combat charm, 0 up for
        /// the Bounty Hunters Charm); 0 when the ability is not a coin-levelled charm's.</summary>
        public int GetCharmLevel(int abilityId)
        {
            var block = CharmSettingsManager.CoinLevelsFor(abilityId);
            return block == null ? 0 : block.LevelFromCoins(GetCharmCoins(abilityId));
        }

        /// <summary>The level with the share of the way to the next one (41.95 = level 41, 95 pct to 42); 0 when not levelled.</summary>
        public double GetCharmLevelExact(int abilityId)
        {
            var block = CharmSettingsManager.LeveledBlockFor(abilityId);
            return block == null ? 0 : block.ExactLevelFromCoins(GetCharmCoins(abilityId));
        }

        /// <summary>Sets the coins put into a coin-levelled charm (held to 0 .. the coins that reach its top level), then shows
        /// the level it reaches on every copy carried and, when the charm is switched on, makes the ability use it at once.
        /// Returns the whole level. <paramref name="holdToTop"/> false (an infusion): the coins are stored as given, so a top
        /// level lowered between the gem's check and this credit never takes back coins already paid - the level is held
        /// to the new top instead (CodeRabbit).</summary>
        public int SetCharmCoins(int abilityId, long coins, bool holdToTop = true)
        {
            var prop = CharmCoinsProperty(abilityId);
            var block = CharmSettingsManager.CoinLevelsFor(abilityId);
            if (prop == null || block == null) return 0;

            coins = holdToTop ? Math.Clamp(coins, 0, block.MaxCoins) : Math.Max(0, coins);
            SetProperty(prop.Value, coins);
            Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(this, prop.Value, coins));
            return ApplyCharmLevel(abilityId, block.LevelFromCoins(coins));
        }

        /// <summary>Sets a coin-levelled charm to exactly the start of a level (test tools: /charm level, /testchar preset).</summary>
        public void SetCharmLevel(int abilityId, int level)
        {
            var block = CharmSettingsManager.CoinLevelsFor(abilityId);
            if (block == null) return;
            SetCharmCoins(abilityId, block.CoinsToReach(Math.Clamp(level, block.FirstLevel, block.TopLevel)));
        }

        /// <summary>Shows a level on every copy of the charm carried and, when the charm is on, in the live ability.</summary>
        private int ApplyCharmLevel(int abilityId, int level)
        {
            foreach (var item in GetAllPossessionsDeep())
                if (item.IsAbilityCharm && item.CharmGrantsAbility == abilityId)
                    MirrorCharmLevel(item, level);

            if (CharmAbilityRegistry.IsActive(this, abilityId))
                ActiveCharmLevels[abilityId] = level;
            return level;
        }

        /// <summary>Before a levelled charm item is used: makes its shown level the player's.</summary>
        public void SyncLevelledCharmItem(WorldObject item, int abilityId)
        {
            if (CharmCoinsProperty(abilityId) == null) return;
            MirrorCharmLevel(item, GetCharmLevel(abilityId));
        }

        /// <summary>At login, and after a price curve change: every levelled charm carried shows the level its coins reach
        /// today, and a switched-on one uses it.</summary>
        public void SyncLevelledCharms()
        {
            foreach (var block in CharmSettingsManager.LeveledBlocks.Values)
            {
                var abilityId = CharmSettingsManager.LeveledAbilityId(block.Name);
                ApplyCharmLevel(abilityId, block.LevelFromCoins(GetCharmCoins(abilityId)));
            }
            // the Bounty Hunters Charm is levelled by coins too (2026-12-13). With no coins in it there is nothing to show
            // (level 0, as the item starts), so the many logins without it skip a pass over the whole pack.
            var discountCoins = GetCharmCoins(CharmAbilityRegistry.BountyHuntersAbilityId);
            if (discountCoins > 0)
                ApplyCharmLevel(CharmAbilityRegistry.BountyHuntersAbilityId, CharmSettingsManager.BountyHunters.LevelFromCoins(discountCoins));
        }

        private static void MirrorCharmLevel(WorldObject item, int level)
        {
            if (item.CharmLevel == level) return;
            item.CharmLevel = level;
            item.SaveBiotaToDatabase();
        }

        // -- Charm Infusion Gems ---------------------------------------------

        /// <summary>True for a Charm Infusion Gem (an item whose CharmInfusionCoins is set).</summary>
        public static bool IsCharmInfusionGem(WorldObject item) => (item?.GetProperty(PropertyInt.CharmInfusionCoins) ?? 0) > 0;

        /// <summary>"Level 41 (95% to 42)" - or "Level 100 (max)" at the charm's top level.</summary>
        public static string CharmLevelText(CharmSettingsManager.ICoinLevels block, long coins)
        {
            var level = block.LevelFromCoins(coins);
            if (level >= block.TopLevel) return $"Level {block.TopLevel} (max)";
            // from the whole-coin thresholds, never a float difference (which could print -1% or 100%)
            var from = block.CoinsToReach(level);
            var span = block.CoinsToReach(level + 1) - from;
            var pct = span > 0 ? (int)Math.Clamp((coins - from) * 100 / span, 0, 99) : 0;
            return $"Level {level} ({pct}% to {level + 1})";
        }

        /// <summary>A Charm Infusion Gem was used on something (Gem.HandleActionUseOnTarget).</summary>
        public void UseCharmInfusionGem(WorldObject gem, WorldObject target)
        {
            var amount = (long)(gem.GetProperty(PropertyInt.CharmInfusionCoins) ?? 0);
            var abilityId = target?.CharmGrantsAbility ?? 0;
            var block = target != null && target.IsAbilityCharm ? CharmSettingsManager.CoinLevelsFor(abilityId) : null;

            if (amount <= 0)
            {
                TellCharm($"This gem is not set up right ({gem.WeenieClassId}). Please tell a developer.");
                SendUseDoneEvent();
                return;
            }
            if (block == null)
            {
                TellCharm("Use a Charm Infusion Gem on a levelled charm: Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters.");
                SendUseDoneEvent();
                return;
            }
            if (!OwnsItem(target) || !OwnsItem(gem))
            {
                TellCharm("The gem and the charm must both be in your own pack.");
                SendUseDoneEvent();
                return;
            }

            var coins = GetCharmCoins(abilityId);
            var room = block.MaxCoins - coins;
            if (room <= 0)
            {
                TellCharm($"Your {block.DisplayName} charm is already level {block.TopLevel}.");
                SendUseDoneEvent();
                return;
            }
            if (amount > room)
            {
                TellCharm($"Your {block.DisplayName} charm needs only {room:N0} more coins to reach level {block.TopLevel}. This gem holds {amount:N0}, so it was not used. Use smaller gems to finish.");
                SendUseDoneEvent();
                return;
            }

            // another prompt already open (a second gem, a rare or augment gem): say so, as Gem.cs does, instead of nothing
            // the use ends once the prompt is up, as crafting does (RecipeManager); the answer then applies or does nothing
            if (!ConfirmationManager.EnqueueSend(new Confirmation_Custom(Guid, (response, _) =>
                {
                    if (response)
                        ApplyCharmInfusionGem(gem, target, block, abilityId, coins, amount);
                }), CharmInfusionPromptText(block, coins, amount)))
            {
                SendUseDoneEvent(WeenieError.ConfirmationInProgress);
                return;
            }
            SendUseDoneEvent();
        }

        private void ApplyCharmInfusionGem(WorldObject gem, WorldObject charm, CharmSettingsManager.ICoinLevels block, int abilityId, long coinsBefore, long amount)
        {
            // Everything can change between the prompt and the answer (another gem, a retune, the gem or charm moved) - check again.
            if (!OwnsItem(gem) || !OwnsItem(charm) || charm.CharmGrantsAbility != abilityId)
            {
                TellCharm("The gem and the charm must both still be in your pack. Nothing was used.");
                return;
            }
            if (GetCharmCoins(abilityId) != coinsBefore)
            {
                TellCharm($"Your {block.DisplayName} charm changed. Use the gem again.");
                return;
            }
            if (coinsBefore + amount > block.MaxCoins)
            {
                TellCharm($"That gem would now take your {block.DisplayName} charm past level {block.TopLevel}, so it was not used.");
                return;
            }
            // The gem goes first: if it cannot be used up, no coins are added (a gem never adds coins twice).
            if (!TryConsumeFromInventoryWithNetworking(gem, 1))
            {
                TellCharm("The gem could not be used, so nothing changed. Please try again.");
                return;
            }

            // the gem is gone, so every coin it held is credited: no hold to the top level here (it was checked above)
            var level = SetCharmCoins(abilityId, coinsBefore + amount, holdToTop: false);
            var coins = GetCharmCoins(abilityId);
            log.Info($"[CHARM] {Name} put {amount} Prestige Coins into {block.DisplayName} with {gem.Name} ({gem.WeenieClassId}): {coinsBefore} -> {coins} coins, level {level}.");

            TellCharm($"You put {amount:N0} Prestige {(amount == 1 ? "Coin" : "Coins")} into your {block.DisplayName} Charm.");
            TellCharm(CharmProgressText(block, coins));
            TellCharm(block.PlayerText(level));
            SaveBiotaToDatabase();
        }

        /// <summary>The Yes / No pop-up for a gem. Coins lead, as one coin can be well under 0.01 of a level:
        /// "Put 1 Prestige Coin into your Pandemic Charm?\n\nCoins: 963 -> 964\nLevel 5, 258 more coins to level 6".</summary>
        public static string CharmInfusionPromptText(CharmSettingsManager.ICoinLevels block, long coinsBefore, long amount)
        {
            var coinsAfter = coinsBefore + amount;
            var levelBefore = block.LevelFromCoins(coinsBefore);
            var levelAfter = block.LevelFromCoins(coinsAfter);

            var levelLine = levelAfter > levelBefore || levelAfter >= block.TopLevel
                ? $"Level {levelBefore} -> {CharmLevelText(block, coinsAfter)}"
                : $"Level {levelAfter}, {CoinsToNextLevelText(block, coinsAfter)}";

            return $"Put {amount:N0} Prestige {(amount == 1 ? "Coin" : "Coins")} into your {block.DisplayName} Charm?\n\nCoins: {coinsBefore:N0} -> {coinsAfter:N0}\n{levelLine}";
        }

        /// <summary>"258 more coins to level 6" ("1 more coin ..."); null at the charm's top level.</summary>
        public static string CoinsToNextLevelText(CharmSettingsManager.ICoinLevels block, long coins)
        {
            var level = block.LevelFromCoins(coins);
            if (level >= block.TopLevel) return null;
            var toNext = block.CoinsToReach(level + 1) - coins;
            return $"{toNext:N0} more {(toNext == 1 ? "coin" : "coins")} to level {level + 1}";
        }

        /// <summary>"Armor Breaker Charm - Level 41 (95% to 42) - 14,210 coins put in - 46 more coins to level 42".</summary>
        public static string CharmProgressText(CharmSettingsManager.ICoinLevels block, long coins)
        {
            var next = CoinsToNextLevelText(block, coins);
            return $"{block.DisplayName} Charm - {CharmLevelText(block, coins)} - {coins:N0} coins put in{(next == null ? "" : " - " + next)}";
        }

        /// <summary>The Bounty Hunters Charm's cut for an item bounty started now, in basis points (100 = 1 pct), and the
        /// level it comes from: the player's level when the charm is switched on and enabled on the server, else 0. Its level
        /// counts in full anywhere - no tier rule, no zone cap (owner 2026-12-13).</summary>
        public int BountyHuntersDiscountBasisPoints(out int level)
        {
            level = 0;
            if (!HasBountyHuntersCharm) return 0;
            return CharmSettingsManager.BountyHunters.DiscountFor(GetCharmCoins(CharmAbilityRegistry.BountyHuntersAbilityId), out level);
        }

        /// <summary>True when the item is in this player's own pack or worn (not on the ground, not someone else's).</summary>
        private bool OwnsItem(WorldObject item) =>
            item != null && FindObject(item.Guid.Full, SearchLocations.MyInventory | SearchLocations.MyEquippedItems) != null;

        private void TellCharm(string text) => Session?.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
    }
}
