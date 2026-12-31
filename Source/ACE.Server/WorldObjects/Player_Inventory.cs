using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;

using ACE.Database;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Network;
using ACE.Server.WorldObjects.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        /// <summary>
        /// Returns all inventory, side slot items, items in side containers, and all wielded items.
        /// </summary>
        public List<WorldObject> GetAllPossessions()
        {
            var results = new List<WorldObject>();

            results.AddRange(Inventory.Values);

            foreach (var item in Inventory.Values)
            {
                if (item is Container container)
                    results.AddRange(container.Inventory.Values);
            }

            results.AddRange(EquippedObjects.Values.Distinct());

            return results;
        }

        public int GetEncumbranceCapacity()
        {
            var strength = Attributes[PropertyAttribute.Strength].Current;

            return (int)((150 * strength) + (AugmentationIncreasedCarryingCapacity * 30 * strength));
        }

        public bool HasEnoughBurdenToAddToInventory(WorldObject worldObject)
        {
            // We can still pick up null items, for some reason, we have the conditional for that
            return (EncumbranceVal + (worldObject.EncumbranceVal ?? 0) <= (GetEncumbranceCapacity() * 3));
        }

        public bool HasEnoughBurdenToAddToInventory(int totalEncumbranceToCheck)
        {
            return (EncumbranceVal + totalEncumbranceToCheck <= (GetEncumbranceCapacity() * 3));
        }

        public int GetAvailableBurden()
        {
            return (GetEncumbranceCapacity() * 3) - EncumbranceVal ?? 0;
        }

        public bool HasEnoughBurdenToAddToInventory(List<WorldObject> worldObjects)
        {
            var burdenTotal = 0;

            foreach (var worldObject in worldObjects)
                burdenTotal += worldObject.EncumbranceVal ?? 0;

            return (EncumbranceVal + burdenTotal <= (GetEncumbranceCapacity() * 3));
        }

        /// <summary>
        /// If enough burden is available, this will try to add (via create) an item to the main pack. If the main pack is full, it will try to add it to the first side pack with room.
        /// </summary>
        public bool TryCreateInInventoryWithNetworking(WorldObject item)
        {
            return TryCreateInInventoryWithNetworking(item, out _);
        }

        /// <summary>
        /// If enough burden is available, this will try to add (via create) an item to the main pack. If the main pack is full, it will try to add it to the first side pack with room.
        /// </summary>
        public bool TryCreateInInventoryWithNetworking(WorldObject item, out Container container)
        {
            // Block duplicate ability charms — only one charm per ability allowed in inventory
            if (item.IsAbilityCharm && item.CharmGrantsAbility.HasValue)
            {
                var abilityId = item.CharmGrantsAbility.Value;
                var existing = GetAllPossessionsDeep()
                    .FirstOrDefault(i => i.Guid != item.Guid && i.IsAbilityCharm && i.CharmGrantsAbility == abilityId && i.OwnerId != null && i.OwnerId != 0); // skip items removed by recipe but not yet GC'd

                if (existing != null)
                {
                    var article = (!string.IsNullOrEmpty(item.Name) && "aeiouAEIOU".Contains(item.Name[0])) ? "an" : "a";
                    Session.Network.EnqueueSend(new GameMessageSystemChat(
                        $"You already have {article} {item.Name} in your inventory. You may only carry one at a time.",
                        ChatMessageType.Broadcast));
                    container = null;
                    return false;
                }
            }

            // captured before the add, which can merge the item into an existing stack
            var ledgerWcid = item.WeenieClassId;
            var ledgerUnits = (long)(item.StackSize ?? 1);

            if (!TryAddToInventory(item, out container)) // We don't have enough burden available or no empty pack slot.
                return false;

            PyrealLedger.OnCurrencyItem(this, ledgerWcid, ledgerUnits, true);

            Session.Network.EnqueueSend(new GameMessageCreateObject(item));

            if (item is Container itemAsContainer)
            {
                Session.Network.EnqueueSend(new GameEventViewContents(Session, itemAsContainer));

                foreach (var obj in itemAsContainer.Inventory.Values)
                    Session.Network.EnqueueSend(new GameMessageCreateObject(obj, Adminvision, false));
            }

            Session.Network.EnqueueSend(
                new GameEventItemServerSaysContainId(Session, item, container),
                new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));
            VaultManager.KeepSlotLast(this, item, container);

            if (item.WeenieType == WeenieType.Coin || item.WeenieType == WeenieType.Container)
                UpdateCoinValue();

            item.SaveBiotaToDatabase();

            return true;
        }

        public bool TryConsumeFromInventoryWithNetworking(WorldObject item, int amount = int.MaxValue)
        {
            // ILT unlimited ability charms (IsAbilityCharm + UnlimitedUse) stay in inventory on normal
            // “consume” paths (casting, vendors, etc.). Recipe upgrades use RecipeManager.DestroyItem
            // to force-remove. Other UnlimitedUse items (infinite scarabs, ammo, etc.) are handled at
            // their call sites or here like vanilla ACE.
            if (item.IsAbilityCharm && item.UnlimitedUse)
                return true;

            var ledgerWcid = item.WeenieClassId;
            var ledgerUnits = Math.Min((long)amount, (long)(item.StackSize ?? 1));

            if (amount >= (item.StackSize ?? 1))
            {
                // the caller may have looked 'item' up before a wait: what the pack holds under that guid now must still be
                // the same object, or its stack size above was not the size of what is about to be removed
                if (!ReferenceEquals(GetInventoryItem(item.Guid), item))
                    return false;

                if (!TryRemoveFromInventory(item.Guid, out item))
                    return false;

                Session.Network.EnqueueSend(new GameMessageInventoryRemoveObject(item));

                item.Destroy();
            }
            else
            {
                var stack = FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out var stackFoundInContainer, out var stackRootOwner, out _);

                // the same rule as above: part of a stack is only taken from the object the caller passed
                if (stack == null || stackRootOwner == null || !ReferenceEquals(stack, item))
                    return false;

                if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))
                    return false;

                Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));
            }

            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

            if (item.WeenieType == WeenieType.Coin)
                UpdateCoinValue();

            PyrealLedger.OnCurrencyItem(this, ledgerWcid, ledgerUnits, false);

            return true;
        }

        public bool TryConsumeFromInventoryWithNetworking(uint wcid, int amount = int.MaxValue)
        {
            var items = GetInventoryItemsOfWCID(wcid);
            //items = items.OrderBy(o => o.Value).ToList();

            var leftReq = amount;
            foreach (var item in items)
            {
                var removeNum = Math.Min(leftReq, item.StackSize ?? 1);
                if (!TryConsumeFromInventoryWithNetworking(item, removeNum))
                    return false;

                leftReq -= removeNum;
                if (leftReq <= 0)
                    break;
            }
            return true;
        }

        private void DeepSave(WorldObject item)
        {
            DeepSave([item], this.Guid.ToString() + " : DeepSave : " + item.Guid.ToString(), soldItems: false);
        }

        private static long deepSaveSellSequence;

        /// <summary>
        /// Saves items that were just sold to a vendor, one queue task per chunk instead of one per item.<para />
        /// Must be called before the vendor queues the database removal for these items, so this save runs first.
        /// </summary>
        private void DeepSaveSoldItems(List<WorldObject> items)
        {
            // SaveBiotasInParallel has no parallelism cap, so bound how many connections one task can open
            const int chunkSize = 32;

            for (var i = 0; i < items.Count; i += chunkSize)
            {
                var chunk = items.GetRange(i, Math.Min(chunkSize, items.Count - i));

                // Unique per call, since UniqueQueue replaces a pending task that shares a key (see DeepSave below)
                DeepSave(chunk, $"{Guid} : DeepSaveSell : {Interlocked.Increment(ref deepSaveSellSequence)}", soldItems: true);
            }
        }

        private void DeepSave(IReadOnlyList<WorldObject> items, string sourceTrace, bool soldItems)
        {
            var biotas = new Collection<(Biota biota, ReaderWriterLockSlim rwLock)>();

            // Every object whose flags this save is responsible for, captured NOW. The callback
            // clears flags on this set AND on whatever the container holds when the save completes,
            // because each side misses a case the other covers: a sub-item that leaves the container
            // in flight is only in the captured set, and a sub-item with no changes to write (so not
            // in biotas) that a player batch save left SaveInProgress is only found by walking the
            // container.
            var savedObjects = new List<WorldObject>(items.Count);

            // Ownership: DeepSave never SETS SaveInProgress, so every flag it clears was set by some
            // other save. A flag set BEFORE this enqueue belongs to a save that is already ahead of us
            // in the single-threaded queue (or was orphaned by one) - safe to clear once ours completes.
            // A flag set AFTER this enqueue belongs to a newer save still in flight; clearing it would
            // hand the object to a third save early. SaveBiotaToDatabase stamps a monotonic SaveToken
            // together with SaveInProgress; the counter's value now is the cutoff (see
            // WorldObject_Database.cs for why a token and not a timestamp).
            var enqueuedToken = CurrentSaveToken;

            foreach (var item in items)
            {
                savedObjects.Add(item);

                if (item.ChangesDetected)
                    biotas.Add((item.Biota, item.BiotaDatabaseLock));

                // if the player is dropping a container to the landblock,
                // we must ensure any items within the container also have the correct properties
                if (item is Container container)
                {
                    foreach (var subItem in container.Inventory.Values)
                    {
                        savedObjects.Add(subItem);

                        if (subItem.ChangesDetected)
                            biotas.Add((subItem.Biota, subItem.BiotaDatabaseLock));
                    }
                }
            }

            // Always enqueue, even with nothing to write: the callback below is the only thing that
            // clears a SaveInProgress a player batch save may have left on an item that has since
            // left the player's inventory - the batch callback only touches current possessions.

            // The sourceTrace becomes the UniqueQueue key ("SaveBiotasInParallel " + trace), and
            // UniqueQueue REPLACES a pending entry that shares a key - the earlier task and its
            // callback never run. A bare player guid was the same key SavePlayerToDatabase uses, so:
            //   - a DeepSave replacing a pending batch save dropped every batched write, and left
            //     SaveInProgress stranded true on the player (which blocks login) and its possessions;
            //   - a later enqueue replacing a pending DeepSave meant the dropped item's new ContainerId
            //     was never written - log out and back in before the landblock saved and the item
            //     loaded back into the player's inventory.
            // Keyed per player AND per item so neither can happen. Player_Trade.cs already uses a
            // composite key for the same reason.
            DatabaseManager.Shard.SaveBiotasInParallel(biotas, result =>
            {
                // Clear the flags on the world thread, matching the other SaveBiotasInParallel callers.
                var clearFlagsAction = new ActionChain();
                clearFlagsAction.AddAction(WorldManager.ActionQueue, ActionType.PlayerInventory_DeepSaveCallback, () =>
                {
                    void ClearIfOurs(WorldObject wo)
                    {
                        if (wo.IsDestroyed || !wo.SaveInProgress)
                            return;
                        if (!SaveFlagOwnedAtOrBefore(wo.SaveToken, enqueuedToken))
                            return;   // a newer save owns this flag; its own callback clears it

                        wo.SaveInProgress = false;
                        wo.SaveStartTime = DateTime.MinValue; // Reset for next save
                    }

                    foreach (var wo in savedObjects)
                        ClearIfOurs(wo);

                    foreach (var item in items)
                    {
                        if (item is Container savedContainer)
                        {
                            foreach (var subItem in savedContainer.Inventory.Values)
                                ClearIfOurs(subItem);
                        }
                    }

                    if (!result)
                    {
                        if (soldItems)
                        {
                            // Sold items have no next batch save. The vendor's queued remove still deletes these rows,
                            // but if that fails too, a row may still name this player as its container.
                            log.Error($"[SAVE] DeepSave failed for {Name} - {items.Count} sold item(s) ({string.Join(", ", items.Select(i => $"{i.Name} (0x{i.Guid})"))}), {biotas.Count} biota(s) may not have been written before the vendor remove");
                        }
                        else
                        {
                            // ChangesDetected is deliberately left alone here, so a failed write is picked up
                            // by the next landblock or player batch save rather than lost.
                            log.Warn($"[SAVE] DeepSave failed for {Name} - {items[0].Name} (0x{items[0].Guid}), {biotas.Count} biota(s) will be retried by the next batch save");
                        }
                    }
                });
                clearFlagsAction.EnqueueChain();
            }, sourceTrace);
        }

        public enum RemoveFromInventoryAction
        {
            None,

            ToWieldedSlot,

            DropItem,
            GiveItem,
            TradeItem,
            SellItem,

            ToCorpseOnDeath,

            ConsumeItem,
            SpendItem
        }

        public bool TryRemoveFromInventoryWithNetworking(uint objectGuid, out WorldObject item, RemoveFromInventoryAction removeFromInventoryAction)
        {
            return TryRemoveFromInventoryWithNetworking(new ObjectGuid(objectGuid), out item, removeFromInventoryAction); // todo fix
        }

        /// <summary>
        /// Removes the item from inventory with networking.
        /// </summary>
        /// <param name="objectGuid"></param>
        /// <param name="item"></param>
        /// <param name="removeFromInventoryAction"></param>
        /// <param name="deferSave">Set to true if the removal should not be saved in this function call. Mainly for use when the item is about to be saved elsewhere.</param>
        /// <param name="sendEncumbranceUpdate">Set to false when removing many items, and send the final EncumbranceVal once afterwards.</param>
        /// <returns></returns>
        public bool TryRemoveFromInventoryWithNetworking(ObjectGuid objectGuid, out WorldObject item, RemoveFromInventoryAction removeFromInventoryAction, bool deferSave = false, bool sendEncumbranceUpdate = true)
        {
            if (!TryRemoveFromInventory(objectGuid, out item))
                return false;

            if (removeFromInventoryAction != RemoveFromInventoryAction.SellItem && removeFromInventoryAction != RemoveFromInventoryAction.GiveItem)
                Session.Network.EnqueueSend(new GameMessagePublicUpdateInstanceID(item, PropertyInstanceId.Container, ObjectGuid.Invalid));

            if (removeFromInventoryAction == RemoveFromInventoryAction.GiveItem || removeFromInventoryAction == RemoveFromInventoryAction.SpendItem || removeFromInventoryAction == RemoveFromInventoryAction.ToCorpseOnDeath)
                Session.Network.EnqueueSend(new GameMessageInventoryRemoveObject(item));

            if (Session.AccessLevel >= AccessLevel.Admin)
            {
                if (removeFromInventoryAction == RemoveFromInventoryAction.DropItem)
                    PlayerManager.BroadcastToAuditChannel(this, $"Admin {Name} dropped {item.Name} ({item.Guid}) at {Location?.ToString() ?? "Unknown Location"}.");
            }

            if (removeFromInventoryAction != RemoveFromInventoryAction.ToWieldedSlot)
            {
                // The item has gone off-player, so we must do some additional work

                if (sendEncumbranceUpdate)
                    Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                if (item.WeenieType == WeenieType.Coin || item.WeenieType == WeenieType.Container)
                    UpdateCoinValue();

                // We must update the database with the latest ContainerId and WielderId properties.
                // If we don't, the player can drop the item, log out, and log back in. If the landblock hasn't queued a database save in that time,
                // the player will end up loading with this object in their inventory even though the landblock is the true owner. This is because
                // when we load player inventory, the database still has the record that shows this player as the ContainerId for the item.
                if (!deferSave) DeepSave(item);
            }

            if (removeFromInventoryAction == RemoveFromInventoryAction.ConsumeItem || removeFromInventoryAction == RemoveFromInventoryAction.TradeItem)
            {
                Session.Network.EnqueueSend(new GameMessageDeleteObject(item));
            }

            return true;
        }

        public void TryShuffleStance(EquipMask wieldedLocation)
        {
            //Console.WriteLine($"{Name}.TryStanceShuffle({wieldedLocation})");

            // do the appropriate combat stance shuffling, based on the item types
            // todo: instead of switching the weapon immediately, the weapon should be swapped in the middle of the animation chain

            if (CombatMode != CombatMode.NonCombat && CombatMode != CombatMode.Undef)
            {
                switch (wieldedLocation)
                {
                    case EquipMask.MissileWeapon:

                        HandleActionChangeCombatMode(CombatMode.Missile);
                        break;

                    case EquipMask.Held:
                        HandleActionChangeCombatMode(CombatMode.Magic);
                        break;

                    default:
                        HandleActionChangeCombatMode(CombatMode.Melee);
                        break;
                }
            }
        }

        /// <summary>
        /// This will set the CurrentWieldedLocation property to wieldedLocation and the Wielder property to this guid and will add it to the EquippedObjects dictionary.<para />
        /// It will also increase the EncumbranceVal and Value.
        /// </summary>
        public bool TryEquipObjectWithNetworking(WorldObject item, EquipMask wieldedLocation)
        {
            if (!TryEquipObjectWithBroadcasting(item, wieldedLocation))
                return false;

            Session.Network.EnqueueSend(
                new GameMessagePublicUpdateInstanceID(item, PropertyInstanceId.Wielder, ObjectGuid.Invalid),
                new GameMessagePublicUpdatePropertyInt(item, PropertyInt.CurrentWieldedLocation, 0),
                new GameEventWieldItem(Session, item.Guid.Full, wieldedLocation),
                new GameMessageSound(Guid, Sound.WieldObject));

            // zone lock (2026-10-07): while the armor lock holds, every ZC piece moves the T10 Max Health share, rated or not
            if (item.GearMaxHealth != null
                || (ACE.Server.Managers.ZoneControl.ZoneControlManager.IsZcGear(item) && ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(this)))
                HandleMaxHealthUpdate();

            // T11+ gear lines on the character panel (display only)
            SyncZcGearDisplay();

            TryShuffleStance(wieldedLocation);

            // handle item spells
            if (item.ItemCurMana > 0)
                TryActivateSpells(item);

            // handle equipment sets
            if (item.HasItemSet)
                EquipItemFromSet(item);

            return true;
        }

        private bool TryActivateSpells(WorldObject item)
        {
            // check activation requirements
            var result = item.CheckUseRequirements(this);

            if (!result.Success)
            {
                if (result.Message != null)
                    Session.Network.EnqueueSend(result.Message);

                return false;
            }

            // handle special case
            if (item.ItemCurMana == 1)
            {
                item.ItemCurMana = 0;
                return false;
            }

            var isAffecting = true;     // ??

            foreach (var spell in item.Biota.GetKnownSpellsIds(BiotaDatabaseLock))
            {
                if (item.HasProcSpell((uint)spell))
                    continue;

                if (spell == item.SpellDID)
                    continue;

                var success = CreateItemSpell(item, (uint)spell);

                if (success)
                    isAffecting = true;
            }

            if (isAffecting)
            {
                item.OnSpellsActivated();
                item.ItemCurMana--;
            }

            return true;
        }

        public enum DequipObjectAction
        {
            None,

            DequipToPack,
            DequipToOffPlayerContainer,

            DropItem,
            GiveItem,
            TradeItem,
            SellItem,

            ToCorpseOnDeath,

            ConsumeItem
        }

        public bool TryDequipObjectWithNetworking(uint objectGuid, out WorldObject item, DequipObjectAction dequipObjectAction)
        {
            return TryDequipObjectWithNetworking(new ObjectGuid(objectGuid), out item, dequipObjectAction); // todo fix this
        }

        /// <summary>
        /// This will remove the Wielder and CurrentWieldedLocation properties on the item and will remove it from the EquippedObjects dictionary.<para />
        /// It does not add it to inventory as you could be unwielding to the ground or a chest.<para />
        /// It will also decrease the EncumbranceVal and Value.
        /// </summary>
        public bool TryDequipObjectWithNetworking(ObjectGuid objectGuid, out WorldObject item, DequipObjectAction dequipObjectAction, bool deferSave = false, bool sendEncumbranceUpdate = true)
        {
            if (!TryDequipObjectWithBroadcasting(objectGuid, out item, out var wieldedLocation, (dequipObjectAction == DequipObjectAction.DropItem)))
                return false;

            Session.Network.EnqueueSend(
                new GameMessagePublicUpdateInstanceID(item, PropertyInstanceId.Wielder, ObjectGuid.Invalid),
                new GameMessagePublicUpdatePropertyInt(item, PropertyInt.CurrentWieldedLocation, 0),
                new GameMessagePickupEvent(item),
                new GameMessageSound(Guid, Sound.UnwieldObject));

            if (Session.AccessLevel >= AccessLevel.Admin && dequipObjectAction == DequipObjectAction.DropItem)
                PlayerManager.BroadcastToAuditChannel(this, $"Admin {Name} dropped {item.Name} ({item.Guid}) from equipped at {Location?.ToString() ?? "Unknown Location"}.");


            // handle equipment sets
            if (item.HasItemSet)
                DequipItemFromSet(item);

            // zone lock (2026-10-07): while the armor lock holds, every ZC piece moves the T10 Max Health share, rated or not
            if (item.GearMaxHealth != null
                || (ACE.Server.Managers.ZoneControl.ZoneControlManager.IsZcGear(item) && ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(this)))
                HandleMaxHealthUpdate();

            // any piece can lower a max vital (Endurance / Self from All Attributes, Fortify Vitals, Max Health Pct, Max Health):
            // cap the current values now rather than at the next regen tick, then fix the panel
            ClampVitalsToMax();
            SyncZcGearDisplay();

            if (dequipObjectAction == DequipObjectAction.ToCorpseOnDeath || dequipObjectAction == DequipObjectAction.TradeItem)
                Session.Network.EnqueueSend(new GameMessageDeleteObject(item));

            if (dequipObjectAction == DequipObjectAction.ConsumeItem)
            {
                Session.Network.EnqueueSend(new GameMessageDeleteObject(item));
                item.Destroy();
            }

            if (dequipObjectAction != DequipObjectAction.DequipToPack)
            {
                // The item has gone off-player, so we must do some additional work

                if (sendEncumbranceUpdate)
                    Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                // We must update the database with the latest ContainerId and WielderId properties.
                // If we don't, the player can drop the item, log out, and log back in. If the landblock hasn't queued a database save in that time,
                // the player will end up loading with this object in their inventory even though the landblock is the true owner. This is because
                // when we load player inventory, the database still has the record that shows this player as the ContainerId for the item.
                if (!deferSave)
                    DeepSave(item);
            }

            if (dequipObjectAction != DequipObjectAction.ToCorpseOnDeath)
            {
                // Universal Quiver charm: an emptied ammo slot in missile mode keeps firing from the charm, so no swap
                var quiverCovers = CombatMode == CombatMode.Missile && wieldedLocation == EquipMask.MissileAmmo
                    && GetQuiverVirtualAmmo(GetEquippedMissileLauncher()) != null;

                if (RequiresStanceSwap(wieldedLocation) && !quiverCovers)
                {
                    var newCombatMode = CombatMode.Melee;

                    if (CombatMode == CombatMode.Missile && wieldedLocation == EquipMask.MissileAmmo)
                        newCombatMode = CombatMode.NonCombat;

                    HandleActionChangeCombatMode(newCombatMode);
                }
            }

            return true;
        }

        /// <summary>
        /// Returns TRUE if unwielding an item from wieldedLocation
        /// should cause the player to switch to a new stance
        /// </summary>
        public bool RequiresStanceSwap(EquipMask wieldedLocation, bool checkMissile = true)
        {
            if (CombatMode == CombatMode.NonCombat)
                return false;

            switch (wieldedLocation)
            {
                case EquipMask.MeleeWeapon:
                case EquipMask.MissileWeapon:
                case EquipMask.Held:
                case EquipMask.Shield:
                case EquipMask.TwoHanded:
                    return true;
            }

            if (checkMissile && CombatMode == CombatMode.Missile && wieldedLocation == EquipMask.MissileAmmo)
                return true;

            return false;
        }


        // =====================================
        // Helper Functions - Inventory Movement
        // =====================================

        [Flags]
        public enum SearchLocations
        {
            None                = 0x00,
            MyInventory         = 0x01,
            MyEquippedItems     = 0x02,
            Landblock           = 0x04,
            LastUsedContainer   = 0x08,
            WieldedByOther      = 0x10,
            TradedByOther       = 0x20,
            ObjectsKnownByMe    = 0x40,
            LastUsedHook        = 0x80,
            LocationsICanMove   = MyInventory | MyEquippedItems | Landblock | LastUsedContainer,
            Everywhere          = 0xFF
        }

        /// <summary>Account Vault: the strongbox open in this player's loot window (VaultManager.Slot). Found with
        /// SearchLocations.LastUsedContainer, as an opened chest is: the box itself has no owner, its items' owner is the box.</summary>
        public VaultPage OpenStrongbox;

        /// <summary>Account Vault: the storage slot this player's client was told about - not a pack of the player's.</summary>
        public VaultManager.StorageSlot StorageSlot;

        /// <summary>The plugin asked for StorageSlot.Plain - at login it may ask before the slot is there.</summary>
        internal bool PlainStorageSlot;

        /// <summary>Account Vault: this login's client is told of one more pack slot, for the storage slot (decided before SendSelf).</summary>
        public bool HasStorageSlot;

        /// <summary>The pack slots the client is told of: the player's own and the storage slot.</summary>
        public int ClientContainerCapacity => (ContainerCapacity ?? 0) + (HasStorageSlot ? 1 : 0);

        public WorldObject FindObject(uint objectGuid, SearchLocations searchLocations)
        {
            return FindObject(new ObjectGuid(objectGuid), searchLocations, out _, out _, out _);
        }

        public WorldObject FindObject(uint objectGuid, SearchLocations searchLocations, out Container foundInContainer, out Container rootOwner, out bool wasEquipped)
        {
            return FindObject(new ObjectGuid(objectGuid), searchLocations, out foundInContainer, out rootOwner, out wasEquipped); // todo Fix this so it's not creating a new ObjectGuid
        }

        public WorldObject FindObject(ObjectGuid objectGuid, SearchLocations searchLocations, out Container foundInContainer, out Container rootOwner, out bool wasEquipped)
        {
            WorldObject result;

            foundInContainer = null;
            rootOwner = null;
            wasEquipped = false;

            if (objectGuid == Guid) // Object we're looking for is us
            {
                rootOwner = this;
                return this;
            }

            if (searchLocations.HasFlag(SearchLocations.MyInventory))
            {
                result = GetInventoryItem(objectGuid, out foundInContainer);

                if (result != null)
                {
                    rootOwner = this;
                    return result;
                }
            }

            if (searchLocations.HasFlag(SearchLocations.MyEquippedItems))
            {
                result = GetEquippedItem(objectGuid);

                if (result != null)
                {
                    rootOwner = this;
                    wasEquipped = true;
                    return result;
                }
            }

            if (searchLocations.HasFlag(SearchLocations.Landblock))
            {
                result = CurrentLandblock?.GetObject(objectGuid, true, true);

                if (result != null)
                {
                    // Don't describe objects the player can't see
                    if (result.Visibility && !Adminvision)
                    {
                        if (result is Player hiddenPlayer)
                        {
                            if (ServerConfig.variation_interaction_diag_verbose.Value)
                                log.Warn($"[VariationInteraction] FindObject(Landblock): actor={Name}({Guid.Full:X8}) cannot use player={hiddenPlayer.Name}({hiddenPlayer.Guid.Full:X8}) — PropertyBool.Visibility (Adminvision={Adminvision}).");
                        }
                        return null;
                    }

                    return result;
                }
            }

            if (searchLocations.HasFlag(SearchLocations.LastUsedContainer))
            {
                if (OpenStrongbox is VaultPage strongbox && strongbox.IsOpen && strongbox.Viewer == Guid.Full && !IsDead && !suicideInProgress && CombatMode == CombatMode.NonCombat)
                {
                    if (objectGuid == strongbox.Guid)
                        return strongbox;

                    result = strongbox.GetInventoryItem(objectGuid, out foundInContainer);

                    if (result != null)
                    {
                        rootOwner = strongbox;
                        return result;
                    }
                }

                if (CurrentLandblock?.GetObject(LastOpenedContainerId) is Container lastOpenedContainer)
                {
                    if (lastOpenedContainer is Vendor lastUsedVendor)
                    {
                        if (lastUsedVendor.TryGetItemForSale(objectGuid, out result))
                        {
                            rootOwner = lastUsedVendor;
                            return result;
                        }
                    }
                    if (lastOpenedContainer.IsOpen && lastOpenedContainer.Viewer == Guid.Full)
                    {
                        result = lastOpenedContainer.GetInventoryItem(objectGuid, out foundInContainer);

                        if (result != null)
                        {
                            rootOwner = lastOpenedContainer;
                            return result;
                        }
                    }
                }
            }

            if (searchLocations.HasFlag(SearchLocations.WieldedByOther))
            {
                result = CurrentLandblock?.GetWieldedObject(objectGuid);

                if (result != null)
                {
                    rootOwner = result.Wielder as Container;
                    return result;
                }
            }

            if (searchLocations.HasFlag(SearchLocations.TradedByOther))
            {
                if (IsTrading && TradePartner != ObjectGuid.Invalid)
                {
                    if (CurrentLandblock?.GetObject(TradePartner) is Player currentTradePartner)
                    {
                        if (currentTradePartner.ItemsInTradeWindow.Contains(objectGuid))
                        {
                            result = currentTradePartner.GetEquippedItem(objectGuid) ?? currentTradePartner.GetInventoryItem(objectGuid);

                            if (result != null)
                                return result;
                        }
                    }
                }
            }

            if (searchLocations.HasFlag(SearchLocations.ObjectsKnownByMe))
            {
                result = GetKnownObjects().FirstOrDefault(o => o.Guid == objectGuid);

                if (result != null)
                {
                    // Don't describe objects the player can't see
                    if (result.Visibility && !Adminvision)
                        return null;

                    return result;
                }
            }

            if (searchLocations.HasFlag(SearchLocations.LastUsedHook))
            {
                if (CurrentLandblock?.GetObject(LasUsedHookId) is Hook lastUsedHook)
                {
                    result = lastUsedHook.GetInventoryItem(objectGuid, out foundInContainer);

                    if (result != null)
                    {
                        rootOwner = lastUsedHook;
                        return result;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// This would be used if you need to pickup something without a MoveTo action.
        /// It will broadcast the pickup motion and add a delay for the animation length
        /// </summary>
        private ActionChain StartPickupChain()
        {
            StopExistingMoveToChains();

            ActionChain pickupChain = new ActionChain();

            // start picking up item animation
            EnqueueBroadcast(new GameMessageUpdatePosition(this));

            var motion = new Motion(CurrentMotionState.Stance, MotionPickup);

            EnqueueBroadcastMotion(motion);

            // Wait for animation to progress
            var motionTable = DatManager.PortalDat.ReadFromDat<MotionTable>(MotionTableId);
            var pickupAnimationLength = motionTable.GetAnimationLength(CurrentMotionState.Stance, MotionPickup, MotionCommand.Ready);
            pickupChain.AddDelaySeconds(pickupAnimationLength);

            // counted as a delayed action until the caller's action, added to this chain next, runs (it lowers the count
            // first thing: DelayedActionRuns)
            DelayedActionQueued();

            return pickupChain;
        }

        /// <summary>The pickup under way is from or into the open strongbox: no motion was started, none is ended.</summary>
        private bool pickupWithoutMotion;

        private MotionCommand GetPickupMotion(WorldObject objectWereReachingToward)
        {
            pickupWithoutMotion = objectWereReachingToward is VaultPage strongbox && strongbox == OpenStrongbox;

            if (objectWereReachingToward.Location == null)
                return MotionCommand.Invalid;

            // hack for jump looting --

            // in retail, this bug was a result of actions running on motion callbacks,
            // when the motions exited the animation queue

            // since a 'crouch down' motion cannot be performed while jumping,
            // this crouch down motion exited the animation queue immediately

            // here we are just skipping the animation if the player is jumping
            if (IsJumping && ServerConfig.allow_jump_loot.Value)
                return MotionCommand.Invalid;

            MotionCommand pickupMotion;

            var item_location_z = objectWereReachingToward.Location.PositionZ;

            if (!(objectWereReachingToward is Corpse))
                item_location_z += objectWereReachingToward.Height * 0.5f;

            if (item_location_z >= Location.PositionZ + (Height * 0.90))
                pickupMotion = MotionCommand.Pickup20; // Reach up
            else if (item_location_z >= Location.PositionZ + (Height * 0.70))
                pickupMotion = MotionCommand.Pickup15; // Reach over and up just a little bit
            else if (item_location_z >= Location.PositionZ + (Height * 0.50))
                pickupMotion = MotionCommand.Pickup10; // Reach over and down just a little bit
            else if (item_location_z >= Location.PositionZ + (Height * 0.20))
                pickupMotion = MotionCommand.Pickup5; // Bend down a little bit
            else
                pickupMotion = MotionCommand.Pickup; // At foot height or lower

            return pickupMotion;
        }

        /// <summary>
        /// This would be used if your pickup action first requires a MoveTo action
        /// It will add a chain to broadcast the pickup motion and then add a delay for the animation length
        /// </summary>
        private ActionChain AddPickupChainToMoveToChain(MotionCommand pickupMotion)
        {
            if (pickupMotion == MotionCommand.Invalid)
                return new ActionChain();

            // start picking up item animation
            EnqueueBroadcast(new GameMessageUpdatePosition(this));

            var motion = new Motion(CurrentMotionState.Stance, pickupMotion);

            EnqueueBroadcastMotion(motion);

            // Wait for animation to progress
            var motionTable = DatManager.PortalDat.ReadFromDat<MotionTable>(MotionTableId);
            var pickupAnimationLength = motionTable.GetAnimationLength(CurrentMotionState.Stance, pickupMotion, MotionCommand.Ready);

            var pickupChain = new ActionChain();
            pickupChain.AddDelaySeconds(pickupAnimationLength);

            return pickupChain;
        }

        /// <summary>
        /// If you want to subtract from a stack, amount should be negative.
        /// </summary>
        private bool AdjustStack(WorldObject stack, int amount, Container container, Container rootContainer)
        {
            // a give or a drop lands after a walk or an animation, and the stack may have been merged into another one meanwhile: it is no more
            if (stack.IsDestroyed)
            {
                SendTransientError($"{stack.Name} is no longer there");
                return false;
            }

            // Account Vault: a give or a drop lands after a walk, and the stack may have been put into storage on the way
            if (stack.Container is VaultPage && stack.Container != container)
            {
                SendTransientError($"{stack.Name} is in your storage now");
                return false;
            }

            // the same for every caller that looked the stack up before a wait: what its owner holds under that guid now
            // must still be this object (a stack on the ground has no owner to ask)
            if (!StillHeldBy(stack, rootContainer))
            {
                SendTransientError($"{stack.Name} is no longer there");
                return false;
            }

            if (stack.StackSize + amount <= 0 || stack.StackSize + amount > stack.MaxStackSize)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to adjust stack by an invalid amount amount ({4}) 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name, amount);
                return false;
            }

            stack.StackSize += amount;
            stack.EncumbranceVal = (stack.StackUnitEncumbrance ?? 0) * (stack.StackSize ?? 1);
            stack.Value = (stack.StackUnitValue ?? 0) * (stack.StackSize ?? 1);

            if (container != null)
            {
                // We add to these values because amount will be negative if we're subtracting from a stack, so we want to add a negative number.
                container.EncumbranceVal += (stack.StackUnitEncumbrance ?? 0) * amount;
                container.Value += (stack.StackUnitValue ?? 0) * amount;
            }

            if (rootContainer != null && rootContainer != container)
            {
                rootContainer.EncumbranceVal += (stack.StackUnitEncumbrance ?? 0) * amount;
                rootContainer.Value += (stack.StackUnitValue ?? 0) * amount;
            }

            return true;
        }

        public PickupState PickupState { get; set; }
        public Action NextPickup { get; set; }

        public void StartPickup()
        {
            PickupState = PickupState.Start;
            IsBusy = true;
        }

        public void EnqueuePickupDone(MotionCommand pickupMotion)
        {
            PickupState = PickupState.Return;

            if (!pickupWithoutMotion)
            {
                var returnStance = new Motion(CurrentMotionState.Stance);
                EnqueueBroadcastMotion(returnStance);
            }

            var animTime = DatManager.PortalDat.ReadFromDat<MotionTable>(MotionTableId).GetAnimationLength(pickupMotion);

            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(animTime);
            actionChain.AddAction(this, ActionType.PlayerInventory_SetPickupDone, () =>
            {
                PickupState = PickupState.None;
                IsBusy = false;

                if (NextPickup != null)
                {
                    NextPickup();
                    NextPickup = null;
                }
            });
            actionChain.EnqueueChain();
        }

        private bool HandleActionPutItemInContainer_Verify(uint itemGuid, uint containerGuid, int placement,
            out Container itemRootOwner, out WorldObject item, out Container containerRootOwner, out Container container, out bool itemWasEquipped)
        {
            
            itemRootOwner = null;
            item = null;
            container = null;
            containerRootOwner = null;
            itemWasEquipped = false;

            if (suicideInProgress)
            {
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YoureTooBusy));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (IsBusy)
            {
                
                if (PickupState != PickupState.Return || NextPickup != null)
                {
                    Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YoureTooBusy));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                }
                else
                {
                    NextPickup = () => { if (!VaultManager.OverStorageWindow(this, itemGuid)) HandleActionPutItemInContainer(itemGuid, containerGuid, placement); };   // the same check as the first ask
                }

                return false;
            }

            // Account Vault: the storage slot and the strongboxes it lists are no items and no packs of the player's
            if (VaultManager.OnDrag(this, itemGuid, containerGuid, placement))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            //OnPutItemInContainer(itemGuid, containerGuid, placement);

            item = FindObject(itemGuid, SearchLocations.LocationsICanMove, out _, out itemRootOwner, out itemWasEquipped);
            container = FindObject(containerGuid, SearchLocations.MyInventory | SearchLocations.Landblock | SearchLocations.LastUsedContainer, out _, out containerRootOwner, out _) as Container;

            if (item == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Source item not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (!item.Guid.IsDynamic() || item is Creature || item.Stuck)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to move item 0x{2:X8}:{3}.", Guid.Full, Name, item.Guid.Full, item.Name);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (itemRootOwner != this && containerRootOwner == this && !HasEnoughBurdenToAddToInventory(item))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You are too encumbered to carry that!"));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (container == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Target container not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (container is Corpse)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You cannot put {item.Name} in that.")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            // Account Vault: money and the other excluded items stay out of it (a move within the same strongbox is fine)
            if (container is VaultPage && item.Container != container && VaultManager.WhyNotStored(item) is string excluded)
            {
                SendTransientError(excluded);
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (container is VaultPage && item.UseBackpackSlot)
            {
                SendTransientError(VaultManager.WhyNotPack(item));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (container is VaultPage loadingPage && !loadingPage.InventoryLoaded)   // Account Vault: its items are still on their way - its room is not known yet
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"{container.Name} is still loading - try again in a moment."));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }
            if (container is VaultPage fullPage && item.Container != fullPage && fullPage.Inventory.Count >= VaultPage.PageItems)   // the client is told "no limit" (VaultManager.Slot), so it cannot say this itself
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"{fullPage.Name} is full ({VaultPage.PageItems} items)."));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return false;
            }

            if (IsTrading && item.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.TradeItemBeingTraded));
                return false;
            }

            if (containerRootOwner != this) // Is our target on the landscape?
            {
                // Account Vault: attuned items may go into the character's own open Personal Strongbox, nowhere else - also not out of it
                if ((itemRootOwner == this || itemRootOwner is VaultPage) && item.IsAttunedOrContainsAttuned && !(container is VaultPage attunedPage && attunedPage.AcceptsAttunedFrom(this)))
                {
                    if (container is VaultPage)
                        SendTransientError($"{item.Name} is attuned - it only goes in your Personal Strongbox");
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.AttunedItem));
                    return false;
                }

                if (containerRootOwner != null && !containerRootOwner.IsOpen)
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.TheContainerIsClosed));
                    return false;
                }
            }

            if (containerRootOwner is Corpse corpse)
            {
                if (!corpse.IsMonster)
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.Dead));
                    return false;
                }
            }

            if (container is Hook hook)
            {
                if (ServerConfig.house_hook_limit.Value)
                {
                    if (hook.House.HouseMaxHooksUsable != -1 && hook.House.HouseCurrentHooksUsable <= 0)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.YouHaveUsedAllTheHooks));
                        return false;
                    }
                }

                if (ServerConfig.house_hookgroup_limit.Value)
                {
                    var itemHookGroup = item.HookGroup ?? HookGroupType.Undef;
                    var houseHookGroupMax = hook.House.GetHookGroupMaxCount(itemHookGroup);
                    var houseHookGroupCurrent = hook.House.GetHookGroupCurrentCount(itemHookGroup);
                    if (houseHookGroupMax != -1 && houseHookGroupCurrent >= houseHookGroupMax)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                        Session.Player.SendWeenieErrorWithString(WeenieErrorWithString.MaxNumberOf_Hooked, itemHookGroup.ToSentence());
                        return false;
                    }
                }
            }

            if (item is Container)
            {
                // Blocking all attempts to put containers in things that aren't Players and Storage. This may not be retail, but at this time appears to be best catch all solution to Quest stamp bypass issue.
                if (container is not Player && container is not Storage)
                {
                    //Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You cannot put {item.Name} in that.")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                    return false;
                }
            }

            //if (container is Storage storage)
            //{
            //    if (!storage.IsOpen || storage.Viewer != Guid.Full)
            //    {
            //        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.TheContainerIsClosed));
            //        return false;
            //    }
            //}

            //if (container is Chest chest)
            //{
            //    if (!chest.IsOpen || chest.Viewer != Guid.Full)
            //    {
            //        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.TheContainerIsClosed));
            //        return false;
            //    }
            //}

            if (containerRootOwner == null) // container is on landscape, so you must have it open
            {
                if (!container.IsOpen || container.Viewer != Guid.Full)
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.TheContainerIsClosed));
                    return false;
                }
            }

            return true;
        }

        // =========================================
        // Game Action Handlers - Inventory Movement 
        // =========================================

        /// <summary>
        /// This method processes the Game Action (F7B1) Put Item In Container (0x0019)
        /// This is raised when we:
        /// - move an item around in our inventory.
        /// - dequip an item.
        /// - Pickup an item off of the landblock or a container on the landblock
        /// - Put an item into a container on the landblock
        /// - Move an item between containers on a landblock
        /// </summary>
        public void HandleActionPutItemInContainer(uint itemGuid, uint containerGuid, int placement = 0)
        {
            //Console.WriteLine($"{Name}.HandleActionPutItemInContainer({itemGuid:X8}, {containerGuid:X8}, {placement})");
            
            if (!IsBusy)   // else it waits as it was asked (NextPickup), and the pack is picked then
                containerGuid = VaultManager.LootPack(this, itemGuid, containerGuid, ref placement);   // Account Vault

            if (!HandleActionPutItemInContainer_Verify(itemGuid, containerGuid, placement,
                out Container itemRootOwner, out WorldObject item, out Container containerRootOwner, out Container container, out bool itemWasEquipped))
            {
                return;
            }
            

            if ((itemRootOwner == this && containerRootOwner != this) || (itemRootOwner != this && containerRootOwner == this)) // Movement is between the player and the world
            {
                if (itemRootOwner is Vendor)
                {
                    Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.NotAllTheItemsAreAvailable));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                    return;
                }

                var itemAsContainer = item as Container;

                // Checking to see if item to pick is an container itself and IsOpen
                if (itemAsContainer != null && !VerifyContainerOpenStatus(itemAsContainer, item))
                    return;

                WorldObject moveToTarget;
                if (itemRootOwner == this)
                    moveToTarget = containerRootOwner ?? container; // Movement is from player
                else
                    moveToTarget = itemRootOwner ?? item; // Movement is too player

                CreateMoveToChain(moveToTarget, (success) =>
                {
                    if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to pick up the item
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    if (!success)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    // Was this item picked up by someone else?
                    if (itemRootOwner == null && item.CurrentLandblock == null)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    if (itemRootOwner != this && containerRootOwner == this)
                    {
                        // moving from world container to player
                        if (item.IsUniqueOrContainsUnique && !CheckUniques(item))
                        {
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                            return;
                        }
                    }

                    StartPickup();

                    var pickupMotion = GetPickupMotion(moveToTarget);
                    var pickupChain = AddPickupChainToMoveToChain(pickupMotion);

                    pickupChain.AddAction(this, ActionType.PlayerInventory_DoPickup, () =>
                    {
                        // Was this item picked up by someone else?
                        if (itemRootOwner == null && item.CurrentLandblock == null)
                        {
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (!StrongboxStillOpen(itemGuid, itemRootOwner, container))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // the pack aimed at is checked again as the item lands: a trade may have handed it over, or offered it,
                        // during the walk (CodeRabbit #663)
                        if (containerRootOwner == this && !PickupPackStillOurs(container, itemGuid))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // Checking to see if item to pick is an container itself and IsOpen
                        if (!VerifyContainerOpenStatus(itemAsContainer, item))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (item.QuestRestriction != null && !QuestManager.HasQuest(item.QuestRestriction))
                        {
                            QuestManager.HandleNoQuestError(item);
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        //var questSolve = false;
                        //var isFromMyCorpse = false;
                        //var isFromAPlayerCorpse = false;
                        //var isFromMyHook = false;
                        //var isFromMyStorage = false;

                        //if (itemRootOwner != this && containerRootOwner == this && item.Quest != null) // We're picking up a quest item
                        //{
                        //    if ( itemRootOwner != null && (itemRootOwner.WeenieType == WeenieType.Corpse || itemRootOwner.WeenieType == WeenieType.Hook || itemRootOwner.WeenieType == WeenieType.Storage))
                        //    {
                        //        if (itemRootOwner is Corpse && itemRootOwner.VictimId.HasValue && itemRootOwner.VictimId.Value == Guid.Full)
                        //            isFromMyCorpse = true;
                        //        if (itemRootOwner is Hook && itemRootOwner.HouseOwner.HasValue && itemRootOwner.HouseOwner.Value == Guid.Full)
                        //            isFromMyHook = true;
                        //        if (itemRootOwner is Storage && itemRootOwner.HouseOwner.HasValue && itemRootOwner.HouseOwner.Value == Guid.Full)
                        //            isFromMyStorage = true;
                        //    }

                        //    if (!QuestManager.CanSolve(item.Quest) && !isFromMyCorpse && !isFromMyHook && !isFromMyStorage)
                        //    {
                        //        QuestManager.HandleSolveError(item.Quest);
                        //        EnqueuePickupDone(pickupMotion);
                        //        return;
                        //    }
                        //    else
                        //    {
                        //        if (!isFromMyCorpse && !isFromMyHook && !isFromMyStorage)
                        //            questSolve = true;
                        //    }
                        //}

                        var itemFoundOnCorpse = itemRootOwner is Corpse;

                        var isFromAPlayerCorpse = false;
                        if (itemFoundOnCorpse && itemRootOwner.Level > 0)
                            isFromAPlayerCorpse = true;

                        var questSolve = false;
                        if (item.Quest != null) // We're picking up an item with a quest stamp that can also be a timer/limiter
                        {
                            var itemFoundOnMyCorpse = itemFoundOnCorpse && (itemRootOwner.VictimId == Guid.Full);
                            if (item.GeneratorId != null || (itemFoundOnCorpse && !itemFoundOnMyCorpse)) // item is controlled by a generator or is on a corpse that is not my own
                            {
                                if (QuestManager.CanSolve(item.Quest))
                                {
                                    questSolve = true;
                                }
                                else
                                {
                                    QuestManager.HandleSolveError(item.Quest);
                                    EnqueuePickupDone(pickupMotion);
                                    return;
                                }
                            }
                        }

                        // Earned augmentation gems (AugGems): the player's own earned gem with no room left crumbles here, and
                        // anyone else's goes to its earner instead of into this pack
                        if (itemFoundOnCorpse && (ACE.Server.Managers.ZoneControl.AugGems.CrumbleOnPickup(this, item, itemRootOwner)
                            || ACE.Server.Managers.ZoneControl.AugGems.SendHomeOnPickup(this, item, itemRootOwner)))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }
                        // ... one that comes into the pack counts toward the hunting card: sent again once it is in
                        if (itemRootOwner != this && containerRootOwner == this)
                            ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, item);

                        // Capture item data before it might be destroyed during stackable merges
                        bool isGroundPickup = itemRootOwner == null && containerRootOwner == this;
                        bool isContainerWithdrawal = itemRootOwner is Container && 
                                                     itemRootOwner.WeenieType != WeenieType.Corpse &&
                                                     !(itemRootOwner is Player) && 
                                                     containerRootOwner == this;
                        bool isStackableItem = item is Stackable;
                        string capturedItemName = item?.Name;
                        long capturedItemQuantity = item?.StackSize ?? 1;
                        uint capturedItemWeenieClassId = item?.WeenieClassId ?? 0;
                        Container capturedChest = isContainerWithdrawal ? (itemRootOwner as Container) : null;

                        // For stackable items, check if there's an existing stack that might merge
                        // Cache inventory query to avoid multiple scans (optimization - reduces GC pressure)
                        WorldObject existingStack = null;
                        int originalStackSize = 0;
                        List<WorldObject> cachedStacksOfType = null;
                        if (isStackableItem && (isGroundPickup || isContainerWithdrawal))
                        {
                            try
                            {
                                // GetInventoryItemsOfWCID already returns a List, no need for .ToList()
                                cachedStacksOfType = GetInventoryItemsOfWCID(capturedItemWeenieClassId);
                                existingStack = cachedStacksOfType?.FirstOrDefault();
                                originalStackSize = existingStack?.StackSize ?? 0;
                            }
                            catch (Exception ex)
                            {
                                // If caching fails, fall back to non-cached behavior
                                log.Error($"Error caching inventory query: {ex.Message}");
                                cachedStacksOfType = null;
                                existingStack = null;
                                originalStackSize = 0;
                            }
                        }

                        if (DoHandleActionPutItemInContainer(item, itemRootOwner, itemWasEquipped, container, containerRootOwner, placement))
                        {
                            // Log ground pickup after successful processing
                            if (isGroundPickup)
                            {
                                if (isStackableItem && existingStack != null)
                                {
                                    // Check if this was a merge (existing stack size increased)
                                    int newStackSize = existingStack.StackSize ?? 0;
                                    if (newStackSize > originalStackSize)
                                    {
                                        // This was a merge, logging is handled in HandleActionStackableMerge
                                        // But also check for any overflow-created new stack
                                        try
                                        {
                                            // Use cached query result to avoid re-scanning inventory (with fallback)
                                            var newStack = cachedStacksOfType?.FirstOrDefault(x => x != existingStack) 
                                                ?? GetInventoryItemsOfWCID(capturedItemWeenieClassId).FirstOrDefault(x => x != existingStack);
                                            if (newStack != null)
                                            {
                                                TransferLogger.LogGroundPickup(this, newStack);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            log.Error($"Error logging overflow-created new stack pickup: {ex.Message}");
                                        }
                                    }
                                    else
                                    {
                                        // No merge occurred, this stackable item became a new stack
                                        try
                                        {
                                            // Use cached query result to avoid re-scanning inventory (with fallback)
                                            var newStack = cachedStacksOfType?.FirstOrDefault(x => x != existingStack)
                                                ?? GetInventoryItemsOfWCID(capturedItemWeenieClassId).FirstOrDefault(x => x != existingStack);
                                            if (newStack != null)
                                            {
                                                TransferLogger.LogGroundPickup(this, newStack);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            log.Error($"Error logging stackable ground pickup (new stack): {ex.Message}");
                                        }
                                    }
                                }
                                else if (isStackableItem && existingStack == null)
                                {
                                    // No existing stack, this is definitely a new stackable item
                                    try
                                    {
                                        // Use cached query result to avoid re-scanning inventory (with fallback)
                                        var newStack = cachedStacksOfType?.FirstOrDefault()
                                            ?? GetInventoryItemsOfWCID(capturedItemWeenieClassId).FirstOrDefault();
                                        if (newStack != null)
                                        {
                                            TransferLogger.LogGroundPickup(this, newStack);
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        log.Error($"Error logging stackable ground pickup (no existing stack): {ex.Message}");
                                    }
                                }
                                else if (!isStackableItem)
                                {
                                    // Non-stackable ground pickup
                                    try
                                    {
                                        TransferLogger.LogGroundPickup(this, item);
                                    }
                                    catch (Exception ex)
                                    {
                                        log.Error($"Error logging non-stackable ground pickup: {ex.Message}");
                                    }
                                }
                            }
                            
                            // Log chest/container withdrawal after successful processing
                            if (isContainerWithdrawal && capturedChest != null)
                            {
                                if (isStackableItem && existingStack != null)
                                {
                                    // Check if this was a merge (existing stack size increased)
                                    int newStackSize = existingStack.StackSize ?? 0;
                                    if (newStackSize > originalStackSize)
                                    {
                                        // This was a merge, log only the amount withdrawn (not the whole stack)
                                        try
                                        {
                                            var withdrawnAmount = newStackSize - originalStackSize;
                                            if (withdrawnAmount > 0)
                                                TransferLogger.LogChestWithdrawal(this, existingStack, capturedChest, withdrawnAmount);
                                        }
                                        catch (Exception ex)
                                        {
                                            log.Error($"Error logging chest withdrawal (merged stack): {ex.Message}");
                                        }
                                        
                                        // Also check for any overflow-created new stack
                                        try
                                        {
                                            // Use cached query result to avoid re-scanning inventory (with fallback)
                                            var newStack = cachedStacksOfType?.FirstOrDefault(x => x != existingStack)
                                                ?? GetInventoryItemsOfWCID(capturedItemWeenieClassId).FirstOrDefault(x => x != existingStack);
                                            if (newStack != null)
                                            {
                                                TransferLogger.LogChestWithdrawal(this, newStack, capturedChest);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            log.Error($"Error logging chest withdrawal (overflow stack): {ex.Message}");
                                        }
                                    }
                                    else
                                    {
                                        // No merge occurred, this stackable item became a new stack
                                        try
                                        {
                                            // Use cached query result to avoid re-scanning inventory (with fallback)
                                            var newStack = cachedStacksOfType?.FirstOrDefault(x => x != existingStack)
                                                ?? GetInventoryItemsOfWCID(capturedItemWeenieClassId).FirstOrDefault(x => x != existingStack);
                                            if (newStack != null)
                                            {
                                                TransferLogger.LogChestWithdrawal(this, newStack, capturedChest);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            log.Error($"Error logging chest withdrawal (new stack): {ex.Message}");
                                        }
                                    }
                                }
                                else if (isStackableItem && existingStack == null)
                                {
                                    // No existing stack, this is definitely a new stackable item
                                    try
                                    {
                                        // Use cached query result to avoid re-scanning inventory (with fallback)
                                        var newStack = cachedStacksOfType?.FirstOrDefault()
                                            ?? GetInventoryItemsOfWCID(capturedItemWeenieClassId).FirstOrDefault();
                                        if (newStack != null)
                                        {
                                            TransferLogger.LogChestWithdrawal(this, newStack, capturedChest);
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        log.Error($"Error logging chest withdrawal (no existing stack): {ex.Message}");
                                    }
                                }
                                else if (!isStackableItem)
                                {
                                    // Non-stackable chest withdrawal
                                    try
                                    {
                                        TransferLogger.LogChestWithdrawal(this, item, capturedChest);
                                    }
                                    catch (Exception ex)
                                    {
                                        log.Error($"Error logging chest withdrawal (non-stackable): {ex.Message}");
                                    }
                                }
                            }
                            
                            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                            if (item.WeenieType == WeenieType.Coin || item.WeenieType == WeenieType.Container)
                                UpdateCoinValue();

                            if (itemRootOwner == this)
                            {
                                item.EmoteManager.OnDrop(this);
                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.DropItem));
                                // an earned augmentation gem out of the pack: the hunting card counts carried gems (AugGems)
                                ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, item);
                            }
                            else if (containerRootOwner == this)
                            {
                                if (itemAsContainer != null) // We're picking up a pack
                                {
                                    Session.Network.EnqueueSend(new GameEventViewContents(Session, itemAsContainer));

                                    foreach (var packItem in itemAsContainer.Inventory)
                                        Session.Network.EnqueueSend(new GameMessageCreateObject(packItem.Value));
                                }

                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.PickUpItem));

                                item.EmoteManager.OnPickup(this);
                                item.NotifyOfEvent(RegenerationType.PickUp);

                                if (questSolve)
                                    item.EmoteManager.OnQuest(this);

                                if (isFromAPlayerCorpse)
                                {
                                    log.Debug($"[CORPSE] {Name} (0x{Guid}) picked up {item.Name} (0x{item.Guid}) from {itemRootOwner.Name} (0x{itemRootOwner.Guid})");
                                    item.SaveBiotaToDatabase();
                                }
                            }

                            if (ServerConfig.house_hook_limit.Value)
                            {
                                if (container is Hook toHook && toHook.House.HouseMaxHooksUsable != -1 && toHook.House.HouseCurrentHooksUsable <= 0)
                                {
                                    SendWeenieError(WeenieError.YouAreNowUsingMaxHooks);
                                }
                                else if (itemRootOwner is Hook fromHook && fromHook.House.HouseMaxHooksUsable != -1 && fromHook.House.HouseCurrentHooksUsable == 1)
                                {
                                    SendWeenieError(WeenieError.YouAreNoLongerUsingMaxHooks);
                                }
                            }

                            if (ServerConfig.house_hookgroup_limit.Value)
                            {
                                if (container is Hook toHook)
                                {
                                    var itemHookGroup = item.HookGroup ?? HookGroupType.Undef;
                                    var houseHookGroupMax = toHook.House.GetHookGroupMaxCount(itemHookGroup);
                                    var houseHookGroupCurrent = toHook.House.GetHookGroupCurrentCount(itemHookGroup);

                                    if (houseHookGroupMax != -1 && houseHookGroupCurrent >= houseHookGroupMax)
                                        SendWeenieErrorWithString(WeenieErrorWithString.MaxNumberOf_HookedUntilOneIsRemoved, itemHookGroup.ToSentence());
                                }
                                else if (itemRootOwner is Hook fromHook)
                                {
                                    var itemHookGroup = item.HookGroup ?? HookGroupType.Undef;
                                    var houseHookGroupMax = fromHook.House.GetHookGroupMaxCount(itemHookGroup);
                                    var houseHookGroupCurrent = fromHook.House.GetHookGroupCurrentCount(itemHookGroup);

                                    if (houseHookGroupMax != -1 && houseHookGroupCurrent == houseHookGroupMax - 1)
                                        SendWeenieErrorWithString(WeenieErrorWithString.NoLongerMaxNumberOf_Hooked, itemHookGroup.ToSentence());
                                }
                            }
                        }
                        EnqueuePickupDone(pickupMotion);
                    });

                    pickupChain.EnqueueChain();

                }, null, false);    // if player is within UseRadius of moveToTarget, do not perform rotation
            }
            else // This is a self-contained movement
            {
                var _containerRootOwner = containerRootOwner ?? container;

                if (_containerRootOwner != this && _containerRootOwner != itemRootOwner)
                {
                    // this *should* be a self-contained movement..
                    // duplicated check/message from client
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                    SendTransientError($"You must first pick up the {item.Name}");
                    return;
                }

                var wieldedLocation = item.CurrentWieldedLocation ?? EquipMask.None;

                // note that special sequence for swapping arrows while in missile combat
                // is not handled here, but is still handled downstream
                if (RequiresStanceSwap(wieldedLocation, false))
                {
                    HandleActionChangeCombatMode(CombatMode.Melee, true, () =>
                    {
                        if (!HandleActionPutItemInContainer_Verify(itemGuid, containerGuid, placement,
                            out Container itemRootOwner, out WorldObject item, out Container containerRootOwner, out Container container, out bool itemWasEquipped))
                        {
                            return;
                        }
                        DoHandleActionPutItemInContainer(item, itemRootOwner, itemWasEquipped, container, containerRootOwner, placement);
                    });
                }
                else
                {
                    DoHandleActionPutItemInContainer(item, itemRootOwner, itemWasEquipped, container, containerRootOwner, placement);
                }
            }
        }

        /// <summary>Account Vault: a drag lands a moment after it was checked, and the strongbox it is from or into may have closed
        /// meanwhile (a sort, another strongbox, a fight) - its items may be in another one by now. The player is told.
        /// An item let go over the storage plugin's window stays too: after a quick drag its hold came after this move was asked for.</summary>
        private bool StrongboxStillOpen(uint itemGuid, Container from, Container to)
        {
            if (VaultManager.OverStorageWindow(this, itemGuid))
                return false;
            foreach (var end in new[] { from, to })
            {
                if (end is VaultPage strongbox && (strongbox != OpenStrongbox || !strongbox.IsOpen || strongbox.Viewer != Guid.Full))
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.TheContainerIsClosed));
                    return false;
                }
            }
            return true;
        }

        private bool VerifyContainerOpenStatus(Container itemAsContainer, WorldObject item)
        {
            // Checking to see if item to pick is an container itself and IsOpen
            if (itemAsContainer != null && itemAsContainer.IsOpen)
            {
                if (itemAsContainer.Viewer == Session.Player.Guid.Full)
                {
                    // We're the one that has it open. Close it before picking it up
                    itemAsContainer.Close(this);
                }
                else
                {
                    // We're not who has it open. Can't pick up something someone else is viewing!
                    Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString.The_IsCurrentlyInUse, item.Name));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// True when <paramref name="item"/>, looked up earlier, is still the object <paramref name="rootOwner"/> holds under
        /// that guid: this player's packs and worn items, or another container's contents. An item with no owner (on the
        /// ground) is not checked here.
        /// </summary>
        private bool StillHeldBy(WorldObject item, Container rootOwner)
        {
            if (rootOwner == null)
                return true;

            var heldNow = rootOwner == this
                ? FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out _, out _, out _)
                : rootOwner.GetInventoryItem(item.Guid) ?? (rootOwner as Creature)?.GetEquippedItem(item.Guid);

            return GiveStackStillHeld(item, heldNow);
        }

        private bool DoHandleActionPutItemInContainer(WorldObject item, Container itemRootOwner, bool itemWasEquipped, Container container, Container containerRootOwner, int placement)
        {
            //Console.WriteLine($"-> DoHandleActionPutItemInContainer({item.Name}, {itemRootOwner?.Name}, {itemWasEquipped}, {container?.Name}, {containerRootOwner?.Name}, {placement})");

            // The move can land after a walk or a stance change, and 'item' was looked up before it: what its owner holds
            // under that guid now must still be the same object, because the steps below take the item out by guid.
            if (!StillHeldBy(item, itemRootOwner))
            {
                SendTransientError($"{item.Name} is no longer there");
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                return false;
            }

            Position prevLocation = null;
            Landblock prevLandblock = null;

            var prevContainer = item.Container;
            var ledgerUnits = (long)(item.StackSize ?? 1);
            
#if DEBUG
            log.Debug($"[SAVE DEBUG] DoHandleActionPutItemInContainer START for {item.Name} (0x{item.Guid}) | ItemRootOwner={(itemRootOwner is Player itemRootPlayer ? $"Player {itemRootPlayer.Name}" : $"{itemRootOwner?.Name ?? "null"} (0x{(itemRootOwner?.Guid.Full ?? 0):X8})")} | ContainerRootOwner={(containerRootOwner is Player containerRootPlayer ? $"Player {containerRootPlayer.Name}" : $"{containerRootOwner?.Name ?? "null"} (0x{(containerRootOwner?.Guid.Full ?? 0):X8})")} | Target Container={(container is Player targetPlayer ? $"Player {targetPlayer.Name}" : $"{container?.Name ?? "null"} (0x{(container?.Guid.Full ?? 0):X8})")} | PrevContainer={(prevContainer is Player prevPlayer ? $"Player {prevPlayer.Name}" : $"{prevContainer?.Name ?? "null"} (0x{(prevContainer?.Guid.Full ?? 0):X8})")} | ItemWasEquipped={itemWasEquipped}");
#endif

            OnPutItemInContainer(item.Guid.Full, container.Guid.Full, placement);

            if (Session.AccessLevel >= AccessLevel.Admin && containerRootOwner == this)
            {
                if (item.CurrentLandblock != null)
                {
                    PlayerManager.BroadcastToAuditChannel(this, $"Admin {Name} picked up {item.Name} ({item.Guid}) at {Location?.ToString() ?? "Unknown Location"}.");
                }
                else if (itemRootOwner != null && itemRootOwner != this)
                {
                    PlayerManager.BroadcastToAuditChannel(this, $"Admin {Name} took {item.Name} ({item.Guid}) from {itemRootOwner.Name} ({itemRootOwner.Guid}) at {Location?.ToString() ?? "Unknown Location"}.");
                }
            }

            if (item.CurrentLandblock != null) // Movement is an item pickup off the landblock
            {
                prevLocation = new Position(item.Location);
                prevLandblock = item.CurrentLandblock;

                item.CurrentLandblock.RemoveWorldObject(item.Guid, false, true);
                item.Location = null;
            }
            else if (itemWasEquipped) // Movement is an equipped item to a container on the landblock
            {
                // room for it first: taken off and then refused by full packs it was nowhere, and a save that came by (one still waiting from
                // wearing it straight out of a strongbox) wrote that down - gone for good (12-13)
                if (container.GetFreeInventorySlots(false) <= 0)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"There is no room for your {item.Name} - it stays on."));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false;
                }

                var dequipObjectAction = containerRootOwner == this ? DequipObjectAction.DequipToPack : DequipObjectAction.DequipToOffPlayerContainer;

                if (!TryDequipObjectWithNetworking(item.Guid, out _, dequipObjectAction, deferSave: container is VaultPage))   // into a strongbox: saved below, once it is in
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryDequipObjectWithNetworking failed!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false;
                }
            }
            else // Movement is within the same pack or between packs in a container on the landblock
            {
                var itemRootCreature = itemRootOwner as Creature;

                if (itemRootOwner != null && !itemRootOwner.TryRemoveFromInventory(item.Guid) && (itemRootCreature == null || !itemRootCreature.TryDequipObject(item.Guid, out _, out _)))
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryRemoveFromInventory failed!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false; // fix: execution was falling through to TryAddToInventory, duping the item
                }

                if (itemRootOwner == this && containerRootOwner != this && container is not VaultPage)   // into a strongbox: saved below, once it is in
                {
                    // We must update the database with the latest ContainerId and WielderId properties.
                    // If we don't, the player can drop the item, log out, and log back in. If the landblock hasn't queued a database save in that time,
                    // the player will end up loading with this object in their inventory even though the landblock is the true owner. This is because
                    // when we load player inventory, the database still has the record that shows this player as the ContainerId for the item.
                    DeepSave(item);
                }
            }

            var burdenCheck = itemRootOwner != this && containerRootOwner == this;
            
