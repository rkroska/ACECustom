using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Physics.Managers;
using ACE.Server.WorldObjects;
using ACE.Server.Network.GameMessages.Messages;
using log4net;

namespace ACE.Server.Physics.Common
{
    /// <summary>
    /// Player visibility tracking
    /// Keeps track of which objects are currently known / visible to a player
    /// </summary>
    public class ObjectMaint
    {

        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        /// <summary>
        /// The client automatically removes known objects if they remain outside visibility for this amount of time
        /// </summary>
        public static readonly float DestructionTime = 25.0f;

        /// <summary>
        /// Aligns physics ObjMaint checks with <see cref="Player_Tracking"/> / <see cref="PrestigeManager"/> networking gates.
        /// </summary>
        private static int? GetVariationForVisibility(PhysicsObj obj, int? variationOverride = null)
        {
            // Always prefer the effective (Location-first) variation so this matches the
            // networking/visibility gates. A raw physics-position variation passed by a caller is
            // only a last-resort fallback for objects that have no WorldObject/Location yet
            // (e.g. a projectile mid-flight); it must never override the effective value, or a
            // Location/Position variation split makes missiles/spells enumerate the wrong layer.
            return VariationManager.GetEffectiveVariationForVisibility(obj?.WeenieObj?.WorldObject)
                ?? obj?.Position?.Variation
                ?? variationOverride;
        }

        /// <summary>
        /// Whether a and b may be linked here (known, visible, a known player, a target): the same variation - and, for a
        /// private object (WorldObject.PrivateToPlayer, 2026-12-04), only that object and its own player, so no other player
        /// ever learns of it and nothing it broadcasts reaches them (WorldObject_Private.cs).
        /// </summary>
        private static bool SameVariationForVisibility(PhysicsObj a, PhysicsObj b, int? aOverride = null, int? bOverride = null)
        {
            return VariationManager.SameVariationForVisibility(
                GetVariationForVisibility(a, aOverride),
                GetVariationForVisibility(b, bOverride))
                && PrivateAllows(a, b);
        }

        /// <summary>WorldObject.PrivateAllows for two physics objects: a private object is linked with its own player only.</summary>
        private static bool PrivateAllows(PhysicsObj a, PhysicsObj b)
            => WorldObject.PrivateAllows(a?.WeenieObj?.WorldObject, b?.WeenieObj?.WorldObject);

        /// <summary>The identity test for removals (variant review item 3, tightened by review 2026-09-13): the stored
        /// instance is the same PhysicsObj, OR an older PhysicsObj of the same WorldObject (a failed AddPhysicsObj re-inits
        /// a fresh PhysicsObj on the WO and every sweep passes the WO's current one). A recycled guid belongs to a
        /// different WorldObject and must not match.</summary>
        private static bool SameInstanceOrSameWorldObject(PhysicsObj stored, PhysicsObj given)
        {
            if (ReferenceEquals(stored, given)) return true;
            var storedWo = stored?.WeenieObj?.WorldObject;
            return storedWo != null && ReferenceEquals(storedWo, given?.WeenieObj?.WorldObject);
        }

        private readonly ReaderWriterLockSlim rwLock = new ReaderWriterLockSlim(LockRecursionPolicy.SupportsRecursion);

        /// <summary>
        /// The owner of this ObjectMaint instance
        /// This is who we are tracking object visibility for, ie. a Player
        /// </summary>
        public PhysicsObj PhysicsObj { get; }

        /// <summary>
        /// This list of objects that are known to a player
        /// </summary>
        /// <remarks>
        /// 
        /// - When an object enters PVS / VisibleCell range of a player,
        /// it is added to this list, and the VisibleObject list
        /// 
        /// - When an object exits PVS / VisibleCell range of a player,
        /// it is removed from the VisibleObject list, and added to the destruction queue.
        /// if it remains outside PVS for DestructionTime, the client automatically culls the object,
        /// and it is removed from this list of known objects.
        ///
        /// - This is only maintained for players.
        /// </remarks>
        private Dictionary<uint, PhysicsObj> KnownObjects { get; } = new Dictionary<uint, PhysicsObj>();

        /// <summary>
        /// This list of objects that are currently within PVS / VisibleCell range
        /// only maintained for players
        /// </summary>
        private Dictionary<uint, PhysicsObj> VisibleObjects { get; } = new Dictionary<uint, PhysicsObj>();

        /// <summary>
        /// Objects that were previously visible to the client,
        /// but have been outside the PVS for less than 25 seconds
        /// only maintained for players
        /// </summary>
        private Dictionary<PhysicsObj, double> DestructionQueue { get; } = new Dictionary<PhysicsObj, double>();

        /// <summary>
        /// A list of players that currently know about this object
        /// This is maintained for all server-spawned WorldObjects, and is used for broadcasting
        /// </summary>
        private Dictionary<uint, PhysicsObj> KnownPlayers { get; } = new Dictionary<uint, PhysicsObj>();

        /// <summary>
        /// For monster and CombatPet FindNextTarget
        /// - for monsters, contains players and combat pets
        /// - for combat pets, contains monsters
        /// </summary>
        private Dictionary<uint, PhysicsObj> VisibleTargets { get; } = new Dictionary<uint, PhysicsObj>();

        /// <summary>
        /// Handles monsters targeting things they would not normally target
        /// - For faction mobs, retaliate against same-faction players and combat pets
        /// - For regular monsters, retaliate against faction mobs
        /// - For regular monsters that do *not* have a FoeType, retaliate against monsters that are foes with this creature
        /// </summary>
        private Dictionary<uint, PhysicsObj> RetaliateTargets { get; } = new Dictionary<uint, PhysicsObj>();

