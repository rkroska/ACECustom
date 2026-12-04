using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

using log4net;

using ACE.Database;
using ACE.Server.Diagnostics;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Physics.Common;
using ACE.Server.WorldObjects;
using ACE.Server.Physics;

namespace ACE.Server.Entity
{
    /// <summary>
    /// A generator profile for a Generator
    /// </summary>
    public class GeneratorProfile
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// The id for the profile. This id will be either a GUID from Landblock_Instances or an incremental id based on profile order from biota entry. 
        /// </summary>
        public uint Id;

        public string LinkId => ObjectGuid.IsStatic(Id) ? $"0x{Id:X8}" : $"{Id}";

        /// <summary>
        /// The biota with all the generator profile info
        /// </summary>
        public PropertiesGenerator Biota;

        /// <summary>
        /// A list of objects that have been spawned by this generator
        /// Mapping of object guid => registry node, which provides a bunch of detailed info about the spawn
        /// </summary>
        public readonly Dictionary<uint, WorldObjectInfo> Spawned = new Dictionary<uint, WorldObjectInfo>();

        /// <summary>
        /// The list of pending times awaiting respawning
        /// </summary>
        public readonly List<DateTime> SpawnQueue = new List<DateTime>();

        /// <summary>
        /// Returns TRUE if this profile is a placeholder object
        /// Placeholder objects are used for linkable generators,
        /// and are used as a template for the real items contained in the links.
        /// </summary>
        public bool IsPlaceholder { get => WeenieClassId == 3666; }

        /// <summary>
        /// TRUE if this Profile generated treasure using TreasureGenerator
        /// </summary>
        public bool GeneratedTreasureItem { get; private set; }

        /// <summary>
        /// The total # of active spawned objects + awaiting spawning
        /// </summary>
        public int CurrentCreate
        {
            get
            {
                if (!GeneratedTreasureItem)
                {
                    return Spawned.Count + SpawnQueue.Count;
                }
                else
                {
                    if (Spawned.Count > 0 || SpawnQueue.Count > 0)
                        return 1;
                    else
                        return 0;
                }
            }
        }

        /// <summary>
        /// Returns the InitCreate for this generator profile
        /// </summary>
        public int InitCreate { get => Biota.InitCreate; }

        /// <summary>
        /// Returns the MaxCreate for this generator profile
        /// </summary>
        public int MaxCreate { get => Biota.MaxCreate; }

        /// <summary>
        /// Returns the WeenieClassId for this generator profile
        /// </summary>
        public uint WeenieClassId { get => Biota.WeenieClassId; }

        /// <summary>
        /// Flag indicates if generator profile is performing the initial spawn (TRUE / default),
        /// or the respawn (false)
        /// </summary>
        public bool FirstSpawn { get; set; } = true;

        /// <summary>
        /// The number of consecutive spawn failures for this profile (e.g. due to missing weenies)
        /// </summary>
        public int ConsecutiveSpawnFailures { get; set; } = 0;

        /// <summary>
        /// The delay for respawning objects
        /// </summary>
        public float Delay
        {
            get
            {
                if (Generator is Chest)
                    return 0;

                return Biota.Delay ?? Generator.GeneratorProfiles[0].Biota.Delay ?? 0.0f;
            }
        }