#if DEBUG
            //log.Debug($"[SAVE DEBUG] DoHandleActionPutItemInContainer calling TryAddToInventory for {item.Name} (0x{item.Guid}) | Target container={(container is Player targetPlayer ? $"Player {targetPlayer.Name}" : $"{container?.Name ?? "null"} (0x{(container?.Guid.Full ?? 0):X8})")} | BurdenCheck={burdenCheck} | Placement={placement}");
#endif

            if (!container.TryAddToInventory(item, VaultManager.PlaceInBox(this, container.Guid.Full, placement), true, burdenCheck))   // Account Vault: PlaceInBox
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"Unable to put {item.Name} into container")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));

                if (prevLocation != null)
                {
                    var landblockReturn = new ActionChain();

                    landblockReturn.AddDelaySeconds(1);
                    landblockReturn.AddAction(prevLandblock, ActionType.PlayerInventory_RemoveTrackedObject, () => RemoveTrackedObject(item, false));
                    landblockReturn.AddDelaySeconds(1);
                    landblockReturn.AddAction(prevLandblock, ActionType.PlayerInventory_AddObjectToLandblock, () =>
                    {
                        item.Location = new Position(prevLocation);
                        LandblockManager.AddObject(item);
                    });
                    landblockReturn.EnqueueChain();
                }
                else if (itemRootOwner == null || !itemRootOwner.TryAddToInventory(item, burdenCheck: container is not VaultPage))   // (it was the player's a moment ago)
                {
                    log.Error($"{Name}.DoHandleActionPutItemInContainer({item.Name} ({item.Guid}), {itemRootOwner?.Name} ({itemRootOwner?.Guid}), {itemWasEquipped}, {container.Name} ({container.Guid}), {containerRootOwner?.Name} ({containerRootOwner?.Guid}), {placement}) - removed item from original location, failed to add to new container, failed to re-add to original location");
                }

                return false;
            }

            if (container != containerRootOwner && containerRootOwner != null)
            {
                containerRootOwner.EncumbranceVal += (item.EncumbranceVal ?? 0);
                containerRootOwner.Value += (item.Value ?? 0);
            }

            // Account Vault: into or out of a strongbox the row is written at once, naming where the item is now. (Written before the move,
            // as above, it could name nothing at all.)
            if (container != prevContainer && (container is VaultPage || prevContainer is VaultPage))
            {
                VaultManager.SaveItem(item);
            }
            // when moving from a non-stuck container to a different container,
            // the database must be synced immediately
            else if (prevContainer != null && !prevContainer.Stuck && container != prevContainer)
            {
#if DEBUG
                log.Debug($"[SAVE DEBUG] DoHandleActionPutItemInContainer triggering save for {item.Name} (0x{item.Guid}) | Moving from {(prevContainer is Player prevPlayer2 ? $"Player {prevPlayer2.Name}" : $"{prevContainer.Name} (0x{prevContainer.Guid})")} to {(container is Player newPlayer ? $"Player {newPlayer.Name}" : $"{container.Name} (0x{container.Guid})")} | Item ContainerId={item.ContainerId} (0x{(item.ContainerId ?? 0):X8}) | Item Container={item.Container?.Name ?? "null"} (0x{(item.Container?.Guid.Full ?? 0):X8})");
#endif
                item.SaveBiotaToDatabase();
            }

            Session.Network.EnqueueSend(
                new GameMessagePublicUpdateInstanceID(item, PropertyInstanceId.Container, container.Guid),
                new GameEventItemServerSaysContainId(Session, item, container));
            VaultManager.KeepSlotLast(this, item, container);

            // Log chest/container deposits (player putting item into world container)
            // Check if depositing into a world container (chest, storage, etc.) - not into player inventory or corpse
            bool isContainerDeposit = itemRootOwner == this && 
                                     containerRootOwner != this && 
                                     container is Container &&
                                     container.WeenieType != WeenieType.Corpse &&
                                     !(container is Player);
            if (isContainerDeposit)
            {
                try
                {
                    TransferLogger.LogChestDeposit(this, item, container);
                }
                catch (Exception ex)
                {
                    log.Error($"Error logging chest deposit: {ex.Message}");
                }
            }

            PyrealLedger.OnItemMoved(this, item, ledgerUnits, itemRootOwner, containerRootOwner);

            return true;
        }

        /// <summary>
        /// This method processes the Game Action (F7B1) Drop Item (0x001B)
        /// This is raised when we:
        /// - drop an equipped item
        /// - drop an item from inventory
        /// </summary>
        public void HandleActionDropItem(uint itemGuid)
        {
            if (IsBusy || Teleporting || suicideInProgress)
            {
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YoureTooBusy));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            var item = FindObject(itemGuid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out _, out _, out var wasEquipped);

            if (item == null)
            {
                if (!VaultManager.TellInStorage(this, itemGuid))
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Item not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (item.IsAttunedOrContainsAttuned)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.AttunedItem));
                return;
            }

            if (IsTrading && item.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.TradeItemBeingTraded));
                return;
            }

            var actionChain = StartPickupChain();

            actionChain.AddAction(this, ActionType.PlayerInventory_DropItem, () =>
            {
                DelayedActionRuns();   // the motion's wait is over, whatever follows

                if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to drop the item
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.ActionCancelled));
                    return;
                }

                if (VaultManager.OverStorageWindow(this, itemGuid))   // a quick drag: its hold came after the drop was asked for
                {
                    EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance));
                    return;
                }

                // the drop lands after the motion, and 'item' was looked up before it: it must still be the same object,
                // carried or worn, because it is taken out by guid below
                if (!StillHeldBy(item, this))
                {
                    SendTransientError($"{item.Name} is no longer there");
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance));
                    return;
                }

                if (wasEquipped)
                {
                    if (!TryDequipObjectWithNetworking(item.Guid.Full, out _, DequipObjectAction.DropItem))
                    {
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Failed to dequip item!")); // Custom error message
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                        return;
                    }
                }
                else
                {
                    if (!TryRemoveFromInventoryWithNetworking(item.Guid.Full, out _, RemoveFromInventoryAction.DropItem))
                    {
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Failed to remove item from inventory!")); // Custom error message
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                        return;
                    }
                }

                if (TryDropItem(item))
                {
                    // drop success
                    Session.Network.EnqueueSend(
                        new GameMessagePublicUpdateInstanceID(item, PropertyInstanceId.Container, ObjectGuid.Invalid),
                        new GameEventItemServerSaysMoveItem(Session, item),
                        new GameMessageUpdatePosition(item));

                    EnqueueBroadcast(new GameMessageSound(Guid, Sound.DropItem));

                    item.EmoteManager.OnDrop(this);

                    // an earned augmentation gem out of the pack: the hunting card counts carried gems (AugGems, CodeRabbit #662)
                    ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, item);

                    PyrealLedger.OnItemMoved(this, item, item.StackSize ?? 1, this, null);

                    // Log ground drop for transfer monitoring (after successful drop and client notification)
                    try
                    {
                        TransferLogger.LogGroundDrop(this, item);
                    }
                    catch (Exception ex)
                    {
                        log.Error($"Error logging ground drop: {ex.Message}");
                    }
                }
                else
                {
                    // drop failed, re-add to inventory
                    if (TryAddToInventory(item))
                    {
                        Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                        if (item.WeenieType == WeenieType.Coin || item.WeenieType == WeenieType.Container)
                            UpdateCoinValue();

                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    }
                    else
                        log.Warn($"0x{item.Guid}:{item.Name} for player {Name} lost from HandleActionDropItem failure.");
                }

                var returnStance = new Motion(CurrentMotionState.Stance);
                EnqueueBroadcastMotion(returnStance);
            });

            actionChain.EnqueueChain();
        }

        private bool TryDropItem(WorldObject item)
        {
            item.Location = new Position(Location);
            item.Placement = ACE.Entity.Enum.Placement.Resting;  // This is needed to make items lay flat on the ground.

            // increased precision for non-ethereal objects
            var ethereal = item.Ethereal;
            item.Ethereal = true;

            if (!CurrentLandblock.AddWorldObject(item, item.Location.Variation))
                return false;

            // use radius?
            var targetPos = Location.InFrontOf(1.1f);
            targetPos.LandblockId = new LandblockId(targetPos.GetCell());

            // try slide to new position
            var transit = item.PhysicsObj.transition(item.PhysicsObj.Position, new Physics.Common.Position(targetPos), false);

            if (transit != null && transit.SpherePath.CurCell != null)
            {
                item.PhysicsObj.SetPositionInternal(transit);

                item.SyncLocation(item.Location.Variation);

                item.SendUpdatePosition(true);
            }
            item.Ethereal = ethereal;

            return true;
        }

        /// <summary>
        /// This method processes the Game Action (F7B1) Get And Wield Item (0x001A)
        /// This is raised when we:
        /// - try to wield an item in from inventory
        /// - try to wield an item in a chest
        /// - try to wield an item on the landscape
        /// - try to transfer a wielded item to another wield location
        /// </summary>
        public void HandleActionGetAndWieldItem(uint itemGuid, EquipMask wieldedLocation)
        {
            //Console.WriteLine($"{Name}.HandleActionGetAndWieldItem({itemGuid:X8}, {wieldedLocation})");
            

            // todo fix this, it seems IsAnimating is always true for a player
            // todo we need to know when a player is busy to avoid additional actions during that time
            /*if (IsAnimating)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, WeenieError.YoureTooBusy));
                return;
            }*/

            var item = FindObject(new ObjectGuid(itemGuid), SearchLocations.LocationsICanMove, out var fromContainer, out var rootOwner, out var wasEquipped);
            

            if (item == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Item not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (!item.Guid.IsDynamic() || item is Creature || item.Stuck)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to move item 0x{2:X8}:{3}.", Guid.Full, Name, item.Guid.Full, item.Name);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (rootOwner != this && !HasEnoughBurdenToAddToInventory(item))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You are too encumbered to carry that!"));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (!item.ValidLocations.HasValue || item.ValidLocations == EquipMask.None)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to wield item 0x{2:X8}:{3} to {4} (0x{4:X}), not in item's validlocatiions {5} (0x{5:X}).", Guid.Full, Name, item.Guid.Full, item.Name, wieldedLocation, item.ValidLocations ?? 0);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.InvalidInventoryLocation));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (rootOwner != this) // Movement is an item pickup off the landblock
            {
                if (CombatMode != CombatMode.NonCombat)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Cannot pick that up and wield it while not at peace!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                    return;
                }

                CreateMoveToChain(rootOwner ?? item, (success) =>
                {
                    if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to pick up the item
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    if (!success)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    // Was this item picked up by someone else?
                    if (rootOwner == null && item.CurrentLandblock == null)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    StartPickup();

                    var pickupMotion = GetPickupMotion(rootOwner ?? item);
                    var pickupChain = AddPickupChainToMoveToChain(pickupMotion);

                    pickupChain.AddAction(this, ActionType.PlayerInventory_GetAndWieldInventory, () =>
                    {
                        // Was this item picked up by someone else?
                        if (rootOwner == null && item.CurrentLandblock == null)
                        {
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (!StrongboxStillOpen(itemGuid, rootOwner, null))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // the item was looked up before the walk: where it was, the same object must still be there, because
                        // it is taken out by guid below
                        if (!StillHeldBy(item, rootOwner))
                        {
                            SendTransientError($"{item.Name} is no longer there");
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // wielded straight out of a strongbox: the same Unique check as taking it into the packs
                        if (rootOwner is VaultPage && item.IsUniqueOrContainsUnique && !CheckUniques(item))
                        {
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // and the same QuestRestriction check
                        if (rootOwner is VaultPage && item.QuestRestriction != null && !QuestManager.HasQuest(item.QuestRestriction))
                        {
                            QuestManager.HandleNoQuestError(item);
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (DoHandleActionGetAndWieldItem(item, fromContainer, rootOwner, wasEquipped, wieldedLocation))
                        {
                            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                            EnqueueBroadcast(new GameMessageSound(Guid, Sound.PickUpItem));

                            item.EmoteManager.OnPickup(this);
                            item.NotifyOfEvent(RegenerationType.PickUp);
                        }
                        EnqueuePickupDone(pickupMotion);
                    });

                    pickupChain.EnqueueChain();

                }, null, false);    // if player is within UseRadius of moveToTarget, do not perform rotation
            }
            else
            {
                DoHandleActionGetAndWieldItem(item, fromContainer, rootOwner, wasEquipped, wieldedLocation);
            }
        }

        private bool DoHandleActionGetAndWieldItem(WorldObject item, Container fromContainer, Container itemRootOwner, bool wasEquipped, EquipMask wieldedLocation, bool fromSplit = false)
        {
            // Console.WriteLine($"-> DoHandleActionGetAndWieldItem({item.Name}, {itemRootOwner?.Name}, {wasEquipped}, {wieldedLocation})");

            // Tier 11+ gear (owner 2026-10-05): bring the item's wield gates up to the CURRENT tier row before they are checked,
            // so a gate change (Creature / Item / Life at T11-T15, Triune at T16+) applies to gear already in players' packs
            // ZcTier OR a legacy WeaponAugScaleTier (older T11 weapons carry only that one)
            if (ACE.Server.Managers.ZoneControl.ZoneCraftGate.TierOf(item) >= ACE.Server.Factories.LootGenerationFactory.ZoneLootSetMinTier)
                ACE.Server.Factories.LootGenerationFactory.RefreshWieldGate(item, ACE.Server.Managers.ZoneControl.ZoneStatResolver.TierOf(item));

            var wieldError = CheckWieldRequirements(item);

            if (wieldError != WeenieError.None)
            {
                // client doesnt show specific wieldError here, just '<item> can't be wielded'?
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, wieldError));
                return false;
            }

            // the client handles dequipping a lot of conflicting items automatically,
            // but there are some cases it misses that must be handled specifically here:
            if (((item.CurrentWieldedLocation ?? 0) & EquipMask.SelectablePlusAmmo) == 0 && !CheckWeaponCollision(item, wieldedLocation))
            {
                // Is this generic message good enough? -- '<item> can't be wielded'?
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, wieldError));
                return false;
            }

            // Unwield wand/missile launcher/two-handed if dual wielding
            if (wieldedLocation == EquipMask.Shield && !item.IsShield)
            {
                var mainWeapon = GetEquippedMeleeWeapon(true);

                if (mainWeapon != null && !mainWeapon.IsTwoHanded)
                    mainWeapon = null;

                mainWeapon = mainWeapon ?? GetEquippedMissileWeapon() ?? GetEquippedWand();

                // special case: instead of sending the typical DequipItem -> GetAndWieldItem here,
                // the client just sends GetAndWieldItem, and the server is responsible for detecting if DequipItem is needed

                if (mainWeapon != null)
                {
                    // this wasn't a thing in retail, and can bug out the client during laggy conditions

                    // if main-hand slot is filled with anything other than a 1-handed melee weapon, send error
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.ConflictingInventoryLocation));
                    return false;

                    /*if (CombatMode != CombatMode.NonCombat)
                    {
                        HandleActionChangeCombatMode(CombatMode.Melee, true, () =>
                        {
                            if (!DoHandleActionGetAndWieldItem_DequipItemToInventory(mainWeapon, item))
                                return;

                            DoHandleActionGetAndWieldItem(item, itemRootOwner, wasEquipped, wieldedLocation);
                        });
                        return true;
                    }
                    else if (!DoHandleActionGetAndWieldItem_DequipItemToInventory(mainWeapon, item))
                    {
                        return false;
                    }*/
                }
            }

            // Unwield dual weapon if equipping thrown weapon
            if (wieldedLocation == EquipMask.MissileWeapon)
            {
                var dualWield = GetDualWieldWeapon();

                // special case: instead of sending the typical DequipItem -> GetAndWieldItem here,
                // the client just sends GetAndWieldItem, and the server is responsible for detecting if DequipItem is needed

                if (dualWield != null)
                {
                    // this wasn't a thing in retail, and can bug out the client during laggy conditions

                    // if wielding an off-hand weapon, send error
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.ConflictingInventoryLocation));
                    return false;

                    /*if (CombatMode != CombatMode.NonCombat)
                    {
                        HandleActionChangeCombatMode(CombatMode.Melee, true, () =>
                        {
                            if (!DoHandleActionGetAndWieldItem_DequipItemToInventory(dualWield, item))
                                return;

                            DoHandleActionGetAndWieldItem(item, itemRootOwner, wasEquipped, wieldedLocation);
                        });
                        return true;
                    }
                    else if (!DoHandleActionGetAndWieldItem_DequipItemToInventory(dualWield, item))
                    {
                        return false;
                    }*/
                }
            }

            if (((item.ValidLocations ?? 0) & wieldedLocation) == 0)
            {
                if (item.ValidLocations == EquipMask.MeleeWeapon && wieldedLocation == EquipMask.Shield)
                {
                    // allow dual wielding
                }
                else
                {
                    log.Warn($"{Name} tried to wield {item.Name} ({item.Guid}) in slot {wieldedLocation}, which doesn't match valid slots {item.ValidLocations}");
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false;
                }
            }

            // client bug: equip wand or bow
            // then equip melee weapon instead, then swap melee weapon to offhand slot
            // client automatically sends a request to wield the wand/bow again, only this time with EquipMask.MeleeWeapon
            // this client bug will still exist for melee weapons
            if (wieldedLocation == EquipMask.MeleeWeapon && ((item.ValidLocations ?? EquipMask.None) & wieldedLocation) == 0)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                return false;
            }

            // verify Aetheria slot, client doesn't handle this
            if ((wieldedLocation & EquipMask.Sigil) != 0)
            {
                if (wieldedLocation.HasFlag(EquipMask.SigilOne)   && !AetheriaFlags.HasFlag(AetheriaBitfield.Blue) ||
                    wieldedLocation.HasFlag(EquipMask.SigilTwo)   && !AetheriaFlags.HasFlag(AetheriaBitfield.Yellow) ||
                    wieldedLocation.HasFlag(EquipMask.SigilThree) && !AetheriaFlags.HasFlag(AetheriaBitfield.Red))
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false;
                }
            }

            // TODO: this handles armor slots,
            // trinkets and weapons would need to be handled a bit differently

            // TODO: slots view is bugged here
            // for both slots view and non-slots view, the client is oddly sending 2 packets, similar to dual wielding weapon swapping
            // for non-slots view, the 2 packets it sends both have the full coverage slots in wieldedLocation
            // for slots view, it sends the correct packet first, with the full coverage, and then it sends a packet with coverage for just 1 slot
            // this bugs out CurrentWieldedLocation, as it won't be covering all of the slots... so for armor/clothing we set wieldedLocation to item.ValidLocations here
            if (item is Clothing)
                wieldedLocation = item.ValidLocations ?? 0;

            // verify item slot is valid
            // restricting this to two-handed for now, as without that clamp, it bugs out dual wielding and possibly other things
            if (item.WeaponSkill == Skill.TwoHandedCombat && (wieldedLocation & item.ValidLocations) == 0)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                return false;
            }

            if (!WieldedLocationIsAvailable(item, wieldedLocation))
            {
                // filtering to just armor here, or else trinkets and dual wielding breaks
                //var existing = GetEquippedClothingArmor(item.ClothingPriority ?? 0).FirstOrDefault();
                var existing = GetEquippedItems(item, wieldedLocation).FirstOrDefault();

                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You must remove your {existing?.Name} to wield {item.Name}"));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                return false;
            }

            if (wasEquipped) // Movement is an equipped item to another equipped item slot
            {
                var prevLocation = item.CurrentWieldedLocation;

                item.CurrentWieldedLocation = wieldedLocation;
                Session.Network.EnqueueSend(new GameMessagePublicUpdatePropertyInt(item, PropertyInt.CurrentWieldedLocation, (int)wieldedLocation));

                Session.Network.EnqueueSend(new GameEventWieldItem(Session, item.Guid.Full, wieldedLocation));

                // handle swapping melee weapon between hands
                if (IsInChildLocation(item))
                {
                    ResetChild(item);
                    EnqueueBroadcast(new GameMessageParentEvent(this, item));

                    // handle swapping dual-wielded weapons
                    if (IsDoubleSend)
                        HandleActionGetAndWieldItem(Prev_PutItemInContainer[0].ItemGuid, (EquipMask)prevLocation);
                    else
                        Session.Network.EnqueueSend(new GameMessageSound(Guid, Sound.WieldObject));
                }

                // perform stance swapping if necessary
                TryShuffleStance(wieldedLocation);

                return true;
            }

            if (item.CurrentLandblock != null) // Movement is an item pickup off the landblock
            {
                item.CurrentLandblock.RemoveWorldObject(item.Guid, false, true);
                item.Location = null;
            }
            else // Movement is within the same pack or between packs in a container on the landblock
            {
                if (!fromSplit && !itemRootOwner.TryRemoveFromInventory(item.Guid))
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryRemoveFromInventory failed!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    return false; // fix: execution was falling through to TryEquipObjectWithNetworking, duping the item into both inventory and equipped dicts
                }
            }

            if (!TryEquipObjectWithNetworking(item, wieldedLocation))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryEquipObjectWithNetworking failed!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));

                // Account Vault: back into the strongbox it came from (a split's new stack is undone by the caller)
                if (!fromSplit && itemRootOwner is VaultPage strongbox && strongbox.TryAddToInventory(item, strongbox.Inventory.Count))
                    return false;

                // todo: So the item isn't lost, we should try to put the item in the players inventory, or if that's full, on the landblock.
                log.WarnFormat("Item 0x{0:X8}:{1} for player {2} lost from DoHandleActionGetAndWieldItem failure.", item.Guid.Full, item.Name, Name);

                return false;
            }

            // if wielding from a loose container, we must save immediately
            // (Account Vault: out of a strongbox too; a split's two stacks are written together by the caller)
            if (itemRootOwner is VaultPage)
            {
                if (!fromSplit)
                    VaultManager.SaveItem(item);
            }
            // (Account Vault: held = the caller writes it together with the stack it was split from)
            else if (fromContainer != null && !fromContainer.Stuck && !(fromSplit && VaultManager.IsUnwritten(item)))
                item.SaveBiotaToDatabase();

            return true;
        }

        /// <summary>
        /// Client will automatically send any unequip (PutItemInContainer) message before the GetAndWield, but misses some instances and can be memory hacked to ignore others.
        //  Let's just make sure our status is accurate before actually equipping an item! 
        /// </summary>
        /// <param name="item">The weapon we are attempting to equip</param>
        /// <returns>True if the items were successfuly remove and the new item can attempt to be equipped, otherwise false</returns>
        private bool CheckWeaponCollision(WorldObject item = null, EquipMask? wieldedLocation = null, CombatMode? combatMode = null)
        {
            // Client actually allows these equip scenarios:
            // Shield with a Two-Handed weapon.

            combatMode = combatMode ?? CombatMode;

            WorldObject offhand, mainhand, ammo;
            if (item != null && wieldedLocation != null)
            {
                // Equipping a new item
                switch (wieldedLocation)
                {
                    case EquipMask.Shield:
                        // Remove any items in the shield/offhand slot, two-handed weapons, missile weapons or casters
                        offhand = GetEquippedOffHand();
                        if (offhand != null)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, but is occupied by '{offhand.Name}'");
                            return false;
                        }

                        mainhand = GetEquippedMainHand();
                        // Remove any Two Handed, Caster (magic), or Missile Weapons
                        if (mainhand != null && (mainhand.IsTwoHanded || mainhand.IsCaster || mainhand.IsAmmoLauncher))
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{mainhand.Name}'");
                            return false;
                        }

                        break;
                    case EquipMask.MissileWeapon:
                        // Should not have any items in either hand for ammo launchers (bows, atlatls)
                        // Thrown weapons (ie. phials) can have a shield
                        offhand = GetEquippedOffHand();
                        if (offhand != null && item.IsAmmoLauncher)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{offhand.Name}'");
                            return false;
                        }

                        mainhand = GetEquippedMainHand();
                        if (mainhand != null)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{mainhand.Name}'");
                            return false;
                        }

                        // Ensure our ammo types align properly
                        ammo = GetEquippedAmmo();
                        if (item.AmmoType != null && ammo != null && ammo.AmmoType != item.AmmoType)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}), AmmoType: {item.AmmoType} in slot {wieldedLocation}, which conflicts with ammo of '{ammo.Name}' ({ammo.AmmoType})");
                            return false;
                        }

                        break;
                    case EquipMask.MissileAmmo:
                        // Ensure our ammo types align properly
                        mainhand = GetEquippedMainHand();
                        if (mainhand != null && mainhand.AmmoType != null && item.AmmoType != null && mainhand.AmmoType != item.AmmoType)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}), AmmoType: {item.AmmoType} in slot {wieldedLocation}, which conflicts with AmmoType of '{mainhand.Name}' ({mainhand.AmmoType})");
                            return false;
                        }

                        break;
                    case EquipMask.TwoHanded:
                        // Should not have any items in the shield/offhand slot, two-handed weapons, missile weapons or casters
                        offhand = GetEquippedOffHand();
                        if (offhand != null)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{offhand.Name}'");
                            return false;
                        }

                        mainhand = GetEquippedMainHand();
                        // Remove anything in the main hand!
                        if (mainhand != null)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{mainhand.Name}'");
                            return false;
                        }
                        break;
                    case EquipMask.MeleeWeapon:
                        // Should not have any Caster, Missile, or TwoHanders equipped
                        offhand = GetEquippedOffHand();
                        if (offhand != null && (offhand.IsTwoHanded || offhand.IsCaster || offhand.IsAmmoLauncher))
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{offhand.Name}'");
                            return false;
                        }

                        mainhand = GetEquippedMainHand();
                        if (mainhand != null && (mainhand.IsTwoHanded || mainhand.IsCaster || mainhand.IsAmmoLauncher))
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{mainhand.Name}'");
                            return false;
                        }
                        break;

                    case EquipMask.Held:
                        // Should not have any items in offhand slot for casters only
                        if (item.IsCaster)
                        {
                            offhand = GetEquippedOffHand();
                            if (offhand != null)
                            {
                                log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{offhand.Name}'");
                                return false;
                            }
                        }

                        // Should not have any items still in mainhand slot
                        mainhand = GetEquippedMainHand();
                        if (mainhand != null)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with '{mainhand.Name}'");
                            return false;
                        }

                        // items such as 23307 - Ball of Gunk have EquipMask.Held and no DefaultCombatMode
                        // can only be wielded in NonCombat mode
                        if (combatMode != CombatMode.NonCombat && item.DefaultCombatStyle == null)
                        {
                            log.Warn($"'{Name}' tried to wield '{item.Name}' ({item.Guid}) in slot {wieldedLocation}, which conflicts with {combatMode} combat mode");
                            return false;
                        }
                        break;
                }
            }
            else
            {
                // changing combat mode

                // Just do a quick sanity check to ensure the player isn't wielding two weapons they shouldn't
                mainhand = GetEquippedMainHand();
                offhand = GetEquippedOffHand();

                // Wielding just one item is perfectly fine...its when they have two if might be suspect
                if (mainhand != null)
                {
                    if (offhand != null)
                    {
                        // Can't wield these with anything else!
                        if (mainhand.IsTwoHanded || mainhand.IsAmmoLauncher || mainhand.IsCaster)
                        {
                            log.Warn($"'{Name}' is illegally wielding '{mainhand.Name}' ({mainhand.Guid}) and {offhand.Name}' ({offhand.Guid})");
                            return false;
                        }
                    }

                    // Ensure our ammo matches up properly
                    if (mainhand.IsAmmoLauncher)
                    {
                        ammo = GetEquippedAmmo();
                        if (ammo != null && ammo.AmmoType != null && mainhand.AmmoType != null && ammo.AmmoType != mainhand.AmmoType)
                        {
                            log.Warn($"'{Name}' is illegally wielding '{mainhand.Name}' ({mainhand.Guid}) with ammo {ammo.Name}' ({ammo.AmmoType})");
                            return false;
                        }
                    }

                    // items such as 23307 - Ball of Gunk have EquipMask.Held and no DefaultCombatMode
                    // they can be placed in main hand in NonCombat mode, but trying to wield them in combat mode results in the client-side error
                    // 'You can't enter combat mode while wielding the <item>'
                    // however, this client-side check can be bypassed with vtank

                    if (mainhand.DefaultCombatStyle == null)
                    {
                        log.Warn($"'{Name}' is illegally wielding '{mainhand.Name}' ({mainhand.Guid}) in {combatMode} combat mode");
                        return false;
                    }
                }
            }

            // All good at this point
            return true;
        }


        private bool DoHandleActionGetAndWieldItem_DequipItemToInventory(WorldObject mainWeapon, WorldObject item)
        {
            if (!TryDequipObjectWithNetworking(mainWeapon.Guid, out var dequippedItem, DequipObjectAction.DequipToPack))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Failed to dequip existing weapon!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                return false;
            }

            if (!TryCreateInInventoryWithNetworking(dequippedItem))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Failed to add dequipped item back into inventory!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));

                // todo: if this happens, we should just put back the dequipped item to where it was

                return false;
            }
            return true;
        }

        private WeenieError CheckWieldRequirements(WorldObject item)
        {
            if (!ServerConfig.use_wield_requirements.Value)
                return WeenieError.None;

            var heritageSpecificArmor = item.GetProperty(PropertyInt.HeritageSpecificArmor);
            if (IsOlthoiPlayer)
            {
                if (heritageSpecificArmor == null || (HeritageGroup)heritageSpecificArmor != HeritageGroup)
                    return WeenieError.HeritageRequiresSpecificArmor;
            }
            else
            {
                if (heritageSpecificArmor != null && (HeritageGroup)heritageSpecificArmor != HeritageGroup)
                    return WeenieError.ArmorRequiresSpecificHeritage;
            }

            // A mule (IsTravelLockedMule: the Mule Boost Crystal, one way; not an Olthoi player) has every skill untrained, so it
            // could never meet a wield requirement. It wields anything for its look (tailoring included): an item bound to
            // another character (AllowedWielder, often a main's gear stored on the mule) and all four wield requirement slots
            // are skipped on every item - armor, clothing, jewelry, weapons, casters, ammo (level, skill including Arcane Lore,
            // attribute, stat and aug-count gates, society and creature type). Heritage armor (above: Olthoi body armor) and the
            // slot rules still apply. A mule stays in the Marketplace, the apartments, its house and the Linvak Extas camp (MuleMayBeAt) and earns
            // nothing from kills (XP, luminance, ZC rewards and bounties skip mules). A mule cannot attack or cast at all
            // (MuleRefusesCombat), so a worn weapon is for show. Item cantrips still need Arcane Lore.
            if (IsTravelLockedMule)
                return WeenieError.None;

            var allowedWielder = item.GetProperty(PropertyInstanceId.AllowedWielder);
            if (allowedWielder != null && (allowedWielder != Guid.Full))
                return WeenieError.YouDoNotOwnThatItem; // Unsure of the exact message

            var result = CheckWieldRequirement(item.WieldRequirements, item.WieldSkillType, item.WieldDifficulty);
            if (result != WeenieError.None)
                return result;

            result = CheckWieldRequirement(item.WieldRequirements2, item.WieldSkillType2, item.WieldDifficulty2);
            if (result != WeenieError.None)
                return result;

            result = CheckWieldRequirement(item.WieldRequirements3, item.WieldSkillType3, item.WieldDifficulty3);
            if (result != WeenieError.None)
                return result;

            result = CheckWieldRequirement(item.WieldRequirements4, item.WieldSkillType4, item.WieldDifficulty4);
            if (result != WeenieError.None)
                return result;

            return WeenieError.None;
        }

        private WeenieError CheckWieldRequirement(WieldRequirement wieldRequirement, int? wieldSkillType, int? wieldDifficulty)
        {
            var skillOrAttribute = wieldSkillType ?? 0;
            var difficulty = (uint)(wieldDifficulty ?? 0);

            switch (wieldRequirement)
            {
                case WieldRequirement.Skill:

                    // verify skill level - current / buffed
                    var skill = GetCreatureSkill(ConvertToMoASkill((Skill)skillOrAttribute), false);
                    if (skill.Current < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.RawSkill:

                    // verify skill level - base
                    skill = GetCreatureSkill(ConvertToMoASkill((Skill)skillOrAttribute), false);
                    if (skill.Base < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.Attrib:

                    // verify primary attribute - current / buffed
                    Attributes.TryGetValue((PropertyAttribute)skillOrAttribute, out var attribute);
                    if (attribute.Current < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.RawAttrib:

                    // verify primary attribute - base
                    Attributes.TryGetValue((PropertyAttribute)skillOrAttribute, out attribute);
                    if (attribute.Base < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.SecondaryAttrib:

                    // verify vital - current maxvalue
                    Vitals.TryGetValue((PropertyAttribute2nd)skillOrAttribute, out var vital);
                    if (vital.MaxValue < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.RawSecondaryAttrib:

                    // verify vital - base
                    Vitals.TryGetValue((PropertyAttribute2nd)skillOrAttribute, out vital);
                    if (vital.Base < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.Level:

                    // verify player level
                    if ((Level ?? 1) < difficulty)
                        return WeenieError.LevelTooLow;
                    break;

                case WieldRequirement.Training:

                    // verify skill is trained / specialized
                    skill = GetCreatureSkill(ConvertToMoASkill((Skill)skillOrAttribute), false);
                    if ((int)skill.AdvancementClass < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.IntStat:      // unused in PY16

                    // verify PropertyInt minimum
                    var propInt = GetProperty((PropertyInt)skillOrAttribute) ?? 0;
                    if (propInt < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.BoolStat:     // unused in PY16

                    // verify PropertyBool equal
                    var propBool = GetProperty((PropertyBool)skillOrAttribute) ?? false;
                    if (propBool != Convert.ToBoolean(difficulty))
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.Int64Stat:    // server-side extension (T11 item-aug gate)

                    // verify PropertyInt64 minimum
                    // a retired counter (Triune Weave, a school charm) reads what replaced it (GetInt64ForGate)
                    var propInt64 = GetInt64ForGate((PropertyInt64)skillOrAttribute) ?? 0;
                    if (propInt64 < difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.CreatureType:

                    // verify creature type
                    var creatureType = CreatureType ?? ACE.Entity.Enum.CreatureType.Invalid;
                    if ((int)creatureType != difficulty)
                        return WeenieError.SkillTooLow;
                    break;

                case WieldRequirement.HeritageType:

                    // verify heritage type
                    if ((int)HeritageGroup != difficulty)
                        return WeenieError.ArmorRequiresSpecificHeritage;
                    break;
            }

            return WeenieError.None;
        }


        // =========================================
        // Game Action Handlers - Inventory Stacking 
        // =========================================

        /// <summary>
        /// This method processes the Game Action (F7B1) Stackable Split To Container (0x0055)
        /// This is raised when we:
        /// - try to split a stack into the same container
        /// - try to split a stack off of the landblock into a container
        /// - try to split a stack into a different container that doesn't already have a stack that can support a merge
        /// </summary>
        public void HandleActionStackableSplitToContainer(uint stackId, uint containerId, int placementPosition, int amount)
        {
            //Console.WriteLine($"{Name}.HandleActionStackableSplitToContainer({stackId:X8}, {containerId:X8}, {placementPosition}, {amount})");

            if (amount <= 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split item with invalid amount ({3}) 0x{2:X8}.", Guid.Full, Name, stackId, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            containerId = VaultManager.LootPack(this, stackId, containerId, ref placementPosition);   // Account Vault
            placementPosition = VaultManager.PlaceInBox(this, containerId, placementPosition);
            var stack = FindObject(new ObjectGuid(stackId), SearchLocations.LocationsICanMove, out var stackFoundInContainer, out var stackRootOwner, out _);
            var container = FindObject(new ObjectGuid(containerId), SearchLocations.MyInventory | SearchLocations.Landblock | SearchLocations.LastUsedContainer, out _, out var containerRootOwner, out _) as Container;

            if (stack == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Source stack not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (!stack.Guid.IsDynamic() || stack.Stuck)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to move item 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            var isStackable = stack is Stackable;
            if (!isStackable)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split an item 0x{2:X8}:{3} that is not stackable.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                //Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot split that!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stackRootOwner != this && containerRootOwner == this && !HasEnoughBurdenToAddToInventory(stack))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You are too encumbered to carry that!"));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (container == null)
            {
                if (!VaultManager.OnDrag(this, stackId, containerId, placementPosition))   // Account Vault: onto the slot or a closed strongbox - told what to do
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Target container not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (container is Corpse)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You cannot put {stack.Name} in that.")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            // Account Vault: the open strongbox trades only with the player's own packs (a whole item is refused the same way in
            // PutItemInContainer)
            if (stackRootOwner != this && containerRootOwner != this && container != stackRootOwner
                && (container == OpenStrongbox || stackRootOwner is VaultPage))
            {
                SendTransientError($"You must first pick up the {stack.Name}");
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.StackSize == null || stack.StackSize == 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split invalid item 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Stack not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.StackSize <= amount)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split item with invalid amount ({4}) 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (IsTrading && stack.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.TradeItemBeingTraded));
                return;
            }

            // (a Personal Strongbox is its stacks' root owner: an attuned stack leaves it only for its own character)
            if (stack.IsAttunedOrContainsAttuned && (stackRootOwner == this || stackRootOwner is VaultPage) && containerRootOwner != this && !(container is VaultPage attunedPage && attunedPage.AcceptsAttunedFrom(this)))
            {
                if (container is VaultPage)
                    SendTransientError($"{stack.Name} is attuned - it only goes in your Personal Strongbox");
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            // Account Vault: a strongbox takes a split only from the player it is open for (as a put does)
            if (container is VaultPage splitIntoPage && containerRootOwner == null && (!splitIntoPage.IsOpen || splitIntoPage.Viewer != Guid.Full))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.TheContainerIsClosed));
                return;
            }

            if (container is VaultPage && stack.Container != container && VaultManager.WhyNotStored(stack) is string excluded)   // Account Vault: as PutItemInContainer
            {
                SendTransientError(excluded);
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (container is VaultPage loadingPage && !loadingPage.InventoryLoaded)   // Account Vault: its room is not known yet
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"{container.Name} is still loading - try again in a moment."));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }
            if (container is VaultPage fullPage && fullPage.Inventory.Count >= VaultPage.PageItems)   // the client is told "no limit" (VaultManager.Slot), so it cannot say this itself
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"{fullPage.Name} is full ({VaultPage.PageItems} items)."));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if ((stackRootOwner == this && containerRootOwner != this)  || (stackRootOwner != this && containerRootOwner == this)) // Movement is between the player and the world
            {
                if (stackRootOwner is Vendor)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot merge from vendor")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                    return;
                }

                WorldObject moveToObject;

                if (stackRootOwner == this)
                    moveToObject = containerRootOwner ?? container;
                else
                    moveToObject = stackRootOwner ?? stack;

                var stackOriginalContainer = stack.ContainerId;

                CreateMoveToChain(moveToObject, (success) =>
                {
                    if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to split the item
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    if (!success)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    // We make sure the stack is still valid. It could have changed during our movement
                    if (stackOriginalContainer != stack.ContainerId || stack.StackSize < amount)
                    {
                        log.DebugFormat("Player 0x{0:X8}:{1} tried to split an item that's no longer valid 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split failed!")); // Custom error message
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    StartPickup();

                    var pickupMotion = GetPickupMotion(moveToObject);
                    var pickupChain = AddPickupChainToMoveToChain(pickupMotion);

                    pickupChain.AddAction(this, ActionType.PlayerInventory_StackableSplitToContainer, () =>
                    {
                        // We make sure the stack is still valid. It could have changed during our pickup animation
                        if (stackOriginalContainer != stack.ContainerId || stack.StackSize < amount)
                        {
                            log.DebugFormat("Player 0x{0:X8}:{1} tried to split an item that's no longer valid 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split failed!")); // Custom error message
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (!StrongboxStillOpen(stackId, stackRootOwner, container))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // the pack aimed at is checked again as the stack lands: a trade may have handed it over, or offered it,
                        // during the walk (CodeRabbit #663)
                        if (containerRootOwner == this && !PickupPackStillOurs(container, stackId))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // Earned augmentation gems (AugGems): part of a corpse stack checks the pickup room as the whole stack does -
                        // the player's own earned gems with no room left crumble here (CodeRabbit #662), and anyone else's whole
                        // stack goes to its earner instead of into this pack
                        if (stackRootOwner is Corpse && (ACE.Server.Managers.ZoneControl.AugGems.CrumbleOnPickup(this, stack, stackRootOwner)
                            || ACE.Server.Managers.ZoneControl.AugGems.SendHomeOnPickup(this, stack, stackRootOwner)))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }
                        // ... and gems that come into the pack or leave it count toward the hunting card: sent again once they moved
                        if ((stackRootOwner == this) != (containerRootOwner == this))
                            ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, stack);

                        var newStack = WorldObjectFactory.CreateNewWorldObject(stack.WeenieClassId);

                        if (newStack == null)
                        {
                            // this should never happen under normal circumstances,
                            // but can happen if the player has an item in their inventory that is no longer in the world database
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // an earned augmentation gem keeps its stamp when split (stacks of 1,000, AugGems): the weenie knows none of it
                        ACE.Server.Managers.ZoneControl.AugGems.CopyStamp(stack, newStack);
                        // an item bounty keeps its terms when split (stacks of 1,000 since 2026-12-04): the weenie would roll new ones
                        ItemBounties.CopyTerms(stack, newStack);
                        // a Bag of Vengeance keeps its species when split (stacks since 2026-12-12): the weenie names none
                        ACE.Server.Entity.GearEssences.CopyVengeanceSpecies(stack, newStack);

                        newStack.SetStackSize(amount);

                        if (DoHandleActionStackableSplitToContainer(stack, stackFoundInContainer, stackRootOwner, container, containerRootOwner, newStack, placementPosition, amount))
                        {
                            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                            if (stack.WeenieType == WeenieType.Coin)
                                UpdateCoinValue();

                            if (stackRootOwner == this)
                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.DropItem));
                            else if (containerRootOwner == this)
                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.PickUpItem));
                        }
                        EnqueuePickupDone(pickupMotion);
                    });

                    pickupChain.EnqueueChain();

                }, null, false);    // if player is within UseRadius of moveToTarget, do not perform rotation
            }
            else // This is a self-contained movement
            {
                var newStack = WorldObjectFactory.CreateNewWorldObject(stack.WeenieClassId);

                if (newStack == null)
                {
                    // this should never happen under normal circumstances,
                    // but can happen if the player has an item in their inventory that is no longer in the world database
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                    return;
                }

                // an earned augmentation gem keeps its stamp when split (stacks of 1,000, AugGems): the weenie knows none of it
                ACE.Server.Managers.ZoneControl.AugGems.CopyStamp(stack, newStack);
                // an item bounty keeps its terms when split (stacks of 1,000 since 2026-12-04): the weenie would roll new ones
                ItemBounties.CopyTerms(stack, newStack);
                // a Bag of Vengeance keeps its species when split (stacks since 2026-12-12): the weenie names none
                ACE.Server.Entity.GearEssences.CopyVengeanceSpecies(stack, newStack);

                newStack.SetStackSize(amount);

                DoHandleActionStackableSplitToContainer(stack, stackFoundInContainer, stackRootOwner, container, containerRootOwner, newStack, placementPosition, amount);
            }
        }

        private bool DoHandleActionStackableSplitToContainer(WorldObject stack, Container stackFoundInContainer, Container stackRootOwner, Container container, Container containerRootOwner, WorldObject newStack, int placementPosition, int amount)
        {
            //Console.WriteLine($"{Name}.DoHandleActionStackableSplitToContainer({stack?.Name}, {stackFoundInContainer?.Name}, {stackRootOwner?.Name}, {container?.Name}, {containerRootOwner?.Name}, {newStack?.Name}, {placementPosition}, {amount})");

            // Before we modify the original stack, we make sure we can add the new stack
            if (!container.TryAddToInventory(newStack, placementPosition, true))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryAddToInventory failed!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stack.Guid.Full));
                return false;
            }

            // fix: deduct source stack BEFORE notifying client — if AdjustStack fails after GameMessageCreateObject,
            // the client believes the new stack exists but the source was never reduced, creating a dupe.
            var oldStackSize = stack.StackSize;
            // Account Vault: both halves held until SaveStacks below has them (a save under way takes both or tries again)
            // - also a carried stack that came out of a strongbox and is not written yet: that write has the smaller stack, so the new one goes with it
            var hold = stackFoundInContainer is VaultPage || container is VaultPage || VaultManager.IsUnwritten(stack) ? VaultManager.HoldStacks(stack, newStack) : 0;
            var stacksSaved = false;
            try
            {
                if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))
                {
                    // Undo the TryAddToInventory so no orphaned stack is left in the container
                    if (!container.TryRemoveFromInventory(newStack.Guid))
                        log.Warn($"{Name}.DoHandleActionStackableSplitToContainer - rollback failed: could not remove newStack 0x{newStack.Guid} from container 0x{container.Guid}");
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stack.Guid.Full));
                    return false;
                }

                // Both operations succeeded — safe to update encumbrance and notify client
                if (container != containerRootOwner && containerRootOwner != null)
                {
                    containerRootOwner.EncumbranceVal += (stack.StackUnitEncumbrance * amount);
                    containerRootOwner.Value += (stack.StackUnitValue * amount);
                }

                Session.Network.EnqueueSend(new GameMessageCreateObject(newStack));
                Session.Network.EnqueueSend(new GameEventItemServerSaysContainId(Session, newStack, container));

                var newStackSize = stack.StackSize;
                log.Debug($"[STACK SPLIT] Original stack {stack.Name} (0x{stack.Guid}) | Old StackSize={oldStackSize} | New StackSize={newStackSize} | Amount split={amount} | ChangesDetected={stack.ChangesDetected}");

                if (stackRootOwner == null)
                    EnqueueBroadcast(new GameMessageSetStackSize(stack));
                else
                    Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));

                // CRITICAL: Save the original stack immediately after reducing its StackSize
                // This ensures the StackSize change is persisted to the database before logout
                // Without this, the original stack might retain its old StackSize on reload if there's a cache issue
                // However, if a batch save is in progress, skip the immediate save to avoid duplicate saves
                // The batch save will handle it (and now syncs StackSize correctly)
                if (hold != 0)
                {
                    VaultManager.SaveStacks(stack, newStack);   // Account Vault: both or neither - a crash between two saves made or lost the split part
                    stacksSaved = true;
                }
                else if (stack.ChangesDetected)
                {
                    // Only save immediately if not already in a batch save
                    // If batch save is in progress, the StackSize sync we added will ensure correct value is saved
                    if (!stack.SaveInProgress)
                    {
                        log.Debug($"[STACK SPLIT] Saving original stack {stack.Name} (0x{stack.Guid}) with StackSize={newStackSize}");
                        stack.SaveBiotaToDatabase();
                    }
                    else
                    {
                        log.Debug($"[STACK SPLIT] Original stack {stack.Name} (0x{stack.Guid}) has SaveInProgress=true, skipping immediate save (will be handled by batch save with StackSize sync)");
                    }
                }
                else
                {
                    log.Warn($"[STACK SPLIT] Original stack {stack.Name} (0x{stack.Guid}) does NOT have ChangesDetected=true after AdjustStack! StackSize={oldStackSize}->{newStackSize}");
                }
            }
            finally
            {
                if (hold != 0)
                    VaultManager.ReleaseHold(hold, stacksSaved ? Array.Empty<WorldObject>() : new[] { stack, newStack });   // SaveStacks has both halves now, or nothing changed (a removed newStack is left out)
            }

            PyrealLedger.OnItemMoved(this, newStack, amount, stackRootOwner, containerRootOwner);

            // Log chest deposit for splits from player to chest
            bool isChestDeposit = stackRootOwner == this &&  
                                  containerRootOwner != this && 
                                  container is Container &&
                                  container.WeenieType != WeenieType.Corpse &&
                                  !(container is Player);
            if (isChestDeposit)
            {
                try
                {
                    TransferLogger.LogChestDeposit(this, newStack, container);
                }
                catch (Exception ex)
                {
                    log.Error($"Error logging chest deposit (split): {ex.Message}");
                }
            }

            // Log chest withdrawal for splits from chest to player
            bool isChestWithdrawal = stackRootOwner is Container && 
                                     stackRootOwner.WeenieType != WeenieType.Corpse &&
                                     !(stackRootOwner is Player) && 
                                     containerRootOwner == this;
            if (isChestWithdrawal)
            {
                try
                {
                    TransferLogger.LogChestWithdrawal(this, newStack, stackRootOwner as Container);
                }
                catch (Exception ex)
                {
                    log.Error($"Error logging chest withdrawal (split): {ex.Message}");
                }
            }

            // Log ground pickup for splits from ground to player
            bool isGroundPickup = stackRootOwner == null && containerRootOwner == this;
            if (isGroundPickup)
            {
                try
                {
                    TransferLogger.LogGroundPickup(this, newStack, amount);
                    
                    // Admin audit logging
                    if (Session.AccessLevel >= AccessLevel.Admin)
                    {
                        var stackMsg = amount != 1 ? $"{amount} " : "";
                        PlayerManager.BroadcastToAuditChannel(this, $"Admin {Name} picked up {stackMsg}{newStack.Name} at {Location?.ToString() ?? "Unknown Location"}.");
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"Error logging ground pickup (split): {ex.Message}");
                }
            }

            return true;
        }

        /// <summary>
        /// This method processes the Game Action (F7B1) Stackable Split To 3D (0x0056)
        /// This is raised when we:
        /// - try to split a stack onto the landblock
        /// </summary>
        public void HandleActionStackableSplitTo3D(uint stackId, int amount)
        {
            if (amount <= 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split item with invalid amount ({3}) 0x{2:X8}.", Guid.Full, Name, stackId, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            var stack = FindObject(new ObjectGuid(stackId), SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out var stackFoundInContainer, out var stackRootOwner, out _);

            if (stack == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Stack not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            var isStackable = stack is Stackable;
            if (!isStackable)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split an item 0x{2:X8}:{3} that is not stackable.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                //Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot split that!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.StackSize == null || stack.StackSize == 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split invalid item 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Stack not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.StackSize <= amount)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split item with invalid amount ({4}) 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.IsAttunedOrContainsAttuned)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.AttunedItem));
                return;
            }

            if (IsTrading && stack.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.TradeItemBeingTraded));
                return;
            }

            var actionChain = StartPickupChain();

            actionChain.AddAction(this, ActionType.PlayerInventory_StackableSplitToLandblock, () =>
            {
                DelayedActionRuns();   // the motion's wait is over, whatever follows

                if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to drop the item
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                    return;
                }

                if (VaultManager.OverStorageWindow(this, stackId))   // a quick drag: its hold came after the drop was asked for
                {
                    EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance));
                    return;
                }

                // the stack may have been given away, traded, merged or moved during the animation: it has to be where it was
                if (FindObject(new ObjectGuid(stackId), SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out var foundInNow, out _, out _) != stack
                    || foundInNow != stackFoundInContainer)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split failed!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                    EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance));
                    return;
                }

                // Account Vault: a carried stack that came out of a strongbox and is not written yet - that write has the smaller stack, so the new one goes with it
                var hold = VaultManager.IsUnwritten(stack) ? VaultManager.HoldStacks(stack, null) : 0;
                var stacksSaved = false;
                try
                {
                    if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance));
                        return;
                    }

                    Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));

                    var newStack = WorldObjectFactory.CreateNewWorldObject(stack.WeenieClassId);

                    if (newStack == null)
                    {
                        // this should never happen under normal circumstances,
                        // but can happen if the player has an item in their inventory that is no longer in the world database
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    // an earned augmentation gem keeps its stamp when split (stacks of 1,000, AugGems): the weenie knows none of it
                    ACE.Server.Managers.ZoneControl.AugGems.CopyStamp(stack, newStack);
                    // an item bounty keeps its terms when split (stacks of 1,000 since 2026-12-04): the weenie would roll new ones
                    ItemBounties.CopyTerms(stack, newStack);
                    // a Bag of Vengeance keeps its species when split (stacks since 2026-12-12): the weenie names none
                    ACE.Server.Entity.GearEssences.CopyVengeanceSpecies(stack, newStack);

                    newStack.SetStackSize(amount);

                    Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                    if (stack.WeenieType == WeenieType.Coin)
                        UpdateCoinValue();

                    if (TryDropItem(newStack))
                    {
                        if (hold != 0)
                        {
                            VaultManager.SaveStacks(stack, newStack);   // both or neither
                            stacksSaved = true;
                        }

                        EnqueueBroadcast(new GameMessageSound(Guid, Sound.DropItem));

                        // earned augmentation gems out of the pack: the hunting card counts carried gems (AugGems)
                        ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, newStack);

                        PyrealLedger.OnItemMoved(this, newStack, amount, this, null);

                        // Log the stack split to ground
                        try
                        {
                            TransferLogger.LogGroundDrop(this, newStack);
                        }
                        catch (Exception ex)
                        {
                            log.Error($"Error logging stack split to ground: {ex.Message}");
                        }
                    }
                    else
                    {
                        // restore original stack
                        if (AdjustStack(stack, amount, stackFoundInContainer, stackRootOwner))
                        {
                            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                            if (stack.WeenieType == WeenieType.Coin)
                                UpdateCoinValue();
                        }
                        else
                            log.WarnFormat("Partial stack 0x{0:X8}:{1} for player {2} lost from HandleActionStackableSplitTo3D failure.", stack.Guid.Full, stack.Name, Name);

                        newStack.Destroy();
                    }
                }
                finally
                {
                    if (hold != 0)
                        VaultManager.ReleaseHold(hold, stacksSaved ? Array.Empty<WorldObject>() : new[] { stack });
                }

                var returnStance = new Motion(CurrentMotionState.Stance);
                EnqueueBroadcastMotion(returnStance);
            });

            actionChain.EnqueueChain();
        }

        public void HandleActionStackableSplitToWield(uint stackId, EquipMask wieldedLocation, int amount)
        {
            //Console.WriteLine($"{Name}.HandleActionStackableSplitToWield({stackId:X8}, {wieldedLocation}, {amount})");

            if (amount <= 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split item with invalid amount ({3}) 0x{2:X8}.", Guid.Full, Name, stackId, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            var stack = FindObject(new ObjectGuid(stackId), SearchLocations.LocationsICanMove, out var stackFoundInContainer, out var stackRootOwner, out _);

            if (stack == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Source stack not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (!stack.Guid.IsDynamic() || stack.Stuck)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to move item 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            var isStackable = stack is Stackable;
            if (!isStackable)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split an item 0x{2:X8}:{3} that is not stackable.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                //Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot split that!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stackRootOwner != this && !HasEnoughBurdenToAddToInventory(stack))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You are too encumbered to carry that!"));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.StackSize == null || stack.StackSize == 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split invalid item 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Stack not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stack.StackSize <= amount)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to split item with invalid amount ({4}) 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (IsTrading && stack.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.TradeItemBeingTraded));
                return;
            }

            if (stack.IsAttunedOrContainsAttuned)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (!stack.ValidLocations.HasValue || stack.ValidLocations == EquipMask.None)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to wield item 0x{2:X8}:{3} to {4} (0x{4:X}), not in item's validlocatiions {5} (0x{5:X}).", Guid.Full, Name, stack.Guid.Full, stack.Name, wieldedLocation, stack.ValidLocations ?? 0);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.InvalidInventoryLocation));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                return;
            }

            if (stackRootOwner != this) // Movement is between the player and the world
            {
                if (stackRootOwner is Vendor)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot merge from vendor")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                    return;
                }

                WorldObject moveToObject;

                moveToObject = stackRootOwner ?? stack;

                var stackOriginalContainer = stack.ContainerId;

                CreateMoveToChain(moveToObject, (success) =>
                {
                    if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to split the item
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    if (!success)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    // We make sure the stack is still valid. It could have changed during our movement
                    if (stackOriginalContainer != stack.ContainerId || stack.StackSize < amount)
                    {
                        log.DebugFormat("Player 0x{0:X8}:{1} tried to split an item that's no longer valid 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split failed!")); // Custom error message
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    StartPickup();

                    var pickupMotion = GetPickupMotion(moveToObject);
                    var pickupChain = AddPickupChainToMoveToChain(pickupMotion);

                    pickupChain.AddAction(this, ActionType.PlayerInventory_StackableSplitToWield, () =>
                    {
                        // We make sure the stack is still valid. It could have changed during our pickup animation
                        if (stackOriginalContainer != stack.ContainerId || stack.StackSize < amount)
                        {
                            log.DebugFormat("Player 0x{0:X8}:{1} tried to split an item that's no longer valid 0x{2:X8}:{3}.", Guid.Full, Name, stack.Guid.Full, stack.Name);
                            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Split failed!")); // Custom error message
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (!StrongboxStillOpen(stackId, stackRootOwner, null))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // Account Vault: held until SaveStacks below has both halves (a save under way takes it along or tries again)
                        // - also a stack on the ground that came out of a strongbox and is not written yet
                        var hold = stackRootOwner is VaultPage || VaultManager.IsUnwritten(stack) ? VaultManager.HoldStacks(stack, null) : 0;
                        var stacksSaved = false;
                        try
                        {
                            if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))
                            {
                                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                                EnqueuePickupDone(pickupMotion);   // the pickup ends: no busy player after a failed split
                                return;
                            }

                            if (stackRootOwner == null)
                                EnqueueBroadcast(new GameMessageSetStackSize(stack));
                            else
                                Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));

                            var newStack = WorldObjectFactory.CreateNewWorldObject(stack.WeenieClassId);

                            if (newStack == null)
                            {
                                // this should never happen under normal circumstances,
                                // but can happen if the player has an item in their inventory that is no longer in the world database
                                if (AdjustStack(stack, amount, stackFoundInContainer, stackRootOwner))   // no new stack: the units go back
                                {
                                    if (stackRootOwner == null)
                                        EnqueueBroadcast(new GameMessageSetStackSize(stack));
                                    else
                                        Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));
                                }
                                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                                EnqueuePickupDone(pickupMotion);
                                return;
                            }

                            // an earned augmentation gem keeps its stamp when split (stacks of 1,000, AugGems): the weenie knows none of it
                            ACE.Server.Managers.ZoneControl.AugGems.CopyStamp(stack, newStack);
                            // an item bounty keeps its terms when split (stacks of 1,000 since 2026-12-04): the weenie would roll new ones
                            ItemBounties.CopyTerms(stack, newStack);
                            // a Bag of Vengeance keeps its species when split (stacks since 2026-12-12): the weenie names none
                            ACE.Server.Entity.GearEssences.CopyVengeanceSpecies(stack, newStack);

                            newStack.SetStackSize(amount);

                            if (hold != 0)   // the new stack is held too: wielding would save it alone
                            {
                                var both = VaultManager.HoldStacks(stack, newStack);
                                VaultManager.ReleaseHold(hold);
                                hold = both;
                            }

                            if (DoHandleActionGetAndWieldItem(newStack, stackFoundInContainer, stackRootOwner, false, wieldedLocation, true))
                            {
                                if (hold != 0)
                                {
                                    VaultManager.SaveStacks(stack, newStack);   // Account Vault: both or neither
                                    stacksSaved = true;
                                }

                                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                                if (stack.WeenieType == WeenieType.Coin)
                                    UpdateCoinValue();

                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.PickUpItem));

                                TrackObject(newStack);
                            }
                            else
                            {
                                // restore original stack
                                if (AdjustStack(stack, amount, stackFoundInContainer, stackRootOwner))
                                {
                                    Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                                    if (stack.WeenieType == WeenieType.Coin)
                                        UpdateCoinValue();

                                    if (stackRootOwner == null)
                                        EnqueueBroadcast(new GameMessageSetStackSize(stack));
                                    else
                                        Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));
                                }
                                else
                                    log.WarnFormat("Partial stack 0x{0:X8}:{1} for player {2} lost from HandleActionStackableSplitToWield failure.", stack.Guid.Full, stack.Name, Name);

                                newStack.Destroy();
                            }
                        }
                        finally
                        {
                            if (hold != 0)
                                VaultManager.ReleaseHold(hold, stacksSaved ? Array.Empty<WorldObject>() : new[] { stack });
                        }
                        EnqueuePickupDone(pickupMotion);
                    });

                    pickupChain.EnqueueChain();

                }, null, false);    // if player is within UseRadius of moveToTarget, do not perform rotation
            }
            else // This is a self-contained movement
            {
                // Account Vault: a carried stack that came out of a strongbox and is not written yet - that write has the smaller stack, so the new one goes with it
                var hold = VaultManager.IsUnwritten(stack) ? VaultManager.HoldStacks(stack, null) : 0;
                var stacksSaved = false;
                try
                {
                    if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId, WeenieError.ActionCancelled));
                        return;
                    }

                    Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));

                    var newStack = WorldObjectFactory.CreateNewWorldObject(stack.WeenieClassId);

                    if (newStack == null)
                    {
                        // this should never happen under normal circumstances,
                        // but can happen if the player has an item in their inventory that is no longer in the world database
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, stackId));
                        return;
                    }

                    // an earned augmentation gem keeps its stamp when split (stacks of 1,000, AugGems): the weenie knows none of it
                    ACE.Server.Managers.ZoneControl.AugGems.CopyStamp(stack, newStack);
                    // an item bounty keeps its terms when split (stacks of 1,000 since 2026-12-04): the weenie would roll new ones
                    ItemBounties.CopyTerms(stack, newStack);
                    // a Bag of Vengeance keeps its species when split (stacks since 2026-12-12): the weenie names none
                    ACE.Server.Entity.GearEssences.CopyVengeanceSpecies(stack, newStack);

                    newStack.SetStackSize(amount);

                    if (hold != 0)   // the new stack is held too: wielding would save it alone
                    {
                        var both = VaultManager.HoldStacks(stack, newStack);
                        VaultManager.ReleaseHold(hold);
                        hold = both;
                    }

                    if (!DoHandleActionGetAndWieldItem(newStack, stackFoundInContainer, stackRootOwner, false, wieldedLocation, true))
                    {
                        // restore original stack
                        if (AdjustStack(stack, amount, stackFoundInContainer, stackRootOwner))
                        {
                            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                            if (stack.WeenieType == WeenieType.Coin)
                                UpdateCoinValue();

                            Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));
                        }
                        else
                            log.WarnFormat("Partial stack 0x{0:X8}:{1} for player {2} lost from HandleActionStackableSplitToWield failure.", stack.Guid.Full, stack.Name, Name);

                        newStack.Destroy();
                    }
                    else
                    {
                        if (hold != 0)
                        {
                            VaultManager.SaveStacks(stack, newStack);   // both or neither
                            stacksSaved = true;
                        }

                        TrackObject(newStack);
                    }
                }
                finally
                {
                    if (hold != 0)
                        VaultManager.ReleaseHold(hold, stacksSaved ? Array.Empty<WorldObject>() : new[] { stack });
                }
            }
        }

        /// <summary>
        /// This method processes the Game Action (F7B1) Stackable Merge (0x0054)
        /// This is raised when we:
        /// - try to merge two stacks stack in the same container
        /// - try to merge two stacks stack in different container
        /// - try to merge a stack from the landblock into a container
        /// - try to split a stack into a different container that has a stack that can support a merge
        /// </summary>
        public void HandleActionStackableMerge(uint mergeFromGuid, uint mergeToGuid, int amount)
        {
            //Console.WriteLine($"HandleActionStackableMerge({mergeFromGuid:X8}, {mergeToGuid:X8}, {amount})");

            if (amount <= 0)
            {
                log.WarnFormat("Player 0x{0}:{1} tried to merge item with invalid amount ({3}) 0x{2:X8}.", Guid.Full, Name, mergeFromGuid, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Merge amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            var sourceStack = FindObject(mergeFromGuid, SearchLocations.LocationsICanMove, out _, out var sourceStackRootOwner, out _);
            var targetStack = FindObject(mergeToGuid, SearchLocations.LocationsICanMove, out _, out var targetStackRootOwner, out _);
            

            if (sourceStack == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Source stack not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (!sourceStack.Guid.IsDynamic() || sourceStack.Stuck)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to move item 0x{2:X8}:{3}.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            // Account Vault: the open strongbox trades only with the player's own packs (as PutItemInContainer does)
            if (targetStack != null && sourceStackRootOwner != this && targetStackRootOwner != this && sourceStackRootOwner != targetStackRootOwner
                && (sourceStackRootOwner is VaultPage || targetStackRootOwner is VaultPage))
            {
                SendTransientError($"You must first pick up the {sourceStack.Name}");
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (sourceStackRootOwner != this && targetStackRootOwner == this && !HasEnoughBurdenToAddToInventory(sourceStack))
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You are too encumbered to carry that!"));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (targetStack == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Target stack not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (!targetStack.Guid.IsDynamic() || targetStack.Stuck)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to move item 0x{2:X8}:{3}.", Guid.Full, Name, targetStack.Guid.Full, targetStack.Name);
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.Stuck));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeToGuid));
                return;
            }

            if (targetStackRootOwner is Corpse)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You cannot put {sourceStack.Name} in that.")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (targetStack.Container is VaultPage && sourceStack.Container != targetStack.Container && VaultManager.WhyNotStored(sourceStack) is string excluded)   // Account Vault: as PutItemInContainer
            {
                SendTransientError(excluded);
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            var sourceIsStackable = sourceStack is Stackable;
            var targetIsStackable = targetStack is Stackable;
            if (!sourceIsStackable || !targetIsStackable)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot merge those items!")); // Custom error message
                if (!sourceIsStackable)
                {
                    log.WarnFormat("Player 0x{0:X8}:{1} tried to merge an item 0x{2:X8}:{3} that is not stackable.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name);
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                }
                else
                {
                    log.WarnFormat("Player 0x{0:X8}:{1} tried to merge an item 0x{2:X8}:{3} that is not stackable.", Guid.Full, Name, targetStack.Guid.Full, targetStack.Name);
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeToGuid));
                }
                return;
            }

            if (sourceStack.WeenieClassId != targetStack.WeenieClassId)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to merge different items 0x{2:X8}:{3} and 0x{4:X8}:{5}.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name, targetStack.Guid.Full, targetStack.Name);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Stacks not compatible!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.YouCannotMergeDifferentStacks));
                return;
            }

            // earned augmentation gems stack to 1,000 (AugGems) with one earner and tier stamp per stack: gems only join a stack stamped
            // the same, with room for them. The client picks the target by wcid alone (a loot click tops up the first stack it
            // finds), so a merge the target cannot take goes to a carried stack that can, or into the target's pack as a stack of
            // its own; one into a stack that is not ours is refused
            if (ACE.Server.Managers.ZoneControl.AugGems.IsAugGem(sourceStack))
            {
                ACE.Server.Managers.ZoneControl.AugGems.MakeStackable(sourceStack);
                ACE.Server.Managers.ZoneControl.AugGems.MakeStackable(targetStack);

                if (!ACE.Server.Managers.ZoneControl.AugGems.StacksMatch(sourceStack, targetStack)
                    || (targetStack.StackSize ?? 1) + amount > (targetStack.MaxStackSize ?? 1))
                {
                    var gemStack = targetStackRootOwner == this ? ACE.Server.Managers.ZoneControl.AugGems.FindStackFor(this, sourceStack, amount) : null;
                    if (gemStack != null)
                        targetStack = gemStack;
                    else if (targetStackRootOwner == this)
                    {
                        var gemContainerGuid = (targetStack.Container ?? this).Guid.Full;
                        if (amount >= (sourceStack.StackSize ?? 1))
                            HandleActionPutItemInContainer(mergeFromGuid, gemContainerGuid);
                        else
                            HandleActionStackableSplitToContainer(mergeFromGuid, gemContainerGuid, 0, amount);
                        return;
                    }
                    else
                    {
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Those gems were earned differently and cannot share a stack."));
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.YouCannotMergeDifferentStacks));
                        return;
                    }
                }
            }

            if (sourceStack.StackSize == null || sourceStack.StackSize == 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to merge invalid source item 0x{2:X8}:{3}.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Stack not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            // Item bounties stack to 1,000 (owner 2026-12-04) with ONE set of terms per stack: a merge keeps the target's kill
            // count and tier, so a bounty only joins the same terms (ItemBounties.StacksMatch). The client aims a loot or ground
            // pickup at a stack by wcid alone: one that stack can't take goes to a carried stack that can, else into a pack with
            // a free slot as a stack of its own. Any other merge of different terms is refused, with the reason. A vendor's goods
            // and a bad amount are left to the checks below
            if (!(sourceStackRootOwner is Vendor) && amount > 0 && amount <= sourceStack.StackSize
                && (ItemBounties.IsBountyItem(sourceStack) || ItemBounties.IsBountyItem(targetStack))
                && (!ItemBounties.StacksMatch(sourceStack, targetStack) || (targetStack.StackSize ?? 1) + amount > (targetStack.MaxStackSize ?? 1)))
            {
                if (sourceStackRootOwner != this && targetStackRootOwner == this)
                {
                    var matchingStack = ItemBounties.FindStackFor(this, sourceStack, amount);
                    if (matchingStack != null)
                        targetStack = matchingStack;
                    else
                    {
                        var intoPack = PackForLootedBounty(targetStack);
                        if (amount >= sourceStack.StackSize)
                            HandleActionPutItemInContainer(mergeFromGuid, intoPack.Guid.Full);
                        else
                            HandleActionStackableSplitToContainer(mergeFromGuid, intoPack.Guid.Full, 0, amount);
                        return;
                    }
                }
                else if (!ItemBounties.StacksMatch(sourceStack, targetStack))
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Those bounties have different terms, such as the kill count or tier, so they can't share a stack."));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.YouCannotMergeDifferentStacks));
                    return;
                }
                // the same terms with no room left: refused below, as for any full stack
            }

            // Bags of Vengeance stack (owner 2026-12-12) with ONE species per stack: a merge keeps the target's, so a bag only
            // joins the same species (GearEssences.VengeanceStacksMatch). As for bounties, a loot or ground pickup the target
            // can't take goes to a carried stack that can, else into a pack as a stack of its own; any other merge is refused
            if (!(sourceStackRootOwner is Vendor) && amount > 0 && amount <= sourceStack.StackSize
                && (ACE.Server.Entity.GearEssences.IsVengeanceBag(sourceStack) || ACE.Server.Entity.GearEssences.IsVengeanceBag(targetStack)))
            {
                ACE.Server.Entity.GearEssences.MakeVengeanceStackable(sourceStack);
                ACE.Server.Entity.GearEssences.MakeVengeanceStackable(targetStack);

                if (!ACE.Server.Entity.GearEssences.VengeanceStacksMatch(sourceStack, targetStack)
                    || (targetStack.StackSize ?? 1) + amount > (targetStack.MaxStackSize ?? 1))
                {
                    if (sourceStackRootOwner != this && targetStackRootOwner == this)
                    {
                        var matchingBags = ACE.Server.Entity.GearEssences.FindVengeanceStackFor(this, sourceStack, amount);
                        if (matchingBags != null)
                            targetStack = matchingBags;
                        else
                        {
                            var intoPack = PackForLootedBounty(targetStack);
                            if (amount >= sourceStack.StackSize)
                                HandleActionPutItemInContainer(mergeFromGuid, intoPack.Guid.Full);
                            else
                                HandleActionStackableSplitToContainer(mergeFromGuid, intoPack.Guid.Full, 0, amount);
                            return;
                        }
                    }
                    else if (!ACE.Server.Entity.GearEssences.VengeanceStacksMatch(sourceStack, targetStack))
                    {
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Those Bags of Vengeance name different monsters, so they can't share a stack."));
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.YouCannotMergeDifferentStacks));
                        return;
                    }
                    // the same species with no room left: refused below, as for any full stack
                }
            }

            if (targetStack.StackSize == null || targetStack.StackSize == 0 || targetStack.StackSize == targetStack.MaxStackSize)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to merge invalid target item 0x{2:X8}:{3}.", Guid.Full, Name, targetStack.Guid.Full, targetStack.Name);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Target not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (sourceStack.StackSize < amount)
            {
                log.WarnFormat("Player 0x{0}:{1} tried to merge item with invalid amount ({4}) 0x{2:X8}:{3}.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Merge amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid));
                return;
            }

            if (targetStackRootOwner == this && !CanMergeToInventory(sourceStack, targetStack, amount))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, sourceStack.Guid.Full, WeenieError.None));
                return;
            }

            if (IsTrading)
            {
                if (sourceStack.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.TradeItemBeingTraded));
                    return;
                }
                if (targetStack.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeToGuid, WeenieError.TradeItemBeingTraded));
                    return;
                }
            }

            if (sourceStack.IsAttunedOrContainsAttuned && (sourceStackRootOwner == this || sourceStackRootOwner is VaultPage) && targetStackRootOwner != this
                && !(targetStack.Container is VaultPage attunedTargetPage && attunedTargetPage.AcceptsAttunedFrom(this)))
            {
                if (targetStack.Container is VaultPage)
                    SendTransientError($"{sourceStack.Name} is attuned - it only goes in your Personal Strongbox");
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, sourceStack.Guid.Full));
                return;
            }

            if ((sourceStackRootOwner == this && targetStackRootOwner != this)  || (sourceStackRootOwner != this && targetStackRootOwner == this)) // Movement is between the player and the world
            {
                if (sourceStackRootOwner is Vendor)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You cannot merge from vendor")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, sourceStack.Guid.Full));
                    return;
                }

                WorldObject moveToObject;

                if (sourceStackRootOwner == this)
                    moveToObject = targetStackRootOwner ?? targetStack;
                else
                    moveToObject = sourceStackRootOwner ?? sourceStack;

                var sourceStackOriginalContainer = sourceStack.ContainerId;

                CreateMoveToChain(moveToObject, (success) =>
                {
                    if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to split the item
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    if (!success)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    // We make sure the stack is still valid. It could have changed during our movement
                    if (sourceStackOriginalContainer != sourceStack.ContainerId || sourceStack.StackSize < amount)
                    {
                        log.DebugFormat("Player 0x{0}:{1} tried to merge an item that's no longer valid 0x{2:X8}:{3}.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name);
                        Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Merge Failed!")); // Custom error message
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.ActionCancelled));
                        return;
                    }

                    StartPickup();

                    var pickupMotion = GetPickupMotion(moveToObject);
                    var pickupChain = AddPickupChainToMoveToChain(pickupMotion);

                    pickupChain.AddAction(this, ActionType.PlayerInventory_StackableMerge, () =>
                    {
                        // We make sure the stack is still valid. It could have changed during our pickup animation
                        if (sourceStackOriginalContainer != sourceStack.ContainerId || sourceStack.StackSize < amount)
                        {
                            log.DebugFormat("Player 0x{0}:{1} tried to merge an item that's no longer valid 0x{2:X8}:{3}.", Guid.Full, Name, sourceStack.Guid.Full, sourceStack.Name);
                            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Merge Failed!")); // Custom error message
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        if (!StrongboxStillOpen(mergeFromGuid, sourceStackRootOwner, targetStackRootOwner))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // the carried stack aimed at is checked again as the merge lands: one offered in a trade during the walk, or
                        // in a pack offered, would go to the trade partner (CodeRabbit #663). One a trade handed over fails in the
                        // merge itself, which looks the stack up again in the inventory
                        if (targetStackRootOwner == this && IsTrading && (ItemsInTradeWindow.Contains(targetStack.Guid)
                            || (targetStack.Container != null && ItemsInTradeWindow.Contains(targetStack.Container.Guid))))
                        {
                            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"The {targetStack.Name} is in a trade, so the pickup was cancelled."));
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, mergeFromGuid, WeenieError.ActionCancelled));
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }

                        // Earned augmentation gems (stacks of 1,000, AugGems): a loot click that tops up a carried stack checks the
                        // pickup room too - the player's own earned gem with no room left crumbles here, as on a plain pickup, and
                        // anyone else's goes to its earner instead of into this pack
                        if (sourceStackRootOwner is Corpse && (ACE.Server.Managers.ZoneControl.AugGems.CrumbleOnPickup(this, sourceStack, sourceStackRootOwner)
                            || ACE.Server.Managers.ZoneControl.AugGems.SendHomeOnPickup(this, sourceStack, sourceStackRootOwner)))
                        {
                            EnqueuePickupDone(pickupMotion);
                            return;
                        }
                        // ... and gems that come into the pack or leave it count toward the hunting card: sent again once they moved
                        if ((sourceStackRootOwner == this) != (targetStackRootOwner == this))
                            ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, sourceStack);

                        if (DoHandleActionStackableMerge(sourceStack, targetStack, amount))
                        {
                            PyrealLedger.OnItemMoved(this, sourceStack, amount, sourceStackRootOwner, targetStackRootOwner);

                            // Check if this was a ground pickup (source stack was on ground, target is in inventory)
                            if (sourceStackRootOwner == null && targetStackRootOwner == this)
                            {
                                try
                                {
                                    // Capture the merge amount before the stack might be destroyed
                                    TransferLogger.LogGroundPickup(this, sourceStack, amount);
                                }
                                catch (Exception ex)
                                {
                                    log.Error($"Error logging ground pickup in StackableMerge: {ex.Message}");
                                }
                            }

                            // Check if this was a chest withdrawal (source from chest, target in inventory)
                            bool isChestWithdrawal = sourceStackRootOwner is Container && 
                                                     sourceStackRootOwner.WeenieType != WeenieType.Corpse &&
                                                     !(sourceStackRootOwner is Player) && 
                                                     targetStackRootOwner == this;
                            if (isChestWithdrawal)
                            {
                                try
                                {
                                    // Log with the actual merge amount, not the whole stack
                                    TransferLogger.LogChestWithdrawal(this, sourceStack, sourceStackRootOwner as Container, amount);
                                }
                                catch (Exception ex)
                                {
                                    log.Error($"Error logging chest withdrawal in StackableMerge: {ex.Message}");
                                }
                            }

                            // If the client used the R key to merge a partial stack from the landscape, it also tries to add the "ghosted" item of the picked up stack to the inventory as well.
                            if (sourceStackRootOwner != this && sourceStack.StackSize > 0)
                                Session.Network.EnqueueSend(new GameMessageCreateObject(sourceStack));

                            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                            if (sourceStack.WeenieType == WeenieType.Coin)
                                UpdateCoinValue();

                            if (sourceStackRootOwner == this)
                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.DropItem));
                            else if (targetStackRootOwner == this)
                                EnqueueBroadcast(new GameMessageSound(Guid, Sound.PickUpItem));
                        }
                        EnqueuePickupDone(pickupMotion);
                    });

                    pickupChain.EnqueueChain();

                }, null, false);    // if player is within UseRadius of moveToTarget, do not perform rotation

            }
            else // This is a self-contained movement
            {
                var mergeAmount = amount;
                if (DoHandleActionStackableMerge(sourceStack, targetStack, mergeAmount))
                {
                    PyrealLedger.OnItemMoved(this, sourceStack, mergeAmount, sourceStackRootOwner, targetStackRootOwner);

                    // Check if this was a ground pickup (source stack was on ground, target is in inventory)
                    if (sourceStackRootOwner == null && targetStackRootOwner == this)
                    {
                        try
                        {
                            TransferLogger.LogGroundPickup(this, sourceStack, mergeAmount);
                        }
                        catch (Exception ex)
                        {
                            log.Error($"Error logging ground pickup in StackableMerge: {ex.Message}");
                        }
                    }

                    // Check if this was a chest withdrawal (source from chest, target in inventory)
                    bool isChestWithdrawal = sourceStackRootOwner is Container && 
                                             sourceStackRootOwner.WeenieType != WeenieType.Corpse &&
                                             !(sourceStackRootOwner is Player) && 
                                             targetStackRootOwner == this;
                    if (isChestWithdrawal)
                    {
                        try
                        {
                            TransferLogger.LogChestWithdrawal(this, sourceStack, sourceStackRootOwner as Container, mergeAmount);
                        }
                        catch (Exception ex)
                        {
                            log.Error($"Error logging chest withdrawal in StackableMerge: {ex.Message}");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Item bounties (stacks since 2026-12-04): the pack a looted bounty goes into as a stack of its own when no carried stack
        /// can take it - the pack holding the stack the client aimed at, else the first with a free slot (the main pack, then the
        /// side packs in order), else the main pack, where the pickup fails as any pickup into a full pack does. Never a side
        /// pack offered in a trade: the trade partner would receive the bounty. The pickup checks the pack again as the bounty
        /// lands (PickupPackStillOurs), since the walk to it leaves the player free to trade.
        /// </summary>
        private Container PackForLootedBounty(WorldObject aimedAt)
        {
            bool HasRoom(Container pack) => pack.GetFreeInventorySlots(false) > 0 && !(IsTrading && ItemsInTradeWindow.Contains(pack.Guid));

            var aimedPack = aimedAt?.Container as Container ?? this;
            if (HasRoom(aimedPack))
                return aimedPack;
            if (HasRoom(this))
                return this;
            return GetCachedSideContainers().FirstOrDefault(HasRoom) ?? this;
        }

        /// <summary>
        /// The pack a pickup goes into, checked again as the item lands (CodeRabbit #663): the main pack, or a side pack still in
        /// it and not offered in a trade. The walk to the item leaves the player free to trade - only the pickup itself makes them
        /// busy - so a trade can hand the pack over, or offer it, before the item arrives, and the trade partner would receive
        /// what lands in it. Says why and fails the pickup when the pack can't take it. A merge into a carried stack checks that
        /// stack the same way as it lands (HandleActionStackableMerge).
        /// </summary>
        private bool PickupPackStillOurs(Container pack, uint itemGuid)
        {
            if (pack == this || (pack != null && pack.Container == this && !(IsTrading && ItemsInTradeWindow.Contains(pack.Guid))))
                return true;

            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"The {pack?.Name ?? "pack"} is in a trade or no longer in your inventory, so the pickup was cancelled."));
            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
            return false;
        }

        private bool DoHandleActionStackableMerge(WorldObject sourceStack, WorldObject targetStack, int amount)
        {
            //Console.WriteLine($"DoHandleActionStackableMerge({sourceStack?.Name}, {targetStack?.Name}, {amount})");

            var previousSourceStackCheck = sourceStack;
            //var previousTargetStackCheck = targetStack;

            sourceStack = FindObject(sourceStack.Guid, SearchLocations.LocationsICanMove, out _, out var sourceStackRootOwner, out _);
            targetStack = FindObject(targetStack.Guid, SearchLocations.LocationsICanMove, out var targetStackFoundInContainer, out var targetStackRootOwner, out _);

            if (sourceStack == null || targetStack == null || sourceStack == targetStack)   // (a stack merged with itself was used up, and gone)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full, WeenieError.None));
                return false;
            }

            // a stack never merges into itself: consuming the whole source would destroy the stack it is being added to
            if (ReferenceEquals(sourceStack, targetStack) || sourceStack.Guid == targetStack.Guid)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full));
                return false;
            }

            if (targetStack == null || targetStack.MaxStackSize < targetStack.StackSize + amount)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full));
                return false;
            }

            // Account Vault: known before the source may be destroyed below (a full merge out of a strongbox leaves no source)
            // - or a carried stack that came out of one and is not written yet: that write would have one side of this merge without the other
            var touchesStrongbox = sourceStack.Container is VaultPage || targetStack.Container is VaultPage
                || VaultManager.IsUnwritten(sourceStack) || VaultManager.IsUnwritten(targetStack);

            // Account Vault: both stacks are held from before either changes until SaveStacks has them (a save under way takes both or tries again)
            var hold = touchesStrongbox ? VaultManager.HoldStacks(sourceStack, targetStack) : 0;
            var stacksSaved = false;
            try
            {
                if (amount == sourceStack.StackSize && sourceStack.StackSize + targetStack.StackSize <= targetStack.MaxStackSize) // The merge will consume the entire source stack
                {
                    Session.Network.EnqueueSend(new GameMessageInventoryRemoveObject(sourceStack));

                    if (sourceStackRootOwner != null) // item is contained and not on a landblock
                    {
                        var sourceStackRootPlayer = sourceStackRootOwner as Player;

                        // We don't bother to force a db save on inventory removal because we're about to destroy the stack anyway (and that will delete the db entry).
                        if (sourceStackRootOwner.TryRemoveFromInventory(sourceStack.Guid, out var stackToDestroy) ||
                            sourceStackRootPlayer != null && sourceStackRootPlayer.TryDequipObjectWithNetworking(sourceStack.Guid, out stackToDestroy, DequipObjectAction.DequipToPack))  // test case: merge equipped phials with another stack in inventory
                        {
                            stackToDestroy?.Destroy(enqueueDatabaseRemove: !touchesStrongbox);   // a strongbox's: removed together with the write of the other stack, below
                        }
                        else
                        {
                            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full));
                            return false;
                        }
                    }
                    else // item is on the landblock and not contained
                        sourceStack.Destroy();


                    if (!AdjustStack(targetStack, amount, targetStackFoundInContainer, targetStackRootOwner))
                        return false;

                    if (targetStack.CurrentLandblock != null)
                        targetStack.EnqueueBroadcast(new GameMessageSetStackSize(targetStack));
                    else
                        Session.Network.EnqueueSend(new GameMessageSetStackSize(targetStack));
                }
                else // The merge will reduce the size of the source stack
                {
                    previousSourceStackCheck = sourceStack;
                    //previousTargetStackCheck = targetStack;
                    sourceStack = FindObject(sourceStack.Guid, SearchLocations.LocationsICanMove, out var sourceStackFoundInContainer, out sourceStackRootOwner, out _);
                    targetStack = FindObject(targetStack.Guid, SearchLocations.LocationsICanMove, out targetStackFoundInContainer, out targetStackRootOwner, out _);

                    if (sourceStack == null || sourceStack.StackSize < amount)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full));
                        return false;
                    }

                    if (targetStack == null || targetStack.MaxStackSize < targetStack.StackSize + amount)
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full));
                        return false;
                    }

                    if (!AdjustStack(sourceStack, -amount, sourceStackFoundInContainer, sourceStackRootOwner))
                    {
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, previousSourceStackCheck.Guid.Full));
                        return false;
                    }

                    if (sourceStack.CurrentLandblock != null)
                        sourceStack.EnqueueBroadcast(new GameMessageSetStackSize(sourceStack));
                    else
                        Session.Network.EnqueueSend(new GameMessageSetStackSize(sourceStack));

                    if (!AdjustStack(targetStack, amount, targetStackFoundInContainer, targetStackRootOwner))
                        return false;

                    if (targetStack.CurrentLandblock != null)
                        targetStack.EnqueueBroadcast(new GameMessageSetStackSize(targetStack));
                    else
                        Session.Network.EnqueueSend(new GameMessageSetStackSize(targetStack));
                }

                // Account Vault: a strongbox's stack saves now - no landblock saves it later (review 12-10: a merge with it changed only
                // memory - a reload undid it). Both stacks, or the one left and the removal of the one used up, in one transaction: a crash
                // cannot keep one side's change without the other's
                if (touchesStrongbox)
                {
                    VaultManager.SaveStacks(sourceStack, targetStack, sourceStack.IsDestroyed ? sourceStack.Guid.Full : 0);
                    stacksSaved = true;
                }
            }
            finally
            {
                if (hold != 0)
                    VaultManager.ReleaseHold(hold, stacksSaved ? Array.Empty<WorldObject>() : new[] { sourceStack, targetStack });
            }

            var itemFoundOnCorpse = sourceStackRootOwner is Corpse;

            var isFromAPlayerCorpse = false;
            if (itemFoundOnCorpse && sourceStackRootOwner.Level > 0)
                isFromAPlayerCorpse = true;

            if (isFromAPlayerCorpse)
            {
                log.Debug($"[CORPSE] {Name} (0x{Guid}) merged {amount:N0} {(sourceStack.IsDestroyed ? $"which resulted in the destruction" : $"leaving behind {sourceStack.StackSize:N0}")} of {sourceStack.Name} (0x{sourceStack.Guid}) to {targetStack.Name} (0x{targetStack.Guid}) from {sourceStackRootOwner.Name} (0x{sourceStackRootOwner.Guid})");
                targetStack.SaveBiotaToDatabase();
            }

            return true;
        }


        // =============================================
        // Game Action Handlers - Inventory Give/Receive 
        // =============================================

        /// <summary>
        /// This method processes the Game Action (F7B1) Give Object Request (0x00CD)
        /// This is raised when we:
        /// - try to give an object to another player
        /// - try to give an object to an NPC
        /// </summary>
        public void HandleActionGiveObjectRequest(uint targetGuid, uint itemGuid, int amount)
        {
            if (IsBusy || Teleporting || suicideInProgress)
            {
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YoureTooBusy));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (amount <= 0)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to give item with invalid amount ({3}) 0x{2:X8}.", Guid.Full, Name, itemGuid, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Give amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            var target = FindObject(targetGuid, SearchLocations.Landblock, out _, out _, out _) as Container;
            var item = FindObject(itemGuid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out var itemFoundInContainer, out var itemRootOwner, out var itemWasEquipped);

            if (target == null)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Target not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (item == null)
            {
                if (!VaultManager.TellInStorage(this, itemGuid))
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Item not found!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (item.StackSize < amount)
            {
                log.WarnFormat("Player 0x{0:X8}:{1} tried to give item with invalid amount ({4}) 0x{2:X8}:{3}.", Guid.Full, Name, item.Guid.Full, item.Name, amount);
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Give amount not valid!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid));
                return;
            }

            if (IsTrading && item.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.TradeItemBeingTraded));
                return;
            }

            CreateMoveToChain(target, (success) =>
            {
                if (CurrentLandblock == null) // Maybe we were teleported as we were motioning to pick up the item
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                    return;
                }

                if (!success)
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemGuid, WeenieError.ActionCancelled));
                    return;
                }

                if (VaultManager.OverStorageWindow(this, itemGuid))   // a quick drag: its hold came after the give was asked for
                    return;

                if (target is Player targetAsPlayer)
                    GiveObjectToPlayer(targetAsPlayer, item, itemFoundInContainer, itemRootOwner, itemWasEquipped, amount);
                else
                {
                    // LastGivenItemGuid is set inside GiveObjectToNPC after stack split is determined
                    GiveObjectToNPC(target, item, itemFoundInContainer, itemRootOwner, itemWasEquipped, amount);
                }

            });    // if player is within UseRadius of moveToTarget, perform rotation?
        }

        private void GiveObjectToPlayer(Player target, WorldObject item, Container itemFoundInContainer, Container itemRootOwner, bool itemWasEquipped, int amount)
        {
            if (item.IsAttunedOrContainsAttuned)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.AttunedItem));
                return;
            }

            if (IsTrading && item.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.TradeItemBeingTraded));
                return;
            }

            if (target.IsOlthoiPlayer || IsOlthoiPlayer)
            {
                Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "Olthoi cannot trade items with other players!")); // Custom error message
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                return;
            }

            if ((target.Character.CharacterOptions1 & (int)CharacterOptions1.AllowGive) != (int)CharacterOptions1.AllowGive)
            {
                if (!IsAdmin)
                {
                    Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString._IsNotAcceptingGiftsRightNow, target.Name));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    var msg = new GameMessageSystemChat($"{Name} tries to give you {(item.StackSize > 1 ? $"{item.StackSize} " : "")}{item.GetNameWithMaterial(item.StackSize)}.", ChatMessageType.Broadcast);
                    target.Session.Network.EnqueueSend(msg);
                    return;
                }
            }

            if (target.IsLoggingOut)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.None));
                return;
            }

            if (target.IsBusy)
            {
                Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString._IsTooBusyToAcceptGifts, target.Name));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                var msg = new GameMessageSystemChat($"{Name} tries to give you {(item.StackSize > 1 ? $"{item.StackSize} " : "")}{item.GetNameWithMaterial(item.StackSize)}.", ChatMessageType.Broadcast);
                target.Session.Network.EnqueueSend(msg);
                return;
            }

            // TODO: this seems a bit backwards here...
            // the item is removed from the source player's inventory,
            // and it tries to add to target player's inventory (which does the slot/burden checks, and can also independently fail)
            // these slot/burden checks should be done beforehand, before it tries to remove the item from source player

            if (!target.CanAddToInventory(item))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.None));
                return;
            }

            if (item.IsUniqueOrContainsUnique && !target.CheckUniques(item, this))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.None));
                return;
            }

            if (!RemoveItemForGive(item, itemFoundInContainer, itemWasEquipped, itemRootOwner, amount, out WorldObject itemToGive))
                return;

            var actionChain = new ActionChain();
            if (itemWasEquipped)
                actionChain.AddDelaySeconds(0.5f);

            // This is a hack because our Player_Tracking->RemoveTrackedEquippedObject() is doing GameMessageDeleteObject, not GameMessagePickupEvent
            // Without this, when you give an equipped item to a player, the player won't see it appear in their inventory
            // A bug still exists in the following scenario:
            // Player A equips weapon, gives weapon (while equipped) to player B.
            // Player B then gives weapon back to A. Player B is now bugged. The fix is to fix RemoveTrackedEquippedObject

            actionChain.AddAction(this, ActionType.PlayerInventory_GiveObjectToPlayer, () =>
            {
                var ledgerUnits = (long)(itemToGive.StackSize ?? 1);
                bool given;
                using (PyrealLedger.Begin(PyrealLedger.SrcGive, Guid.Full.ToString(), Name))
                    given = target.TryCreateInInventoryWithNetworking(itemToGive, out _);

                if (given)
                    PyrealLedger.OnCurrencyItem(this, itemToGive.WeenieClassId, ledgerUnits, false, PyrealLedger.SrcGive, target.Guid.Full.ToString(), target.Name);

                if (!given)
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryCreateInInventoryWithNetworking failed!")); // Custom error message

                    // todo: So the item isn't lost, we should try to put the item in the players inventory, or if that's full, on the landblock.

                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, itemToGive.Guid.Full));

                    using (PyrealLedger.Begin(PyrealLedger.SrcIgnore))
                    {
                        if (!TryCreateInInventoryWithNetworking(itemToGive))
                            log.WarnFormat("Item 0x{0:X8}:{1} for player {2} lost from GiveObjecttoPlayer failure.", item.Guid.Full, item.Name, Name);
                    }

                    return;
                }

                if (item == itemToGive)
                    Session.Network.EnqueueSend(new GameEventItemServerSaysContainId(Session, item, target));

                var stackSize = itemToGive.StackSize ?? 1;

                var stackMsg = stackSize != 1 ? $"{stackSize:N0} " : "";
                var itemName = itemToGive.GetNameWithMaterial(stackSize);

                Session.Network.EnqueueSend(new GameMessageSystemChat($"You give {target.Name} {stackMsg}{itemName}.", ChatMessageType.Broadcast));

                // send DO to source player if not splitting a stack
                if (item == itemToGive)
                    Session.Network.EnqueueSend(new GameMessageDeleteObject(item));

                target.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} gives you {stackMsg}{itemName}.", ChatMessageType.Broadcast));

                target.EnqueueBroadcast(new GameMessageSound(target.Guid, Sound.ReceiveItem));

                // earned augmentation gems change hands: each side's hunting card counts its own carried gems (AugGems)
                ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, itemToGive);
                ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(target, itemToGive);

                // Admin audit logging
                if (Session.AccessLevel >= AccessLevel.Admin)
                {
                    var itemDesc = $"{stackMsg}{itemName}";
                    if (itemToGive is Container container && container.Inventory.Count > 0)
                    {
                        itemDesc += " (Container with items)";
                    }
                    PlayerManager.BroadcastToAuditChannel(this, $"Admin {Name} gave {itemDesc} (0x{itemToGive.Guid:X8}) to {target.Name}.");
                }

                // Log the direct give for transfer monitoring
                try
                {
                    TransferLogger.LogDirectGive(this, target, itemToGive, (int)(itemToGive.StackSize ?? 1));
                }
                catch (Exception ex)
                {
                    log.Error($"Error logging direct give: {ex.Message}");
                }
            });

            actionChain.EnqueueChain();
        }

        /// <summary>
        /// Bank lock (/banklock): true, with the item bounced back and the player told why, when the NPC deals with this hand-in
        /// through the bank (BankLock.UsesBank follows the set and its branches). A locked player keeps the item rather than
        /// hand it over for nothing. False for an unlocked player, or a set (or none) that does not touch the bank.
        /// </summary>
        private bool RefuseHandInToLockedBank(WorldObject target, WorldObject item, PropertiesEmote emoteSet)
        {
            if (!IsBankLocked || !BankLock.UsesBank(emoteSet, target.Biota.PropertiesEmote))
                return false;

            Session.Network.EnqueueSend(new GameMessageSystemChat($"{target.Name} uses your bank for that, and your bank is locked.", ChatMessageType.Broadcast));
            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
            return true;
        }

        /// <summary>
        /// Hands an item to an NPC. Town Crier IOUs, forge smiths and Paragon Collectors are handed off to their own code first
        /// (smiths and collectors never take the item here); otherwise the NPC's Give / Refuse emote for the item decides, or
        /// AiAcceptEverything takes it.
        /// </summary>
        private void GiveObjectToNPC(WorldObject target, WorldObject item, Container itemFoundInContainer, Container itemRootOwner, bool itemWasEquipped, int amount)
        {
            if (target == null || item == null) return;

            if (item.Name == "IOU" && item.WeenieType == WeenieType.Book && target.Name == "Town Crier")
            {
                HandleIOUTurnIn(target, item);
                return;
            }

            if (IsOlthoiPlayer && target.CreatureType != ACE.Entity.Enum.CreatureType.Olthoi)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString._CowersFromYou, target.Name));
                return;
            }

            if (target.EmoteManager.IsBusy)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString.AiRefuseItemDuringEmote, target.Name));
                return;
            }

            if (IsTrading && item.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.TradeItemBeingTraded));
                return;
            }

            // Earned augmentation gems are bound to their earner (owner 2026-12-05, AugGems.Protect): no NPC takes one - not the
            // Town Crier, a collector, a community goal, a forge smith or a Give emote - nor a pack holding one, whose contents
            // would go with it
            if (ACE.Server.Managers.ZoneControl.AugGems.HoldsEarnedGem(item))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                SendTransientError(ACE.Server.Managers.ZoneControl.AugGems.NoGiveLine(
                    ACE.Server.Managers.ZoneControl.AugGems.IsEarnedGem(item) ? null : (item.Name ?? "pack")));
                return;
            }

            // Player market: the broker takes the whole item into the account's market stash (MarketService.Stash). The client is
            // told the give failed first; the stash then removes the item from the pack itself, or leaves it with a reason.
            if (target.GetProperty(PropertyBool.MarketBroker) == true)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                var refusal = ACE.Server.Market.MarketService.BrokerTakeRefusal(item, amount);
                if (refusal != null)
                {
                    Session.Network.EnqueueSend(new GameMessageSystemChat($"{target.Name} tells you, \"{refusal}\"", ChatMessageType.Tell));
                    return;
                }
                var brokerName = target.Name;
                ACE.Server.Market.MarketService.Stash(this, item.Guid.Full, (id, msg) =>
                    Session?.Network?.EnqueueSend(new GameMessageSystemChat($"{brokerName} tells you, \"{msg}\"", ChatMessageType.Tell)));
                return;
            }

            // Blacksmithing: a forge smith never takes the weapon. It notes it as the main weapon, or offers the forge.
            if (target.GetProperty(PropertyBool.ForgeSmith) == true)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                ACE.Server.Entity.ForgeService.HandleGive(this, target, item);
                return;
            }

            // Paragon Collector: the item stays with the player; a finished Paragon / Illuminated / Quiddity item is offered
            // for luminance in a popup and only taken on Yes.
            if (target.GetProperty(PropertyBool.ParagonCollector) == true)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));

                // bank lock (/banklock): the collector pays into the bank, which takes nothing in while locked
                if (IsBankLocked)
                {
                    Session.Network.EnqueueSend(new GameMessageSystemChat($"{target.Name} pays into your bank, and your bank is locked.", ChatMessageType.Broadcast));
                    return;
                }

                ACE.Server.Entity.ParagonCollectorService.HandleGive(this, target, item, itemWasEquipped);
                return;
            }

            // Community goal NPC: the client is told the give failed (the item stays put), then the goal takes as much of the
            // stack as still counts (CommunityGoalManager.HandleGive) - every item of a stack, not one per hand-in.
            if (ACE.Server.Managers.CommunityGoals.CommunityGoalManager.TakesGive(target, item))
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                ACE.Server.Managers.CommunityGoals.CommunityGoalManager.HandleGive(this, target, item, itemWasEquipped, amount);
                return;
            }

            var acceptAll = target.AiAcceptEverything && !item.IsStickyAttunedOrContainsStickyAttuned;

            if (target.HasGiveOrRefuseEmoteForItem(Session, item, out var emoteResult) || acceptAll)
            {
                if (acceptAll || (emoteResult.Category == EmoteCategory.Give && target.AllowGive))
                {
                    // bank lock (/banklock): an accept-everything NPC with no Give set for the item has no emote to look at
                    if (RefuseHandInToLockedBank(target, item, emoteResult))
                        return;

                    // Pre-removal gate: verify the player can carry the rewards BEFORE consuming the
                    // turn-in. The reward emote chain runs asynchronously, but the turn-in is removed
                    // and Destroy()-ed synchronously below — so without this check a full inventory
                    // would void the turn-in while the async chain aborts the (uncarriable) reward.
                    var turnInStack = item.StackSize ?? 1;
                    var givenAmount = acceptAll ? Math.Min(amount, turnInStack) : 1;

                    // Credit the slot the turn-in frees, but only if the whole stack leaves (giving 1
                    // from a larger stack frees no slot) AND it was in a pack (an equipped item frees
                    // an equipment slot + burden, not a pack slot). Conservative: never over-credits.
                    // The credit is applied inside BuildRewardBatch (before the gives) so its running
                    // capacity check stays accurate.
                    var creditWcid = (!itemWasEquipped && item.WeenieClassId != 0 && givenAmount >= turnInStack)
                        ? item.WeenieClassId : 0u;
                    var rewardBatch = EmoteManager.BuildRewardBatch(this, emoteResult, 0,
                        creditWcid, creditWcid != 0 ? givenAmount : 0, target);

                    if (rewardBatch.PlayerExceedsLimits)
                    {
                        if (rewardBatch.PlayerExceedsAvailableBurden)
                            Session.Network.EnqueueSend(new GameMessageSystemChat(
                                $"{target.Name} has rewards for you, but you are too encumbered to carry them! Drop some items and try again.",
                                ChatMessageType.Broadcast));
                        else
                            Session.Network.EnqueueSend(new GameMessageSystemChat(
                                $"{target.Name} has rewards for you, but you need {rewardBatch.RequiredAdditionalSlots} more free inventory slot(s). Free up some space and try again.",
                                ChatMessageType.Broadcast));

                        // Bounce the item back on the client; the server never removed it.
                        Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                        return;
                    }

                    // for NPCs that accept items with EmoteCategory.Give,
                    // if stacked item, only give 1, ignoring amount indicated, unless they are AiAcceptEverything in which case, take full amount indicated
                    if (RemoveItemForGive(item, itemFoundInContainer, itemWasEquipped, itemRootOwner, givenAmount, out WorldObject itemToGive))
                    {
                        // Track the actual transferred item for emote handlers (may differ from original for stack splits)
                        LastGivenItemGuid = itemToGive.Guid;
                        LastGivenItem = itemToGive; // Store the actual WorldObject reference
                        
                        if (item == itemToGive)
                            Session.Network.EnqueueSend(new GameEventItemServerSaysContainId(Session, item, target));

                        var stackSize = itemToGive.StackSize ?? 1;

                        var stackMsg = stackSize != 1 ? $"{stackSize:N0} " : "";
                        var itemName = itemToGive.GetNameWithMaterial(stackSize);

                        Session.Network.EnqueueSend(new GameMessageSystemChat($"You give {target.Name} {stackMsg}{itemName}.", ChatMessageType.Broadcast));
                        target.EnqueueBroadcast(new GameMessageSound(target.Guid, Sound.ReceiveItem));

                        // an earned augmentation gem out of the pack: the hunting card counts carried gems (AugGems) - read
                        // before the NPC's emotes, which may take the gem
                        ACE.Server.Managers.ZoneControl.AugGems.RefreshCardSoon(this, itemToGive);

                        target.EmoteManager.ExecuteEmoteSet(emoteResult, this);

                        PyrealLedger.OnCurrencyItem(this, itemToGive, stackSize, false, PyrealLedger.SrcGiveNpc, target.WeenieClassId.ToString(), target.Name);
                        PyrealLedger.OnHandedIn(this, itemToGive.WeenieClassId, stackSize, target);

                        itemToGive.Destroy();
                    }
                }
                else if (emoteResult.Category == EmoteCategory.Refuse)
                {
                    // bank lock (/banklock): a Refuse set can still take the item (TakeItems) and pay for it
                    if (RefuseHandInToLockedBank(target, item, emoteResult))
                        return;

                    // Item rejected by npc
                    Session.Network.EnqueueSend(new GameMessageSystemChat($"You allow {target.Name} to examine your {item.NameWithMaterial}.", ChatMessageType.Broadcast));
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full, WeenieError.TradeAiRefuseEmote));

                    // Track the item for emote handlers (RegisterPetSkin needs this to find the essence)
                    LastGivenItemGuid = item.Guid;
                    
                    target.EmoteManager.ExecuteEmoteSet(emoteResult, this);
                }
                else
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString._IsNotAcceptingGiftsRightNow, target.Name));
                    return;
                }
            }
            else
            {
                if (item.WeenieType == WeenieType.Deed && target.AllowGive && target.AiAcceptEverything) // http://acpedia.org/wiki/Housing_FAQ#House_deeds
                {                    
                    var stackSize = item.StackSize ?? 1;

                    var stackMsg = stackSize != 1 ? $"{stackSize} " : "";
                    var itemName = item.GetNameWithMaterial(stackSize);

                    Session.Network.EnqueueSend(new GameMessageSystemChat($"You give {target.Name} {stackMsg}{itemName}.", ChatMessageType.Broadcast));
                    target.EnqueueBroadcast(new GameMessageSound(target.Guid, Sound.ReceiveItem));

                    HandleActionAbandonHouse();

                    return;
                }

                Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, (WeenieErrorWithString)WeenieError.TradeAiDoesntWant, target.Name));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
            }
        }

        private void HandleIOUTurnIn(WorldObject target, WorldObject iouToTurnIn)
        {
            Session.Network.EnqueueSend(new GameMessageSystemChat($"You allow {target.Name} to examine your {iouToTurnIn.NameWithMaterial}.", ChatMessageType.Broadcast));
            Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, iouToTurnIn.Guid.Full, WeenieError.TradeAiRefuseEmote));

            if (!ServerConfig.iou_trades.Value)
            {
                Session.Network.EnqueueSend(new GameEventTell(target, "Sorry! I'm not taking IOUs right now, but if you do wish to discard them, drop them in to the garbage barrels found at the Mana Forges in Hebian-To, Zaikhal, and Cragstone.", this, ChatMessageType.Tell));
                //Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, (WeenieErrorWithString)WeenieError.TradeAiDoesntWant, target.Name));
                //var barrel = WorldObjectFactory.CreateNewWorldObject("ace34726-garbagebarrel");
                //barrel.TimeToRot = 180;
                //barrel.Location = target.Location.InFrontOf(2f);
                //barrel.Location.LandblockId = new LandblockId(barrel.Location.GetCell());
                //barrel.EnterWorld();
                return;
            }

            if (iouToTurnIn is Book book && book.ScribeName == "ACEmulator" && book.ScribeAccount == "prewritten")
            {
                var page = book.GetPage(0);

                if (page != null && page.AuthorName == "ACEmulator" && page.AuthorAccount == "prewritten" && page.AuthorId == uint.MaxValue)
                {
                    var pageText = page.PageText;

                    var split = pageText.Split("\n");

                    if (split.Length > 0)
                    {
                        var success = uint.TryParse(split[0], out var wcid);

                        //Console.WriteLine($"{success.ToString()} {wcid}");

                        Session.Network.EnqueueSend(new GameEventTell(target, "Ahh, an IOU! You know, I collect these for some reason. Let me see if I have something for it somewhere in my pack...", this, ChatMessageType.Tell));

                        if (success)
                        {
                            var item = WorldObjectFactory.CreateNewWorldObject(wcid);

                            if (item != null)
                            {
                                // room for the reward is checked while the IOU is still in the pack: an IOU is only
                                // taken for something that can be handed over
                                // (a single IOU frees the slot it fills, so a full pack still has room for a plain item)
                                var iouSlotFrees = (iouToTurnIn.StackSize ?? 1) <= 1 && !item.UseBackpackSlot && HasEnoughBurdenToAddToInventory(item);
                                if (!CanAddToInventory(item) && !iouSlotFrees)
                                {
                                    Session.Network.EnqueueSend(new GameEventTell(target, $"I have a {item.Name} for it, but your pack is full or too heavy. Make room and hand me the IOU again.", this, ChatMessageType.Tell));
                                    item.Destroy();   // never handed over: release it and its guid
                                    return;
                                }

                                // the IOU is taken first, and nothing is handed over unless it was: it was looked up before
                                // the walk here, and may have left the pack since (RemoveItemForGive tells the player)
                                if (!RemoveItemForGive(iouToTurnIn, null, false, null, 1, out _, true))
                                {
                                    item.Destroy();   // never handed over: release it and its guid
                                    return;
                                }

                                Session.Network.EnqueueSend(new GameEventTell(target, $"You're in luck! This {item.Name} was just left here the other day.", this, ChatMessageType.Tell));
                                Session.Network.EnqueueSend(new GameEventTell(target, "I'll trade it to you for this IOU.", this, ChatMessageType.Tell));
                                Session.Network.EnqueueSend(new GameMessageSystemChat($"You give {target.Name} {iouToTurnIn.Name}.", ChatMessageType.Broadcast));
                                target.EnqueueBroadcast(new GameMessageSound(target.Guid, Sound.ReceiveItem));

                                success = TryCreateInInventoryWithNetworking(item);

                                if (success)
                                {
                                    Session.Network.EnqueueSend(new GameEventTell(target, "Here you go.", this, ChatMessageType.Tell));
                                    Session.Network.EnqueueSend(new GameMessageSystemChat($"{target.Name} gives you {item.Name}.", ChatMessageType.Broadcast));
                                    target.EnqueueBroadcast(new GameMessageSound(target.Guid, Sound.ReceiveItem));

                                    if (ServerConfig.player_receive_immediate_save.Value)
                                        RushNextPlayerSave(5);

                                    log.Debug($"[IOU] {Name} (0x{Guid}) traded in a IOU (0x{iouToTurnIn.Guid}) for {wcid} which became {item.Name} (0x{item.Guid}).");
                                }
                                else
                                {
                                    // not expected after the room check above: the reward is released, and the loss is on record
                                    log.Warn($"[IOU] {Name} (0x{Guid}) gave an IOU (0x{iouToTurnIn.Guid}) for {wcid} and {item.Name} could not be added to the pack.");
                                    Session.Network.EnqueueSend(new GameEventTell(target, $"I could not hand you the {item.Name}. Please tell an admin: your IOU was for item {wcid}.", this, ChatMessageType.Tell));
                                    item.Destroy();
                                }
                                return;
                            }
                            else
                            {
                                Session.Network.EnqueueSend(new GameEventTell(target, "Sorry, doesn't look I've got one of those yet. Check back again later.", this, ChatMessageType.Tell));
                                return;
                            }
                        }
                    }
                }
            }

            Session.Network.EnqueueSend(new GameEventTell(target, "Hmm... Something isn't quite right with this IOU. I can't seem to make out what its for. I'm sorry!", this, ChatMessageType.Tell));
        }

        /// <summary>
        /// True when the stack a give captured before its walk is still the object the giver holds under that guid:
        /// <paramref name="foundNow"/> is what a fresh search of the pack and worn items returned (null when it left).
        /// </summary>
        internal static bool GiveStackStillHeld(WorldObject captured, WorldObject foundNow)
            => captured != null && !captured.IsDestroyed && ReferenceEquals(captured, foundNow);

        private bool RemoveItemForGive(WorldObject item, Container itemFoundInContainer, bool itemWasEquipped, Container itemRootOwner, int amount, out WorldObject itemToGive, bool destroy = false)
        {
            var splitting = item.StackSize > 1 && amount < item.StackSize;

            // The give lands after a walk, and 'item' was looked up before it: it has to be the same object, still carried
            // or worn, whether part of it or all of it is given. A stack being split that went into account storage is
            // left to AdjustStack, which tells the player where it is.
            if (!(splitting && item.Container is VaultPage)
                && !GiveStackStillHeld(item, FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out _, out _, out _)))
            {
                SendTransientError($"{item.Name} is no longer there");
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                itemToGive = null;
                return false;
            }

            if (splitting) // We're splitting a stack
            {
                if (!AdjustStack(item, -amount, itemFoundInContainer, itemRootOwner))
                {
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    itemToGive = null;
                    return false;
                }

                Session.Network.EnqueueSend(new GameMessageSetStackSize(item));

                var newStack = WorldObjectFactory.CreateNewWorldObject(item.WeenieClassId);

                if (newStack == null)
                {
                    // this should never happen under normal circumstances,
                    // but can happen if the player has an item in their inventory that is no longer in the world database
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    itemToGive = null;
                    return false;
                }

                // an earned augmentation gem keeps its stamp when split (stacks of 1,000, AugGems): the weenie knows none of it
                ACE.Server.Managers.ZoneControl.AugGems.CopyStamp(item, newStack);
                // an item bounty keeps its terms when split (stacks of 1,000 since 2026-12-04): the weenie would roll new ones
                ItemBounties.CopyTerms(item, newStack);
                // a Bag of Vengeance keeps its species when split (stacks since 2026-12-12): the weenie names none
                ACE.Server.Entity.GearEssences.CopyVengeanceSpecies(item, newStack);

                newStack.SetStackSize(amount);

                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                if (item.WeenieType == WeenieType.Coin)
                    UpdateCoinValue();

                itemToGive = newStack;

                return true;
            }

            // We're giving the whole object
            if (itemWasEquipped)
            {
                if (!TryDequipObjectWithNetworking(item.Guid, out _, DequipObjectAction.GiveItem))
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryDequipObjectWithNetworking failed!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    itemToGive = null;
                    return false;
                }
            }
            else
            {
                if (!TryRemoveFromInventoryWithNetworking(item.Guid, out _, RemoveFromInventoryAction.GiveItem))
                {
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "TryRemoveFromInventoryWithNetworking failed!")); // Custom error message
                    Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, item.Guid.Full));
                    itemToGive = null;
                    return false;
                }
            }

            if (destroy)
            {
                item.Destroy();
                itemToGive = null;
            }
            else
                itemToGive = item;

            return true;
        }


        // ===========================
        // Game Action Handlers - Misc
        // ===========================

        /// <summary>
        /// This method processes the Game Action (F7B1) Set Inscription (0x00BF)
        /// This is raised when we:
        /// - try to inscribe an item
        /// </summary>
        public void HandleActionSetInscription(uint itemGuid, string inscriptionText)
        {
            var item = FindObject(itemGuid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out _, out _, out _);

            if (item == null)
            {
                if (this is Sentinel || this is Admin)
                    item = FindObject(itemGuid, SearchLocations.Everywhere, out _, out _, out _);

                if (item == null)
                {
                    log.Error("Player_Inventory HandleActionSetInscription failed");
                    return;
                }
            }

            if (item.Inscribable)
            {
                var doInscribe = false;
                if (string.IsNullOrWhiteSpace(item.ScribeAccount) && string.IsNullOrWhiteSpace(item.ScribeName))
                {
                    doInscribe = true;
                }
                else
                {
                    if (this is Sentinel || this is Admin)
                        doInscribe = true;
                    else if (item.ScribeIID.HasValue && item.ScribeIID == Guid.Full && item.ScribeName == Name && item.ScribeAccount == Account.AccountName)
                        doInscribe = true;
                    else if (item.ScribeName == Name && item.ScribeAccount == Account.AccountName)
                        doInscribe = true;
                }

                if (doInscribe)
                {
                    if (string.IsNullOrEmpty(inscriptionText))
                    {
                        item.Inscription = null;
                        item.ScribeName = null;
                        item.ScribeAccount = null;
                        item.ScribeIID = null;
                    }
                    else
                    {
                        item.Inscription = inscriptionText;
                        item.ScribeName = Name;
                        item.ScribeAccount = Account.AccountName;
                        item.ScribeIID = Guid.Full;
                    }

                    // this response was never recorded occuring from retail servers
                    // Session.Network.EnqueueSend(new GameEventInscriptionResponse(Session, item));

                    // There was no direct response from the servers for this event, client just sent it and moved on.
                }
            }
            else
            {
                // Send some cool you cannot inscribe that item message. Not sure how that was handled live, I could not find a pcap of a failed inscription. Og II
                ChatPacket.SendServerMessage(Session, "Target item cannot be inscribed.", ChatMessageType.System);
            }
        }

        // This handles a peculiar sequence sent by the client in certain scenarios
        // The client will double-send 0x19 PutItemInContainer for the same object
        // (swapping dual wield weapons, swapping ammo types in combat)

        private PutItemInContainerEvent[] Prev_PutItemInContainer = new PutItemInContainerEvent[2];
        private bool IsDoubleSend
        {
            get
            {
                if (Prev_PutItemInContainer[0] == null || Prev_PutItemInContainer[1] == null)
                    return false;

                var isDoubleSend = Prev_PutItemInContainer[0].IsDoubleSend(Prev_PutItemInContainer[1]);

                Prev_PutItemInContainer[1] = null;

                return isDoubleSend;
            }
        }

        private void OnPutItemInContainer(uint itemGuid, uint containerGuid, int placement)
        {
            Prev_PutItemInContainer[1] = Prev_PutItemInContainer[0];
            Prev_PutItemInContainer[0] = new PutItemInContainerEvent(itemGuid, containerGuid, placement);
        }
        
        public void GiveFromEmote(WorldObject emoter, uint weenieClassId, int amount = 1, int palette = 0, float shade = 0)
        {
            if (emoter is null || weenieClassId == 0)
            {
                //log.Warn($"Player.GiveFromEmote: Emoter is null: {emoter is null} | weenieClassId == 0: {weenieClassId == 0}");

                if (emoter != null)
                    //log.Warn($"Player.GiveFromEmote: Emoter is {emoter.Name} (0x{emoter.Guid}) | WCID: {emoter.WeenieClassId}");

                return;
            }

            // pyreal ledger: EmoteManager runs this from a delayed action, after ExecuteEmote's own scope has closed,
            // so the NPC is labeled here; otherwise every quest reward of coins or notes would be Unattributed
            using var ledgerScope = PyrealLedger.BeginFor(PyrealLedger.SrcEmote, emoter);

            // a tinted reward is a different-looking item: give it its own stack
            var mergeIntoCarried = palette <= 0 && shade <= 0;

            var itemsToReceive = new ItemsToReceive(this);

            itemsToReceive.Add(weenieClassId, amount, mergeIntoCarried);

            // stacks to create plus stacks topped up; 0 only when the wcid cannot be created as an item
            var itemStacks = itemsToReceive.RequiredSlots + itemsToReceive.SlotsSavedByCarriedStacks;

            if (itemsToReceive.PlayerExceedsLimits)
            {
                // Tell the player specifically why they can't receive the item
                var itemBeingGiven = DatabaseManager.World.GetCachedWeenie(weenieClassId);
                var itemName = amount > 1 ? itemBeingGiven.GetPluralName() : itemBeingGiven.GetName();
                var countPrefix = amount > 1 ? $"{amount:N0} " : "";

                if (itemsToReceive.PlayerExceedsAvailableBurden)
                    Session.Network.EnqueueSend(new GameMessageSystemChat(
                        $"{emoter.Name} tries to give you {countPrefix}{itemName}, but you are too encumbered to carry it! Drop some items and try again.",
                        ChatMessageType.Broadcast));
                else
                    Session.Network.EnqueueSend(new GameMessageSystemChat(
                        $"{emoter.Name} tries to give you {countPrefix}{itemName}, but your inventory is full! Free up some space and try again.",
                        ChatMessageType.Broadcast));

                // Abort the NPC's emote chain so StampQuest (or any following action) does not fire
                if (emoter?.EmoteManager != null)
                    emoter.EmoteManager.AbortEmoteChain = true;

                return;
            }

            if (itemStacks > 0)
            {
                var toMerge = 0;
                if (mergeIntoCarried && ServerConfig.emote_give_merge_stacks.Value)
                    toMerge = Math.Min(amount, GetCarriedStacksWithRoom(weenieClassId).Sum(s => (s.MaxStackSize ?? 1) - (s.StackSize ?? 1)));

                // When part of the reward tops up a carried stack, the parts stay quiet and one "gives you" line covers
                // the whole give (else a give split between a new stack and a top-up would read as two rewards).
                var quiet = toMerge > 0;
                var given = 0;

                void AnnounceGiven()
                {
                    if (!quiet || given <= 0 || (emoter.GetProperty(PropertyBool.NpcInteractsSilently) ?? false))
                        return;

                    var weenie = DatabaseManager.World.GetCachedWeenie(weenieClassId);
                    var name = given > 1 ? weenie.GetPluralName() : weenie.GetName();
                    Session.Network.EnqueueSend(new GameMessageSystemChat($"{emoter.Name} gives you {(given > 1 ? $"{given:N0} " : "")}{name}.", ChatMessageType.Broadcast));
                    EnqueueBroadcast(new GameMessageSound(Guid, Sound.ReceiveItem));
                }

                // creates new stacks for `count` units; false (and the emote chain aborted by TryCreateForGive) when one can't be added
                bool CreateNew(int count)
                {
                    while (count > 0)
                    {
                        var item = WorldObjectFactory.CreateNewWorldObject(weenieClassId);

                        if (item == null)
                        {
                            log.Warn($"Player.GiveFromEmote: Emoter is {emoter.Name} (0x{emoter.Guid}) | WCID: {emoter.WeenieClassId} is not able to be created.");
                            return false;
                        }

                        var units = 1;
                        if (item is Stackable)
                        {
                            units = Math.Min(count, item.MaxStackSize ?? 1);
                            item.SetStackSize(units);
                        }
                        count -= units;

                        if (palette > 0)
                            item.PaletteTemplate = palette;
                        if (shade > 0)
                            item.Shade = shade;

                        if (!TryCreateForGive(emoter, item, announce: !quiet))
                            return false;

                        given += units;
                    }
                    return true;
                }

                // New stacks first, top-ups last: if a new stack can't be added (the pack filled up after the pre-check), the
                // give stops before anything is merged, so a retry of the hand-in can't pay the merged part twice.
                if (!CreateNew(amount - toMerge))
                {
                    AnnounceGiven();   // stacks made before the failure, if the reward needed several
                    return;
                }

                if (toMerge > 0)
                {
                    var merged = GiveIntoCarriedStacks(weenieClassId, toMerge);
                    given += merged;
                    CreateNew(toMerge - merged);   // only if a stack refused its top-up
                }

                AnnounceGiven();
            }
            else
            {
                log.Warn($"Player.GiveFromEmote: itemStacks <= 0: emoter: {emoter.Name} (0x{emoter.Guid}) - {emoter.WeenieClassId} | weenieClassId: {weenieClassId} | amount: {amount}");

                if (ServerConfig.iou_trades.Value)
                {
                    var item = PlayerFactory.CreateIOU(weenieClassId);
                    TryCreateForGive(emoter, item);
                }
            }
        }

        /// <summary>
        /// Like <see cref="GiveFromEmote"/> (tops up carried stacks, then makes new ones) but returns the units actually
        /// delivered and leaves the "gives you" line to the caller, who has something to settle on the result.
        /// </summary>
        public int GiveCountedReward(WorldObject giver, uint weenieClassId, int amount)
        {
            var toMerge = ServerConfig.emote_give_merge_stacks.Value
                ? Math.Min(amount, GetCarriedStacksWithRoom(weenieClassId).Sum(s => (s.MaxStackSize ?? 1) - (s.StackSize ?? 1)))
                : 0;
            var given = 0;

            void CreateNew(int count)
            {
                while (count > 0)
                {
                    var item = WorldObjectFactory.CreateNewWorldObject(weenieClassId);
                    if (item == null)
                        return;

                    var units = 1;
                    if (item is Stackable)
                    {
                        units = Math.Min(count, item.MaxStackSize ?? 1);
                        item.SetStackSize(units);
                    }

                    if (!TryCreateForGive(giver, item, announce: false))
                    {
                        item.Destroy();
                        return;
                    }
                    count -= units;
                    given += units;
                }
            }

            CreateNew(amount - toMerge);
            if (toMerge > 0 && given == amount - toMerge)
            {
                var merged = GiveIntoCarriedStacks(weenieClassId, toMerge);
                given += merged;
                CreateNew(toMerge - merged);
            }

            if (given > 0)
                EnqueueBroadcast(new GameMessageSound(Guid, Sound.ReceiveItem));
            return given;
        }

        /// <summary>
        /// Stacks of this wcid the player carries (main pack first, then side packs in pack-bar order)
        /// that are not full and that a reward may top up. Equipped items are not included. Never:
        /// - an item type that expires (Lifespan): new units would expire with the older stack;
        /// - a stack in an open trade, or inside a side pack offered in one: the trade partner would receive the reward;
        /// - a stack whose name differs from its weenie's (renamed by the player);
        /// - a stack whose palette or shade differs from its weenie's (a tinted reward given earlier);
        /// - an item type with a Unique carry limit: new stacks are checked against it (CheckUniques), top-ups would not be;
        /// - an item bounty (stacks since 2026-12-04): a new bounty has terms of its own, a rolled kill count, and a stack holds
        ///   one set of terms (ItemBounties.StacksMatch).
        /// </summary>
        public List<WorldObject> GetCarriedStacksWithRoom(uint weenieClassId)
        {
            // earned augmentation gems carry an earner and tier stamp per stack (AugGems): a reward never tops one up
            if (ACE.Server.Managers.ZoneControl.AugGems.ForGem(weenieClassId) != null)
                return new List<WorldObject>();

            // a Bag of Vengeance made from the weenie names no species: it never tops up a carried stack of one that does
            if (weenieClassId == ACE.Server.Entity.GearEssences.HuntWcid)
                return new List<WorldObject>();

            var weenie = DatabaseManager.World.GetCachedWeenie(weenieClassId);
            if (weenie == null || weenie.GetProperty(PropertyInt.Lifespan) != null || weenie.GetProperty(PropertyInt.Unique) != null
                || ItemBounties.IsBountyWeenie(weenie))
                return new List<WorldObject>();

            var weenieName = weenie.GetName();
            var weeniePalette = weenie.GetProperty(PropertyInt.PaletteTemplate) ?? 0;
            var weenieShade = weenie.GetProperty(PropertyFloat.Shade) ?? 0;

            return GetInventoryItemsOfWCID(weenieClassId)
                .Where(i => i is Stackable && !i.IsDestroyed && (i.StackSize ?? 1) < (i.MaxStackSize ?? 1)
                    && i.Lifespan == null
                    && i.Name == weenieName
                    && (i.PaletteTemplate ?? 0) == weeniePalette
                    && Math.Abs((i.Shade ?? 0) - weenieShade) < 0.0001
                    // not offered in a trade, on its own or inside an offered side pack (the pack transfers with its contents)
                    && !(IsTrading && (ItemsInTradeWindow.Contains(i.Guid) || (i.Container != null && ItemsInTradeWindow.Contains(i.Container.Guid)))))
                .ToList();
        }

        /// <summary>
        /// Emote Give: tops up stacks of the reward the player already carries, so repeated rewards
        /// (quest currencies, coins) collect in one stack and need no free pack slot. Does what receiving
        /// a new stack does (TryCreateInInventoryWithNetworking): ledger record, burden update, coin value,
        /// immediate save. The caller sends the "gives you" line. Returns how many units were merged.
        /// </summary>
        internal int GiveIntoCarriedStacks(uint weenieClassId, int amount)
        {
            var merged = 0;
            var isCoin = false;

            foreach (var stack in GetCarriedStacksWithRoom(weenieClassId))
            {
                if (merged >= amount)
                    break;

                var add = Math.Min(amount - merged, (stack.MaxStackSize ?? 1) - (stack.StackSize ?? 1));

                if (add <= 0 || !AdjustStack(stack, add, stack.Container as Container, this))
                    continue;

                Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));
                stack.SaveBiotaToDatabase();

                merged += add;
                isCoin |= stack.WeenieType == WeenieType.Coin;
            }

            if (merged == 0)
                return 0;

            // same record TryCreateInInventoryWithNetworking makes for a new stack (source = the emote's ledger scope)
            PyrealLedger.OnCurrencyItem(this, weenieClassId, merged, true);

            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

            if (isCoin)
                UpdateCoinValue();

            if (ServerConfig.player_receive_immediate_save.Value)
                RushNextPlayerSave(5);

            return merged;
        }

        public bool TryCreateForGive(WorldObject giver, WorldObject itemBeingGiven, bool announce = true)
        {
            if (itemBeingGiven.IsUniqueOrContainsUnique && !CheckUniques(itemBeingGiven, giver))
                return false;

            if (!TryCreateInInventoryWithNetworking(itemBeingGiven))
            {
                // Determine why the give failed and tell the player
                if (!HasEnoughBurdenToAddToInventory(itemBeingGiven))
                    Session.Network.EnqueueSend(new GameMessageSystemChat(
                        $"{giver.Name} tries to give you {(itemBeingGiven.StackSize > 1 ? $"{itemBeingGiven.StackSize} " : "")}{itemBeingGiven.GetNameWithMaterial(itemBeingGiven.StackSize)}, but you are too encumbered to carry it! Drop some items and try again.",
                        ChatMessageType.Broadcast));
                else
                    Session.Network.EnqueueSend(new GameMessageSystemChat(
                        $"{giver.Name} tries to give you {(itemBeingGiven.StackSize > 1 ? $"{itemBeingGiven.StackSize} " : "")}{itemBeingGiven.GetNameWithMaterial(itemBeingGiven.StackSize)}, but your inventory is full! Free up some space and try again.",
                        ChatMessageType.Broadcast));

                // Abort the giver's emote chain so StampQuest (or any following action) does not fire
                if (giver?.EmoteManager != null)
                    giver.EmoteManager.AbortEmoteChain = true;

                // Destroy the orphaned item — previously it was silently discarded with no cleanup
                itemBeingGiven.Destroy();
                return false;
            }

            // announce = false: GiveFromEmote sends one line for a give that also topped up a carried stack
            if (announce && !(giver.GetProperty(PropertyBool.NpcInteractsSilently) ?? false))
            {
                var msg = new GameMessageSystemChat($"{giver.Name} gives you {(itemBeingGiven.StackSize > 1 ? $"{itemBeingGiven.StackSize} " : "")}{itemBeingGiven.GetNameWithMaterial(itemBeingGiven.StackSize)}.", ChatMessageType.Broadcast);
                Session.Network.EnqueueSend(msg);

                EnqueueBroadcast(new GameMessageSound(Guid, Sound.ReceiveItem));
            }

            if (ServerConfig.player_receive_immediate_save.Value)
                RushNextPlayerSave(5);

            return true;
        }

        public bool CheckUniques(WorldObject obj, WorldObject giver = null)
        {
            return CheckUniques(new List<WorldObject>() { obj }, giver);
        }

        /// <summary>
        /// Verifies a player can pick up an object that is unique,
        /// or contains uniques.
        public bool CheckUniques(List<WorldObject> objs, WorldObject giver = null)
        {
            var uniqueObjects = new List<WorldObject>();

            foreach (var obj in objs)
                uniqueObjects.AddRange(obj.GetUniqueObjects());

            // build dictionary of wcid => count
            var uniqueTable = new UniqueTable(uniqueObjects);

            // ensure player can add this obj to their inventory
            foreach (var kvp in uniqueTable.Entries)
            {
                var wcid = kvp.Key;
                var entry = kvp.Value;

                var current = GetNumInventoryItemsOfWCID(wcid);

                if (current + entry.Count > entry.Max)
                {
                    var wo = uniqueObjects.FirstOrDefault(i => i.WeenieClassId == wcid);

                    var itemName = entry.Max == 1 ? wo.Name : wo.GetPluralName();

                    var msgTarget = giver is Player player ? player : this;

                    var name = msgTarget == this ? "You" : msgTarget.Name;
                    var msg = $"{name} cannot pick up more than {entry.Max:N0} {itemName}!";

                    msgTarget.Session.Network.EnqueueSend(new GameMessageSystemChat(msg, ChatMessageType.Broadcast));

                    return false;
                }
            }
            return true;
        }

        public void AuditEquippedItems()
        {
            // fixes any 'invisible' equipped items, where CurrentWieldedLocation is None
            // not sure how items could have gotten into this state, possibly from legacy bugs

            var dequipItems = EquippedObjects.Values.Where(i => i.CurrentWieldedLocation == EquipMask.None).ToList();

            foreach (var dequipItem in dequipItems)
            {
                log.Warn($"{Name}.AuditEquippedItems() - dequipping {dequipItem.Name} ({dequipItem.Guid})");
                HandleActionPutItemInContainer(dequipItem.Guid.Full, Guid.Full);
            }

            // Fix duplicate weapons in same hand slot after crash
            // Group weapons by their ParentLocation (RightHand, LeftHand, LeftWeapon, Shield)
            var weaponSlots = new[] { 
                ACE.Entity.Enum.ParentLocation.RightHand,
                ACE.Entity.Enum.ParentLocation.LeftHand,
                ACE.Entity.Enum.ParentLocation.LeftWeapon,
                ACE.Entity.Enum.ParentLocation.Shield
            };

            foreach (var slot in weaponSlots)
            {
                // Get all weapons/items in this slot
                // Exclude MissileAmmo as it can coexist with other items in the same hand
                var itemsInSlot = EquippedObjects.Values
                    .Where(i => i.ParentLocation == slot && i.CurrentWieldedLocation != EquipMask.MissileAmmo)
                    .ToList();

                // If multiple items in same slot, keep only the newest one
                if (itemsInSlot.Count > 1)
                {
                    // Sort by CreationTimestamp descending (newest first), then by Guid for deterministic ordering
                    // Use Guid as fallback when CreationTimestamp is null or equal to ensure consistent behavior
                    var sortedItems = itemsInSlot
                        .OrderByDescending(i => i.CreationTimestamp ?? 0)
                        .ThenByDescending(i => i.Guid.Full)
                        .ToList();
                    
                    // Keep the first (newest), dequip the rest
                    for (int i = 1; i < sortedItems.Count; i++)
                    {
                        var oldItem = sortedItems[i];
                        log.Warn($"{Name}.AuditEquippedItems() - detected duplicate weapon in {slot} slot, dequipping older {oldItem.Name} ({oldItem.Guid}) created at {oldItem.CreationTimestamp}");
                        HandleActionPutItemInContainer(oldItem.Guid.Full, Guid.Full);
                    }
                }
            }
        }

        /// <summary>
        /// Returns the Equipped items matching a weenie class id
        /// </summary>
        public List<WorldObject> GetEquippedObjectsOfWCID(uint weenieClassId)
        {
            return EquippedObjects.Values.Where(i => i.WeenieClassId == weenieClassId).ToList();
        }

        public bool TryConsumeFromEquippedObjectsWithNetworking(uint wcid, int amount = int.MaxValue)
        {
            var items = GetEquippedObjectsOfWCID(wcid);

            var leftReq = amount;
            foreach (var item in items)
            {
                var removeNum = Math.Min(leftReq, item.StackSize ?? 1);
                if (!TryConsumeFromEquippedObjectsWithNetworking(item, removeNum))
                    return false;

                leftReq -= removeNum;
                if (leftReq <= 0)
                    break;
            }
            return true;
        }

        public bool TryConsumeFromEquippedObjectsWithNetworking(WorldObject item, int amount = int.MaxValue)
        {
            if (amount >= (item.StackSize ?? 1))
            {
                if (!TryDequipObjectWithNetworking(item.Guid, out _, DequipObjectAction.ConsumeItem))
                    return false;
            }
            else
            {
                var stack = FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems, out var stackFoundInContainer, out var stackRootOwner, out _);

                if (stack == null || stackRootOwner == null)
                    return false;

                if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))
                    return false;

                Session.Network.EnqueueSend(new GameMessageSetStackSize(stack));
            }

            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

            if (item.WeenieType == WeenieType.Coin)
                UpdateCoinValue();

            return true;
        }

        /// <summary>
        /// Used with UpdateObject to maintain container placement sync on server
        /// </summary>
        public bool MoveItemToFirstContainerSlot(WorldObject target)
        {
            var container = target.Container as Container;

            if (container == null)
            {
                log.Error($"{Name}.Player_Inventory.MoveItemToFirstContainerSlot() - failed to find target item {target.Name} ({target.Guid}) in player inventory");
                return false;
            }

            if (!TryRemoveFromInventory(target.Guid))
            {
                log.Error($"{Name}.Player_Inventory.MoveItemToFirstContainerSlot() - failed to remove target item {target.Name} ({target.Guid}) from player inventory");
                return false;
            }

            if (!container.TryAddToInventory(target, 0, true, false))
            {
                log.Error($"{Name}.Player_Inventory.MoveItemToFirstContainerSlot() - failed to re-add target item {target.Name} ({target.Guid}) to player inventory");
                return false;
            }

            if (container != this)
            {
                // container is sidepack - update EncumbranceVal and Value for Player
                EncumbranceVal += (target.EncumbranceVal ?? 0);
                Value += (target.Value ?? 0);
            }

            return true;
        }

        /// <summary>
        /// Returns the total # of equipped objects matching a wcid
        /// </summary>
        public int GetNumEquippedObjectsOfWCID(uint weenieClassId)
        {
            return GetEquippedObjectsOfWCID(weenieClassId).Select(i => i.StackSize ?? 1).Sum();
        }
    }
}
