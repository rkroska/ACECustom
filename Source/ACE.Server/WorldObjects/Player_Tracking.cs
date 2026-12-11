using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Physics.Common;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        /// <summary>
        /// ObjectId of the currently selected Target (only players and creatures)
        /// </summary>
        private WorldObjectInfo selectedTarget { get; set; }

        public WorldObject SelectedTarget => selectedTarget?.TryGetWorldObject();

        /// <summary>
        /// This dictionary is used to keep track of the last use of any item that implemented shared cooldown.
        /// It is session specific.   I think (could be wrong) cooldowns reset if you logged out and back in.
        /// This is a different mechanic than quest repeat timers and rare item use timers.
        /// example - contacts have a shared cooldown key value 100 so each time a player uses an item that has
        /// a shared cooldown we just add to the dictionary 100, datetime.now()   The check becomes trivial at that
        /// point if on a subsequent use, now() minus the last use value from the dictionary
        /// is greater than or equal to the cooldown, we can do the use - if not you must wait message.   Og II
        /// </summary>
        public Dictionary<int, DateTime> LastUseTracker { get; set; }

        /// <summary>
        /// Debounce for <see cref="TryResendCreateObjectForStaleKnown"/> (post-teleport reconcile only).
        /// </summary>
        private readonly Dictionary<uint, long> _lastStaleKnownResendMs = new();

        private const int StaleKnownResendDebounceMs = 750;

        /// <summary>
        /// The link to this player's Object Maintenance
        /// This is the system from client physics that tracks known objects, visible objects,
        /// and objects that have been occluded for less than 25s that are pending destruction
        /// </summary>
        public ObjectMaint ObjMaint => PhysicsObj.ObjMaint;

        /// <summary>
        /// Returns the list of WorldObjects this Player this player currently knows about
        /// </summary>
        public List<WorldObject> GetKnownObjects()
        {
            if (ObjMaint == null)
            {
                return null;
            }
            return ObjMaint.GetKnownObjectsValuesWhere(i => i?.WeenieObj.WorldObject != null).Select(o => o.WeenieObj.WorldObject).ToList();
        }

        /// <summary>
        /// Sends a network message to player for CreateObject, if applicable
        /// </summary>
        public void TrackObject(WorldObject worldObject, bool delay = false, string createObjectPath = null)
        {
            //Console.WriteLine($"TrackObject({worldObject.Name}, {delay})");

            if (worldObject == null || worldObject.Guid == Guid)
                return;

            // If Visibility is true, do not send object to client, object is meant for server side only, unless Adminvision is true.
            if (worldObject.Visibility && !Adminvision)
                return;

            // A private object (WorldObject_Private.cs) goes to its own player only - not even admin vision shows it to anyone else.
            if (!PrivateAllows(this, worldObject))
                return;

            // Account Vault: a strongbox, the Ledger and a summoned Quartermaster are seen by their own player only
            if (VaultManager.HiddenFrom(this, worldObject))
                return;

            if (!VariationManager.SameVariationForVisibility(
                    VariationManager.GetEffectiveVariationForVisibility(this),
                    VariationManager.GetEffectiveVariationForVisibility(worldObject)))
                return;

            // Quest-gated objects (Player_QuestVisibility.cs): only players holding the quest are sent this object
            var questGated = !string.IsNullOrEmpty(worldObject.VisibleWithQuest);
            if (questGated && !CanSeeQuestGated(worldObject))
                return;

            if (!string.IsNullOrEmpty(createObjectPath))
            {
                var dist2D = VisibilityCreateObjectDiag.Distance2D(this, worldObject);
                var clampWouldBlock = ObjectMaint.InitialClamp && dist2D > ObjectMaint.InitialClamp_Dist;
                VisibilityCreateObjectDiag.LogCreateObject(this, worldObject, createObjectPath, dist2D,
                    clampWouldApply: clampWouldBlock, extra: delay ? "delayed=true" : null);
            }

            if (questGated)
            {
                // the decision, the shown-set entry and the CreateObject as one step (Player_QuestVisibility.cs)
                if (!SendQuestGatedCreate(worldObject))
                    return;
            }
            else
                Session.Network.EnqueueSend(new GameMessageCreateObject(worldObject, Adminvision, Adminvision));

            //Console.WriteLine($"Player {Name} - TrackObject({worldObject.Name})");

            // add creature equipped objects / wielded items (a quest-gated creature's went out with it, under its lock)
            if (worldObject is Creature creature)
            {
                if (!questGated)
                    foreach (var wieldedItem in creature.EquippedObjects.Values)
                        if (IsInChildLocation(wieldedItem))
                            TrackEquippedObject(creature, wieldedItem);

                if (creature.IsMoving)
                    creature.BroadcastMoveTo(this);
            }
        }

        public bool AddTrackedObject(WorldObject worldObject)
        {
            if (worldObject?.PhysicsObj == null || PhysicsObj == null)
                return false;

            var myVar = VariationManager.GetEffectiveVariationForVisibility(this);
            var objVar = VariationManager.GetEffectiveVariationForVisibility(worldObject);

            // Pre-prestige: return false when already known. Prestige (#421): purge stale links on variation mismatch.
            if (ObjMaint.KnownObjectsContainsValue(worldObject.PhysicsObj))
            {
                if (!VariationManager.SameVariationForVisibility(myVar, objVar))
                {
                    if (ServerConfig.variation_interaction_diag_verbose.Value)
                    {
                        log.Warn($"[VariationInteraction] AddTrackedObject purging stale ObjMaint link: viewer={Name}({Guid.Full:X8}) target={worldObject.Name}({worldObject.Guid.Full:X8}) " +
                                 $"effVar_viewer={myVar?.ToString() ?? "null"} effVar_target={objVar?.ToString() ?? "null"}");
                    }

                    _lastStaleKnownResendMs.Remove(worldObject.Guid.Full);

                    worldObject.PhysicsObj.ObjMaint?.RemoveObject(PhysicsObj);
                    if (worldObject is Player knownPlayer)
                        knownPlayer.RemoveTrackedObject(this, false);
                    ObjMaint.RemoveObject(worldObject.PhysicsObj);
                    RemoveTrackedObject(worldObject, false);

                    myVar = VariationManager.GetEffectiveVariationForVisibility(this);
                    objVar = VariationManager.GetEffectiveVariationForVisibility(worldObject);
                }
                else
                    return false;
            }

            if (!VariationManager.SameVariationForVisibility(myVar, objVar))
            {
                if (ServerConfig.variation_interaction_diag_verbose.Value)
                {
                    log.Warn($"[VariationInteraction] AddTrackedObject skipped: viewer={Name}({Guid.Full:X8}) target={worldObject.Name}({worldObject.Guid.Full:X8}) " +
                             $"effVar_viewer={myVar?.ToString() ?? "null"} effVar_target={objVar?.ToString() ?? "null"} " +
                             $"(SameVariationForVisibility=false; client would not receive CreateObject).");
                }
                return false;
            }

            // Match AddVisibleObjects: visible + distance clamp before known, or clamp is bypassed.
            if (!ObjMaint.AddVisibleObject(worldObject.PhysicsObj))
                return false;

            ObjMaint.AddKnownObject(worldObject.PhysicsObj);

            TrackObject(worldObject, createObjectPath: "AddTrackedObject");
            return true;
        }

        /// <summary>
        /// Post-teleport only. Physics can mark ObjMaint known before the client gets CreateObject; the normal
        /// <see cref="AddTrackedObject"/> early-out would skip CO forever. Uses <see cref="TrackObject"/> directly,
        /// same as <see cref="Physics.PhysicsObj.enqueue_objs"/> — not gated on AddTrackedObject.
        /// </summary>
        private bool TryResendCreateObjectForStaleKnown(WorldObject worldObject)
        {
            if (worldObject == null || worldObject.Guid == Guid || worldObject.PhysicsObj == null)
                return false;

            if (!ObjMaint.KnownObjectsContainsValue(worldObject.PhysicsObj))
            {
                AddTrackedObject(worldObject);
                return false;
            }

            if (!VariationManager.SameVariationForVisibility(
                    VariationManager.GetEffectiveVariationForVisibility(this),
                    VariationManager.GetEffectiveVariationForVisibility(worldObject)))
                return false;

            // Ghost-mob fix (2026-07-17): a stale-known resend used to refresh only the CLIENT
            // (CreateObject). If the object-side inverse link (KnownPlayers) was torn by a transient
            // variation refusal, the bare resend cemented a ONE-WAY state — the client renders an
            // object whose death/despawn broadcasts skip this player. Re-add the inverse here:
            // AddKnownPlayer is variation-guarded and idempotent (no-op when the link is intact).
            // Runs AFTER the initial-distance clamp (physics can mark an object known before the client has
            // its CreateObject, and a clamped resend never sends one, so restoring the link there could
            // aim broadcasts at a client without the object) but BEFORE the debounce, whose suppression only
            // means a resend went out moments ago - that client has the object, so the link must heal.
            var dist2D = VisibilityCreateObjectDiag.Distance2D(this, worldObject);
            if (ObjectMaint.InitialClamp && dist2D > ObjectMaint.InitialClamp_Dist)
                return false;

            if (PhysicsObj != null)
                worldObject.PhysicsObj.ObjMaint?.AddKnownPlayer(PhysicsObj);

            var key = worldObject.Guid.Full;
            var now = Environment.TickCount64;
            if (_lastStaleKnownResendMs.TryGetValue(key, out var last) && now - last < StaleKnownResendDebounceMs)
                return false;

            TrackObject(worldObject, createObjectPath: "StaleKnownResend_#467");
            _lastStaleKnownResendMs[key] = now;
            return true;
        }

        /// <summary>
        /// One-shot after teleport (see <see cref="SchedulePostTeleportVisibilityReconcile"/>).
        /// Refreshes this player's view from current cell PVS, then asks visible peers to resend our CO if they
        /// still list us as known from before we left.
        /// </summary>
        public void ReconcileVisibilityAfterArrival()
        {
            if (ObjMaint == null || Session == null || PhysicsObj?.CurCell == null)
                return;

            var myVar = VariationManager.GetEffectiveVariationForVisibility(this);
            var allCandidates = ObjMaint.GetVisibleObjects(PhysicsObj.CurCell, ObjectMaint.VisibleObjectType.All, myVar);

            var resendCount = 0;
            var resendBeyondClamp = 0;
            var maxResendDist2D = 0f;

            foreach (var physObj in allCandidates)
            {
                var wo = physObj?.WeenieObj?.WorldObject;
                if (wo == null || wo.Guid == Guid)
                    continue;

                var dist2D = VisibilityCreateObjectDiag.Distance2D(this, wo);
                var beyondClamp = ObjectMaint.InitialClamp && dist2D > ObjectMaint.InitialClamp_Dist;

                if (beyondClamp)
                {
                    if (ObjMaint.KnownObjectsContainsKey(wo.Guid.Full))
                        resendBeyondClamp++;
                    continue;
                }

                if (!TryResendCreateObjectForStaleKnown(wo))
                    continue;

                resendCount++;
                if (dist2D > maxResendDist2D)
                    maxResendDist2D = dist2D;
            }

            var peerPlayers = ObjectMaint.InitialClamp
                ? ObjMaint.GetVisibleObjectsDist(PhysicsObj.CurCell, ObjectMaint.VisibleObjectType.Players, myVar)
                : ObjMaint.GetVisibleObjects(PhysicsObj.CurCell, ObjectMaint.VisibleObjectType.Players, myVar);
            foreach (var physObj in peerPlayers)
            {
                if (physObj?.WeenieObj?.WorldObject is not Player viewer || viewer.Guid == Guid)
                    continue;

                viewer.TryResendCreateObjectForStaleKnown(this);
            }

            VisibilityCreateObjectDiag.LogReconcileSummary(this, allCandidates.Count, resendCount, resendBeyondClamp, maxResendDist2D);
        }

        /// <summary>
        /// Runs <see cref="ReconcileVisibilityAfterArrival"/> after the 1s post-teleport delay used by physics CO enqueue.
        /// </summary>
        public void SchedulePostTeleportVisibilityReconcile()
        {
            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(1.05);
            actionChain.AddAction(this, ActionType.PlayerTracking_PostTeleportVisibilityReconcile, ReconcileVisibilityAfterArrival);
            actionChain.EnqueueChain();
        }

        public void RemoveTrackedObject(WorldObject wo, bool fromPickup)
        {
            //log.Info($"{Name}.RemoveTrackedObject({wo.Name} ({wo.Guid}), {fromPickup})");

            if (wo != null)
                _lastStaleKnownResendMs.Remove(wo.Guid.Full);

            if (fromPickup)
            {
                Session.Network.EnqueueSend(new GameMessagePickupEvent(wo));

                if (wo.WielderId != null && (wo.ParentLocation ?? 0) != 0)
                    Session.Network.EnqueueSend(new GameMessageParentEvent(wo.Wielder, wo));
            }
            else
            {
                // Don't tell the client to delete something it has never seen
                if (wo.Visibility && !Adminvision)
                    return;

                // ... nor a quest-gated object it was never sent (Player_QuestVisibility.cs)
                if (!string.IsNullOrEmpty(wo.VisibleWithQuest))
                {
                    SendQuestGatedDelete(wo, onlyIfHidden: false);   // the creature's wielded items go with it, under its lock
                    return;
                }
                else
                    Session.Network.EnqueueSend(new GameMessageDeleteObject(wo));
            }

            if (wo is Creature creature)
            {
                foreach (var wieldedItem in creature.EquippedObjects.Values)
                    RemoveTrackedEquippedObject(creature, wieldedItem);
            }
        }


        public void TrackEquippedObject(Creature wielder, WorldObject wieldedItem)
        {
            //Console.WriteLine($"Player {Name} - TrackEquippedObject({wieldedItem.Name}) on Wielder {wielder.Name}");

            // We make sure the item is actually wielded and selectable
            if (((wieldedItem.CurrentWieldedLocation ?? 0) & EquipMask.SelectablePlusAmmo) == 0)
                return;

            // The wielder already knows about this object
            if (wielder == this)
                return;

            Session.Network.EnqueueSend(new GameMessageCreateObject(wieldedItem));
        }

        public void RemoveTrackedEquippedObject(Creature formerWielder, WorldObject worldObject)
        {
            //Console.WriteLine($"Player {Name} - RemoveTrackedEquippedObject({worldObject.Name}) on Former Wielder {formerWielder.Name}");

            // We don't need to remove objects that couldn't have been tracked in the first place
            if (((worldObject.ValidLocations ?? 0) & EquipMask.SelectablePlusAmmo) == 0)
                return;

            // The former wielder already knows about this object was removed
            if (formerWielder == this)
                return;

            // intended for cloaked objects, as DO's should not be sent for them
            // but this breaks regular players, as the state of worldObject has already changed, and is never in a ChildLocation
            //if (!IsInChildLocation(worldObject))
                //return;

            // todo: Until we can fix the tracking system better, sending the PickupEvent like retail causes weapon dissapearing bugs on relog
            //Session.Network.EnqueueSend(new GameMessagePickupEvent(worldObject));

            Session.Network.EnqueueSend(new GameMessageDeleteObject(worldObject));
        }

        public void DeCloak()
        {
            if (CloakStatus == CloakStatus.Off)
                return;

            var actionChain = new ActionChain();

            actionChain.AddAction(this, ActionType.PlayerTracking_DeCloakStep1, () =>
            {
                EnqueueBroadcast(false, new GameMessageDeleteObject(this));
            });
            actionChain.AddAction(this, ActionType.PlayerTracking_DeCloakStep2, () =>
            {
                NoDraw = true;
                EnqueueBroadcastPhysicsState();
                Visibility = false;

                // Ghost keeps a translucency for its own view; it must be gone BEFORE step 3 re-creates the object for
                // everyone else, or they see a half-transparent character (the state update in step 4 does not carry it).
                Translucency = null;
            });
            actionChain.AddDelaySeconds(.5);
            actionChain.AddAction(this, ActionType.PlayerTracking_DeCloakStep3, () =>
            {
                EnqueueBroadcast(false, new GameMessageCreateObject(this));
            });
            actionChain.AddDelaySeconds(.5);
            actionChain.AddAction(this, ActionType.PlayerTracking_DeCloakStep4, () =>
            {
                Cloaked = false;
                Ethereal = false;
                NoDraw = false;
                ReportCollisions = true;
                Translucency = null;
                EnqueueBroadcastPhysicsState();
            });

            actionChain.EnqueueChain();
        }

        /// <summary>
        /// The self-only half of the Ghost cloak (owner 2026-09-22). Everyone else has already been sent a
        /// DeleteObject, so nothing here can reach them: it only changes what YOUR client draws. Call it after
        /// CloakStatus changes, including when stepping between On and Ghost while already cloaked.
        /// </summary>
        public void ApplyCloakSelfView()
        {
            // No stored translucency for Ghost (review 2026-09-24, CodeRabbit #533). Opacity only reaches a client in an
            // object description; the owner never gets one mid-session (see below), so a stored 0.5 only showed at the
            // NEXT login - and then outlived the ghost, leaving the owner see-through to themselves until a relog after
            // decloaking. Without it the owner always draws themselves at full opacity, consistently. Others never see a
            // Ghost at all; admins with adminvision see it at half opacity from SerializePhysicsData, which reads
            // CloakStatus, not this property.
            Translucency = null;

            // *** DO NOT SEND GameMessageUpdateObject TO THE PLAYER ABOUT THEMSELF. *** Tried 2026-09-22 to push
            // translucency (which really does live in the physics description, WorldObject_Networking.cs:295/
            // 368/372, and really is not carried by a property update). It BROKE THE CHARACTER: UpdateObject
            // serializes the PUBLIC object description, and the client keeps its own player state from the
            // PRIVATE one (GameEventPlayerDescription, sent at login). Handing it a public description for its
            // own guid overwrote that cache - health, stamina and mana all read 0, so the client's own movement
            // gate refused to let the player run - and the description's position snapped them in place. The
            // server never wrote a vital; a relog resynced it. Whatever pushes the opacity, it is not this.
            //
            // So for now the self-view only corrects the physics state: the ghost draws, at full opacity.
            if (PhysicsObj != null && Session != null)
            {
                var ps = PhysicsObj.State;
                if (CloakStatus == CloakStatus.Ghost)
                {
                    ps &= ~PhysicsState.Cloaked;
                    ps &= ~PhysicsState.NoDraw;
                }
                Session.Network.EnqueueSend(new GameMessageSetState(this, ps));
            }
        }

        public void HandleCloak()
        {
            // Ghost is physically the same cloak as On - ethereal, no collisions, deleted from everyone else's
            // client - so stepping between them only has to redo the self-side view. Guarded on the PHYSICS flag,
            // not on CloakStatus: the caller sets the status BEFORE calling this, so that the chain below and
            // EnqueueBroadcastPhysicsState both see the state being moved into.
            if (Cloaked ?? false)
            {
                ApplyCloakSelfView();
                return;
            }

            var actionChain = new ActionChain();

            actionChain.AddAction(this, ActionType.PlayerTracking_CloakStep1, () =>
            {
                Cloaked = true;
                Ethereal = true;
                NoDraw = true;
                ReportCollisions = false;
                EnqueueBroadcastPhysicsState();
            });
            actionChain.AddAction(this, ActionType.PlayerTracking_CloakStep2, () =>
            {
                EnqueueBroadcast(false, new GameMessageDeleteObject(this));
            });
            actionChain.AddDelaySeconds(.5);
            actionChain.AddAction(this, ActionType.PlayerTracking_CloakStep3, () =>
            {
                Visibility = true;
            });
            actionChain.AddDelaySeconds(.5);
            actionChain.AddAction(this, ActionType.PlayerTracking_CloakStep4, () =>
            {
                EnqueueBroadcast(false, new GameMessageCreateObject(this, true, true));

                // Last, after the chain's own steps have all been sent: whatever they told your client, this is
                // what you should actually be drawing.
                ApplyCloakSelfView();
            });

            actionChain.EnqueueChain();
        }

        public void HandlePreTeleportVisibility(ACE.Entity.Position newPosition)
        {
            // repro steps without this function:

            // - /teleloc 0x8A0201C2 [59.822445 -59.574703 0.005000] 0.999998 0.000000 0.000000 -0.002014 for 2 players
            // - click minimap to teleport player 1 elsewhere in world
            // - /teleto <player 1 name> for player 2
            // - use facility hub portal gem for player 2 (49563)
            // - player 2 runs down the stairs, into the room with the torch
            // - player 1 waits 25s+ -- /knownplayers from player 1 to confirm once player 2 has exited the destruction queue
            // - player 1 uses facility hub portal gem, runs to player 2
            // - expected: consistent visibility for both players on each others screens
            // - actual: player 2's dot will be on radar for player 1, but they will be invisible in 3d game world, floating weapon if they are wielding

            // after analyzing this bug from many different perspectives, i believe this is some kind of odd client bug
            // even resending the CO does nothing, as player 1's client does indeed know about player 2
            // a DO and then a CO is the only thing that fixes this issue (/objsend can help with this)
            // this part probably deviates from retail a bit, but is the equivalent automated fix

            var fixLevel = ServerConfig.teleport_visibility_fix.Value;

            // disabled by default
            if (fixLevel < 1) return;

            if (Location.Cell == newPosition.Cell && Location.Variation == newPosition.Variation)
                return;

            _lastStaleKnownResendMs.Clear();

            var knownObjs = GetKnownObjects();

            if (fixLevel == 1)
            {
                // filter to players only
                knownObjs = knownObjs.Where(i => i is Player).ToList();
            }
            else if (fixLevel == 2)
            {
                // filter to creatures only
                knownObjs = knownObjs.Where(i => i is Creature).ToList();
            }

            foreach (var knownObj in knownObjs)
            {
                knownObj.PhysicsObj.ObjMaint.RemoveObject(PhysicsObj);

                if (knownObj is Player knownPlayer)
                    knownPlayer.RemoveTrackedObject(this, false);

                ObjMaint.RemoveObject(knownObj.PhysicsObj);
                RemoveTrackedObject(knownObj, false);
            }
        }
    }
}