        /// <summary>
        /// DateTime for when the profile is available as a possible spawn choice
        /// </summary>
        public DateTime NextAvailable { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Returns TRUE if this profile is not currently on timed-out as a result of being notified of destruction/pick-up
        /// </summary>
        public bool IsAvailable => DateTime.UtcNow > NextAvailable;

        /// <summary>
        /// Returns TRUE if this profile MaxCreate is not infinite (-1) and CurrentCreate does not currently meet or exceed MaxCreate
        /// </summary>
        public bool IsMaxed => MaxCreate != -1 && CurrentCreate >= MaxCreate;

        /// <summary>
        /// The generator world object for this profile
        /// </summary>
        public WorldObject Generator;

        public RegenLocationType RegenLocationType => (RegenLocationType)Biota.WhereCreate;

        /// <summary>
        /// Constructs a new active generator profile
        /// from a biota generator
        /// </summary>
        public GeneratorProfile(WorldObject generator, PropertiesGenerator biota, uint profileId)
        {
            Generator = generator;
            Biota = biota;
            Id = profileId;
        }

        /// <summary>
        /// Called upon Generate request<para />
        /// Processes the SpawnQueue
        /// </summary>
        public void Spawn_HeartBeat()
        {
            if (SpawnQueue.Count > 0)
                ProcessQueue();
        }

        /// <summary>
        /// Determines the spawn times for initial object spawning,
        /// and for respawning
        /// </summary>
        private static DateTime GetSpawnTime()
        {
                return DateTime.UtcNow;
        }

        /// <summary>
        /// Enqueues 1 or multiple objects from this generator profile
        /// adds these items to the spawn queue
        /// </summary>
        public void Enqueue(int numObjects = 1)
        {
            for (var i = 0; i < numObjects; i++)
            {
                /*if (MaxObjectsSpawned)
                {
                    log.Debug($"{_generator.Name}.Enqueue({numObjects}): max objects reached");
                    break;
                }*/
                SpawnQueue.Add(GetSpawnTime());
            }
        }

        /// <summary>
        /// Spawns generator objects at the correct SpawnTime
        /// Called on when Generate is requested
        /// </summary>
        public void ProcessQueue()
        {
            var index = 0;

            while (index < SpawnQueue.Count)
            {
                var queuedTime = SpawnQueue[index];

                if (queuedTime > DateTime.UtcNow)
                {
                    // not time to spawn yet
                    index++;
                    continue;
                }

                if (Biota.WeenieClassId == Generator.WeenieClassId)
                {
                    log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} ProcessQueue(): {Generator.Name} attempted to spawn itself, infinite loop avoided.");
                }
                else if (MaxCreate == -1 || Spawned.Count < MaxCreate)
                {
                    var objects = Spawn();

                    if (objects != null)
                    {
                        foreach (var obj in objects)
                        {
                            var woi = new WorldObjectInfo(obj);

                            if(!Spawned.TryAdd(obj.Guid.Full, woi))
                            {
                                log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} ProcessQueue(): failed to add {obj.Name} (0x{obj.Guid}:{obj.WeenieClassId}) to Spawned list");
                            }
                        }
                    }
                }
                else
                {
                    // this shouldn't happen (hopefully)
                    log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} ProcessQueue(): {LinkId}:{Biota.WeenieClassId} object(s) enqueued for {Generator.Name}, but MaxCreate({MaxCreate}) already reached!");
                }

