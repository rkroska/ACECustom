using System;
using System.Collections.Generic;
using System.Linq;

using log4net;

using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages;
using ACE.Server.Entity;

namespace ACE.Server.WorldObjects
{
    public partial class Container : WorldObject
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Cache for side containers to avoid repeated LINQ scans with large inventories
        /// </summary>
        private List<Container> _cachedSideContainers = null;
        private bool _sideContainersCacheDirty = true;

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public Container(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            InitializePropertyDictionaries();
            SetEphemeralValues(false);

            InventoryLoaded = true;
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public Container(Biota biota) : base(biota)
        {
            if (Biota.TryRemoveProperty(PropertyBool.Open, BiotaDatabaseLock))
                ChangesDetected = true;

            // This is a temporary fix for objects that were loaded with this PR when EncumbranceVal was not treated as ephemeral. 2020-03-28
            // This can be removed later.
            //if (Biota.PropertiesInt.ContainsKey(PropertyInt.EncumbranceVal))
            //{
            //    var weenie = DatabaseManager.World.GetCachedWeenie(biota.WeenieClassId);

            //    if (weenie != null && weenie.PropertiesInt.TryGetValue(PropertyInt.EncumbranceVal, out var value))
            //    {
            //        if (biota.PropertiesInt[PropertyInt.EncumbranceVal] != value)
            //        {
            //            biota.PropertiesInt[PropertyInt.EncumbranceVal] = value;
            //            ChangesDetected = true;
            //        }
            //    }
            //    else
            //    {
            //        biota.PropertiesInt.Remove(PropertyInt.EncumbranceVal);
            //        ChangesDetected = true;
            //    }
            //}

            // This is a temporary fix for objects that were loaded with this PR when Value was not treated as ephemeral. 2020-03-28
            // This can be removed later.
            //if (this is not Creature && Biota.PropertiesInt.ContainsKey(PropertyInt.Value))
            //{
            //    var weenie = DatabaseManager.World.GetCachedWeenie(biota.WeenieClassId);

            //    if (weenie != null && weenie.PropertiesInt.TryGetValue(PropertyInt.Value, out var value))
            //    {
            //        if (biota.PropertiesInt[PropertyInt.Value] != value)
            //        {
            //            biota.PropertiesInt[PropertyInt.Value] = value;
            //            ChangesDetected = true;
            //        }
            //    }
            //    else
            //    {
            //        biota.PropertiesInt.Remove(PropertyInt.Value);
            //        ChangesDetected = true;
            //    }
            //}

            InitializePropertyDictionaries();
            SetEphemeralValues(true);

            // A player has their possessions passed via the ctor. All other world objects must load their own inventory
            if (this is not Player && !ObjectGuid.IsPlayer(ContainerId ?? 0))
            {
                DatabaseManager.Shard.GetInventoryInParallel(biota.Id, false, biotas =>
                {
                    EnqueueAction(new ActionEventDelegate(ActionType.Container_SortBiotasIntoInventory, () => SortBiotasIntoInventory(biotas)));
                });
            }
        }

        private void InitializePropertyDictionaries()
        {
            ephemeralPropertyInts ??= [];
        }

        private void SetEphemeralValues(bool fromBiota)
        {
            ephemeralPropertyInts.TryAdd(PropertyInt.EncumbranceVal, EncumbranceVal ?? 0); // Containers are init at 0 burden or their initial value from database. As inventory/equipment is added the burden will be increased
            if (this is not Creature && this is not Corpse) // Creatures/Corpses do not have a value
                ephemeralPropertyInts.TryAdd(PropertyInt.Value, Value ?? 0);

            //CurrentMotionState = motionStateClosed; // What container defaults to open?

            if (!fromBiota && this is not Creature)
                GenerateContainList();

            if (!ContainerCapacity.HasValue)
                ContainerCapacity = 0;

            if (!UseRadius.HasValue)
                UseRadius = 0.5f;

            IsOpen = false;
        }


        public bool InventoryLoaded { get; private set; }

        /// <summary>
        /// This will contain all main pack items, and all side slot items.<para />
        /// To access items inside of the side slot items, you'll need to access that items.Inventory dictionary.<para />
        /// Do not manipulate this dictionary directly.
        /// </summary>
        public Dictionary<ObjectGuid, WorldObject> Inventory { get; } = [];

        /// <summary>
        /// The only time this should be used is to populate Inventory from the ctor.
        /// </summary>
        protected void SortBiotasIntoInventory(IEnumerable<ACE.Database.Models.Shard.Biota> biotas)
        {
            var worldObjects = new List<WorldObject>();
            var nullBiotaCount = 0;

            foreach (var biota in biotas)
            {
                if (biota == null)
                {
                    nullBiotaCount++;
                    continue;
                }
                
                // DEBUG: Check ContainerId in the biota BEFORE creating WorldObject
                uint? biotaContainerId = null;
                if (biota.BiotaPropertiesIID != null)
                {
                    var containerProp = biota.BiotaPropertiesIID.FirstOrDefault(p => p.Type == (ushort)PropertyInstanceId.Container);
                    if (containerProp != null)
                        biotaContainerId = containerProp.Value;
                }

                var worldObject = WorldObjectFactory.CreateWorldObject(biota);
                if (worldObject != null)
                {
                    // DEBUG: Check ContainerId after WorldObject creation
                    if (ServerConfig.log_inventory_load_debug.Value)
                    {
                        log.Debug($"[LOAD DEBUG] Creating WorldObject from biota {biota.Id} (0x{biota.Id:X8}) in container {Name} (0x{Guid:X8}) | Biota ContainerId={biotaContainerId} (0x{(biotaContainerId ?? 0):X8}) | WorldObject ContainerId={worldObject.ContainerId} (0x{(worldObject.ContainerId ?? 0):X8}) | Match={biotaContainerId == worldObject.ContainerId}");
                    }
                    
                    worldObjects.Add(worldObject);
                }
                else
                {
                    var weenie = DatabaseManager.World.GetCachedWeenie(biota.WeenieClassId);
                    log.Warn($"Failed to create WorldObject from biota {biota.Id} (WeenieClassId: {biota.WeenieClassId}, WeenieType: {biota.WeenieType}) in container {Guid}; GetCachedWeenie={(weenie == null ? "null" : "ok")}");
                }
            }

            if (nullBiotaCount > 0)
                log.Error($"Null biota entries in inventory loading for container {Name} (0x{Guid:X8}): count={nullBiotaCount}. Skipped (no shard id/WCID). If this persists after deploy, capture full login logs; historically this often followed unsafe parallel aggregation of inventory lists.");

            SortWorldObjectsIntoInventory(worldObjects);

            if (worldObjects.Count > 0)
                log.Error("Inventory detected without a container to put it in to.");
        }

        /// <summary>
        /// The only time this should be used is to populate Inventory from the ctor.
        /// This will remove from worldObjects as they're sorted.
        /// </summary>
        private void SortWorldObjectsIntoInventory(IList<WorldObject> worldObjects)
        {
            var player = this as Player;

            // This will pull out all of our main pack items and side slot items (foci & containers)
            for (int i = worldObjects.Count - 1; i >= 0; i--)
            {
                var itemContainerId = worldObjects[i].ContainerId ?? 0;
                var thisContainerId = Biota.Id;
                var matches = itemContainerId == thisContainerId;
                
                if (player != null && ServerConfig.log_inventory_load_debug.Value)
                {
                    log.Debug($"[LOAD DEBUG] SortWorldObjectsIntoInventory checking {worldObjects[i].Name} (0x{worldObjects[i].Guid}) | Item ContainerId={itemContainerId} (0x{itemContainerId:X8}) | This ContainerId={thisContainerId} (0x{thisContainerId:X8}) | Matches={matches}");
                }
                
                if (matches)
                {
                    Inventory[worldObjects[i].Guid] = worldObjects[i];
                    worldObjects[i].Container = this;

                    if (worldObjects[i].WeenieType != WeenieType.Container) // We skip over containers because we'll add their burden/value in the next loop.
                    {
                        EncumbranceVal += (worldObjects[i].EncumbranceVal ?? 0);
                        Value += (worldObjects[i].Value ?? 0);
                    }

                    worldObjects.RemoveAt(i);
                }
            }

            // Make sure placement positions are correct. They could get out of sync from a client issue, server issue, or orphaned biota
            var mainPackItems = Inventory.Values.Where(wo => !wo.UseBackpackSlot).OrderBy(wo => wo.PlacementPosition).ToList();
            for (int i = 0; i < mainPackItems.Count; i++)
                mainPackItems[i].PlacementPosition = i;
            var sidPackItems = Inventory.Values.Where(wo => wo.UseBackpackSlot).OrderBy(wo => wo.PlacementPosition).ToList();
            for (int i = 0; i < sidPackItems.Count; i++)
                sidPackItems[i].PlacementPosition = i;

            InventoryLoaded = true;

            // All that should be left are side pack sub contents.

            var sideContainers = GetCachedSideContainers();
            if (player != null && ServerConfig.log_inventory_load_debug.Value)
            {
                log.Debug($"[LOAD DEBUG] Player {player.Name} has {sideContainers.Count} side containers, {worldObjects.Count} remaining items to sort");
            }
            foreach (var container in sideContainers)
            {
                if (player != null && ServerConfig.log_inventory_load_debug.Value)
                {
                    log.Debug($"[LOAD DEBUG] Processing side container {container.Name} (0x{container.Guid}) | Biota.Id={container.Biota.Id} (0x{container.Biota.Id:X8}) | Remaining items={worldObjects.Count}");
                }
                container.SortWorldObjectsIntoInventory(worldObjects); // This will set the InventoryLoaded flag for this sideContainer
                EncumbranceVal += container.EncumbranceVal; // This value includes the containers burden itself + all child items
                Value += container.Value; // This value includes the containers value itself + all child items
            }
            
            if (player != null && worldObjects.Count > 0 && ServerConfig.log_inventory_load_debug.Value)
            {
                log.Warn($"[LOAD DEBUG] Player {player.Name} has {worldObjects.Count} items that couldn't be sorted into any container:");
                foreach (var wo in worldObjects)
                {
                    log.Warn($"[LOAD DEBUG]   - {wo.Name} (0x{wo.Guid}) | ContainerId={wo.ContainerId} (0x{(wo.ContainerId ?? 0):X8})");
                }
            }

            OnInitialInventoryLoadCompleted();
        }

        /// <summary>
        /// Counts the number of actual inventory items, ignoring Packs/Foci.
        /// </summary>
        private int CountPackItems()
        {
            int count = 0;
            foreach (var wo in Inventory.Values)
            {
                if (!wo.UseBackpackSlot)
                    count++;
            }
            return count;
        }

        /// <summary>
        /// Counts the number of containers in inventory, including Foci.
        /// </summary>
        private int CountContainers()
        {
            int count = 0;
            foreach (var wo in Inventory.Values)
            {
                if (wo.UseBackpackSlot)
                    count++;
            }
            return count;
        }

        public int GetFreeInventorySlots(bool includeSidePacks = true)
        {
            int freeSlots = (ItemCapacity ?? 0) - CountPackItems();

            if (includeSidePacks)
            {
                foreach (var item in Inventory.Values)
                {
                    if (item is Container sidePack)
                        freeSlots += (sidePack.ItemCapacity ?? 0) - sidePack.CountPackItems();
                }
            }

            return freeSlots;
        }

        public int GetFreeContainerSlots()
        {
            return (ContainerCapacity ?? 0) - CountContainers();
        }

        /// <summary>
        /// This method will check all containers in our possession
        /// in main inventory or any side packs
        /// </summary>
        public bool HasInventoryItem(ObjectGuid objectGuid)
        {
            return GetInventoryItem(objectGuid) != null;
        }

        /// <summary>
        /// This method will check all containers in our possession
        /// in main inventory or any side packs
        /// </summary>
        public WorldObject GetInventoryItem(ObjectGuid objectGuid)
        {
            return GetInventoryItem(objectGuid, out _);
        }

        /// <summary>
        /// This method will check all containers in our possession
        /// in main inventory or any side packs
        /// </summary>
        public WorldObject GetInventoryItem(uint objectGuid)
        {
            return GetInventoryItem(new ObjectGuid(objectGuid), out _); // todo remove this so it doesnt' create a new ObjectGuid
        }

        /// <summary>
        /// This method will check all containers in our possession
        /// in main inventory or any side packs
        /// </summary>
        public WorldObject GetInventoryItem(ObjectGuid objectGuid, out Container container)
        {
            // First search my main pack for this item..
            if (Inventory.TryGetValue(objectGuid, out var value))
            {
                container = this;
                return value;
            }

            // Next search all containers for item.. run function again for each container.
            var sideContainers = GetCachedSideContainers();
            foreach (var sideContainer in sideContainers)
            {
                var containerItem = ((Container)sideContainer).GetInventoryItem(objectGuid);

                if (containerItem != null)
                {
                    container = (Container)sideContainer;
                    return containerItem;
                }
            }

            container = null;
            return null;
        }

        /// <summary>
        /// Gets side containers from cache, rebuilding if necessary.
        /// Avoids repeated LINQ allocations with large inventories.
        /// </summary>
        protected List<Container> GetCachedSideContainers()
        {
            if (_sideContainersCacheDirty || _cachedSideContainers == null)
            {
                if (_cachedSideContainers == null)
                    _cachedSideContainers = [];
                else
                    _cachedSideContainers.Clear();

                foreach (var item in Inventory.Values)
                {
                    if (item is Container container)
                        _cachedSideContainers.Add(container);
                }

                // Sort by PlacementPosition to maintain consistent ordering
                _cachedSideContainers.Sort((a, b) => (a.PlacementPosition ?? 0).CompareTo(b.PlacementPosition ?? 0));
                _sideContainersCacheDirty = false;
            }
            return _cachedSideContainers;
        }

        /// <summary>
        /// Invalidates the side containers cache when containers are added or removed
        /// </summary>
        private void InvalidateSideContainersCache()
        {
            _sideContainersCacheDirty = true;
        }

        /// <summary>
        /// This method is used to get all inventory items of a type in this container (example of usage get all items of coin on player)
        /// </summary>
        public List<WorldObject> GetInventoryItemsOfTypeWeenieType(WeenieType type)
        {
            var items = new List<WorldObject>();

            // first search me / add all items of type.
            foreach (var item in Inventory.Values)
            {
                if (item.WeenieType == type)
                    items.Add(item);
            }

            // Sort by PlacementPosition
            items.Sort((a, b) => (a.PlacementPosition ?? 0).CompareTo(b.PlacementPosition ?? 0));

            // next search all containers for type.. run function again for each container.
            var sideContainers = GetCachedSideContainers();
            foreach (var container in sideContainers)
                items.AddRange(container.GetInventoryItemsOfTypeWeenieType(type));

            return items;
        }

        /// <summary>
        /// Returns the inventory items matching a weenie class id
        /// </summary>
        public List<WorldObject> GetInventoryItemsOfWCID(uint weenieClassId)
        {
            // Defensive guard: fail safe if inventory not loaded
            if (!InventoryLoaded)
                return new List<WorldObject>();

            var items = new List<WorldObject>();

            // search main pack / creature
            foreach (var item in Inventory.Values)
            {
                if (item.WeenieClassId == weenieClassId)
                    items.Add(item);
            }

            // Sort by PlacementPosition
            items.Sort((a, b) => (a.PlacementPosition ?? 0).CompareTo(b.PlacementPosition ?? 0));

            // next search any side containers
            var sideContainers = GetCachedSideContainers();
            foreach (var container in sideContainers)
                items.AddRange(container.GetInventoryItemsOfWCID(weenieClassId));

            return items;
        }

        /// <summary>
        /// Returns the total # of inventory items matching a wcid
        /// </summary>
        public int GetNumInventoryItemsOfWCID(uint weenieClassId)
        {
            return GetInventoryItemsOfWCID(weenieClassId).Select(i => i.StackSize ?? 1).Sum();
        }

        /// <summary>
        /// Returns the inventory items matching a weenie class name
        /// </summary>
        public List<WorldObject> GetInventoryItemsOfWeenieClass(string weenieClassName)
        {
            // Defensive guard: fail safe if inventory not loaded
            if (!InventoryLoaded)
                return new List<WorldObject>();

            var items = new List<WorldObject>();

            // search main pack / creature
            foreach (var item in Inventory.Values)
            {
                if (item.WeenieClassName.Equals(weenieClassName, StringComparison.OrdinalIgnoreCase))
                    items.Add(item);
            }

            // Sort by PlacementPosition
            items.Sort((a, b) => (a.PlacementPosition ?? 0).CompareTo(b.PlacementPosition ?? 0));

            // next search any side containers
            var sideContainers = GetCachedSideContainers();
            foreach (var container in sideContainers)
                items.AddRange(container.GetInventoryItemsOfWeenieClass(weenieClassName));

            return items;
        }

        /// <summary>
        /// Returns the total # of inventory items matching a weenie class name
        /// </summary>
        public int GetNumInventoryItemsOfWeenieClass(string weenieClassName)
        {
            return GetInventoryItemsOfWeenieClass(weenieClassName).Select(i => i.StackSize ?? 1).Sum();
        }

        /// <summary>
        /// Returns all of the trade notes from inventory + side packs
        /// </summary>
        public List<WorldObject> GetTradeNotes()
        {
            // Defensive guard: fail safe if inventory not loaded
            if (!InventoryLoaded)
                return new List<WorldObject>();

            var items = new List<WorldObject>();

            // search main pack / creature
            foreach (var item in Inventory.Values)
            {
                if (item.ItemType == ItemType.PromissoryNote && item.WeenieClassId != 43901)
                    items.Add(item);
            }

            // Sort by PlacementPosition
            items.Sort((a, b) => (a.PlacementPosition ?? 0).CompareTo(b.PlacementPosition ?? 0));

            // next search any side containers
            var sideContainers = GetCachedSideContainers();
            foreach (var container in sideContainers)
                items.AddRange(container.GetTradeNotes());

            return items;
        }

        /// <summary>
        /// If enough burden is available, this will try to add an item to the main pack. If the main pack is full, it will try to add it to the first side pack with room.<para />
        /// It will also increase the EncumbranceVal and Value.
        /// </summary>
        public bool TryAddToInventory(WorldObject worldObject, int placementPosition = 0, bool limitToMainPackOnly = false, bool burdenCheck = true)
        {
            if (worldObject == null) return false;

            return TryAddToInventory(worldObject, out _, placementPosition, limitToMainPackOnly, burdenCheck);
        }

        /// <summary>
        /// Returns TRUE if there are enough free inventory slots and burden available to add items
        /// </summary>
        public bool CanAddToInventory(int totalContainerObjectsToAdd, int totalInventoryObjectsToAdd, int totalBurdenToAdd)
        {
            if (this is Player player && !player.HasEnoughBurdenToAddToInventory(totalBurdenToAdd))
                return false;

            return (GetFreeContainerSlots() >= totalContainerObjectsToAdd) && (GetFreeInventorySlots() >= totalInventoryObjectsToAdd);
        }

        /// <summary>
        /// Returns TRUE if there are enough free inventory slots and burden available to add item
        /// </summary>
        public bool CanAddToInventory(WorldObject worldObject)
        {
            if (this is Player player && !player.HasEnoughBurdenToAddToInventory(worldObject))
                return false;

            if (worldObject.UseBackpackSlot)
                return GetFreeContainerSlots() > 0;
            else
                return GetFreeInventorySlots() > 0;
        }

        /// <summary>
        /// Returns TRUE if there are enough free inventory slots and burden available to add all items
        /// </summary>
        public bool CanAddToInventory(List<WorldObject> worldObjects)
        {
            return CanAddToInventory(worldObjects, out _, out _);
        }

        /// <summary>
        /// Returns TRUE if there are enough free inventory slots and burden available to add all items
        /// </summary>
        public bool CanAddToInventory(List<WorldObject> worldObjects, out bool TooEncumbered, out bool NotEnoughFreeSlots)
        {
            TooEncumbered = false;
            NotEnoughFreeSlots = false;

            if (worldObjects.Count == 0) // There are no objects to add (e.g. 1 way trade)
                return true;

            if (this is Player player && !player.HasEnoughBurdenToAddToInventory(worldObjects))
            {
                TooEncumbered = true;
                return false;
            }

            var containers = worldObjects.Where(w => w.UseBackpackSlot).ToList();
            if (containers.Count > 0)
            {
                if (GetFreeContainerSlots() < containers.Count)
                {
                    NotEnoughFreeSlots = true;
                    return false;
                }
            }

            if (GetFreeInventorySlots() < (worldObjects.Count - containers.Count))
            {
                NotEnoughFreeSlots = true;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Returns TRUE if there are enough free inventory slots and burden available to add item
        /// </summary>
        public bool CanAddToContainer(WorldObject worldObject, bool includeSidePacks = true)
        {
            if (this is Player player && !player.HasEnoughBurdenToAddToInventory(worldObject))
                return false;

            if (worldObject.UseBackpackSlot)
                return GetFreeContainerSlots() > 0;
            else
                return GetFreeInventorySlots(includeSidePacks) > 0;
        }

        /// <summary>
        /// Returns TRUE if there are enough free burden available to merge item and merge target will not exceed maximum stack size
        /// </summary>
        public bool CanMergeToInventory(WorldObject worldObject, WorldObject mergeTarget, int mergeAmout)
        {
            if (this is Player player && !player.HasEnoughBurdenToAddToInventory(worldObject))
                return false;

            var currentStackSize = mergeTarget.StackSize;
            var maxStackSize = mergeTarget.MaxStackSize;
            var newStackSize = currentStackSize + mergeAmout;

            return newStackSize <= maxStackSize;
        }

        /// <summary>
        /// If enough burden is available, this will try to add an item to the main pack. If the main pack is full, it will try to add it to the first side pack with room.<para />
        /// It will also increase the EncumbranceVal and Value.
        /// </summary>
        public bool TryAddToInventory(WorldObject worldObject, out Container container, int placementPosition = 0, bool limitToMainPackOnly = false, bool burdenCheck = true)
        {
            var containerInfo = this is Player p ? $"Player {p.Name}" : $"{Name} (0x{Guid})";
            var itemInfo = worldObject is Player itemPlayer ? $"Player {itemPlayer.Name}" : $"{worldObject.Name} (0x{worldObject.Guid})";
            // log.Debug($"[SAVE DEBUG] TryAddToInventory START for {itemInfo} | Target container={containerInfo} | limitToMainPackOnly={limitToMainPackOnly} | burdenCheck={burdenCheck} | placementPosition={placementPosition}");
            
            // ── Unique Charm Constraint (deep guard) ──
            // Collect all ability IDs from the incoming object (or its nested contents),
            // using both the WCID registry and the IsAbilityCharm/CharmGrantsAbility data-driven
            // properties so that charm bags and non-registry charms can't bypass the rule.
            //
            // NOTE: TryCreateInInventoryWithNetworking (Player_Inventory.cs) has a separate
            // shallow duplicate guard that fires first for direct pickups. This deep guard
            // is intentionally redundant defense-in-depth — it catches charms dragged into
            // nested bags or added via code paths that bypass TryCreateInInventory.
            if (GetRootOwner() is Player rootPlayerForCharm)
            {
                var incomingAbilityIds = new System.Collections.Generic.HashSet<int>();
                var incomingGuids      = new System.Collections.Generic.HashSet<ObjectGuid>();
                var duplicateInIncoming = CollectIncomingAbilityCharms(worldObject, incomingAbilityIds, incomingGuids);

                if (duplicateInIncoming || incomingAbilityIds.Count > 0)
                {
                    WorldObject conflict = null;
                    if (!duplicateInIncoming)
                    {
                        conflict = rootPlayerForCharm.GetAllPossessionsDeep().FirstOrDefault(possession =>
                            !incomingGuids.Contains(possession.Guid) &&
                            possession.OwnerId != null &&
                            possession.OwnerId != 0 &&
                            possession.IsAbilityCharm &&
                            possession.CharmGrantsAbility.HasValue &&
                            incomingAbilityIds.Contains(possession.CharmGrantsAbility.Value));
                    }

                    if (duplicateInIncoming || conflict != null)
                    {
                        var charmName = worldObject.Name ?? "Ability Charm";
                        var article   = (!string.IsNullOrEmpty(charmName) && "aeiouAEIOU".Contains(charmName[0])) ? "an" : "a";
                        rootPlayerForCharm.Session.Network.EnqueueSend(new GameMessageSystemChat(
                            $"You already have {article} {charmName} in your inventory. You may only carry one at a time.",
                            ChatMessageType.System));
                        container = null;
                        return false;
                    }
                }
            }


            // bug: should be root owner
            if (this is Player player && burdenCheck)
            {
                if (!player.HasEnoughBurdenToAddToInventory(worldObject))
                {
                    // log.Debug($"[SAVE DEBUG] TryAddToInventory FAILED for {itemInfo} - insufficient burden in {containerInfo}");
                    container = null;
                    return false;
                }

            }

            List<WorldObject> containerItems;

            if (worldObject.UseBackpackSlot)
            {
                containerItems = Inventory.Values.Where(i => i.UseBackpackSlot).ToList();

                if ((ContainerCapacity ?? 0) <= containerItems.Count)
                {
                    // log.Debug($"[SAVE DEBUG] TryAddToInventory FAILED for {itemInfo} - container capacity full in {containerInfo} ({containerItems.Count}/{ContainerCapacity ?? 0})");
                    container = null;
                    return false;
                }
            }
            else
            {
                containerItems = Inventory.Values.Where(i => !i.UseBackpackSlot).ToList();

                if ((ItemCapacity ?? 0) <= containerItems.Count)
                {
                    // Can we add this to any side pack?
                    if (!limitToMainPackOnly)
                    {
                        var containers = Inventory.Values.OfType<Container>().ToList();
                        // Pack bar order (PlacementPosition), top pack first. This used to sort on
                        // Placement - the resting pose, which is Resting for every packed item - so
                        // overflow landed in whatever order the inventory dictionary held the packs.
                        containers.Sort((a, b) => (a.PlacementPosition ?? 0).CompareTo(b.PlacementPosition ?? 0));
                        
                        // log.Debug($"[SAVE DEBUG] TryAddToInventory main pack full for {itemInfo} in {containerInfo} ({containerItems.Count}/{ItemCapacity ?? 0}), trying {containers.Count} side packs");

                        foreach (var sidePack in containers)
                        {
                            // log.Debug($"[SAVE DEBUG] TryAddToInventory trying side pack {sidePack.Name} (0x{sidePack.Guid}) for {itemInfo}");
                            if (sidePack.TryAddToInventory(worldObject, out container, placementPosition, true))
                            {
                                EncumbranceVal += (worldObject.EncumbranceVal ?? 0);
                                Value += (worldObject.Value ?? 0);
                                
                                // log.Debug($"[SAVE DEBUG] TryAddToInventory SUCCESS - {itemInfo} added to side pack {sidePack.Name} (0x{sidePack.Guid})");
                                return true;
                            }
                        }

                        // log.Debug($"[SAVE DEBUG] TryAddToInventory FAILED for {itemInfo} - all side packs full in {containerInfo}");
                    }
                    else
                    {
                        // log.Debug($"[SAVE DEBUG] TryAddToInventory FAILED for {itemInfo} - main pack full and limitToMainPackOnly=true in {containerInfo}");
                    }

                    container = null;
                    return false;
                }
            }

            if (Inventory.ContainsKey(worldObject.Guid))
            {
                container = null;
                return false;
            }

            worldObject.Location = null;
            worldObject.Placement = ACE.Entity.Enum.Placement.Resting;

            worldObject.OwnerId = Guid.Full;
            var oldContainerId = worldObject.ContainerId;
            // CRITICAL FIX: Use Biota.Id instead of Guid.Full for ContainerId
            // SortWorldObjectsIntoInventory compares against Biota.Id, so ContainerId must match Biota.Id
            // For players, Biota.Id == Guid.Full, but for side packs, Biota.Id is the database ID (not the GUID)
            worldObject.ContainerId = Biota.Id;
            worldObject.Container = this;
            worldObject.PlacementPosition = placementPosition; // Server only variable that we use to remember/restore the order in which items exist in a container
            
            // Verify ContainerId was set correctly
            var newContainerId = worldObject.ContainerId;
            var containerBiotaId = Biota.Id;
            // log.Debug($"[SAVE DEBUG] TryAddToInventory setting ContainerId for {itemInfo} | Old ContainerId={oldContainerId} (0x{(oldContainerId ?? 0):X8}) | Set ContainerId={Biota.Id} (0x{Biota.Id:X8}) | Read back ContainerId={newContainerId} (0x{(newContainerId ?? 0):X8}) | Container={containerInfo} | Container Biota.Id={containerBiotaId} (0x{containerBiotaId:X8})");

            // Ensure ContainerId property matches Container's Biota.Id - if they don't match, fix it
            if (worldObject.ContainerId != Biota.Id)
            {
                // log.Warn($"[SAVE DEBUG] TryAddToInventory ContainerId mismatch detected for {itemInfo} | ContainerId property={worldObject.ContainerId} (0x{(worldObject.ContainerId ?? 0):X8}) | Container.Biota.Id={Biota.Id} (0x{Biota.Id:X8}) | Fixing...");
                worldObject.ContainerId = Biota.Id;
            }

            // Move all the existing items PlacementPosition over.
            if (!worldObject.UseBackpackSlot)
            {
                foreach (var item in containerItems)
                {
                    if (!item.UseBackpackSlot && item.PlacementPosition >= placementPosition)
                        ShiftPlace(item, 1);
                }
            }
            else
            {
                foreach (var item in containerItems)
                {
                    if (item.UseBackpackSlot && item.PlacementPosition >= placementPosition)
                        ShiftPlace(item, 1);
                }
            }

            Inventory.Add(worldObject.Guid, worldObject);

            // Invalidate side containers cache if we added a container
            if (worldObject is Container)
                InvalidateSideContainersCache();

            EncumbranceVal += (worldObject.EncumbranceVal ?? 0);
            Value += (worldObject.Value ?? 0);

            container = this;

                OnAddItem(worldObject);

            return true;
        }

        /// <summary>
        /// Removes all items from an inventory
        /// </summary>
        /// <returns>TRUE if all items were removed successfully</returns>
        public bool ClearInventory(bool forceSave = false)
        {
            InvalidateSideContainersCache(); // Cache will be stale after clearing

            var success = true;
            var itemGuids = Inventory.Keys.ToList();
            foreach (var itemGuid in itemGuids)
            {
                if (!TryRemoveFromInventory(itemGuid, out var item, forceSave))
                    success = false;

                if (success)
                    item.Destroy();
            }
            if (forceSave)
                SaveBiotaToDatabase();

            return success;
        }

        /// <summary>
        /// Removes all items from an inventory that are unmanaged/controlled
        /// </summary>
        /// <returns>TRUE if all unmanaged items were removed successfully</returns>
        public bool ClearUnmanagedInventory(bool forceSave = false)
        {
            if (this is Storage || WeenieClassId == (uint)ACE.Entity.Enum.WeenieClassName.W_STORAGE_CLASS)
                return false; // Do not clear storage, ever.

            var success = true;
            // Build list of unmanaged item GUIDs (optimized from Where + Select + ToList)
            var itemGuids = new List<ObjectGuid>();
            foreach (var kvp in Inventory)
            {
                if (kvp.Value.GeneratorId == null)
                    itemGuids.Add(kvp.Key);
            }

            // Now safe to modify inventory during this iteration
            foreach (var itemGuid in itemGuids)
            {
                if (!TryRemoveFromInventory(itemGuid, out var item, forceSave))
                    success = false;

                if (success)
                    item.Destroy();
            }
            if (forceSave)
                SaveBiotaToDatabase();

            return success;
        }

        /// <summary>An item moves up or down one place because another one came or went.</summary>
        protected virtual void ShiftPlace(WorldObject item, int by) => item.PlacementPosition += by;

        /// <summary>
        /// This will clear the ContainerId and PlacementPosition properties.<para />
        /// It will also subtract the EncumbranceVal and Value.
        /// </summary>
        public bool TryRemoveFromInventory(ObjectGuid objectGuid, bool forceSave = false)
        {
            return TryRemoveFromInventory(objectGuid, out _, forceSave);
        }

        /// <summary>
        /// This will clear the ContainerId and PlacementPosition properties and remove the object from the Inventory dictionary.<para />
        /// It will also subtract the EncumbranceVal and Value.
        /// </summary>
        public bool TryRemoveFromInventory(ObjectGuid objectGuid, out WorldObject item, bool forceSave = false)
        {
            // first search me / add all items of type.
            if (Inventory.Remove(objectGuid, out item))
            {
                int removedItemsPlacementPosition = item.PlacementPosition ?? 0;

                item.OwnerId = null;
                item.ContainerId = null;
                item.Container = null;
                item.PlacementPosition = null;

                // Move all the existing items PlacementPosition over (optimized: single loop)
                var useBackpackSlot = item.UseBackpackSlot;
                foreach (var invItem in Inventory.Values)
                {
                    // Only adjust items in same category (pack items OR containers)
                    if (invItem.UseBackpackSlot == useBackpackSlot && invItem.PlacementPosition > removedItemsPlacementPosition)
                        ShiftPlace(invItem, -1);
                }

                EncumbranceVal -= (item.EncumbranceVal ?? 0);
                Value -= (item.Value ?? 0);

                // Invalidate side containers cache if we removed a container
                if (item is Container)
                    InvalidateSideContainersCache();

                if (forceSave)
                    item.SaveBiotaToDatabase();

                OnRemoveItem(item);

                return true;
            }

            // next search all containers for item.. run function again for each container.
            var sideContainers = GetCachedSideContainers();
            foreach (var container in sideContainers)
            {
                if (container.TryRemoveFromInventory(objectGuid, out item))
                {
                    EncumbranceVal -= (item.EncumbranceVal ?? 0);
                    Value -= (item.Value ?? 0);

                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// This is raised by Player.HandleActionUseItem.<para />
        /// The item does not exist in the players possession.<para />
        /// If the item was outside of range, the player will have been commanded to move using DoMoveTo before ActOnUse is called.<para />
        /// When this is called, it should be assumed that the player is within range.
        /// </summary>
        public override void ActOnUse(WorldObject wo)
        {
            if (wo is not Player player)
                return;

            // If we have a previous container open, let's close it
            if (player.LastOpenedContainerId != ObjectGuid.Invalid && player.LastOpenedContainerId != Guid)
            {
                if (CurrentLandblock?.GetObject(player.LastOpenedContainerId) is Container lastOpenedContainer && lastOpenedContainer.IsOpen && lastOpenedContainer.Viewer == player.Guid.Full)
                    lastOpenedContainer.Close(player);
            }

            if ((OwnerId.HasValue && OwnerId.Value > 0) || (ContainerId.HasValue && ContainerId.Value > 0))
                return; // Do nothing else if container is owned by something.

            if (!IsOpen)
            {
                Open(player);
            }
            else
            {
                if (Viewer == 0)
                    Close(null);
                else if (Viewer == player.Guid.Full)
                    Close(player);
                else
                    player.SendTransientError(InUseMessage);
            }
        }

        public string InUseMessage
        {
            get
            {
                // verified this message was sent for corpses, instead of WeenieErrorWithString.The_IsCurrentlyInUse
                var currentViewer = "someone else";

                if (ServerConfig.container_opener_name.Value)
                {
                    var name = CurrentLandblock?.GetObject(Viewer)?.Name;
                    if (name != null)
                        currentViewer = name;
                }
                return $"The {Name} is already in use by {currentViewer}!";
            }
        }

        public virtual void Open(Player player)
        {
            if (IsOpen)
            {
                player.SendTransientError(InUseMessage);
                return;
            }

            player.LastOpenedContainerId = Guid;

            IsOpen = true;

            Viewer = player.Guid.Full;

            DoOnOpenMotionChanges();

            SendInventory(player);

            if (this is not Chest && !ResetMessagePending && ResetInterval.HasValue)
            {
                var actionChain = new ActionChain();
                if (ResetInterval.Value < 15)
                    actionChain.AddDelaySeconds(15);
                else
                    actionChain.AddDelaySeconds(ResetInterval.Value);
                actionChain.AddAction(this, ActionType.Container_Reset, Reset);
                //actionChain.AddAction(this, () =>
                //{
                //    Close(player);
                //});
                actionChain.EnqueueChain();

                ResetMessagePending = true;
            }
        }

        protected virtual float DoOnOpenMotionChanges()
        {
            return 0;
        }

        private void SendInventory(Player player)
        {
            // send createobject for all objects in this container's inventory to player
            var itemsToSend = new List<OutboundGameMessage>();
            var containerViews = new List<OutboundGameMessage>();

            // Optimized: Single loop instead of two separate scans
            foreach (var item in Inventory.Values)
            {
                // FIXME: only send messages for unknown objects
                itemsToSend.Add(new GameMessageCreateObject(item));

                if (item is Container container)
                {
                    foreach (var containerItem in container.Inventory.Values)
                        itemsToSend.Add(new GameMessageCreateObject(containerItem));
                    
                    // Send sub-container view (previously done in second loop)
                    containerViews.Add(new GameEventViewContents(player.Session, container));
                }
            }

            player.Session.Network.EnqueueSend(new GameEventViewContents(player.Session, this));
            
            // Send all container views
            if (containerViews.Count > 0)
                player.Session.Network.EnqueueSend(containerViews.ToArray());

            player.Session.Network.EnqueueSend(itemsToSend.ToArray());
        }

        private void SendDeletesForMyInventory(Player player)
        {
            // send deleteobjects for all objects in this container's inventory to player
            var itemsToSend = new List<OutboundGameMessage>();

            foreach (var item in Inventory.Values)
            {
                // FIXME: only send messages for known objects
                itemsToSend.Add(new GameMessageDeleteObject(item));

                if (item is Container container)
                {
                    foreach (var containerItem in container.Inventory.Values)
                        itemsToSend.Add(new GameMessageDeleteObject(containerItem));
                }
            }

            player.Session.Network.EnqueueSend(itemsToSend.ToArray());
        }

        public virtual void Close(Player player)
        {
            if (!IsOpen) return;

            var animTime = DoOnCloseMotionChanges();

            if (animTime <= 0)
                FinishClose(player);
            else
            {
                var actionChain = new ActionChain();
                actionChain.AddDelaySeconds(animTime / 2.0f);
                actionChain.AddAction(this, ActionType.Container_FinishClose, () => FinishClose(player));
                actionChain.EnqueueChain();
            }
        }

        protected virtual float DoOnCloseMotionChanges()
        {
            return 0;
        }

        public virtual void FinishClose(Player player)
        {
            IsOpen = false;
            Viewer = 0;

            if (player != null)
            {
                player.Session.Network.EnqueueSend(new GameEventCloseGroundContainer(player.Session, this));

                if (player.LastOpenedContainerId == Guid)
                    player.LastOpenedContainerId = ObjectGuid.Invalid;

                // send deleteobject for all objects in this container's inventory to player
                // this seems logical, but it bugs out the client for re-opening chests w/ respawned items
                /*var itemsToSend = new List<GameMessage>();

                foreach (var item in Inventory.Values)
                    itemsToSend.Add(new GameMessageDeleteObject(item));

                player.Session.Network.EnqueueSend(itemsToSend.ToArray());*/
            }

        }

        public virtual void Reset()
        {
            InvalidateSideContainersCache(); // Cache will be stale after reset

            var player = CurrentLandblock.GetObject(Viewer) as Player;

            if (IsOpen)
                Close(player);

            //if (IsGenerator)
            //{
            //    ResetGenerator();
            //    if (InitCreate > 0)
            //        Generator_Regeneration();
            //}

            ClearUnmanagedInventory();

            ResetMessagePending = false;
        }

        public void GenerateContainList()
        {
            if (Biota.PropertiesCreateList == null)
                return;

            foreach (var item in Biota.PropertiesCreateList.Where(x => x.DestinationType == DestinationType.Contain || x.DestinationType == DestinationType.ContainTreasure))
            {
                var wo = WorldObjectFactory.CreateNewWorldObject(item.WeenieClassId);

                if (wo == null)
                    continue;

                if (!Guid.IsPlayer())
                    wo.GeneratorId = Guid.Full; // add this to mark item as "managed" so container resets don't delete it.

                if (item.Palette > 0)
                    wo.PaletteTemplate = item.Palette;
                if (item.Shade > 0)
                    wo.Shade = item.Shade;
                if (item.StackSize > 1)
                    wo.SetStackSize(item.StackSize);

                TryAddToInventory(wo);
            }
        }

        public void MergeAllStackables()
        {
            var inventory = Inventory.Values.ToList();

            for (int i = inventory.Count - 1; i > 0; i--)
            {
                var sourceItem = inventory[i];

                if (sourceItem.MaxStackSize == null || sourceItem.MaxStackSize <= 1)
                    continue;

                for (int j = 0; j < i; j++)
                {
                    var destinationItem = inventory[j];

                    if (destinationItem.WeenieClassId != sourceItem.WeenieClassId || destinationItem.StackSize == destinationItem.MaxStackSize)
                        continue;

                    // earned augmentation gems keep one earner and tier stamp per stack (AugGems, 2026-12-04): never fold others together
                    if (!ACE.Server.Managers.ZoneControl.AugGems.StacksMatch(sourceItem, destinationItem))
                        continue;

                    // item bounties hold one set of terms per stack (stacks since 2026-12-04): never fold different ones together
                    if (!ItemBounties.StacksMatch(sourceItem, destinationItem))
                        continue;

                    // a Bag of Vengeance holds one species per stack (stacks since 2026-12-12)
                    if (!ACE.Server.Entity.GearEssences.VengeanceStacksMatch(sourceItem, destinationItem))
                        continue;

                    var amount = Math.Min(sourceItem.StackSize ?? 0, (destinationItem.MaxStackSize - destinationItem.StackSize) ?? 0);

                    sourceItem.SetStackSize(sourceItem.StackSize - amount);

                    destinationItem.SetStackSize(destinationItem.StackSize + amount);

                    if (sourceItem.StackSize == 0)
                    {
                        TryRemoveFromInventory(sourceItem.Guid);
                        if (!sourceItem.IsDestroyed)
                            sourceItem.Destroy();
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// This event is raised after the containers items have been completely loaded from the database
        /// </summary>
        protected virtual void OnInitialInventoryLoadCompleted()
        {
            // empty base
        }

        /// <summary>
        /// This event is raised when player adds item to container
        /// </summary>
        protected virtual void OnAddItem(WorldObject addedItem)
        {
            if (addedItem != null)
                UpdateCharms(true, addedItem);
        }

        /// <summary>
        /// This event is raised when player removes item from container
        /// </summary>
        protected virtual void OnRemoveItem(WorldObject removedItem)
        {
            if (removedItem != null)
            {
                UpdateCharms(false, removedItem);       // existing spell-charm cleanup
                CheckAbilityCharmRemoval(removedItem);  // ability charm cleanup
            }
        }

        private void UpdateCharms(bool adding, WorldObject item)
        {
            if (GetRootOwner() is not Player player) return;
            ProcessCharmRecursively(player, item, adding, 0);
        }

        private static void ProcessCharmRecursively(Player player, WorldObject item, bool adding, int depth)
        {
            // Safety guard: Prevent infinite recursion stack overflow
            if (depth > 50) return;

            bool isCharm = item.GetProperty(PropertyBool.IsCharm) ?? false;
            if (isCharm)
            {
                List<uint> spells = [];
                if (item.SpellDID.HasValue) spells.Add(item.SpellDID.Value);
                List<int> knownSpells = item.Biota.GetKnownSpellsIds(item.BiotaDatabaseLock);
                foreach (int spellId in knownSpells) spells.Add((uint)spellId);

                foreach (uint spellId in spells)
                {
                    if (adding)
                    {
                        if (player.EnchantmentManager.GetEnchantment(spellId, item.Guid.Full) == null)
                            player.CreateItemSpell(item, spellId);
                    }
                    else
                    {
                        player.RemoveItemSpell(item, spellId);
                    }
                }
            }

            if (item is not Container container) return;
            List<WorldObject> children = [.. container.Inventory.Values];
            foreach (var child in children) ProcessCharmRecursively(player, child, adding, depth + 1);
        }

        /// <summary>
        /// Helper to find the root owner (Player usually)
        /// </summary>
        public WorldObject GetRootOwner()
        {
            WorldObject current = this;
            int safety = 0;
            while (current.Container != null && safety < 100)
            {
                current = current.Container;
                safety++;
            }
            return current;
        }

        /// <summary>
        /// This event is raised when a stackable item's size changes within this container (merge or split)
        /// </summary>
        public virtual void OnStackSizeChanged(WorldObject stack, int amount)
        {
            // empty base
        }

        public virtual MotionCommand MotionPickup => MotionCommand.Pickup;

        public override bool IsAttunedOrContainsAttuned => base.IsAttunedOrContainsAttuned || Inventory.Values.Any(i => i.IsAttunedOrContainsAttuned);

        public override bool IsStickyAttunedOrContainsStickyAttuned => base.IsStickyAttunedOrContainsStickyAttuned || Inventory.Values.Any(i => i.IsStickyAttunedOrContainsStickyAttuned);

        public override bool IsUniqueOrContainsUnique => base.IsUniqueOrContainsUnique || Inventory.Values.Any(i => i.IsUniqueOrContainsUnique);

        public override bool IsBeingTradedOrContainsItemBeingTraded(HashSet<ObjectGuid> guidList) => base.IsBeingTradedOrContainsItemBeingTraded(guidList) || Inventory.Values.Any(i => i.IsBeingTradedOrContainsItemBeingTraded(guidList));

        public override List<WorldObject> GetUniqueObjects()
        {
            var uniqueObjects = new List<WorldObject>();

            if (Unique != null)
                uniqueObjects.Add(this);

            foreach (var item in Inventory.Values)
                uniqueObjects.AddRange(item.GetUniqueObjects());

            return uniqueObjects;
        }

        public override void OnTalk(WorldObject activator)
        {
            if (activator is Player player)
            {
                if (IsOpen)
                    player.Session.Network.EnqueueSend(new GameMessageSystemChat(ActivationTalk, ChatMessageType.Broadcast));
            }
        }

        /// <summary>
        /// Recursively collects all ability IDs and object GUIDs found in the incoming world object
        /// (and any nested containers), using both the WCID registry and the data-driven
        /// IsAbilityCharm / CharmGrantsAbility properties.  Used by TryAddToInventory to enforce
        /// the one-charm-per-ability constraint against data-driven and nested charms.
        /// </summary>
        private static bool CollectIncomingAbilityCharms(WorldObject node,
            System.Collections.Generic.HashSet<int> abilityIds,
            System.Collections.Generic.HashSet<ObjectGuid> guids)
        {
            guids.Add(node.Guid);

            int? incomingAbility = null;

            // Data-driven: charm declares its own ability directly
            if (node.IsAbilityCharm && node.CharmGrantsAbility.HasValue)
            {
                incomingAbility = node.CharmGrantsAbility.Value;
            }
            else
            {
                // Registry fallback: charm WCID is mapped to an ability ID
                var wcidAbility = CharmAbilityRegistry.GetAbilityIdForWCID(node.WeenieClassId);
                if (wcidAbility.HasValue)
                {
                    incomingAbility = wcidAbility.Value;
                }
            }

            if (incomingAbility.HasValue)
            {
                if (!abilityIds.Add(incomingAbility.Value))
                    return true;
            }

            // Recurse into nested containers (e.g. a backpack containing a charm)
            if (node is Container nested)
            {
                foreach (var child in nested.Inventory.Values)
                {
                    if (CollectIncomingAbilityCharms(child, abilityIds, guids))
                        return true;
                }
            }

            return false;
        }

        private void CheckAbilityCharmRemoval(WorldObject item)
        {
            if (GetRootOwner() is not Player player) return;
            CheckAbilityCharmRemovalRecursively(player, item);
        }

        private static void CheckAbilityCharmRemovalRecursively(Player player, WorldObject item)
        {
            if (item.IsAbilityCharm && item.IsCharmActivated && item.CharmGrantsAbility.HasValue)
            {
                var actionChain = new ActionChain();
                // 1-second delay lets recipe upgrades add the replacement charm before we deactivate.
                // The lambda re-checks ownership and suppresses if the item is still with this player.
                actionChain.AddDelaySeconds(1.0f);
                actionChain.AddAction(player, ActionType.GameMessage_None, () =>
                {
                    try
                    {
                        if (player.Session == null) return;

                        // Guard: item may have been destroyed/GC'd during the 1-second window
                        // (e.g. consumed by a recipe tick before this chain fired).
                        // Traversing a destroyed Container graph via GetRootOwner can NRE.
                        if (item.IsDestroyed) return;

                        // Use GetRootOwner() — depth-bounded, consistent with TryAddToInventory
                        var current = (item.Container as Container)?.GetRootOwner() ?? item;

                        if (current is Player owner && owner.Guid == player.Guid)
                            return; // item still with player — suppress deactivation

                        var id = item.CharmGrantsAbility.Value;

                        // Suppress if a replacement activated charm for the same ability
                        // is already in inventory (e.g. tier-upgrade recipe: old removed, new added)
                        var hasReplacement = player.GetAllPossessions()
                            .Any(p => p.Guid != item.Guid
                                   && p.IsAbilityCharm
                                   && p.IsCharmActivated
                                   && p.CharmGrantsAbility == id);
                        if (hasReplacement)
                            return;

                        var abilityName = CharmAbilityRegistry.GetDisplayName(id) ?? item.Name;

                        CharmAbilityRegistry.Apply(player, id, false);

                        // Only clear the item's activation flag when the new holder hasn't already
                        // re-activated it — avoids clobbering state after a trade during the delay.
                        var newOwner = (item.Container as Container)?.GetRootOwner() as Player;
                        var reactivatedByNewOwner = newOwner != null
                            && newOwner.Guid != player.Guid
                            && item.IsCharmActivated;
                        if (!reactivatedByNewOwner)
                        {
                            item.IsCharmActivated = false;
                            item.SaveBiotaToDatabase();
                        }

                        // ILT: Infinite Casting — restore client comp requirement when stone leaves inventory
                        if (id == CharmAbilityRegistry.InfiniteCastingAbilityId)
                        {
                            player.SpellComponentsRequired = true;
                            player.Session.Network.EnqueueSend(new GameMessagePublicUpdatePropertyBool(player, PropertyBool.SpellComponentsRequired, true));
                        }

                        // ILT: Asheron's Favor — remove Health + Natural Armor enchantments when charm leaves inventory
                        if (id == CharmAbilityRegistry.AsheronsFavorAbilityId)
                            player.RemoveAsheronsFavorEnchantments();

                        if (!player.Teleporting)
                        {
                            player.Session.Network.EnqueueSend(new GameMessageSystemChat(
                                $"Your {item.Name} has left your inventory. {abilityName} has been deactivated.",
                                ChatMessageType.Broadcast));
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Warn($"[CharmRemoval] Exception in deferred charm-removal for {item?.Name} (guid={item?.Guid}): {ex.Message}");
                    }
                });
                actionChain.EnqueueChain();
            }

            if (item is Container container)
            {
                foreach (var child in container.Inventory.Values)
                    CheckAbilityCharmRemovalRecursively(player, child);
            }
        }

    }
}
