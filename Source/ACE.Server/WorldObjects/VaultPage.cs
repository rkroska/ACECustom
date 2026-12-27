using System;
using System.Collections.Generic;
using System.Linq;
using ACE.Entity;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// Account Vault (owner 2026-10-28): one page of a player's vault - a strongbox of 250 items that lives in the shard and is never
    /// placed in the world: its owner opens it from the storage slot in their packs (VaultManager.Slot). An account page (VaultAccount)
    /// holds any character's items of that account except attuned ones; an attuned page (VaultCharacter) holds one character's items,
    /// attuned included. A page is never destroyed.
    /// </summary>
    public class VaultPage : Storage
    {
        public const int PageItems = 250;   // owner 12-13 (was 100); ItemCapacity is one byte: 255 is the most. The client is told "no limit" (VaultManager.Slot)

        /// <summary>A new page, taking its values from the Vault Page weenie.</summary>
        public VaultPage(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
            VaultManager.Track(this);
        }

        /// <summary>A page restored from the database.</summary>
        public VaultPage(Biota biota) : base(biota)
        {
            SetEphemeralValues();
            VaultManager.Track(this);
        }

        private void SetEphemeralValues()
        {
            ItemCapacity = PageItems;
            ContainerCapacity = 0;
            TimeToRot = -1;   // never rots: a rotted page was destroyed WITH its items (2026-10-28 TEST, when pages stood in the world)
        }

        public long? VaultAccount
        {
            get => GetProperty(PropertyInt64.VaultAccount);
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.VaultAccount); else SetProperty(PropertyInt64.VaultAccount, value.Value); }
        }

        public uint? VaultCharacter
        {
            get => GetProperty(PropertyInstanceId.VaultCharacter);
            set { if (!value.HasValue) RemoveProperty(PropertyInstanceId.VaultCharacter); else SetProperty(PropertyInstanceId.VaultCharacter, value.Value); }
        }

        public int VaultPageNumber
        {
            get => GetProperty(PropertyInt.VaultPageNumber) ?? 0;
            set => SetProperty(PropertyInt.VaultPageNumber, value);
        }

        public bool IsAttunedPage => (VaultCharacter ?? 0) != 0;

        /// <summary>The player who asked for this page while its items are still loading.</summary>
        public Player PendingViewer;

        /// <summary>The player whose client shows this page in its loot window (Player.OpenStrongbox is this page).</summary>
        public Player ShownTo;

        /// <summary>Counts its openings: what was started for an earlier one ends (VaultManager.WatchBox).</summary>
        public int Opened;

        /// <summary>What a Plain client (VaultManager.StorageSlot) was told this open strongbox is: a chest in the world. Null = not that client.</summary>
        public Container Chest;

        /// <summary>The first item a Plain client's loot window shows (VaultManager.ShowPart).</summary>
        public int ShownFrom;

        /// <summary>Whether this player may use this page at all (its account / its character).</summary>
        public bool BelongsTo(Player player)
        {
            if (IsAttunedPage)
                return VaultCharacter == player.Guid.Full;

            return VaultAccount == player.Account?.AccountId;
        }

        /// <summary>Attuned items may go only into the depositing character's own attuned page.</summary>
        public bool AcceptsAttunedFrom(Player player) => IsAttunedPage && VaultCharacter == player.Guid.Full && Viewer == player.Guid.Full;

        public override ActivationResult CheckUseRequirements(WorldObject activator)
        {
            return new ActivationResult(false);   // opened by VaultManager only (a use of its icon in the storage slot)
        }

        protected override void OnInitialInventoryLoadCompleted()
        {
            base.OnInitialInventoryLoadCompleted();

            VaultManager.OnPageLoaded(this);
        }

        /// <summary>A plugin's move from one strongbox to another: no save and no log line here, the mover does both.</summary>
        public bool BulkMove;

        /// <summary>/storage sort: these items, in this order, are what is in the strongbox now. An item that was in another one changes its
        /// container to this one directly (it never names none), and only what changed is touched. The sort gives every strongbox its
        /// new contents in one go - between two calls an item can be missing from, or still be listed in, the other one.</summary>
        public void SetContentsForSort(List<WorldObject> items)
        {
            Inventory.Clear();
            for (var slot = 0; slot < items.Count; slot++)
            {
                var item = items[slot];
                if (item.Container is VaultPage from && from != this)
                {
                    from.EncumbranceVal -= item.EncumbranceVal ?? 0;
                    from.Value -= item.Value ?? 0;
                    EncumbranceVal += item.EncumbranceVal ?? 0;
                    Value += item.Value ?? 0;
                    item.OwnerId = Guid.Full;
                    item.ContainerId = Biota.Id;
                    item.Container = this;
                }
                if (item.PlacementPosition != slot)
                    item.PlacementPosition = slot;
                Inventory[item.Guid] = item;
            }
        }

        /// <summary>The same items in another order, first to last.</summary>
        public void Rearrange(List<WorldObject> items)
        {
            for (var slot = 0; slot < items.Count; slot++)
            {
                items[slot].PlacementPosition ??= 0;
                if (items[slot].PlacementPosition != slot)
                    ShiftPlace(items[slot], slot - items[slot].PlacementPosition.Value);
            }
        }

        // the items' places, written for the whole strongbox at once (VaultManager.PlacesChanged)
        internal bool PlacesUnsaved, PlacesTimer;
        internal int PlacesSaving;

        /// <summary>Its place alone does not make an item "changed": that would save up to 249 items for every one taken.</summary>
        protected override void ShiftPlace(WorldObject item, int by)
        {
            var changed = item.ChangesDetected;
            base.ShiftPlace(item, by);
            item.ChangesDetected = changed;
            VaultManager.PlacesChanged(this);
        }

        protected override void OnAddItem(WorldObject addedItem)
        {
            if (BulkMove)
                return;
            base.OnAddItem(addedItem);
            VaultManager.LogMove(this, addedItem, true);
            if (ShownFrom > 0 && addedItem.PlacementPosition >= ShownFrom + VaultManager.PartItems)   // put behind the last one shown: it is to be seen
                ShownFrom = addedItem.PlacementPosition.Value - VaultManager.PartItems + 1;

            // An item that arrives with changes nobody writes: a stack SPLIT into the strongbox (the split saves only the stack it took
            // from; the new one waited for the box to close, and a crash before that lost it - review 12-11). Saved on the world queue
            // once the move is done: a split that rolls back has taken the new stack out again by then, and a whole item the move saved
            // itself has nothing left to write (review 12-10)
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
            {
                if (addedItem.Container == this && !addedItem.IsDestroyed && addedItem.ChangesDetected && !addedItem.SaveInProgress)
                    addedItem.SaveBiotaToDatabase();
                if (ShownFrom > 0)   // the client was told its place in the strongbox, not in the part it shows
                    VaultManager.ShowPart(this);
            }));
        }

        protected override void OnRemoveItem(WorldObject removedItem)
        {
            if (BulkMove)
                return;
            base.OnRemoveItem(removedItem);
            VaultManager.LogMove(this, removedItem, false);
        }

        /// <summary>A page is never destroyed: Destroy() deletes its row and every item on it and recycles the guid. Anything that tries
        /// (rot, a landblock clean-up, a GM tool) is refused and logged, and the page is put away instead.</summary>
        public override void Destroy(bool raiseNotifyOfDestructionEvent = true, bool fromLandblockUnload = false, bool enqueueDatabaseRemove = true)
        {
            VaultManager.RefuseDestroy(this, fromLandblockUnload);
        }

        public override void FinishClose(Player player)
        {
            base.FinishClose(player);   // the client closes its loot window

            VaultManager.OnPageClosed(this, player);
        }
    }
}