                SpawnQueue.RemoveAt(index);
            }

            FirstSpawn = false;
        }

        /// <summary>
        /// Spawns an object from the generator queue
        /// for RNG treasure, can spawn multiple objects
        /// If an object failed to spawn, but FirstSpawn is true, the object will still be returned as a spawned item, but, it will have been Destroy()'d first.
        /// </summary>
        public List<WorldObject> Spawn()
        {
            // boss groups: gens sharing a BossGroupId keep ONE spawn alive between them across any
            // number of landblocks. Deny = drop this attempt BEFORE creating the object (a denied
            // profile just retries next cycle — must not enter the FirstSpawn failed-slot path).
            var bossGroup = Generator.GetProperty(PropertyInt.BossGroupId);
            if (bossGroup != null && !BossGroupManager.TryClaimSpawn(bossGroup.Value, Generator, Delay))
                return null;

            var objects = new List<WorldObject>();

            if (RegenLocationType.HasFlag(RegenLocationType.Treasure))
            {
                objects = TreasureGenerator();
                if (objects == null)
                    return null;

                if (objects.Count > 0)
                {
                    Generator.GeneratedTreasureItem = true;
                    GeneratedTreasureItem = true;
                }
            }
            else
            {
                if (Biota.WeenieClassId == 0)
                {
                    Interlocked.Increment(ref ServerDiagnostics.GeneratorSpawnFailuresRecorded);
                    if (LogRateLimiter.ShouldEmit($"gen_wcid0:{Generator.Guid.Full}:{LinkId}", TimeSpan.FromMinutes(1), out var suppressed))
                    {
                        log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.Spawn(): invalid wcid 0 in profile {LinkId} at {Generator.Location?.ToString() ?? "null"}");
                        if (suppressed > 0)
                            log.Warn($"[GENERATOR] Rate-limiter: {suppressed} similar invalid-wcid-0 messages were suppressed for this generator profile before this log window.");
                    }
                    return null;
                }

                var wo = WorldObjectFactory.CreateNewWorldObject(Biota.WeenieClassId);
                if (wo == null)
                {
                    ConsecutiveSpawnFailures++;
                    Interlocked.Increment(ref ServerDiagnostics.GeneratorSpawnFailuresRecorded);
                    if (LogRateLimiter.ShouldEmit($"gen_spawn_fail:{Generator.Guid.Full}:{Biota.WeenieClassId}", TimeSpan.FromSeconds(30), out var suppressed))
                    {
                        log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.Spawn(): failed to create wcid {Biota.WeenieClassId} (profile {LinkId}, gen LOC {Generator.Location?.ToString() ?? "null"})");
                        if (suppressed > 0)
                            log.Warn($"[GENERATOR] Rate-limiter: {suppressed} similar \"failed to create wcid\" messages were suppressed for this generator/wcid in the last 30s.");
                    }
                    if (ConsecutiveSpawnFailures >= 5)
                    {
                        Generator.FaultGeneratorServer($"Consecutive spawn failures ({ConsecutiveSpawnFailures}) for WCID {Biota.WeenieClassId} (missing from database)");
                    }
                    return null;
                }
                ConsecutiveSpawnFailures = 0;
                if (wo is Creature creature && creature.IsMonster && creature.Attackable)
                {
                    // PROVISIONAL LOCATION (2026-07-30): zone resolution keys on Location (landblock +
                    // variation), but the Spawn_* handlers below don't assign one until after this block —
                    // so every generator-spawned mob resolved landblock 0, matched no zone, and silently
                    // received NO spawn snapshot: attributes, max health/stamina/mana, crit resist ratings,
                    // prop stamps and APPEARANCE were all skipped. Placed (landblock_instance) mobs were
                    // unaffected because WorldObjectFactory sets Location first, which is why this went
                    // unnoticed until a variation Default authored spawn-snapshot stats for the first time.
                    // Safe: Spawn_Scatter and Spawn_Default both open by overwriting Location outright, so
                    // this value only ever survives long enough to be resolved against.
                    var generatorVariation = Generator.Location?.Variation;   // null while the generator has no Location yet
                    if (Generator.Location != null)
                        wo.Location = new ACE.Entity.Position(Generator.Location);

                    // bonus engine (shiny): the spawn-time shiny chance x a live Shiny bonus, never above 1
                    var variantChance = ServerConfig.creature_variant_chance.Value;
                    var shinyMult = ACE.Server.Managers.Bonuses.BonusEngine.Mult(ACE.Server.Managers.Bonuses.BonusReward.Shiny, generatorVariation ?? 0);
                    if (shinyMult > 1.0)
                        variantChance = Math.Min(1.0, variantChance * shinyMult);
                    CreatureVariantHelper.MaybeApplyRandomVariant(creature, (float)variantChance);
                    PrestigeManager.ApplyPrestigeScaling(creature, generatorVariation);
                    Managers.ZoneControl.ZoneSpawnScaler.ApplyToSpawn(creature);
                    Managers.Rifts.RiftManager.TryApplyRiftScaling(creature, generatorVariation);
                }

                if (Biota.PaletteId.HasValue && Biota.PaletteId > 0)
                    wo.PaletteTemplate = (int)Biota.PaletteId;

                if (Biota.Shade.HasValue && Biota.Shade > 0)
                    wo.Shade = Biota.Shade;

                if ((Biota.Shade.HasValue && Biota.Shade > 0) || (Biota.PaletteId.HasValue && Biota.PaletteId > 0))
                    wo.CalculateObjDesc(); // to update icon

                if (Biota.StackSize.HasValue && Biota.StackSize > 0)
                    wo.SetStackSize(Biota.StackSize);

                objects.Add(wo);
            }

            var spawned = new List<WorldObject>();

            foreach (var obj in objects)
            {
                //log.Debug($"{_generator.Name}.Spawn({obj.Name})");

                obj.Generator = Generator;
                obj.GeneratorId = Generator.Guid.Full;

                // inherited, so a generator of generators passes it all the way down to the creatures
                if (Generator.GetProperty(PropertyBool.OnlyCombatPetsCanDamage) == true)
                    obj.SetProperty(PropertyBool.OnlyCombatPetsCanDamage, true);

                // GeneratorNoCorpse: nested generators inherit the flag; creatures get NoCorpse and keep the flag,
                // which is what tells CreateCorpse to drop nothing (plain NoCorpse still drops loot on the ground).
                if (Generator.GetProperty(PropertyBool.GeneratorNoCorpse) == true)
                {
                    if (obj.IsGenerator)
                        obj.SetProperty(PropertyBool.GeneratorNoCorpse, true);

                    if (obj is Creature noCorpseCreature && obj is not Player)
                    {
                        noCorpseCreature.NoCorpse = true;
                        obj.SetProperty(PropertyBool.GeneratorNoCorpse, true);
                    }
                }

                // SpawnColourMutationChance: nested generators inherit the chance; each creature rolls for itself.
                var colourChance = Generator.GetProperty(PropertyFloat.SpawnColourMutationChance) ?? 0.0;
                if (colourChance > 0.0)
                {
                    if (obj.IsGenerator)
                        obj.SetProperty(PropertyFloat.SpawnColourMutationChance, colourChance);
                    else if (obj is Creature spawnedCreature && obj is not Player && obj is not CombatPet
                             && ACE.Common.ThreadSafeRandom.Next(0.0f, 1.0f) < colourChance)
                        ApplySpawnColour(spawnedCreature);
                }

                var success = false;

                if (RegenLocationType.HasFlag(RegenLocationType.Specific))
                    success = Spawn_Specific(obj);

                else if (RegenLocationType.HasFlag(RegenLocationType.Scatter))
                    success = Spawn_Scatter(obj);

                else if (RegenLocationType.HasFlag(RegenLocationType.Contain))
                    success = Spawn_Container(obj);

                else if (RegenLocationType.HasFlag(RegenLocationType.Shop))
                    success = Spawn_Shop(obj);

                else
                    success = Spawn_Default(obj);

                // after the spawn: the generator link (exempt generators) and the final location are only set by now
                if (success && obj is Creature poolCreature)
                    Managers.ZoneControl.ZoneSlayerPool.RecordGenerated(poolCreature, Generator, MaxCreate);

                if (bossGroup != null && success)
                    BossGroupManager.OnBossSpawned(bossGroup.Value, Generator, obj);

                // The one that answers "who spawned this mob" - every object, tagged with its generator.
                if (Generator.GenDiag)
                    log.Warn($"[GenDiag] SPAWN {obj.Name} [{obj.WeenieClassId}] 0x{obj.Guid} " +
                             $"by 0x{Generator.Guid}:{Generator.Name} [{Generator.WeenieClassId}] " +
                             $"success={success} where={RegenLocationType} " +
                             $"gen.CurrentCreate={Generator.CurrentCreate} gen.MaxCreate={Generator.MaxCreate} " +
                             $"loc={obj.Location}");

                // if first spawn fails, don't continually attempt to retry
                if (success || FirstSpawn)
                    spawned.Add(obj);

                // If the object failed to spawn, we still destroy it. This cleans up the object and releases the GUID.
                // This object still may be returned in the spawned collection if FirstSpawn is true. This is to prevent retry spam.
                if (!success)
                {
                    if (ServerConfig.log_generator_debug.Value || ServerConfig.generator_spawn_failure_warn_logging.Value)
                    {
                        var msg = $"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.Spawn(): failed to spawn {obj.Name} (0x{obj.Guid}:{obj.WeenieClassId}) from profile {LinkId} at {RegenLocationType}{(obj.Location != null ? $"\n Gen LOC: {Generator.Location}\n Obj LOC: {obj.Location}" : "")}";
                        if (ServerConfig.generator_spawn_failure_warn_logging.Value)
                            log.Warn(msg);
                        else
                            log.Debug(msg);
                    }
                    obj.Destroy();
                }
            }

            return spawned;
        }

        /// <summary>
        /// SpawnColourMutationChance hit: paint a random vivid mutation colour (the Chromatic Catalyst pool) onto a
        /// creature before it enters the world. Models drawn mostly with full-colour textures are skipped, since the
        /// colour would not show. Capturing the creature keeps the colour (CapturedPaletteTemplate).
        /// </summary>
        private static void ApplySpawnColour(Creature creature)
        {
            var (fixedPolys, drawnPolys) = ACE.Server.Services.PetMutationService.MeasureFixedColourPolygons(creature.SetupTableId, null, null);
            if (ACE.Server.Services.PetMutationService.IsFixedColourModel(fixedPolys, drawnPolys))
                return;

            var pool = ACE.Server.Services.PetMutationService.GetVibrantPalettePool();
            if (pool == null || pool.Count == 0)
                return;

            var paletteId = pool[ACE.Common.ThreadSafeRandom.Next(0, pool.Count - 1)].PaletteId; // Next(min, max) includes max
            if (paletteId == 0)
                return;

            // A 0x04 template is a full palette override; Creature.CalculateObjDesc applies it.
            creature.PaletteTemplate = (int)paletteId;
        }

        /// <summary>
        /// Spawns an object at a specific position
        /// </summary>
        public bool Spawn_Specific(WorldObject obj)
        {
            // specific position
            if ((Biota.ObjCellId ?? 0) > 0)
                obj.Location = new ACE.Entity.Position(Biota.ObjCellId ?? 0, Biota.OriginX ?? 0, Biota.OriginY ?? 0, Biota.OriginZ ?? 0, Biota.AnglesX ?? 0, Biota.AnglesY ?? 0, Biota.AnglesZ ?? 0, Biota.AnglesW ?? 0, false, Generator.Location.Variation);

            // offset from generator location
            else
            {
                if (ServerConfig.use_generator_rotation_offset.Value)
                {
                    var offset = Vector3.Transform(new Vector3(Biota.OriginX ?? 0, Biota.OriginY ?? 0, Biota.OriginZ ?? 0), Generator.Location.Rotation);

                    if (Generator.GeneratorType == GeneratorType.Relative)
                    {
                        var rotate = new Quaternion(Biota.AnglesX ?? 0, Biota.AnglesY ?? 0, Biota.AnglesZ ?? 0, Biota.AnglesW ?? 0) * Generator.Location.Rotation;

                        obj.Location = new ACE.Entity.Position(Generator.Location.Cell, Generator.Location.PositionX + offset.X, Generator.Location.PositionY + offset.Y, Generator.Location.PositionZ + offset.Z, rotate.X, rotate.Y, rotate.Z, rotate.W, false, Generator.Location.Variation);
                    }
                    else
                        obj.Location = new ACE.Entity.Position(Generator.Location.Cell, Generator.Location.PositionX + offset.X, Generator.Location.PositionY + offset.Y, Generator.Location.PositionZ + offset.Z, Biota.AnglesX ?? 0, Biota.AnglesY ?? 0, Biota.AnglesZ ?? 0, Biota.AnglesW ?? 0, false, Generator.Location.Variation);
                }
                else
                    obj.Location = new ACE.Entity.Position(Generator.Location.Cell, Generator.Location.PositionX + Biota.OriginX ?? 0, Generator.Location.PositionY + Biota.OriginY ?? 0, Generator.Location.PositionZ + Biota.OriginZ ?? 0, Biota.AnglesX ?? 0, Biota.AnglesY ?? 0, Biota.AnglesZ ?? 0, Biota.AnglesW ?? 0, false, Generator.Location.Variation);
            }

            if (IndoorPlacementDiagLogging.Enabled && obj.Location != null && IndoorPlacementDiagLogging.IsColo(obj.Location.Cell))
            {
                var specificCell = (Biota.ObjCellId ?? 0) > 0;
                log.Info($"[IndoorPlaceDiag] Spawn_Specific gen=0x{Generator.Guid:X8} name={Generator.Name} spawn={obj.Name} wcid={obj.WeenieClassId} profile={LinkId} regen={RegenLocationType} specificCellBranch={specificCell} biotaObjCell=0x{Biota.ObjCellId ?? 0:X8} biotaXYZ=({Biota.OriginX},{Biota.OriginY},{Biota.OriginZ}) genCell=0x{Generator.Location.Cell:X8} genXYZ=({Generator.Location.PositionX},{Generator.Location.PositionY},{Generator.Location.PositionZ}) genVar={Generator.Location.Variation} objCell=0x{obj.Location.Cell:X8} objXYZ=({obj.Location.PositionX},{obj.Location.PositionY},{obj.Location.PositionZ}) objVar={obj.Location.Variation}");
            }

            if (!VerifyLandblock(obj) || !VerifyWalkableSlope(obj))
                return false;

            return obj.EnterWorld();
        }

        public bool Spawn_Scatter(WorldObject obj)
        {
            float genRadius = (float)(Generator.GetProperty(PropertyFloat.GeneratorRadius) ?? 0f);

            // boss groups: a runtime radius override (plugin/command tuning) beats the weenie value
            var scatterBossGroup = Generator.GetProperty(PropertyInt.BossGroupId);
            if (scatterBossGroup != null && BossGroupManager.GetRadiusOverride(scatterBossGroup.Value) is float ovRadius)
                genRadius = ovRadius;
            obj.Location = new ACE.Entity.Position(Generator.Location);

            // Skipping using same offset code above for offsetting scatter pos due to issues with rotation that were not expected at time content was rebuilt (Colo, others)
            // perhaps it should be same or similar but not able to spend time on verifying it out and making rotational adjustments at this time.

            //if (ServerConfig.use_generator_rotation_offset.Value)
            //{
            //    var offset = Vector3.Transform(new Vector3(Biota.OriginX ?? 0, Biota.OriginY ?? 0, Biota.OriginZ ?? 0), Generator.Location.Rotation);

            //    obj.Location = new ACE.Entity.Position(Generator.Location.Cell, Generator.Location.PositionX + offset.X, Generator.Location.PositionY + offset.Y, Generator.Location.PositionZ + offset.Z, Biota.AnglesX ?? 0, Biota.AnglesY ?? 0, Biota.AnglesZ ?? 0, Biota.AnglesW ?? 0);
            //}
            //else
            //    obj.Location = new ACE.Entity.Position(Generator.Location.Cell, Generator.Location.PositionX + Biota.OriginX ?? 0, Generator.Location.PositionY + Biota.OriginY ?? 0, Generator.Location.PositionZ + Biota.OriginZ ?? 0, Biota.AnglesX ?? 0, Biota.AnglesY ?? 0, Biota.AnglesZ ?? 0, Biota.AnglesW ?? 0);

            // the following allows profile to offset from generators position, with no rotation changes, before then scattering from that position. Use case is mainly to spawn something higher or lower.

            if ((Biota.ObjCellId ?? 0) == 0) // if ObjCellId is specific, throw out that position (probably a linkable) and just use the generator's position else use the data as an offset. It is also possible that scatter always throws out all of it all cases.
            {
                obj.Location.PositionX += Biota.OriginX ?? 0;
                obj.Location.PositionY += Biota.OriginY ?? 0;
                obj.Location.PositionZ += Biota.OriginZ ?? 0;
            }

            obj.Location.PositionZ += 0.05f;

            // we are going to delay this scatter logic until the physics engine,
            // where the remnants of this function are in the client (SetScatterPositionInternal)

            // this is due to each randomized position being required to go through the full InitialPlacement process, to verify success
            // if InitialPlacement fails, then we retry up to maxTries

            obj.ScatterPos = new SetPosition(new Physics.Common.Position(obj.Location), SetPositionFlags.RandomScatter, genRadius);

            var success = obj.EnterWorld();

            obj.ScatterPos = null;

            // The "retry once at the generator's own position" fallback (2026-07, for camps whose scatter radius is
            // mostly water / cliff) now lives INSIDE PhysicsObj.SetScatterPositionInternal as the last try, so it
            // happens within the ONE enter_world. Doing it here with a second obj.EnterWorld() after a failure
            // produced ghost creatures (viewers already "knew" the guid from the destroyed first PhysicsObj, so the
            // re-entered one never got a CreateObject) and orphaned them from the generator (the landblock failure
            // path nulls obj.Generator), which leaked spawn slots until the landblock reloaded. Idols 0x2C30 v2,
            // 2026-09-12. A false here is now a real failure: Spawn() destroys the object and the profile retries on
            // its next regen cycle, exactly as stock.

            return success;
        }

        public bool Spawn_Container(WorldObject obj)
        {
            var success = Generator is Container container && container.TryAddToInventory(obj);

            if (!success)
                log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.Spawn_Container({obj.Name}) - failed to add to container inventory");

            return success;
        }

        public bool Spawn_Shop(WorldObject obj)
        {
            // spawn item in vendor shop inventory
            if (!(Generator is Vendor vendor))
            {
                log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.Spawn_Shop({obj.Name}) - generator is not a vendor type");
                return false;
            }

            vendor.AddDefaultItem(obj);
            return true;
        }

        public bool Spawn_Default(WorldObject obj)
        {
            // default location handler?
            //log.Debug($"{_generator.Name}.Spawn_Default({obj.Name}): default handler for RegenLocationType {RegenLocationType}");

            obj.Location = new ACE.Entity.Position(Generator.Location);

            return obj.EnterWorld();
        }

        public bool VerifyLandblock(WorldObject obj)
        {
            if (obj.Location == null || obj.Location.Landblock != Generator.Location.Landblock)
            {
                //log.Debug($"{_generator.Name}.VerifyLandblock({obj.Name}) - spawn location is invalid landblock");
                return false;
            }
            return true;
        }

        private static bool VerifyWalkableSlope(WorldObject obj)
        {
            if (!obj.Location.Indoors && !obj.Location.IsWalkable() && !VerifyWalkableSlopeExcludedLandblocks.Contains(obj.Location.LandblockId.Landblock))
            {
                //log.Debug($"{_generator.Name}.VerifyWalkableSlope({obj.Name}) - spawn location is unwalkable slope");
                return false;
            }
            return true;
        }

        /// <summary>
        /// A list of landblocks the excluded from VerifyWalkableSlope check
        /// 
        /// TODO gmriggs
        /// Hack until this can be looked into more.
        /// </summary>
        private static HashSet<ushort> VerifyWalkableSlopeExcludedLandblocks = new HashSet<ushort>()
        {
            0x9EE5,     // Northwatch Castle
            0xF92F,     // Freebooter Keep
        };

        /// <summary>
        /// Generates a randomized treasure from LootGenerationFactory
        /// </summary>
        public List<WorldObject> TreasureGenerator()
        {
            // profile.WeenieClassId is not a weenieClassId,
            // it's a DeathTreasure or WieldedTreasure table DID
            // there is no overlap of DIDs between these 2 tables,
            // so they can be searched in any order..
            var deathTreasure = DatabaseManager.World.GetCachedDeathTreasure(Biota.WeenieClassId);
            if (deathTreasure != null)
            {
                // TODO: get randomly generated death treasure from LootGenerationFactory
                //log.Debug($"{_generator.Name}.TreasureGenerator(): found death treasure {Biota.WeenieClassId}");
                return LootGenerationFactory.CreateRandomLootObjects(deathTreasure);
            }
            else
            {
                var wieldedTreasure = DatabaseManager.World.GetCachedWieldedTreasure(Biota.WeenieClassId);
                if (wieldedTreasure != null)
                {
                    // TODO: get randomly generated wielded treasure from LootGenerationFactory
                    //log.Debug($"{_generator.Name}.TreasureGenerator(): found wielded treasure {Biota.WeenieClassId}");

                    // roll into the wielded treasure table
                    //var table = new TreasureWieldedTable(wieldedTreasure);
                    return WorldObject.GenerateWieldedTreasureSets(wieldedTreasure);
                }
                else
                {
                    log.Debug($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.TreasureGenerator(): couldn't find death treasure or wielded treasure for ID {Biota.WeenieClassId}");
                    return null;
                }
            }
        }

        /// <summary>
        /// Removes all of the objects from a container for this profile
        /// </summary>
        public void RemoveTreasure()
        {
            var container = Generator as Container;
            if (container == null)
            {
                log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.RemoveTreasure(): container not found");
                return;
            }
            // Snapshot first: inventoryObj.Destroy -> NotifyGenerator -> Spawned.Remove would
            // mutate the dictionary we're enumerating.
            foreach (var spawned in new List<uint>(Spawned.Keys))
            {
                var inventoryObjGuid = new ObjectGuid(spawned);
                if (!container.Inventory.TryGetValue(inventoryObjGuid, out var inventoryObj))
                {
                    log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.WeenieClassId} {Generator.Name}.RemoveTreasure(): couldn't find {inventoryObjGuid}");
                    continue;
                }
                container.TryRemoveFromInventory(inventoryObjGuid);
                inventoryObj.Destroy();
            }
            Spawned.Clear();
        }


        /// <summary>
        /// Callback system for objects notifying their generators of events,
        /// ie. item pickup
        /// </summary>
        public void NotifyGenerator(ObjectGuid target, RegenerationType eventType)
        {
            //log.Debug($"{_generator.Name}.NotifyGenerator({target:X8}, {eventType})");

            Spawned.TryGetValue(target.Full, out var woi);

            if (woi == null) return;

            var adjEventType = eventType; // some generators use pickup when they mean to use destruction, some use destruction when they mean to use pickup. this data comes from 16py mostly and these issues are corrected below.
            var whenCreate = Biota.WhenCreate;
            var adjWhenCreate = Biota.WhenCreate;

            if (eventType == RegenerationType.PickUp && whenCreate == RegenerationType.Destruction)
                adjEventType = RegenerationType.Destruction;

            if (eventType == RegenerationType.Destruction && whenCreate == RegenerationType.PickUp)
                adjEventType = RegenerationType.PickUp;

            // If WhenCreate is Undef, assume it means Destruction (bad data)
            if (eventType == RegenerationType.Destruction && whenCreate == RegenerationType.Undef)
                adjWhenCreate = RegenerationType.Destruction;

            // If WhenCreate is Undef, assume it means Pickup (bad data)
            if (eventType == RegenerationType.PickUp && whenCreate == RegenerationType.Undef)
                adjWhenCreate = RegenerationType.PickUp;

            //if (eventType != adjEventType)
            //    log.Warn($"0x{Generator.Guid}:{Generator.Name}({Generator.WeenieClassId}).GeneratorProfile[{LinkId}].NotifyGenerator: RegenerationType = {eventType.ToString()}, WhenCreate = {whenCreate.ToString()}, Using {adjEventType.ToString()} as RegenerationType instead");

            if (whenCreate != adjWhenCreate)
                log.Warn($"[GENERATOR] 0x{Generator.Guid}:{Generator.Name}({Generator.WeenieClassId}).GeneratorProfile[{LinkId}].NotifyGenerator: RegenerationType = {eventType.ToString()}, WhenCreate = {whenCreate.ToString()}, Using {adjWhenCreate.ToString()} as WhenCreate instead");

            if (adjWhenCreate != adjEventType)
                return;

            Spawned.Remove(woi.Guid.Full);

            var bossGroup = Generator.GetProperty(PropertyInt.BossGroupId);
            if (bossGroup != null)
                BossGroupManager.OnBossRemoved(bossGroup.Value, woi.Guid.Full);

            NextAvailable = DateTime.UtcNow.AddSeconds(Delay);
        }

        public void Reset()
        {
            // Snapshot first: wo.Destroy raises NotifyOfEvent(Destruction) -> NotifyGenerator ->
            // Spawned.Remove, which would mutate the dictionary we're enumerating.
            foreach (var rNode in new List<WorldObjectInfo>(Spawned.Values))
            {
                var wo = rNode.TryGetWorldObject();

                if (wo != null)
                {
                    if (wo.IsGenerator)
                        wo.ResetGenerator();

                    if (wo.Container == Generator)
                    {
                        var container = Generator as Container;
                        if (container?.TryRemoveFromInventory(wo.Guid) ?? false)
                            wo.Destroy();
                    }

                    wo.Destroy();
                }
            }

            CleanupProfile();
        }

        public void KillAll()
        {
            // Snapshot first: Smite -> death -> NotifyGenerator can call Spawned.Remove, which would
            // mutate the dictionary we're enumerating and throw "Collection was modified".
            foreach (var rNode in new List<WorldObjectInfo>(Spawned.Values))
            {
                var wo = rNode.TryGetWorldObject();

                if (wo is Creature creature && !creature.IsDead)
                    creature.Smite(Generator, true);
            }

            CleanupProfile();
        }

        public void DestroyAll(bool fromLandblockUnload = false)
        {
            // Snapshot first: wo.Destroy raises NotifyOfEvent(Destruction) -> NotifyGenerator ->
            // Spawned.Remove, which would mutate the dictionary we're enumerating and throw
            // "Collection was modified" (aborting removeinst/landblock-unload mid-destroy).
            foreach (var rNode in new List<WorldObjectInfo>(Spawned.Values))
            {
                var wo = rNode.TryGetWorldObject();

                if (wo != null && (!(wo is Creature creature) || !creature.IsDead))
                    wo.Destroy(true, fromLandblockUnload);
            }

            CleanupProfile();
        }

        private void CleanupProfile()
        {
            Spawned.Clear();
            SpawnQueue.Clear();

            NextAvailable = DateTime.UtcNow;

            GeneratedTreasureItem = false;
            Generator.GeneratedTreasureItem = false;
            ConsecutiveSpawnFailures = 0;
        }
    }
}
