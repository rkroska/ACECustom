using System;
using System.Collections.Generic;
using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Moves straight between the player's packs and a strongbox held in server memory (owner 2026-12-09: "open straight to the vault
    /// without dropping a chest / npc or anything"): the storage plugin's take / put and /storage get. No window is open for them.
    /// A move is refused whenever the drag path would refuse it (busy, dying, trading, a PK fight) and runs the drag path's checks.
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>Plain /storage, a Storage Keeper, a click on the storage slot: the plugin's window; without the plugin, where to click
        /// (the retail client shows a loot window only for something its player opened).</summary>
        public static void OpenStorage(Player player, bool packClicked = false)
        {
            if (!CanUseVault(player, out var why))
            {
                Say(player, why);
                return;
            }
            if (!WireSubscribed(player))
            {
                Say(player, player.StorageSlot != null
                    ? "Your storage is the last pack beside your inventory: click it to see your strongboxes, then double-click one to open it."
                    : SlotAvailable(player)
                        ? "Your storage pack shows beside your inventory after you log out and in again."
                        : "Storage is not set up on this server yet. Please tell a GM.");
                return;
            }
            // the plugin opens its window (APPEND-ONLY tag, 2026-12-09); "pack" = the slot was clicked: a plugin may leave its window closed then
            WireSend(player, packClicked ? "[[VSO]]pack" : "[[VSO]]");
            WireState(player);
            if (!packClicked)   // clicks come often, and the plugin was told of every change: no need for all the items again
                WireAsk(player, null);
        }

        private static readonly Dictionary<uint, double> LastDirectByAccount = new();

        /// <summary>One direct move per account per 0.25 s, stamped before any database read (a macro cannot flood the reads).</summary>
        private static bool DirectGapOk(Player player)
        {
            var accountId = player.Account.AccountId;
            var now = Time.GetUnixTime();
            lock (Sync)
            {
                if (LastDirectByAccount.TryGetValue(accountId, out var last) && now - last < 0.25)
                {
                    WireRefuse(player, "One move at a time - a moment.");
                    return false;
                }
                LastDirectByAccount[accountId] = now;
            }
            return true;
        }

        /// <summary>What the drag path refuses refuses a direct move too: dying (a store would keep items off the corpse), busy, trading
        /// (a take could land in a pack offered in the trade), a recent player fight, portal space.</summary>
        private static bool DirectMoveAllowed(Player player)
        {
            var why = WhyNoDirectMove(player);
            if (why == null)
                return true;
            WireRefuse(player, why);
            return false;
        }

        /// <summary>Why storage may not be used right now, or null (a direct move, a strongbox's window).</summary>
        private static string WhyNoDirectMove(Player player)
        {
            string why = null;
            if (player.IsDead || player.suicideInProgress)
                why = "Not while you are dying.";
            else if (player.IsBusy)
                why = "You are too busy right now - try it again in a moment.";
            else if (player.IsTrading)
                why = "Not while you are trading.";
            else if (player.PKTimerActive)
                why = "Not so soon after a fight with another player.";
            else if (player.Teleporting)
                why = "Wait until you have arrived.";
            return why;
        }

        /// <summary>One item between the player's packs and box N, in memory: the box is loaded (never set down), the item moves through
        /// the same container code a drag uses, both rows are saved. The account's open strongbox (a chest window) closes first, so no
        /// window misses the change. Refused - nothing moved - when the item is gone, the box or the packs are full, or an attuned item
        /// would leave the player's own Personal box. The caller has checked DirectGapOk.</summary>
        private static void DirectMove(Player player, uint guid, bool take, bool bound, int number)
        {
            if (!DirectMoveAllowed(player))
                return;
            if (take && PackWithRoom(player) == 0)
            {
                WireRefuse(player, "Your packs are full - make room first.");
                return;
            }
            var accountId = player.Account.AccountId;
            lock (Sync)
            {
                if (OpenByAccount.TryGetValue(accountId, out var open) && OpenElsewhere(player, open, out var other))
                {
                    WireRefuse(player, other);
                    return;
                }
                if (!WireMoving.Add(accountId))
                {
                    WireRefuse(player, "One move at a time - a moment.");
                    return;
                }
            }
            void Done()
            {
                lock (Sync)
                    WireMoving.Remove(accountId);
            }

            try
            {
                VaultPage mineOpen;
                lock (Sync)
                    OpenByAccount.TryGetValue(accountId, out mineOpen);
                if (mineOpen != null)
                    ClosePage(mineOpen, player);
            }
            catch (Exception e)
            {
                log.Error($"[VAULT] direct move for {player.Name}: closing the open box failed: {e}");
                Done();
                WireRefuse(player, "That move could not be done - nothing was moved.");
                return;
            }

            var kind = bound ? PageKind.Attuned : PageKind.Account;
            LookupPage(player, kind, number, failed: Done, then: (pageId, biota) =>
            {
                try
                {
                    if (Gone(player))
                    {
                        Done();
                        return;
                    }
                    if (take && !pageId.HasValue)
                    {
                        Done();
                        WireRefuse(player, "That item is not in your storage any more.");
                        return;
                    }
                    var page = ResolvePage(player, kind, accountId, number, pageId, biota);   // a put may make the free first box
                    if (page == null)
                    {
                        Done();
                        WireRefuse(player, "That strongbox cannot be used - nothing was moved.", say: false);   // ResolvePage said why in chat
                        return;
                    }
                    lock (Sync)
                        KeepLoadedLocked(page);   // loaded for the move: kept in memory from now, the sweep lets it go later
                    WaitThenDirect(player, guid, take, page, Time.GetUnixTime() + 30, Done);
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] direct move for {player.Name} failed before the move: {e}");
                    Done();
                    WireRefuse(player, "That move could not be done - nothing was moved.");
                }
            });
        }

        private static void WaitThenDirect(Player player, uint guid, bool take, VaultPage page, double deadline, Action done)
        {
            var waiting = false;
            try
            {
                if (Gone(player) || player.CurrentLandblock == null)
                    return;
                if (!IsLiveCopy(page))
                {
                    WireRefuse(player, "Your strongbox was put away meanwhile - nothing was moved. Try it again.");
                    return;
                }
                if (!page.InventoryLoaded)
                {
                    if (Time.GetUnixTime() > deadline)
                    {
                        ForgetUnloaded(page);
                        WireRefuse(player, "Your strongbox took too long to load - nothing was moved.");
                        return;
                    }
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(0.25);
                    chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () => WaitThenDirect(player, guid, take, page, deadline, done));
                    chain.EnqueueChain();
                    waiting = true;
                    return;
                }
                // checked again now: the setting, a fight or a trade may have come while the box loaded
                if (!ServerConfig.vault_enabled.Value)
                {
                    WireRefuse(player, "Storage is closed right now - nothing was moved.");
                    return;
                }
                if (IsSorting(player.Account.AccountId))
                {
                    WireRefuse(player, "Your strongboxes are being sorted - try it again when they are done.");
                    return;
                }
                if (!DirectMoveAllowed(player))
                    return;
                if (IsOpenPage(page))
                {
                    WireRefuse(player, "Close the open strongbox first, then try it again.");
                    return;
                }
                // the mover is the box's viewer for the move: the audit line names them and the plugin gets its change notice (LogMove)
                var viewer = page.Viewer;
                page.Viewer = player.Guid.Full;
                try
                {
                    if (take)
                        DirectTake(player, guid, page);
                    else
                        DirectPut(player, guid, page);
                }
                finally
                {
                    page.Viewer = viewer;
                }
            }
            catch (Exception e)
            {
                log.Error($"[VAULT] direct move for {player.Name} failed: {e}");
                WireRefuse(player, "That move could not be done - please tell a GM if the item is missing.");
            }
            finally
            {
                if (!waiting)
                    done();
            }
        }

        /// <summary>Into the player's packs with what TryCreateInInventoryWithNetworking sends, without its "currency created" ledger
        /// line (this is a move, not new money). False: nothing changed.</summary>
        private static bool GiveToPacks(Player player, WorldObject item)
        {
            if (!player.TryAddToInventory(item, out var container))
                return false;
            player.Session.Network.EnqueueSend(new GameMessageCreateObject(item));
            player.Session.Network.EnqueueSend(
                new GameEventItemServerSaysContainId(player.Session, item, container),
                new GameMessagePrivateUpdatePropertyInt(player, PropertyInt.EncumbranceVal, player.EncumbranceVal ?? 0));
            if (item.WeenieType == WeenieType.Coin)
                player.UpdateCoinValue();
            return true;
        }

        /// <summary>/storage get: one item back into the packs.</summary>
        public static void GetItem(Player player, ItemRow row)
        {
            if (!CanUseVault(player, out var why))
                Say(player, why);
            else if (DirectGapOk(player))
                DirectMove(player, row.Guid, true, row.Page.Attuned, row.Page.Number);
        }

        private static void DirectTake(Player player, uint guid, VaultPage page)
        {
            if (TakeOut(player, guid, page, out var item) is string why)
                WireRefuse(player, why);
            else if (!WireSubscribed(player))   // /storage get without a plugin: nothing else on screen says it worked
                Say(player, $"{item.Name} is back in your packs.");
        }

        /// <summary>A stored item into the player's packs. Null = done, else why not (nothing moved). <paramref name="batch"/>: one of many, the
        /// caller writes them all (SaveItems, SaveChangedItems); it is in there as soon as it has moved.</summary>
        private static string TakeOut(Player player, uint guid, VaultPage page, out WorldObject item, List<WorldObject> batch = null)
        {
            var key = new ObjectGuid(guid);
            if (!page.Inventory.TryGetValue(key, out item))
                return $"That item is no longer in {PageName(page)}.";
            // only the website can ask for this one: in the game nobody opens another character's Personal Strongbox
            if (item.IsAttunedOrContainsAttuned && page.VaultCharacter is uint owner && owner != player.Guid.Full)
                return $"{item.Name} is attuned - only the character of this Personal Strongbox can take it.";
            if (PackWithRoom(player) == 0)
                return "Your packs are full - make room first.";
            if (!player.HasEnoughBurdenToAddToInventory(item))
                return $"You cannot carry {item.Name} - too much burden.";
            // the pickup checks of the drag path (Player_Inventory: CheckUniques, QuestRestriction)
            if (item.IsUniqueOrContainsUnique && !player.CheckUniques(item))
                return $"You cannot carry another {item.Name}.";
            if (item.QuestRestriction != null && !player.QuestManager.HasQuest(item.QuestRestriction))
                return $"{item.Name} needs a quest this character has not done.";
            var units = (long)(item.StackSize ?? 1);
            if (!page.TryRemoveFromInventory(key, out item))
                return $"{PageName(page)} would not let go of that item - nothing was moved.";
            if (!GiveToPacks(player, item))
            {
                if (!page.TryAddToInventory(item, page.Inventory.Count))
                    log.Error($"[VAULT] direct take for {player.Name}: {item.Name} 0x{guid:X8} could not go back into 0x{page.Biota.Id:X8} - its saved row still names it");
                return $"{item.Name} would not fit in your packs.";
            }

            // saved first: a log or an emote that throws must not leave the move unwritten (review 12-11)
            if (batch != null)
            {
                batch.Add(item);
            }
            else
            {
                SaveItem(item);
                SaveChangedItems(page, 20);
            }
            PyrealLedger.OnItemMoved(player, item, units, page, player);
            ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(player, item);
            try { TransferLogger.LogChestWithdrawal(player, item, page); }
            catch (Exception e) { log.Error($"[VAULT] transfer log (direct take) for {player.Name} failed: {e.Message}"); }

            item.EmoteManager.OnPickup(player);
            item.NotifyOfEvent(RegenerationType.PickUp);
            return null;
        }

        private static void DirectPut(Player player, uint guid, VaultPage page)
        {
            if (PutIn(player, guid, page, out _) is string why)
                WireRefuse(player, why);
        }

        /// <summary>An item the player carries into a strongbox, else as TakeOut.</summary>
        private static string PutIn(Player player, uint guid, VaultPage page, out WorldObject item, List<WorldObject> batch = null)
        {
            item = player.FindObject(guid, Player.SearchLocations.MyInventory, out _, out _, out var wielded);
            if (item == null || wielded)
                return "You are not carrying that item (worn items have to come off first).";
            if (item is Container || item.UseBackpackSlot)
                return WhyNotPack(item) + ".";
            if (item.Stuck || !item.Guid.IsDynamic())
                return $"{item.Name} cannot be stored.";
            if (WhyNotStored(item) is string excluded)
                return $"{excluded}.";
            if (item.IsAttunedOrContainsAttuned && !(page.IsAttunedPage && page.VaultCharacter == player.Guid.Full))
                return $"{item.Name} is attuned - it can only go in its own character's Personal Strongbox.";
            if (page.Inventory.Count >= VaultPage.PageItems)
                return $"{PageName(page)} is full.";
            var units = (long)(item.StackSize ?? 1);
            // GiveItem: the client drops the item from its packs; encumbrance and coin value are updated there. deferSave: the row is
            // written once, naming the strongbox (or the packs again) - never a row naming nothing
            if (!player.TryRemoveFromInventoryWithNetworking(item.Guid, out item, Player.RemoveFromInventoryAction.GiveItem, deferSave: true))
                return $"{item?.Name ?? "That item"} could not be taken out of your packs - nothing was moved.";
            if (!page.TryAddToInventory(item, page.Inventory.Count))
            {
                // never lost: straight back into the packs (its row still names them)
                if (!GiveToPacks(player, item))
                    log.Error($"[VAULT] direct put for {player.Name}: {item.Name} 0x{guid:X8} could not go back into the packs - its saved row still names them, check it");
                return $"{PageName(page)} would not take {item.Name}.";
            }
            // written whatever the item's save flag says: a flag the player's batch save left on it, now that it has left the packs, would
            // stop every later save, and its row would go on naming the packs (review 12-11). Then the box and whatever is still unwritten.
            if (batch != null)
            {
                batch.Add(item);
            }
            else
            {
                SaveItem(item);
                SaveChangedItems(page, 20);
            }
            PyrealLedger.OnItemMoved(player, item, units, player, page);
            ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(player, item);
            try { TransferLogger.LogChestDeposit(player, item, page); }
            catch (Exception e) { log.Error($"[VAULT] transfer log (direct put) for {player.Name} failed: {e.Message}"); }
            return null;
        }
    }
}