        // Client structures -
        // When client unloads a cell/landblock, but still knows about objects in those cells?
        //public Dictionary<uint, LostCell> LostCellTable;
        //public List<PhysicsObj> NullObjectTable;
        //public Dictionary<uint, WeenieObject> WeenieObjectTable;
        //public List<WeenieObject> NullWeenieObjectTable;

        public ObjectMaint() { }

        public ObjectMaint(PhysicsObj obj)
        {
            PhysicsObj = obj;
        }


        public PhysicsObj GetKnownObject(uint objectGuid)
        {
            rwLock.EnterReadLock();
            try
            {
                KnownObjects.TryGetValue(objectGuid, out var obj);
                return obj;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public int GetKnownObjectsCount()
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownObjects.Count;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public bool KnownObjectsContainsKey(uint guid)
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownObjects.ContainsKey(guid);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public bool KnownObjectsContainsValue(PhysicsObj value)
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownObjects.ContainsValue(value);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<KeyValuePair<uint, PhysicsObj>> GetKnownObjectsWhere(Func<KeyValuePair<uint, PhysicsObj>, bool> predicate)
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownObjects.Where(predicate).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetKnownObjectsValues()
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownObjects.Values.ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetKnownObjectsValuesWhere(Func<PhysicsObj, bool> predicate)
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownObjects.Values.Where(predicate).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Adds an object to the list of known objects
        /// only maintained for players
        /// </summary>
        /// <returns>true if previously an unknown object</returns>
        public bool AddKnownObject(PhysicsObj obj)
        {
            // Initial sanity checks (no lock needed yet)
            if (!SameVariationForVisibility(PhysicsObj, obj))
                return false;

            // Check if already known (optimistic read to avoid write lock overhead). Variant review 2026-09-12
            // (item 3): "known" means THIS instance - a stale destroyed instance under the same guid is evicted
            // below and replaced, never treated as already known.
            bool alreadyKnown = false;
            rwLock.EnterReadLock();
            try {
                if (KnownObjects.TryGetValue(obj.ID, out var existing) && ReferenceEquals(existing, obj)) alreadyKnown = true;
            } finally { rwLock.ExitReadLock(); }
            if (alreadyKnown) return false;

            bool added = false;
            bool shouldAddKnownPlayer = false;
            PhysicsObj evictedKnown = null;

            // Phase 1: Update LOCAL state (Lock This)
            rwLock.EnterWriteLock();
            try
            {
                // Double-check inside write lock
                if (KnownObjects.TryGetValue(obj.ID, out var current) && !ReferenceEquals(current, obj))
                {
                    KnownObjects.Remove(obj.ID);
                    DestructionQueue.Remove(current);
                    evictedKnown = current;
                }
                if (!KnownObjects.ContainsKey(obj.ID))
                {
                    added = KnownObjects.TryAdd(obj.ID, obj);
                    shouldAddKnownPlayer = added && obj.IsPlayer;
                }
            }
            finally
            {
                rwLock.ExitWriteLock();
            }

            // Phase 2: Update THIS instance's KnownPlayers (outside lock to avoid recursive lock)
            if (shouldAddKnownPlayer)
                AddKnownPlayer(obj);

            // Phase 3: Update REMOTE state (Unlock This -> Call Other)
            // Ideally we do this outside the lock to prevent deadlocks (A holds A, calls B. B holds B, calls A)
            if (evictedKnown != null && PhysicsObj.IsPlayer)
                evictedKnown.ObjMaint?.RemoveKnownPlayer(PhysicsObj);   // the stale instance no longer counts us as a viewer
            if (added)
            {
                obj.ObjMaint.AddKnownPlayer(PhysicsObj);
            }

            return added;
        }

        /// <summary>
        /// Adds a list of objects to the known objects list
        /// only maintained for players
        /// </summary>
        /// <param name="objs">A list of currently visible objects</param>
        /// <returns>The list of visible objects that were previously unknown</returns>
        private List<PhysicsObj> AddKnownObjects(IEnumerable<PhysicsObj> objs)
        {
            var newObjs = new List<PhysicsObj>();

            foreach (var obj in objs)
            {
                if (AddKnownObject(obj))
                    newObjs.Add(obj);
            }

            return newObjs;
        }

        public bool RemoveKnownObject(PhysicsObj obj, bool inversePlayer = true)
        {
            // Lock Safety: Always update local state first, release lock, THEN update remote state.
            bool removed = false;
            PhysicsObj current = null;

            rwLock.EnterWriteLock();
            try
            {
                // Variant review 2026-09-12 (item 3): remove only if the table holds THIS instance - or an older
                // PhysicsObj of the SAME WorldObject (review 2026-09-13: a failed AddPhysicsObj re-inits a fresh
                // PhysicsObj on the WO, and the sweeps pass the WO's current one; the old ID-keyed remove cleared
                // that entry, so this must too). A recycled guid belongs to a DIFFERENT WorldObject and stays.
                if (KnownObjects.TryGetValue(obj.ID, out current) && SameInstanceOrSameWorldObject(current, obj))
                    removed = KnownObjects.Remove(obj.ID);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }

            // Remote update outside lock to prevent deadlocks. The inverse link lives on the instance the table
            // HELD (CodeRabbit #519): when that is an older PhysicsObj of the same WorldObject, the caller's fresh
            // instance has an empty tracker and the stale one would keep pointing at us.
            if (removed && inversePlayer && PhysicsObj.IsPlayer)
            {
                 // We don't need a lock here because we are calling a method on another object
                 // that will handle its own locking.
                 (current ?? obj).ObjMaint.RemoveKnownPlayer(PhysicsObj);
            }

            return removed;
        }


        public int GetVisibleObjectsCount()
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleObjects.Count;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public bool VisibleObjectsContainsKey(uint key)
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleObjects.ContainsKey(key);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<KeyValuePair<uint, PhysicsObj>> GetVisibleObjectsWhere(Func<KeyValuePair<uint, PhysicsObj>, bool> predicate)
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleObjects.Where(predicate).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetVisibleObjectsValues(int? Variation)
        {
            rwLock.EnterReadLock();
            try
            {
                // Filter by the effective (Location-first) variation of self vs each candidate,
                // consistent with GetVisibleObjects. The passed Variation is retained for call
                // compatibility but is no longer trusted as a raw physics-position value.
                return VisibleObjects.Values.Where(x => SameVariationForVisibility(PhysicsObj, x)).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetVisibleObjectsValuesWhere(Func<PhysicsObj, bool> predicate)
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleObjects.Values.Where(predicate).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<Creature> GetVisibleObjectsValuesOfTypeCreature()
        {
            try
            {
                rwLock.EnterReadLock();
                try
                {
                    return VisibleObjects.Values.Select(v => v.WeenieObj.WorldObject).OfType<Creature>().ToList();
                }
                finally
                {
                    rwLock.ExitReadLock();
                }
            }
            catch (Exception ex)
            {
                log.Warn($"{PhysicsObj.Name}.ObjectMaint.GetVisibleObjectsValuesOfTypeCreature(): thrown exception: {ex.Message}, {VisibleObjects?.Count}");
                return new List<Creature>();
            }
        }

        /// <summary>
        /// Returns a list of objects that are currently visible from a cell
        /// </summary>
        public List<PhysicsObj> GetVisibleObjects(ObjCell cell, VisibleObjectType type = VisibleObjectType.All, int? VariationId = null)
        {
            rwLock.EnterReadLock();
            try
            {
                if (PhysicsObj.CurLandblock == null || cell == null)
                    return new List<PhysicsObj>();

                // use PVS / VisibleCells for EnvCells not seen outside
                // (mostly dungeons, also some large indoor areas ie. caves)
                if (cell is EnvCell envCell)
                    return GetVisibleObjects(envCell, type, VariationId);

                // use current landblock + adjacents for outdoors,
                // and envcells seen from outside (all buildings)
                var visibleObjs = PhysicsObj.CurLandblock.GetServerObjects(true);

                return ApplyFilter(visibleObjs, type)
                    .Where(i => i.ID != PhysicsObj.ID && (i.CurCell is not EnvCell indoors || indoors.SeenOutside))
                    .Where(i => SameVariationForVisibility(PhysicsObj, i, VariationId, null))
                    .ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Returns a list of objects that are currently visible from a dungeon cell
        /// </summary>
        private List<PhysicsObj> GetVisibleObjects(EnvCell cell, VisibleObjectType type, int? VariationId = null)
        {
            var visibleObjs = new List<PhysicsObj>();

            // add objects from current cell
            cell.AddObjectListTo(visibleObjs);

            // add objects from visible cells
            foreach (var envCell in cell.VisibleCells.Values)
            {
                if (envCell != null)
                    envCell.AddObjectListTo(visibleObjs);
            }

            // if SeenOutside, add objects from outdoor landblock
            if (cell.SeenOutside)
            {
                var outsideObjs = PhysicsObj.CurLandblock.GetServerObjects(true).Where(i => i.CurCell is not EnvCell indoors || indoors.SeenOutside);

                visibleObjs.AddRange(outsideObjs);
            }

            return ApplyFilter(visibleObjs, type)
                .Where(i => !i.DatObject && i.ID != PhysicsObj.ID)
                .Where(i => SameVariationForVisibility(PhysicsObj, i, VariationId, null))
                .Distinct()
                .ToList();
        }

        public enum VisibleObjectType
        {
            All,
            Players,
            AttackTargets
        };

        private IEnumerable<PhysicsObj> ApplyFilter(List<PhysicsObj> objs, VisibleObjectType type)
        {
            IEnumerable<PhysicsObj> results = objs;

            if (type == VisibleObjectType.Players)
            {
                results = objs.Where(i => i.IsPlayer);
            }
            else if (type == VisibleObjectType.AttackTargets)
            {
                if (PhysicsObj.WeenieObj.IsCombatPet)
                    results = objs.Where(i => i.WeenieObj.IsMonster && i.WeenieObj.PlayerKillerStatus != PlayerKillerStatus.PK);    // combat pets cannot attack pk-only creatures (ie. faction banners)
                else if (PhysicsObj.WeenieObj.IsFactionMob)
                    results = objs.Where(i => i.IsPlayer || i.WeenieObj.IsCombatPet || i.WeenieObj.IsMonster && !i.WeenieObj.SameFaction(PhysicsObj));
                else
                {
                    // adding faction mobs here, even though they are retaliate-only, for inverse visible targets
                    results = objs.Where(i => i.IsPlayer || i.WeenieObj.IsCombatPet && PhysicsObj.WeenieObj.PlayerKillerStatus != PlayerKillerStatus.PK || i.WeenieObj.IsFactionMob || i.WeenieObj.PotentialFoe(PhysicsObj));
                }
            }
            return results;
        }

        public static bool InitialClamp = true;

        /// <summary>Max 2D distance for adding visible objects / CreateObject. Matches upstream ACE default (112.5).</summary>
        public static float InitialClamp_Dist = 112.5f;
        public static float InitialClamp_DistSq = InitialClamp_Dist * InitialClamp_Dist;

        /// <summary>
        /// Adds an object to the list of visible objects
        /// only maintained for players
        /// </summary>
        /// <returns>TRUE if object was previously not visible, and added to the visible list</returns>
        public bool AddVisibleObject(PhysicsObj obj)
        {
            return AddVisibleObject(obj, out _);
        }

        /// <summary>
        /// Adds an object to the list of visible objects, reporting whether it was already in
        /// KnownObjects at add time (see the known-without-CreateObject heal in <see cref="AddVisibleObjects"/>).
        /// </summary>
        /// <returns>TRUE if object was previously not visible, and added to the visible list</returns>
        public bool AddVisibleObject(PhysicsObj obj, out bool wasKnownAlready)
        {
            bool added = false;
            bool callInverse = false;
            wasKnownAlready = false;
            PhysicsObj evictedVisible = null, evictedKnown = null;

            rwLock.EnterWriteLock();
            try
            {
                if (!SameVariationForVisibility(PhysicsObj, obj))
                    return false;

                // Variant review 2026-09-12 (item 3): the ID-keyed tables can still hold a DESTROYED instance under
                // this guid (reload-landblock, quest reload, a recycled dynamic guid, the old scatter re-entry).
                // A new PhysicsObj with the same guid was then rejected as "already visible" and never got a
                // CreateObject - real on the server, invisible on the client until relog (ghost idol F000285E).
                // Evict the stale instance from both tables AND the destruction queue (so its later expiry cannot
                // clobber the new entry) and take the new one. A repeat of the SAME instance still returns false.
                var wasVisible = false;
                if (VisibleObjects.TryGetValue(obj.ID, out var staleVisible) && ReferenceEquals(staleVisible, obj))
                    return false;

                var wasKnown = KnownObjects.TryGetValue(obj.ID, out var staleKnown) && ReferenceEquals(staleKnown, obj);
                wasKnownAlready = wasKnown;
                var dist2DSq = PhysicsObj.Position.Distance2DSquared(obj.Position);

                // Always clamp distance — do not skip when already in KnownObjects (AddTrackedObject used to
                // call AddKnownObject first, which bypassed clamp and sent CreateObject at 9-LB PVS range).
                // CodeRabbit #519 round 2: the clamp runs BEFORE any stale-instance eviction. A rejected replacement
                // must leave the tables untouched - the early return skips the inverse cleanup and the DeleteObject
                // below, so evicting first would have left the client holding the old guid with nothing to clear it.
                if (InitialClamp && dist2DSq > InitialClamp_DistSq)
                {
                    if (PhysicsObj.IsPlayer && PhysicsObj.WeenieObj.WorldObject is Player viewer && ServerConfig.visibility_create_object_diag_verbose.Value)
                    {
                        var dist2D = (float)Math.Sqrt(dist2DSq);
                        VisibilityCreateObjectDiag.LogAddVisibleObject(viewer, obj, added: false, rejectedByClamp: true, dist2D, wasKnown, wasVisible);
                    }

                    return false;
                }

                // Evict a DIFFERENT instance under this guid from both tables and the destruction queue (see above);
                // the inverse links and the client-side delete for it are handled outside the lock below.
                if (staleVisible != null && !ReferenceEquals(staleVisible, obj))
                {
                    VisibleObjects.Remove(obj.ID);
                    DestructionQueue.Remove(staleVisible);
                    evictedVisible = staleVisible;
                }

                if (staleKnown != null && !ReferenceEquals(staleKnown, obj))
                {
                    KnownObjects.Remove(obj.ID);
                    DestructionQueue.Remove(staleKnown);
                    evictedKnown = staleKnown;
                }

                //Console.WriteLine($"{PhysicsObj.Name}.AddVisibleObject({obj.Name})");
                VisibleObjects.TryAdd(obj.ID, obj);
                added = true;
                callInverse = obj.WeenieObj.IsMonster;

                if (PhysicsObj.IsPlayer && PhysicsObj.WeenieObj.WorldObject is Player viewerAdded && ServerConfig.visibility_create_object_diag_verbose.Value)
                {
                    var dist2D = (float)Math.Sqrt(dist2DSq);
                    VisibilityCreateObjectDiag.LogAddVisibleObject(viewerAdded, obj, added: true, rejectedByClamp: false, dist2D, wasKnown, wasVisible);
                }
            }
            finally
            {
                rwLock.ExitWriteLock();
            }

            // Cross-instance call OUTSIDE the lock to prevent A↔B deadlock
            if (callInverse)
                obj.ObjMaint.AddVisibleTarget(PhysicsObj, false);

            // Undo the stale instances' inverse links outside the lock (same shape as RemoveVisibleObject /
            // RemoveKnownObject). The stale object may already be torn down, so guard every hop.
            if (evictedVisible != null)
                evictedVisible.ObjMaint?.RemoveVisibleTarget(PhysicsObj);
            if (evictedKnown != null && PhysicsObj.IsPlayer)
                evictedKnown.ObjMaint?.RemoveKnownPlayer(PhysicsObj);

            // Review 2026-09-13: the client may STILL hold the evicted instance (it was in the destruction queue, i.e. not
            // yet culled), and a CreateObject for a guid the client holds is a no-op - so the old visual would stay until
            // relog. Send a DeleteObject for the stale guid first; a DeleteObject for an unheld guid is a no-op (the
            // ghost-mob sweep relies on that already). The caller's CreateObject then lands on a clean slate.
            var evicted = evictedVisible ?? evictedKnown;
            if (evicted != null && PhysicsObj.IsPlayer && PhysicsObj.WeenieObj?.WorldObject is Player viewerPlayer
                && evicted.WeenieObj?.WorldObject is WorldObject staleWo)
                viewerPlayer.Session?.Network.EnqueueSend(new GameMessageDeleteObject(staleWo));

            return added;
        }

        /// <summary>
        /// Add a list of visible objects - maintains both known and visible objects
        /// only maintained for players
        /// </summary>
        public List<PhysicsObj> AddVisibleObjects(ICollection<PhysicsObj> objs)
        {
            // No outer lock — each call manages its own lock and cross-instance calls
            // are made outside their respective locks (matching the pattern used by AddVisibleTargets).
            var visibleAdded = new List<PhysicsObj>();
            List<PhysicsObj> knownNotVisibleHeals = null;

            foreach (var obj in objs)
            {
                if (!AddVisibleObject(obj, out var wasKnownAlready))
                    continue;

                visibleAdded.Add(obj);

                // Known-without-CreateObject heal: a healthy object is Known while not Visible only
                // inside the <=25s destruction-queue window (DestroyObjects removes Known at expiry).
                // Known + not visible + NOT queued means the client never got (or no longer has) this
                // object while the known-flag suppresses every CreateObject path — the "invisible
                // until relog" state. Route it through the caller's CreateObject batch; a duplicate
                // CO for an object the client does hold is a no-op (post-teleport reconcile relies
                // on that already). Queue membership must be read before RemoveObjectsToBeDestroyed
                // below rescues re-entering objects.
                if (wasKnownAlready && !IsInDestructionQueue(obj))
                {
                    (knownNotVisibleHeals ??= new List<PhysicsObj>()).Add(obj);
                    if (PhysicsObj.IsPlayer && PhysicsObj.WeenieObj.WorldObject is Player viewerHeal)
                        VisibilityCreateObjectDiag.LogKnownNotVisibleHeal(viewerHeal, obj);
                }
            }

            RemoveObjectsToBeDestroyed(objs);

            var newlyKnown = AddKnownObjects(visibleAdded);
            if (knownNotVisibleHeals != null)
                newlyKnown.AddRange(knownNotVisibleHeals);
            return newlyKnown;
        }

        /// <summary>
        /// Removes an object from the visible objects list
        /// only run for players
        /// and also removes the player from the object's visible targets list
        /// </summary>
        public bool RemoveVisibleObject(PhysicsObj obj, bool inverseTarget = true)
        {
            bool removed = false;
            PhysicsObj current = null;
            rwLock.EnterWriteLock();
            try
            {
                // Variant review 2026-09-12 (item 3): identity-checked, see RemoveKnownObject.
                if (VisibleObjects.TryGetValue(obj.ID, out current) && SameInstanceOrSameWorldObject(current, obj))
                    removed = VisibleObjects.Remove(obj.ID);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }

            // Cross-instance call OUTSIDE the lock to prevent deadlock - on the instance the table held (see RemoveKnownObject)
            if (removed && inverseTarget)
                (current ?? obj).ObjMaint.RemoveVisibleTarget(PhysicsObj);

            return removed;
        }


        public int GetDestructionQueueCount()
        {
            rwLock.EnterReadLock();
            try
            {
                return DestructionQueue.Count;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public Dictionary<PhysicsObj, double> GetDestructionQueueCopy()
        {
            rwLock.EnterReadLock();
            try
            {
                var result = new Dictionary<PhysicsObj, double>();

                foreach (var kvp in DestructionQueue)
                    result[kvp.Key] = kvp.Value;

                return result;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Adds an object to the destruction queue
        /// Called when an object exits the PVS range
        /// only maintained for players
        /// </summary>
        public bool AddObjectToBeDestroyed(PhysicsObj obj)
        {
            bool visibleRemoved;
            bool added;

            rwLock.EnterWriteLock();
            try
            {
                // Inline the VisibleObjects removal to avoid re-entrant lock on same instance
                visibleRemoved = VisibleObjects.Remove(obj.ID, out _);

                //Console.WriteLine($"Destructing PhysObj: {obj.Name}, {obj.Position.Variation}");
                added = !DestructionQueue.ContainsKey(obj) &&
                        DestructionQueue.TryAdd(obj, PhysicsTimer.CurrentTime + DestructionTime);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }

            // Cross-instance call OUTSIDE the lock (mirrors RemoveVisibleObject fix)
            if (visibleRemoved)
                obj.ObjMaint.RemoveVisibleTarget(PhysicsObj);

            return added;
        }

        /// <summary>
        /// Adds a list of objects to the destruction queue
        /// only maintained for players
        /// </summary>
        public void AddObjectsToBeDestroyed(List<PhysicsObj> objs)
        {
            // No outer lock — AddObjectToBeDestroyed manages its own lock
            foreach (var obj in objs)
                AddObjectToBeDestroyed(obj);
        }

        /// <summary>
        /// Removes an object from the destruction queue if it has been invisible for less than 25s
        /// this is only used for players
        /// </summary>
        /// <summary>Read-only destruction-queue membership check (see the known-without-CreateObject heal in AddVisibleObjects).</summary>
        public bool IsInDestructionQueue(PhysicsObj obj)
        {
            rwLock.EnterReadLock();
            try
            {
                return DestructionQueue.ContainsKey(obj);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public bool RemoveObjectToBeDestroyed(PhysicsObj obj)
        {
            rwLock.EnterWriteLock();
            try
            {
                double time = -1;
                DestructionQueue.TryGetValue(obj, out time);
                if (time != -1 && time > PhysicsTimer.CurrentTime)
                {
                    DestructionQueue.Remove(obj, out _);
                    return true;
                }

                return false;
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        /// <summary>Variant review 2026-09-12 (item 3 / 3-A3): if this object's destruction-queue entry has EXPIRED
        /// but DestroyObjects has not run yet (it runs on the viewer's cell change or the 5 s heartbeat), the client
        /// has already culled it. Treat it as absent NOW - drop it from the tables - so a re-entry sends a fresh
        /// CreateObject instead of being refused as "already known". Returns true when it purged.</summary>
        public bool PurgeIfExpired(PhysicsObj obj)
        {
            bool expired;
            rwLock.EnterReadLock();
            try
            {
                expired = DestructionQueue.TryGetValue(obj, out var time) && time <= PhysicsTimer.CurrentTime;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
            if (!expired) return false;
            RemoveObject(obj);   // handles its own locking; also drops the queue entry
            return true;
        }

        /// <summary>
        /// Removes objects from the destruction queue when they re-enter visibility within 25s
        /// this is only used for players
        /// </summary>
        private void RemoveObjectsToBeDestroyed(IEnumerable<PhysicsObj> objs)
        {
            foreach (var obj in objs)
                RemoveObjectToBeDestroyed(obj);
        }

        /// <summary>
        /// Removes any objects that have been in the destruction queue for more than 25s
        /// this is only used for players
        /// </summary>
        public List<PhysicsObj> DestroyObjects()
        {
            // Snapshot under read lock — no writes here
            List<PhysicsObj> expiredObjs;
            rwLock.EnterReadLock();
            try
            {
                expiredObjs = DestructionQueue.Where(kvp => kvp.Value <= PhysicsTimer.CurrentTime)
                    .Select(kvp => kvp.Key).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }

            // RemoveObject handles its own locking
            foreach (var expiredObj in expiredObjs)
                RemoveObject(expiredObj);

            return expiredObjs;
        }

        /// <summary>
        /// Removes an object after it has expired from the destruction queue, or it has been destroyed
        /// </summary>
        public void RemoveObject(PhysicsObj obj, bool inverse = true)
        {
            if (obj == null) return;

            // These two handle their own locks and make cross-instance calls outside them
            RemoveKnownObject(obj, inverse);
            RemoveVisibleObject(obj, inverse);

            // Batch the remaining purely-local removals under a single write lock
            rwLock.EnterWriteLock();
            try
            {
                DestructionQueue.Remove(obj, out _);
                if (obj.IsPlayer)
                    KnownPlayers.Remove(obj.ID, out _);
                VisibleTargets.Remove(obj.ID);
                RetaliateTargets.Remove(obj.ID);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }


        public int GetKnownPlayersCount()
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownPlayers.Count;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<KeyValuePair<uint, PhysicsObj>> GetKnownPlayersWhere(Func<KeyValuePair<uint, PhysicsObj>, bool> predicate)
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownPlayers.Where(predicate).ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetKnownPlayersValues()
        {
            rwLock.EnterReadLock();
            try
            {
                return KnownPlayers.Values.ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<Player> GetKnownPlayersValuesAsPlayer()
        {
            rwLock.EnterReadLock();
            try
            {
                List<Player> players = new List<Player>();
                foreach (var value in KnownPlayers.Values)
                {
                    if (value.WeenieObj.WorldObject is Player player)
                    {
                        players.Add(player);
                    }
                }
                return players;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<Creature> GetKnownObjectsValuesAsCreature()
        {
            rwLock.EnterReadLock();
            try
            {
                List<Creature> creatures = new List<Creature>();
                foreach (var value in KnownObjects.Values)
                {
                    if (value.WeenieObj.WorldObject is Creature creature)
                    {
                        creatures.Add(creature);
                    }
                }
                return creatures;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Adds a player who currently knows about this object
        /// - this is maintained for all server-spawned objects
        /// 
        /// when an object broadcasts, it sends network messages
        /// to all players who currently know about this object
        /// </summary>
        /// <returns>true if previously an unknown object</returns>
        /// <remarks>Public since the ghost-mob fix (2026-07-17): the stale-known CO resend path
        /// re-adds the inverse link from Player_Tracking to heal one-way objects.</remarks>
        public bool AddKnownPlayer(PhysicsObj obj)
        {
            rwLock.EnterWriteLock();
            try
            {
                return AddKnownPlayerInternal(obj);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Internal version - caller MUST hold rwLock in write mode
        /// </summary>
        private bool AddKnownPlayerInternal(PhysicsObj obj)
        {
            // only tracking players who know about this object
            if (!obj.IsPlayer)
            {
                log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddKnownPlayer({obj.Name}): tried to add a non-player");
                return false;
            }
            if (PhysicsObj.DatObject)
            {
                log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddKnownPlayer({obj.Name}): tried to add player for dat object");
                return false;
            }
            // a private object and another player (checked first, so the variation diagnostic below never reports it)
            if (!PrivateAllows(PhysicsObj, obj))
                return false;
            if (!SameVariationForVisibility(PhysicsObj, obj))
            {
                // Ghost-mob diagnostic (2026-07-17): this refusal is the primary tear point for one-way
                // CreateObjects (client renders an object whose KnownPlayers list misses them, so death
                // deletes and movement updates skip that client). It used to be log.Debug = invisible.
                if (ServerConfig.variation_interaction_diag_verbose.Value)
                    log.Warn($"[GhostMob] {PhysicsObj.Name}(0x{PhysicsObj.ID:X8}).AddKnownPlayer({obj.Name}): REFUSED - different variation " +
                             $"(objVar={GetVariationForVisibility(PhysicsObj)?.ToString() ?? "null"} playerVar={GetVariationForVisibility(obj)?.ToString() ?? "null"}); " +
                             $"if a CreateObject was already delivered this is now a one-way object for that client.");
                else
                    log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddKnownPlayer({obj.Name}): tried to add player in a different Variation");
                return false;
            }

            // TryAdd for existing keys still modifies collection?
            if (KnownPlayers.ContainsKey(obj.ID))
                return false;

            KnownPlayers.TryAdd(obj.ID, obj);
            return true;
        }

        /// <summary>
        /// Adds a list of players known to this object
        /// </summary>
        public List<PhysicsObj> AddKnownPlayers(IEnumerable<PhysicsObj> objs)
        {
            rwLock.EnterWriteLock();
            try
            {
                var newObjs = new List<PhysicsObj>();

                foreach (var obj in objs)
                {
                    if (AddKnownPlayerInternal(obj))
                        newObjs.Add(obj);
                }

                return newObjs;
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Removes a known player for this object
        /// </summary>
        public bool RemoveKnownPlayer(PhysicsObj obj)
        {
            //Console.WriteLine($"{PhysicsObj.Name} ({PhysicsObj.ID:X8}).ObjectMaint.RemoveKnownPlayer({obj.Name})");

            rwLock.EnterWriteLock();
            try
            {
                return KnownPlayers.Remove(obj.ID, out _);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }


        public int GetVisibleTargetsCount()
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleTargets.Count;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public int GetRetaliateTargetsCount()
        {
            rwLock.EnterReadLock();
            try
            {
                return RetaliateTargets.Count;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public bool VisibleTargetsContainsKey(uint key)
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleTargets.ContainsKey(key);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public bool RetaliateTargetsContainsKey(uint key)
        {
            rwLock.EnterReadLock();
            try
            {
                return RetaliateTargets.ContainsKey(key);
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetVisibleTargetsValues()
        {
            rwLock.EnterReadLock();
            try
            {
                return VisibleTargets.Values.ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<PhysicsObj> GetRetaliateTargetsValues()
        {
            rwLock.EnterReadLock();
            try
            {
                return RetaliateTargets.Values.ToList();
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public List<Creature> GetVisibleTargetsValuesOfTypeCreature()
        {
            try
            {
                rwLock.EnterReadLock();
                try
                {
                    if (VisibleTargets.Count == 0)
                    {
                        return new List<Creature>();
                    }

                    // Match targets on the effective (Location-first) variation of self vs each
                    // candidate - consistent with visibility/collision, so a Location/Position
                    // variation split can't drop valid targets (mob wouldn't aggro / retaliate).
                    return VisibleTargets.Values
                        .Where(v => SameVariationForVisibility(PhysicsObj, v))
                        .Select(v => v.WeenieObj.WorldObject)
                        .OfType<Creature>()
                        .ToList();
                }
                finally
                {
                    rwLock.ExitReadLock();
                }
            }
            catch (Exception ex)
            {
                log.Warn($"{PhysicsObj.Name}.ObjectMaint.GetVisibleTargetsValuesOfTypeCreature(): thrown exception: {ex.Message}, {VisibleTargets?.Count}");
                return new List<Creature>();
            }
        }


        /// <summary>
        /// For monster and CombatPet FindNextTarget
        /// - for monsters, contains players and combat pets
        /// - for combat pets, contains monsters
        /// </summary>
        private bool AddVisibleTarget(PhysicsObj obj, bool clamp = true, bool foeType = false)
        {
            if (PhysicsObj.WeenieObj.IsCombatPet)
            {
                // only tracking monsters
                if (!obj.WeenieObj.IsMonster)
                {
                    log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddVisibleTarget({obj.Name}): tried to add a non-monster");
                    return false;
                }
            }
            else if (PhysicsObj.WeenieObj.IsFactionMob)
            {
                // only tracking players, combat pets, and monsters of differing faction
                if (!obj.IsPlayer && !obj.WeenieObj.IsCombatPet && (!obj.WeenieObj.IsMonster || PhysicsObj.WeenieObj.SameFaction(obj)))
                {
                    log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddVisibleTarget({obj.Name}): tried to add a non-player / non-combat pet / non-opposing faction mob");
                    return false;
                }
            }
            else
            {
                // handle special case:
                // we want to select faction mobs for monsters inverse targets,
                // but not add to the original monster
                if (obj.WeenieObj.IsFactionMob)
                {
                    obj.ObjMaint.AddVisibleTarget(PhysicsObj);
                    return false;
                }

                // handle special case:
                // if obj has a FoeType of this creature, and this creature doesn't have a FoeType for obj,
                // we only want to perform the inverse
                if (obj.WeenieObj.FoeType != null && obj.WeenieObj.FoeType == PhysicsObj.WeenieObj.WorldObject?.CreatureType &&
                    (PhysicsObj.WeenieObj.FoeType == null || obj.WeenieObj.WorldObject != null && PhysicsObj.WeenieObj.FoeType != obj.WeenieObj.WorldObject.CreatureType))
                {
                    obj.ObjMaint.AddVisibleTarget(PhysicsObj);
                    return false;
                }

                // only tracking players and combat pets
                if (!obj.IsPlayer && !obj.WeenieObj.IsCombatPet && PhysicsObj.WeenieObj.FoeType == null)
                {
                    log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddVisibleTarget({obj.Name}): tried to add a non-player / non-combat pet");
                    return false;
                }
            }
            if (PhysicsObj.DatObject)
            {
                log.Debug($"{PhysicsObj.Name}.ObjectMaint.AddVisibleTarget({obj.Name}): tried to add player for dat object");
                return false;
            }

            if (clamp && InitialClamp && obj.IsPlayer && !obj.ObjMaint.KnownObjects.ContainsKey(obj.ID))
            {
                var distSq = PhysicsObj.Position.Distance2DSquared(obj.Position);

                if (distSq > InitialClamp_DistSq)
                    return false;
            }

            bool added = false;
            
            rwLock.EnterWriteLock();
            try
            {
                // TryAdd for existing keys still modifies collection?
                if (VisibleTargets.ContainsKey(obj.ID))
                    return false;

                //Console.WriteLine($"{PhysicsObj.Name} ({PhysicsObj.ID:X8}).ObjectMaint.AddVisibleTarget({obj.Name})");

                VisibleTargets.Add(obj.ID, obj);
                added = true;
            }
            finally
            {
                rwLock.ExitWriteLock();
            }

            // maintain inverse for monsters / combat pets (outside lock to prevent deadlock)
            if (added && !obj.IsPlayer)
                obj.ObjMaint.AddVisibleTarget(PhysicsObj);

            return added;
        }

        /// <summary>
        /// For monster and CombatPet FindNextTarget
        /// - for monsters, contains players and combat pets
        /// - for combat pets, contains monsters
        /// </summary>
        public List<PhysicsObj> AddVisibleTargets(IEnumerable<PhysicsObj> objs)
        {
            // No outer lock needed - each AddVisibleTarget call handles its own locking
            // This is safer because AddVisibleTarget makes cross-instance calls that
            // must happen outside the lock to prevent deadlocks
            var visibleAdded = new List<PhysicsObj>();

            foreach (var obj in objs)
            {
                if (AddVisibleTarget(obj))
                    visibleAdded.Add(obj);
            }

            // AddKnownPlayers handles its own locking
            return AddKnownPlayers(visibleAdded.Where(o => o.IsPlayer));
        }

        private bool RemoveVisibleTarget(PhysicsObj obj)
        {
            //Console.WriteLine($"{PhysicsObj.Name} ({PhysicsObj.ID:X8}).ObjectMaint.RemoveVisibleTarget({obj.Name})");
            
            rwLock.EnterWriteLock();
            try
            {
                return VisibleTargets.Remove(obj.ID);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        public List<PhysicsObj> GetVisibleObjectsDist(ObjCell cell, VisibleObjectType type, int? VariationId = null)
        {
            rwLock.EnterReadLock();
            try
            {
                var visibleObjs = GetVisibleObjects(cell, type, VariationId);

                var dist = new List<PhysicsObj>();
                foreach (var obj in visibleObjs)
                {
                    var distSq = PhysicsObj.Position.Distance2DSquared(obj.Position);

                    if (distSq <= InitialClamp_DistSq)
                        dist.Add(obj);
                }

                return dist;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Adds a retaliate target for a monster that it would not normally attack
        /// </summary>
        public void AddRetaliateTarget(PhysicsObj obj)
        {
            rwLock.EnterWriteLock();
            try
            {
                if (RetaliateTargets.ContainsKey(obj.ID))
                {
                    //Console.WriteLine($"{PhysicsObj.Name}.AddRetaliateTarget({obj.Name}) - retaliate target already exists");
                    return;
                }
                //Console.WriteLine($"{PhysicsObj.Name}.AddRetaliateTarget({obj.Name})");
                RetaliateTargets.Add(obj.ID, obj);

                // we're going to add retaliate targets to the list of visible targets as well,
                // so that we don't have to traverse both VisibleTargets and RetaliateTargets
                // in all of the logic based on VisibleTargets
                if (VisibleTargets.ContainsKey(obj.ID))
                {
                    //Console.WriteLine($"{PhysicsObj.Name}.AddRetaliateTarget({obj.Name}) - visible target already exists");
                    return;
                }
                VisibleTargets.Add(obj.ID, obj);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Called when a monster goes back to sleep
        /// </summary>
        public void ClearRetaliateTargets()
        {
            rwLock.EnterWriteLock();
            try
            {
                // remove retaliate targets from visible targets
                foreach (var retaliateTarget in RetaliateTargets)
                    VisibleTargets.Remove(retaliateTarget.Key);

                RetaliateTargets.Clear();
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        public bool RemoveRetaliateTarget(PhysicsObj obj)
        {
            rwLock.EnterWriteLock();
            try
            {
                return RetaliateTargets.Remove(obj.ID);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }

        /// <summary>
        /// Clears all of the ObjMaint tables for an object
        /// </summary>
        private void RemoveAllObjects()
        {
            KnownObjects.Clear();
            VisibleObjects.Clear();
            DestructionQueue.Clear();
            KnownPlayers.Clear();
            VisibleTargets.Clear();
            RetaliateTargets.Clear();
        }

        /// <summary>
        /// The destructor cleans up all ObjMaint references
        /// to this PhysicsObj
        /// </summary>
        public void DestroyObject()
        {
            rwLock.EnterWriteLock();
            try
            {
                foreach (var obj in KnownObjects.Values)
                    obj.ObjMaint.RemoveObject(PhysicsObj);

                // we are maintaining the inverses here,
                // so passing false to iterate with modifying these collections
                foreach (var obj in KnownPlayers.Values)
                    obj.ObjMaint.RemoveObject(PhysicsObj, false);

                foreach (var obj in VisibleTargets.Values)
                    obj.ObjMaint.RemoveObject(PhysicsObj, false);

                foreach (var obj in RetaliateTargets.Values)
                    obj.ObjMaint.RemoveObject(PhysicsObj, false);

                RemoveAllObjects();

                ServerObjectManager.RemoveServerObject(PhysicsObj);
            }
            finally
            {
                rwLock.ExitWriteLock();
            }
        }
    }
}
