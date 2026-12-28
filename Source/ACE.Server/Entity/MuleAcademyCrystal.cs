using System;
using System.Collections.Generic;
using System.Linq;

using log4net;

using ACE.Common;
using ACE.Database;
using ACE.DatLoader;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// The academy Mule Boost Crystal (owner 2026-12-18): placed at the four Training Academies. One click on a new character
    /// destroys its starter items (worn and carried, the Sack and the magic Foci included), makes it a mule exactly as the
    /// Marketplace crystal (wcid 260005) does, fills all 8 side slots with Mule Packs and logs it out: the retail client only
    /// draws the 8th side slot after a relog, and the mule login rule (Player.PlayerEnterWorld) starts it in the Marketplace.
    /// Everything is done here, on the server; the weenie carries no emotes.
    /// Protections: only in a Training Academy (base layer), only level 5 or lower, never a mule already, never an Olthoi
    /// player, never twice (the Marketplace crystal's quest stamp), and only when everything the character owns is a starter
    /// item or pyreals (removed whatever the amount) - anything else is named and nothing changes. The plan is checked again after the Yes, against the same items.
    /// </summary>
    public static class MuleAcademyCrystal
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private const string Tag = "[MULE-ACADEMY]";

        /// <summary>The academy crystal weenie (a look-alike of 260005 with no emotes).</summary>
        public const uint Wcid = 777711000;

        /// <summary>The four Training Academy dungeons (where new characters start).</summary>
        private static readonly HashSet<ushort> AcademyLandblocks = new HashSet<ushort> { 0x7202, 0x7F03, 0x8602, 0x8C04 };

        private const int MaxLevel = 5;

        /// <summary>The Marketplace crystal's quest stamp: one Mule Boost per character, whichever crystal.</summary>
        private const string MuleStamp = "ThisIsTheMuleCrystalStamp";

        private const uint MulePackWcid = 310056;     // Mule Pack (Red108SlotPackAttunedBonded)

        /// <summary>Pyreals: any amount is removed (owner 2026-12-18), so they are not held to a starter amount.</summary>
        private const uint PyrealWcid = 273;

        /// <summary>
        /// The new mule is not left bare: it wears one of these plain robes (no spells, no requirements), picked at random,
        /// in a random color (owner 2026-12-18). Faran, Faran with Hood, Dho Vest and Robe (2), Suikan (2), Vestiri,
        /// Vestiri with Hood, Empyrean.
        /// </summary>
        private static readonly uint[] Robes = { 5850, 5851, 5852, 5853, 5854, 5855, 28615, 28614, 22123 };
        private const int MulePacks = 8;

        /// <summary>The Linvak Extas Recall Gem: every new mule gets one (near its drop spot is a mule place: Player.MuleCampDrop).</summary>
        public const uint MuleGemWcid = 777711001;

        /// <summary>The Marketplace Mule Boost Crystal (emotes only): a mule using it also gets the gem when it carries none
        /// (GiveGemIfMissing); the crystal's own emotes still run.</summary>
        public const uint MarketplaceCrystalWcid = 260005;
        private const int MuleStrength = 5000;
        private const int MuleLevel = 180;
        private const int MuleCarryAugs = 5;
        private const double PopupSeconds = 60;

        /// <summary>
        /// Items the academy hands out that are in neither starterGear.json nor the character creation data: the academy
        /// NPCs' gifts (coats, oil, stein, chat book, exit token, library key, facility hub gem, PK recruiter key),
        /// Blackmoor's Favor and Asheron's Benediction.
        /// </summary>
        private static readonly uint[] AcademyItems =
        {
            8378, 12711, 13210, 13211, 13212, 13213, 13214, 13215, 13216, 13217, 13218, 13219,
            29328, 29335, 30999, 31000, 31001, 49563, 694200109,
        };

        public static readonly string Question =
            "Become a mule? This cannot be undone. Your skills are reset and your starter items, bags and pyreals are removed. "
            + $"You get {MulePacks} Mule Packs, an 8th pack slot and a recall gem to Linvak Extas. You are then logged out: log back in to find yourself in the "
            + $"Marketplace with all {MulePacks} bags.";

        /// <summary>A single item a new character can get two of (dual wield gives the starter weapon twice).</summary>
        private const long SingleItemLimit = 2;

        private static Dictionary<uint, long> starterLimits;
        private static readonly object starterLock = new object();

        /// <summary>
        /// Every item a new character can start with, and the most of it (all stacks together) character creation can hand
        /// out: starterGear.json per skill plus the most any one heritage adds (stack sizes added up; a single item counts 2), the character
        /// creation clothing of every heritage and sex (hat, shirt, pants, shoes) and the academy items above (2 each).
        /// More than that (a bought kit, a third copy given by another character) is not a starter item and is never
        /// destroyed. Pyreals are not held to this: any amount is removed (Check).
        /// Built once.
        /// </summary>
        private static Dictionary<uint, long> StarterLimits
        {
            get
            {
                lock (starterLock)
                {
                    if (starterLimits != null)
                        return starterLimits;

                    var limits = new Dictionary<uint, long>();

                    static void AddGear(Dictionary<uint, long> totals, IEnumerable<StarterItem> gear)
                    {
                        foreach (var item in gear ?? Enumerable.Empty<StarterItem>())
                        {
                            if (item == null || item.WeenieId == 0)
                                continue;
                            totals.TryGetValue(item.WeenieId, out var total);
                            totals[item.WeenieId] = total + (item.StackSize > 1 ? item.StackSize : SingleItemLimit);
                        }
                    }

                    // a character gets each trained skill's gear plus that skill's gear for its OWN heritage only
                    // (PlayerFactory): all skills added up, then the most any one heritage adds on top
                    var heritageTotals = new Dictionary<ushort, Dictionary<uint, long>>();
                    var config = StarterGearFactory.GetStarterGearConfiguration();
                    foreach (var skill in config?.Skills ?? new List<StarterGearSkill>())
                    {
                        AddGear(limits, skill.Gear);
                        foreach (var heritage in skill.Heritage ?? new List<StarterHeritage>())
                        {
                            if (heritage == null)
                                continue;
                            if (!heritageTotals.TryGetValue(heritage.HeritageId, out var totals))
                                heritageTotals[heritage.HeritageId] = totals = new Dictionary<uint, long>();
                            AddGear(totals, heritage.Gear);
                        }
                    }
                    foreach (var wcid in heritageTotals.Values.SelectMany(t => t.Keys).Distinct().ToList())
                    {
                        limits.TryGetValue(wcid, out var common);
                        limits[wcid] = common + heritageTotals.Values.Max(t => t.TryGetValue(wcid, out var n) ? n : 0);
                    }

                    var singles = new List<uint>(AcademyItems);
                    foreach (var heritage in DatManager.PortalDat.CharGen.HeritageGroups.Values)
                    {
                        foreach (var sex in heritage.Genders.Values)
                        {
                            foreach (var gear in sex.HeadgearList.Concat(sex.ShirtList).Concat(sex.PantsList).Concat(sex.FootwearList))
                                singles.Add(gear.WeenieDefault);
                        }
                    }
                    foreach (var wcid in singles)
                    {
                        if (wcid != 0 && !limits.ContainsKey(wcid))
                            limits[wcid] = SingleItemLimit;
                    }

                    starterLimits = limits;
                    log.Info($"{Tag} starter item list built: {limits.Count} weenies");
                    return starterLimits;
                }
            }
        }

        /// <summary>
        /// A mule using the Marketplace crystal gets a Linvak Extas Recall Gem when none is on it (worn, packs or side packs),
        /// so mules made before the gem existed, or that lost theirs, can have one. Anything else is left to the crystal's emotes.
        /// </summary>
        public static void GiveGemIfMissing(Player player)
        {
            try
            {
                if (!player.IsTravelLockedMule || player.GetAllPossessionsDeep().Any(i => i.WeenieClassId == MuleGemWcid))
                    return;

                var gem = WorldObjectFactory.CreateNewWorldObject(MuleGemWcid);
                if (gem == null)
                {
                    log.Error($"{Tag} {player.Name}: no recall gem could be created (wcid {MuleGemWcid} missing from the world database?)");
                    return;
                }

                if (!player.TryCreateInInventoryWithNetworking(gem))
                {
                    gem.Destroy();
                    Say(player, "Make room in your pack for your recall gem to Linvak Extas, then use the crystal again.");
                    return;
                }

                log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) got a recall gem from the Marketplace crystal");
                Say(player, "Here is your recall gem to Linvak Extas.");
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} GiveGemIfMissing failed for {player?.Name}: {ex}");
            }
        }

        public static void HandleUse(Player player, WorldObject crystal)
        {
            try
            {
                var refusal = Check(player, out var items);
                if (refusal != null)
                {
                    log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) refused: {refusal}");
                    Say(player, refusal);
                    return;
                }

                var signature = Signature(items);

                var sent = player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (yes, timedOut) =>
                {
                    if (!yes || timedOut)
                    {
                        log.Info($"{Tag} {player.Name} declined (timedOut={timedOut})");
                        Say(player, "Nothing was changed. Use the crystal again if you change your mind.");
                        return;
                    }
                    Execute(player, signature);
                }), Question, PopupSeconds);

                if (!sent)
                    Say(player, "Answer the question already in front of you first.");
                else
                    log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) offered the academy Mule Boost at 0x{player.Location.Cell:X8}: {items.Count} starter item(s)");
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} HandleUse failed for {player?.Name}: {ex}");
                Say(player, "Something went wrong. Nothing was changed. Please tell the staff.");
            }
        }

        /// <summary>Why the character cannot use the crystal now, or null. items = everything it owns (worn and carried).</summary>
        private static string Check(Player player, out List<WorldObject> items)
        {
            items = null;

            if (player.Session == null || player.IsLoggingOut || player.Teleporting || player.PKLogout || player.IsBusy)
                return "Not now.";

            if (player.IsTrading)
                return "Finish or close your trade first.";

            // a swing or shot already under way would still land after the change (it is not checked again)
            if (player.Attacking || player.CombatMode != CombatMode.NonCombat)
                return "Leave combat mode first.";

            // the packs it hands out must exist before anything is destroyed
            if (DatabaseManager.World.GetCachedWeenie(MulePackWcid) == null)
                return "The crystal is not ready. Please tell the staff.";

            if (player.IsMule)
                return player.IsOlthoiPlayer ? "The Olthoi cannot become mules." : "You are already a mule.";

            if (player.IsOlthoiPlayer)
                return "The Olthoi cannot become mules.";

            if (player.QuestManager.HasQuest(MuleStamp))
                return "You have already used a Mule Boost.";

            if ((player.Level ?? 1) > MaxLevel)
                return $"Only a new character (level {MaxLevel} or lower) can use this crystal. The Mule Boost Crystal in the Marketplace works for any character.";

            var location = player.Location;
            if (location == null || !AcademyLandblocks.Contains((ushort)(location.LandblockId.Raw >> 16)) || VariationManager.NormalizeBase(location.Variation) != null)
                return "This crystal only works inside a Training Academy.";

            items = player.GetAllPossessionsDeep().Distinct().ToList();

            // a starter item: a starter weenie, and no more of it (all stacks together) than a new character can get
            var limits = StarterLimits;
            var others = new List<string>();
            foreach (var group in items.GroupBy(i => i.WeenieClassId))
            {
                if (group.Key == PyrealWcid)
                    continue;   // removed whatever the amount

                var total = group.Sum(i => (long)(i.StackSize ?? 1));
                if (!limits.TryGetValue(group.Key, out var limit) || total > limit)
                    others.Add(group.First().Name);
            }
            if (others.Count > 0)
            {
                var names = string.Join(", ", others.Distinct().Take(10));
                return $"This crystal only removes starter items. Move these off your character first: {names}{(others.Distinct().Count() > 10 ? ", ..." : "")}.";
            }

            return null;
        }

        private static string Signature(List<WorldObject> items)
        {
            return string.Join(",", items.OrderBy(i => i.Guid.Full).Select(i => $"{i.Guid.Full:X8}x{i.StackSize ?? 1}"));
        }

        private static void Execute(Player player, string signature)
        {
            var step = "check";
            try
            {
                // checked again after the Yes: the same place, the same rules, the same items
                var refusal = Check(player, out var items);
                if (refusal != null)
                {
                    log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) said Yes, refused: {refusal}");
                    Say(player, refusal + " Nothing was changed.");
                    return;
                }
                if (Signature(items) != signature)
                {
                    log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) said Yes, but what it carries changed");
                    Say(player, "What you carry changed. Nothing was changed: use the crystal again.");
                    return;
                }

                log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) said Yes: removing {items.Count} starter item(s): "
                    + string.Join(", ", items.Select(i => $"{i.Name} x{i.StackSize ?? 1} (0x{i.Guid.Full:X8} wcid {i.WeenieClassId})")));

                // 1. the starter items: worn ones, then everything inside a side pack, then the top-level items and packs
                step = "removing the starter items";
                var failed = new List<string>();

                foreach (var worn in player.EquippedObjects.Values.Distinct().ToList())
                {
                    // ConsumeItem destroys the item
                    if (!player.TryDequipObjectWithNetworking(worn.Guid, out _, Player.DequipObjectAction.ConsumeItem))
                        failed.Add(worn.Name);
                }

                var carried = player.GetAllPossessionsDeep().Distinct().ToList();
                foreach (var item in carried.Where(i => i.Container != player).Concat(carried.Where(i => i.Container == player)).ToList())
                {
                    if (!player.TryConsumeFromInventoryWithNetworking(item))
                        failed.Add(item.Name);
                }

                // a removal that failed stops here, before the mule change starts: the items removed so far are starter items and
                // pyreals the player said Yes to giving up, the rest are still carried, so the crystal can simply be used again
                // to finish (no half-made mule, no pack slot left taken)
                if (failed.Count > 0)
                {
                    log.Error($"{Tag} {player.Name}: could not remove {string.Join(", ", failed)} - stopped before the mule change");
                    Say(player, $"These could not be removed: {string.Join(", ", failed)}. Everything else was removed, but you are not a mule yet: use the crystal again to finish, and tell the staff if this repeats.");
                    return;
                }

                // 2. the mule, as the Marketplace crystal makes it (260005's Yes branch, less the aetheria mana stone). IsMule
                // first: should a later step fail, the character is a mule already (kept to the Marketplace, cannot fight),
                // never a strong character free to roam; the stamp comes last (step 5).
                step = "skills and properties";
                player.UpdateProperty(player, PropertyBool.IsMule, true);
                for (var skill = 1; skill <= 54; skill++)
                {
                    if (Enum.IsDefined(typeof(Skill), skill))
                        player.ResetSkill((Skill)skill);
                }

                player.UpdateProperty(player, PropertyInt.AugmentationIncreasedCarryingCapacity, MuleCarryAugs);
                player.UpdateProperty(player, PropertyInt.Level, MuleLevel);
                player.UpdateProperty(player, PropertyInt.AugmentationExtraPackSlot, 1);
                player.UpdateProperty(player, PropertyInt.AvailableSkillCredits, 0);

                player.Strength.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)MuleStrength));
                player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Strength));

                // 3. all 8 side slots: the server's slot count goes up now (the client's after the relog below)
                player.ContainerCapacity = (byte)(7 + player.AugmentationExtraPackSlot);
                player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(player, PropertyInt.ContainersCapacity, player.ClientContainerCapacity));

                step = "the packs";
                var packs = 0;
                for (var i = 0; i < MulePacks; i++)
                {
                    var pack = WorldObjectFactory.CreateNewWorldObject(MulePackWcid);
                    if (pack != null && player.TryCreateInInventoryWithNetworking(pack))
                        packs++;
                    else
                        pack?.Destroy();
                }

                // 4. a robe instead of nothing: worn as character creation does it (the client sees it at the relog below)
                var robe = WorldObjectFactory.CreateNewWorldObject(Robes[ThreadSafeRandom.Next(0, Robes.Length - 1)]);
                if (robe != null)
                {
                    RandomizeColor(robe);
                    if (player.TryEquipObject(robe, robe.ValidLocations ?? EquipMask.None))
                        robe.SaveBiotaToDatabase();
                    else
                    {
                        log.Error($"{Tag} {player.Name}: could not put on {robe.Name}");
                        robe.Destroy();
                    }
                }
                else
                    log.Error($"{Tag} {player.Name}: no robe could be created (wcid missing from the world database?)");

                // 5. the recall gem to Linvak Extas, in the main pack (emptied above); a gem that could not be given never stops
                // the change: the player is told, and the Marketplace crystal gives one to a mule without it (GiveGemIfMissing)
                step = "the gem";
                var gemGiven = false;
                try
                {
                    var gem = WorldObjectFactory.CreateNewWorldObject(MuleGemWcid);
                    if (gem == null)
                        log.Error($"{Tag} {player.Name}: no recall gem could be created (wcid {MuleGemWcid} missing from the world database?)");
                    else if (player.TryCreateInInventoryWithNetworking(gem))
                        gemGiven = true;
                    else
                    {
                        log.Error($"{Tag} {player.Name}: the recall gem did not fit");
                        gem.Destroy();
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"{Tag} {player.Name}: the recall gem failed: {ex}");
                }
                if (!gemGiven)
                    Say(player, "Your recall gem to Linvak Extas could not be given: use the Mule Boost Crystal in the Marketplace to get one.");

                // 6. the stamp, and the Run bonus (a new mule)
                step = "the stamp";
                player.QuestManager.Stamp(MuleStamp);
                player.EnsureMuleRun();

                log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) is a mule: {packs} Mule Pack(s), capacity {player.ContainerCapacity}; saving");

                if (packs < MulePacks)
                {
                    log.Error($"{Tag} {player.Name}: only {packs} of {MulePacks} Mule Packs fit");
                    Say(player, $"You are a mule, but only {packs} of {MulePacks} Mule Packs fit. Please tell the staff.");
                }

                // 7. save, and log out only once the save is confirmed
                step = "save";
                SaveThenLogOut(player, packs, 1);
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} Execute failed for {player?.Name} at step '{step}': {ex}");
                Say(player, "Something went wrong. Please tell the staff.");
            }
        }

        private const int SaveTries = 5;
        private const double SaveRetrySeconds = 2;

        /// <summary>
        /// Saves the new mule, then logs it out once the save is confirmed. A save is never started while another one runs
        /// (it waits and tries again), nor once the character has gone or is leaving (its own logout saves it). A save the
        /// database refused ends the session the usual way (Player.BiotaSaveFailed), and that logout saves the mule again.
        /// Only a save still blocked after a few tries leaves the mule logged in, a mule in memory, for the regular saves and
        /// the staff. The save reports back on the database thread; everything else runs on the world queue.
        /// </summary>
        private static void SaveThenLogOut(Player player, int packs, int tries)
        {
            if (Gone(player))
            {
                log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) left before the new mule's save (its logout saves it)");
                return;
            }

            if (player.SaveInProgress)
            {
                RetryOrGiveUp(player, packs, tries);
                return;
            }

            player.SaveBiotaToDatabase(true, saved => WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.MuleAcademy_Saved, () =>
            {
                try
                {
                    if (Gone(player))
                    {
                        log.Info($"{Tag} {player.Name} (0x{player.Guid.Full:X8}) left before the save was confirmed (saved={saved})");
                        return;
                    }

                    if (!saved)
                    {
                        RetryOrGiveUp(player, packs, tries);
                        return;
                    }

                    Say(player, $"Best of luck to you. You are logged out now: log back in to find yourself in the Marketplace with {(packs == MulePacks ? $"all {MulePacks} bags" : $"{packs} bags")}.");
                    player.SavePlayerToDatabase();   // the packs, the robe and the stamp too
                    player.Session?.LogOffPlayer(true);
                }
                catch (Exception ex)
                {
                    log.Error($"{Tag} SaveThenLogOut failed for {player?.Name}: {ex}");
                }
            })));
        }

        /// <summary>No longer the online character, or on its way out.</summary>
        private static bool Gone(Player player) =>
            !ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid.Full), player) || player.IsLoggingOut || player.HasLeftWorldToLogOut;

        private static void RetryOrGiveUp(Player player, int packs, int tries)
        {
            if (tries < SaveTries)
            {
                log.Warn($"{Tag} {player.Name} (0x{player.Guid.Full:X8}): save {tries} could not run or did not go through, trying again");
                var chain = new ActionChain();
                chain.AddDelaySeconds(SaveRetrySeconds);
                chain.AddAction(WorldManager.ActionQueue, ActionType.MuleAcademy_Saved, () =>
                {
                    try
                    {
                        SaveThenLogOut(player, packs, tries + 1);
                    }
                    catch (Exception ex)
                    {
                        log.Error($"{Tag} SaveThenLogOut failed for {player?.Name}: {ex}");
                    }
                });
                chain.EnqueueChain();
                return;
            }

            log.Error($"{Tag} {player.Name} (0x{player.Guid.Full:X8}): the new mule could not be saved after {tries} tries - left logged in");
            Say(player, "Your new mule could not be saved yet. Stay logged in and tell the staff.");
        }

        /// <summary>A random color from the item's own clothing table, as loot does (LootGenerationFactory.RandomizeColorTotallyRandom).</summary>
        private static void RandomizeColor(WorldObject wo)
        {
            if (wo.ClothingBase == null)
                return;

            var table = DatManager.PortalDat.ReadFromDat<ACE.DatLoader.FileTypes.ClothingTable>((uint)wo.ClothingBase);
            if (table == null || table.ClothingSubPalEffects.Count == 0)
                return;

            var pick = table.ClothingSubPalEffects.ElementAt(ThreadSafeRandom.Next(0, table.ClothingSubPalEffects.Count - 1));
            if (pick.Value.Icon == 0)
                return;

            wo.IconId = pick.Value.Icon;
            wo.PaletteTemplate = (int)pick.Key;
            wo.Shade = ThreadSafeRandom.Next(0.0f, 1.0f);
        }

        private static void Say(Player player, string text)
        {
            player?.Session?.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
        }
    }
}
