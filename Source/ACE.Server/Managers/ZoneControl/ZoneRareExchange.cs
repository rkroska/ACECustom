using System;
using System.Collections.Generic;
using System.Linq;

using log4net;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// T11+ RARES: the exchange and bags on rares (owner 2026-12-11, docs/RARE_EXCHANGE_PLAN.md).
    ///
    /// The Sunforger (an NPC with PropertyBool.RareSunforger) never takes an item by hand: like a forge smith, it reads what
    /// was handed over and offers the work in a Yes / No popup with the fee, and does it on Yes.
    ///   - a rare is broken down into Sunforged Filings (1 for a Pristine, 3 for an Ascendant - live settings);
    ///   - Filings are smelted into Sunforged Ingots (3 to 1);
    ///   - a commission (bought with Ingots from the Sunforge Steward, the vendor beside her) is redeemed for a new rare of the commission's
    ///     slot at the redeemer's own tier, every roll at its maximum, the properties chosen at random as on a drop.
    /// Every step takes a pyreal fee (bank first, then pack coins), tagged in the pyreal ledger.
    ///
    /// Bags on rares: up to rare_bag_max_uses bags (default 2) and only the ones that swap properties (Bag of Exchange,
    /// Alteration, Reforging); every property they add lands at its maximum (GearEssences.BuildPlan).
    /// </summary>
    public static class ZoneRareExchange
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const uint FilingsWcid = 78782000;
        public const uint IngotWcid = 78782001;

        /// <summary>The stock Lugian Aetheria Hammer. It already smashes Aetheria and Corrupted weapons by recipe; used on a rare it
        /// breaks the rare down into Filings, the same as handing it to the Sunforger. A recipe can't do this: rares are made from
        /// ordinary loot weenies, and a recipe neither tells Pristine from Ascendant nor asks before destroying.</summary>
        public const uint HammerWcid = 310148;

        public static bool IsHammerOnRare(WorldObject tool, WorldObject target) => tool?.WeenieClassId == HammerWcid && ZoneRare.IsRare(target);

        /// <summary>What a commission makes. The numbers are stored on the commission weenies (PropertyInt.ZcRareCommissionSlot)
        /// by the world SQL - never renumber one.</summary>
        public enum CommissionSlot
        {
            None = 0,
            HeavyWeapon = 1, LightWeapon = 2, FinesseWeapon = 3, TwoHandedWeapon = 4,
            Bow = 5, Crossbow = 6, ThrownWeapon = 7, WarCaster = 8, VoidCaster = 9,
            Helm = 10, Chest = 11, UpperArms = 12, LowerArms = 13, Gloves = 14, Girth = 15, UpperLegs = 16, LowerLegs = 17, Boots = 18,
            Shield = 19, Necklace = 20, Ring = 21, Bracelet = 22, Cloak = 23, Clothing = 24, Trinket = 25,
        }

        /// <summary>How long a Sunforger popup stays open.</summary>
        private const double PopupSeconds = 30;

        /// <summary>The most Ingots smelted in one go: keeps the result one stack.</summary>
        internal const int MaxIngotsPerSmelt = 100;

        // ================================================================ bags on rares

        /// <summary>The bags that may touch a rare: the ones that swap properties. Every other kind either rerolls values that
        /// are already at their maximum, adds or removes lines (a rare holds exactly its tier's count), or works the keys.</summary>
        internal static bool IsRareBagKind(GearEssences.EssenceKind kind)
            => kind == GearEssences.EssenceKind.Trade || kind == GearEssences.EssenceKind.Alteration || kind == GearEssences.EssenceKind.Reforging;

        public static long BagFee => Math.Max(0, ServerConfig.rare_bag_fee.Value);

        /// <summary>The bag rule on a rare, pure for the tests. Null = the bag may be used.</summary>
        internal static string BagRule(long maxUses, int used, bool swapKind, long fee, long funds, string itemName, string rareWord)
        {
            if (maxUses <= 0)
                return null;   // the caller falls back to the old "no bag" text
            if (!swapKind)
                return $"Only a Bag of Exchange, a Bag of Alteration or a Bag of Reforging works on a {rareWord} item.";
            if (used >= maxUses)
                return $"Your {itemName} has taken all {maxUses} bags a {rareWord} item can take.";
            if (fee > 0 && funds < fee)
                return $"Using a bag on a {rareWord} item costs {fee:N0} pyreals. You have {funds:N0} between your bank and your pack.";
            return null;
        }

        /// <summary>Why this bag can't be used on this rare, or null. Called by GearEssences.Verify for rares only.</summary>
        internal static string BagRefusal(Player player, WorldObject target, GearEssences.EssenceKind kind)
        {
            var tier = ZoneRare.TierOfRare(target);
            var max = ServerConfig.rare_bag_max_uses.Value;
            if (max <= 0)
                return ZoneRare.BagRefusalText(target.Name, tier);
            var fee = BagFee;
            if (fee > 0 && player != null && player.IsBankLocked)
                return "Your bank is locked. Unlock it before paying the fee for a bag on a rare.";
            return BagRule(max, target.GetProperty(PropertyInt.ZcRareBagUses) ?? 0, IsRareBagKind(kind), fee,
                fee > 0 && player != null ? ForgeService.Funds(player) : long.MaxValue, target.Name, ZoneRare.TierName(tier));
        }

        /// <summary>The line a bag's popup adds on a rare: maximum rolls, which use this is, and the fee.</summary>
        internal static string BagConfirmNote(WorldObject target)
        {
            if (!ZoneRare.IsRare(target))
                return "";
            var max = ServerConfig.rare_bag_max_uses.Value;
            var used = target.GetProperty(PropertyInt.ZcRareBagUses) ?? 0;
            var fee = BagFee;
            return BagConfirmText(ZoneRare.TierName(ZoneRare.TierOfRare(target)), used, max, fee);
        }

        internal static string BagConfirmText(string rareWord, int used, long max, long fee)
            => $"\n\nThis is a {rareWord} item: every new property lands at its maximum. This is bag {used + 1} of the {max} it can take"
                + (fee > 0 ? $", and it costs {fee:N0} pyreals." : ".");

        /// <summary>Gives a fee back to the bank (a step after the charge failed). The bank lock is honoured: nothing goes in
        /// while it is locked, and the log says what is owed.</summary>
        public static void RefundFee(Player player, long fee, string ledgerKey)
        {
            if (fee <= 0 || player == null)
                return;
            if (player.IsBankLocked)
            {
                log.Warn($"[RareExchange] {player.Name} (0x{player.Guid.Full:X8}): {fee} pyreals ({ledgerKey}) NOT returned - the bank is locked. Credit it by hand after /bankunlock.");
                player.SendMessage($"Your bank is locked, so the {fee:N0} pyreals could not be returned. Tell an admin.");
                return;
            }
            using (PyrealLedger.Begin(PyrealLedger.SrcFee, ledgerKey, ledgerKey, player))
                player.BankedPyreals = (player.BankedPyreals ?? 0) + fee;
            player.SaveBiotaToDatabase();
            log.Info($"[RareExchange] {player.Name}: {fee} pyreals ({ledgerKey}) returned to the bank");
        }

        // ================================================================ amounts (pure)

        internal static long FilingsFor(ZoneRareTier tier, long perPristine, long perAscendant)
            => Math.Max(0, tier == ZoneRareTier.Ascendant ? perAscendant : tier == ZoneRareTier.Pristine ? perPristine : 0);

        /// <summary>How many Ingots <paramref name="filings"/> make, at most <see cref="MaxIngotsPerSmelt"/>.</summary>
        internal static int IngotsFrom(long filings, long perIngot)
            => perIngot <= 0 || filings <= 0 ? 0 : (int)Math.Min(MaxIngotsPerSmelt, filings / perIngot);

        /// <summary>A per-unit fee times a count, never overflowing (capped at long.MaxValue).</summary>
        internal static long TotalFee(long perUnit, long count)
        {
            if (perUnit <= 0 || count <= 0)
                return 0;
            return perUnit > long.MaxValue / count ? long.MaxValue : perUnit * count;
        }

        public static string SlotName(CommissionSlot slot) => slot switch
        {
            CommissionSlot.HeavyWeapon => "Heavy Weapon",
            CommissionSlot.LightWeapon => "Light Weapon",
            CommissionSlot.FinesseWeapon => "Finesse Weapon",
            CommissionSlot.TwoHandedWeapon => "Two-Handed Weapon",
            CommissionSlot.Bow => "Bow",
            CommissionSlot.Crossbow => "Crossbow",
            CommissionSlot.ThrownWeapon => "Thrown Weapon",
            CommissionSlot.WarCaster => "War Magic Caster",
            CommissionSlot.VoidCaster => "Void Magic Caster",
            CommissionSlot.Helm => "Helm",
            CommissionSlot.Chest => "Chest Armor",
            CommissionSlot.UpperArms => "Upper Arm Armor",
            CommissionSlot.LowerArms => "Lower Arm Armor",
            CommissionSlot.Gloves => "Gloves",
            CommissionSlot.Girth => "Girth",
            CommissionSlot.UpperLegs => "Upper Leg Armor",
            CommissionSlot.LowerLegs => "Lower Leg Armor",
            CommissionSlot.Boots => "Boots",
            CommissionSlot.Shield => "Shield",
            CommissionSlot.Necklace => "Necklace",
            CommissionSlot.Ring => "Ring",
            CommissionSlot.Bracelet => "Bracelet",
            CommissionSlot.Cloak => "Cloak",
            CommissionSlot.Clothing => "Clothing",
            CommissionSlot.Trinket => "Trinket",
            _ => null,
        };

        internal static bool IsWeaponSlot(CommissionSlot slot) => slot >= CommissionSlot.HeavyWeapon && slot <= CommissionSlot.VoidCaster;

        /// <summary>The weapon kind ZoneSetWeaponPickFor knows for a weapon slot.</summary>
        internal static string WeaponKind(CommissionSlot slot) => slot switch
        {
            CommissionSlot.HeavyWeapon => "heavy",
            CommissionSlot.LightWeapon => "light",
            CommissionSlot.FinesseWeapon => "finesse",
            CommissionSlot.TwoHandedWeapon => "2h",
            CommissionSlot.Bow => "bow",
            CommissionSlot.Crossbow => "crossbow",
            CommissionSlot.ThrownWeapon => "thrown",
            CommissionSlot.WarCaster => "war",
            CommissionSlot.VoidCaster => "void",
            _ => null,
        };

        /// <summary>The one-item zone loot set that makes a piece of this slot. Null for an unknown slot.</summary>
        internal static LootGenerationFactory.ZoneLootSetCounts CountsFor(CommissionSlot slot)
        {
            var one = new LootGenerationFactory.ZoneLootSetCounts();
            if (IsWeaponSlot(slot))
            {
                var pick = LootGenerationFactory.ZoneSetWeaponPickFor(WeaponKind(slot));
                if (pick == null)
                    return null;
                one.WeaponPicks = new List<LootGenerationFactory.ZoneSetWeaponPick> { pick.Value };
                return one;
            }
            switch (slot)
            {
                case CommissionSlot.Helm: one.Helm = 1; break;
                case CommissionSlot.Chest: one.Chest = 1; break;
                case CommissionSlot.UpperArms: one.Shoulder = 1; break;
                case CommissionSlot.LowerArms: one.Bracer = 1; break;
                case CommissionSlot.Gloves: one.Glove = 1; break;
                case CommissionSlot.Girth: one.Girth = 1; break;
                case CommissionSlot.UpperLegs: one.UpperLeg = 1; break;
                case CommissionSlot.LowerLegs: one.LowerLeg = 1; break;
                case CommissionSlot.Boots: one.Boot = 1; break;
                case CommissionSlot.Shield: one.Shield = 1; break;
                case CommissionSlot.Necklace: one.Amulet = 1; break;
                case CommissionSlot.Ring: one.Ring = 1; break;
                case CommissionSlot.Bracelet: one.Bracelet = 1; break;
                case CommissionSlot.Cloak: one.Cloak = 1; break;
                case CommissionSlot.Clothing: one.Clothing = 1; break;
                case CommissionSlot.Trinket: one.Trinket = 1; break;
                default: return null;
            }
            return one;
        }

        // ================================================================ making a rare

        /// <summary>The outcome of <see cref="Mint"/>.</summary>
        internal sealed class Minted
        {
            public WorldObject Item;        // flagged rare, not yet placed anywhere
            public int ItemTier;            // the tier it is rolled at
            public int GateTier;            // Ascendant: the tier whose wield requirements it carries; 0 for Pristine
            public string ProfileNote;      // which profile it was rolled from
            public string Error;            // set when Item is null
        }

        /// <summary>
        /// Makes one rare of the slot <paramref name="one"/> names, as found at <paramref name="dropTier"/>: a Pristine at that
        /// tier, an Ascendant at that tier plus zc_rare_ascendant_tier_bonus with that tier's wield requirements - exactly as
        /// a drop sets one up (ZoneRare.TryRollDrop). The item is NOT placed: the caller puts it in a pack or destroys it.
        /// Shared by the Sunforger and `/zcrare`. <paramref name="player"/> picks the zone profile when they stand in a zone
        /// of the item's tier (Pristine only), and is named in the provenance line.
        /// </summary>
        internal static Minted Mint(Player player, ZoneRareTier rareTier, LootGenerationFactory.ZoneLootSetCounts one, int dropTier,
            CreatureType? slayerType, string provenanceWord)
        {
            ZoneControlManager.EnsureLoaded();

            var ascendant = rareTier == ZoneRareTier.Ascendant;
            var tier = ascendant ? ZoneRare.AscendantTier(dropTier, ServerConfig.zc_rare_ascendant_tier_bonus.Value) : dropTier;
            var gateTier = ascendant ? dropTier : 0;

            // the profile a kill at this tier would roll from: the zone the player stands in when it is a zone of this tier,
            // else the tier Default every zone of the tier inherits. An Ascendant piece is ALWAYS rolled from its own (item)
            // tier's Default - the kill's zone belongs to the lower drop tier - through the same helper the drop uses.
            var zoneProfile = !ascendant && player != null && ZoneControlManager.GetEffectiveVariation(player) == tier ? ZoneControlManager.ResolveZoneDefaultForPlayer(player) : null;
            var p = zoneProfile ?? (ascendant ? ZoneRare.AscendantProfile(tier) : ZoneControlManager.EvaluateTierDefault(tier));
            var result = new Minted { ItemTier = tier, GateTier = gateTier, ProfileNote = zoneProfile != null ? $"zone {zoneProfile.ScopeKey}" : $"tier {tier} Default" };

            var treasure = Creature.ZoneFallbackTreasureAt(tier);
            var dropFloor = ZoneStatResolver.GradeFloorOf(p);
            List<WorldObject> made;
            using (ZoneStatResolver.ScopeDropFloor(dropFloor))
                made = LootGenerationFactory.CreateZoneLootSet(treasure, one);

            var wo = made.FirstOrDefault(ZoneRare.IsEligible);
            foreach (var extra in made)
                if (!ReferenceEquals(extra, wo))
                    extra.Destroy();
            if (wo == null)
            {
                result.Error = $"the loot generator produced nothing at tier {tier}";
                return result;
            }

            // THE sweep a kill's loot loop runs, in rare mode. No monster: provenance and Slayer are handled around it.
            Creature.ApplyZoneDropSweep(wo, p, null, tier, false, null, dropFloor, rareTier, slayerType, gateTier);

            if (!ZoneRare.IsRare(wo))
            {
                wo.Destroy();
                result.Error = "the item came out of the sweep without the rare flag";
                return result;
            }

            // with no monster the mutator can only write a "Location: <scope> v0" line - replace it with a provenance line
            var kept = (wo.LongDesc ?? "").Split('\n').Where(l => !l.StartsWith("Location:") && !l.StartsWith("Dropped by")).ToList();
            while (kept.Count > 0 && kept[kept.Count - 1].Trim().Length == 0)
                kept.RemoveAt(kept.Count - 1);
            var provenance = $"{provenanceWord}: {player?.Name ?? "(unknown)"}\nTier: {tier}";
            wo.LongDesc = kept.Count > 0 ? string.Join("\n", kept) + "\n\n" + provenance : provenance;

            result.Item = wo;
            return result;
        }

        // ================================================================ the Sunforger

        /// <summary>Something was handed to the Sunforger. The item never leaves the player here; a popup offers the work.</summary>
        public static void HandleGive(Player player, WorldObject npc, WorldObject item)
        {
            if (!ServerConfig.rare_exchange_enabled.Value)
            {
                Say(player, npc, "My forge is banked for now. Come back another time.");
                return;
            }

            if (ZoneRare.IsRare(item))
                OfferBreakdown(player, npc, item);
            else if (item.WeenieClassId == FilingsWcid)
                OfferSmelt(player, npc);
            else if ((item.GetProperty(PropertyInt.ZcRareCommissionSlot) ?? 0) > 0)
                OfferRedeem(player, npc, item);
            else
                Say(player, npc, "I work only perfect things. Hand me a Pristine or Ascendant item to break it down into Sunforged Filings, "
                    + "hand me Filings to smelt them into Ingots, or hand me a commission bought with Ingots and I will make it for you.");
        }

        // ---------------------------------------------------------------- break down

        /// <summary>The Lugian Aetheria Hammer used on a rare: the same breakdown as at the Sunforger, with the hammer's own words.</summary>
        public static void HandleHammer(Player player, WorldObject hammer, WorldObject item)
        {
            if (player.IsBusy)
            {
                player.SendUseDoneEvent(WeenieError.YoureTooBusy);
                return;
            }

            try
            {
                if (!ServerConfig.rare_exchange_enabled.Value)
                    Say(player, null, "The Sunforge is closed for now. Your hammer can't break down perfect things today.");
                else
                    OfferBreakdown(player, null, item, hammer.Guid.Full);
            }
            catch (Exception ex)
            {
                log.Error($"[RareExchange] {player.Name}: hammer on 0x{item.Guid.Full:X8} failed: {ex}");
                Say(player, null, "Something went wrong. Please tell an admin.");
            }
            finally
            {
                player.SendUseDoneEvent();   // always end the client's use, or it stays busy
            }
        }

        private static long BreakdownFee(ZoneRareTier tier) => Math.Max(0, tier == ZoneRareTier.Ascendant
            ? ServerConfig.rare_breakdown_fee_ascendant.Value : ServerConfig.rare_breakdown_fee_pristine.Value);

        private static string CheckInPack(Player player, WorldObject item)
        {
            if (player.FindObject(item.Guid.Full, Player.SearchLocations.MyInventory) == null)
                return player.FindObject(item.Guid.Full, Player.SearchLocations.MyEquippedItems) != null
                    ? $"Take off your {item.Name} first."
                    : $"Your {item.Name} must be in your pack.";
            if (player.IsTrading)
                return "Finish your trade first.";
            return null;
        }

        /// <summary>A locked bank cannot take a refund, so no fee is charged from one: a failed step must leave the pyreals as they were.</summary>
        private static string CheckFee(Player player, long fee)
            => fee > 0 && player.IsBankLocked
                ? "Your bank is locked. Unlock it before paying for this work."
                : fee > 0 && ForgeService.Funds(player) < fee
                ? $"The work costs {fee:N0} pyreals. You have {ForgeService.Funds(player):N0} between your bank and your pack."
                : null;

        private const string NoRoom = "Make room in your pack first: one free slot is needed.";

        /// <param name="hammerGuid">The hammer used, or 0 at the Sunforger. The hammer must still be in the pack on Yes.</param>
        private static void OfferBreakdown(Player player, WorldObject npc, WorldObject item, uint hammerGuid = 0)
        {
            var tier = ZoneRare.TierOfRare(item);
            var fee = BreakdownFee(tier);
            var filings = FilingsFor(tier, ServerConfig.rare_filings_per_pristine.Value, ServerConfig.rare_filings_per_ascendant.Value);
            var refusal = CheckInPack(player, item) ?? CheckFee(player, fee)
                ?? (player.GetFreeInventorySlots() < 1 ? NoRoom : null)
                ?? (filings < 1 || filings > 1000 ? "That can't be broken down today." : null);
            if (refusal != null)
            {
                Say(player, npc, refusal);
                return;
            }

            var itemGuid = item.Guid.Full;
            var itemName = item.NameWithMaterial;
            var price = fee > 0 ? $" for {fee:N0} pyreals" : "";
            var verb = hammerGuid != 0 ? "Smash" : "Break down";
            var question = $"{verb} your {itemName}{price}?\n\nYou get {filings} Sunforged Filings. The {itemName} is destroyed.\n\nThis cannot be undone.";

            Ask(player, npc, question, "break-down", () =>
            {
                var again = player.FindObject(itemGuid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems);
                var why = again == null ? "the item is gone."
                    : !ZoneRare.IsRare(again) ? "that is no longer a rare."
                    : hammerGuid != 0 && player.FindObject(hammerGuid, Player.SearchLocations.MyInventory) == null ? "your hammer is no longer in your pack."
                    : CheckInPack(player, again) ?? CheckFee(player, fee) ?? (player.GetFreeInventorySlots() < 1 ? NoRoom : null);
                if (why != null)
                {
                    Say(player, npc, $"Nothing was done: {why}");
                    return;
                }
                ExecuteBreakdown(player, npc, again, tier, (int)filings, fee);
            });
        }

        private static void ExecuteBreakdown(Player player, WorldObject npc, WorldObject item, ZoneRareTier tier, int filings, long fee)
        {
            if (!ForgeService.ChargeFee(player, fee, "RareBreakdown"))
            {
                Say(player, npc, "Nothing was done: you could not pay the fee.");
                return;
            }

            // the Filings are made and checked against room and burden BEFORE the rare is touched
            var filingsItem = MakeStack(FilingsWcid, filings);
            if (filingsItem == null || !player.CanAddToInventory(filingsItem))
            {
                filingsItem?.Destroy();
                RefundFee(player, fee, "RareBreakdown");
                Say(player, npc, "Nothing was done: you cannot carry the Filings. Make room first.");
                return;
            }

            // the rare goes first (durable before done): a stop between the two steps then costs the player, never duplicates
            var name = item.NameWithMaterial;
            var guid = item.Guid.Full;
            var record = item.GetProperty(PropertyString.ZcModifiers);
            if (!player.TryConsumeFromInventoryWithNetworking(item))
            {
                RefundFee(player, fee, "RareBreakdown");
                log.Error($"[RareExchange] {player.Name}: could not destroy {name} (0x{guid:X8}); fee returned, nothing given");
                Say(player, npc, "Something went wrong. Please tell an admin.");
                return;
            }

            if (!player.TryCreateInInventoryWithNetworking(filingsItem))
            {
                filingsItem.Destroy();
                log.Error($"[RareExchange] {player.Name} (0x{player.Guid.Full:X8}): destroyed {name} (0x{guid:X8}) but could not give {filings} Filings - OWED BY HAND. Record was: {record}");
                Say(player, npc, "Something went wrong. Please tell an admin.");
                return;
            }

            player.SavePlayerToDatabase();
            log.Info($"[RareExchange] BREAKDOWN {player.Name} (0x{player.Guid.Full:X8}, account {player.Account?.AccountName ?? "?"}): {ZoneRare.TierName(tier)} {name} (0x{guid:X8}) -> {filings} Filings, fee {fee}. Record was: {record}");
            Audit(player, $"[RARE] {player.Name} broke down the {name} ({ZoneRare.TierName(tier)}, 0x{guid:X8}) into {filings} Sunforged Filings.");
            Say(player, npc, npc != null
                ? $"It is done. Your {name} is now {filings} Sunforged Filings."
                : $"You smash the {name} into {filings} Sunforged Filings.");
        }

        // ---------------------------------------------------------------- smelt

        private static void OfferSmelt(Player player, WorldObject npc)
        {
            var perIngot = ServerConfig.rare_filings_per_ingot.Value;
            var have = player.GetNumInventoryItemsOfWCID(FilingsWcid);
            var ingots = IngotsFrom(have, perIngot);
            if (perIngot > 0)
                ingots = (int)Math.Min(ingots, 1000 / perIngot);   // the Filings used stay within one stack, so they can always be given back
            if (ingots < 1)
            {
                Say(player, npc, perIngot > 0 ? $"An Ingot takes {perIngot} Sunforged Filings. You have {have}." : "I can't smelt today.");
                return;
            }
            if (player.IsTrading)
            {
                Say(player, npc, "Finish your trade first.");
                return;
            }
            var perFee = Math.Max(0, ServerConfig.rare_smelt_fee.Value);
            if (perFee > 0)
                ingots = (int)Math.Min(ingots, Math.Max(0, ForgeService.Funds(player) / perFee));   // smelt what the player can pay for
            if (ingots < 1)
            {
                Say(player, npc, CheckFee(player, perFee));
                return;
            }
            if (player.GetFreeInventorySlots() < 1)
            {
                Say(player, npc, NoRoom);
                return;
            }
            var fee = TotalFee(perFee, ingots);
            var feeRefusal = CheckFee(player, fee);
            if (feeRefusal != null)
            {
                Say(player, npc, feeRefusal);
                return;
            }

            var use = (int)(ingots * perIngot);
            var price = fee > 0 ? $" for {fee:N0} pyreals" : "";
            var question = $"Smelt {use} Sunforged Filings into {ingots} Sunforged Ingot{(ingots == 1 ? "" : "s")}{price}?";

            Ask(player, npc, question, "smelt", () =>
            {
                if (player.GetNumInventoryItemsOfWCID(FilingsWcid) < use || player.IsTrading || CheckFee(player, fee) != null || player.GetFreeInventorySlots() < 1)
                {
                    Say(player, npc, "Nothing was done: your Filings, your trade or your pyreals changed. Hand me the Filings again.");
                    return;
                }
                // an overburdened player cannot take the Ingot or the Filings back: check both fit before anything is consumed
                var probe = MakeStack(IngotWcid, ingots);
                var fits = probe != null && player.CanAddToInventory(probe);
                probe?.Destroy();
                if (!fits)
                {
                    Say(player, npc, "Nothing was done: you cannot carry the Ingots. Lighten your pack first.");
                    return;
                }
                if (!ForgeService.ChargeFee(player, fee, "RareSmelt"))
                {
                    Say(player, npc, "Nothing was done: you could not pay the fee.");
                    return;
                }
                if (!player.TryConsumeFromInventoryWithNetworking(FilingsWcid, use))
                {
                    RefundFee(player, fee, "RareSmelt");
                    Say(player, npc, "Nothing was done: I could not take the Filings.");
                    return;
                }
                if (!GiveStack(player, IngotWcid, ingots))
                {
                    // give the Filings back: a full pack must cost nothing
                    var back = GiveStack(player, FilingsWcid, use);
                    RefundFee(player, fee, "RareSmelt");
                    log.Warn($"[RareExchange] {player.Name}: no room for {ingots} Ingots; {use} Filings {(back ? "returned" : "NOT returned - check by hand")}, fee returned");
                    Say(player, npc, back ? "Nothing was done: make room in your pack first." : "Something went wrong. Please tell an admin.");
                    return;
                }
                player.SavePlayerToDatabase();   // the reduced Filings stack and the fee persist with the Ingot
                log.Info($"[RareExchange] SMELT {player.Name} (0x{player.Guid.Full:X8}): {use} Filings -> {ingots} Ingots, fee {fee}");
                Say(player, npc, $"It is done: {ingots} Sunforged Ingot{(ingots == 1 ? "" : "s")}.");
            });
        }

        // ---------------------------------------------------------------- redeem

        private static long CommissionFee(ZoneRareTier tier) => Math.Max(0, tier == ZoneRareTier.Ascendant
            ? ServerConfig.rare_commission_fee_ascendant.Value : ServerConfig.rare_commission_fee_pristine.Value);

        /// <summary>The tier a commission is made at: the redeemer's own tier - the highest enabled zone tier they qualify for,
        /// the same tier their rare drops count from. 0 = none (below tier 11 or no enabled zone).</summary>
        private static int RedeemTier(Player player) => ZoneRare.OwnTier(TierHitGate.PlayerTier(player), ZoneControlManager.EnabledZoneTiers);

        private static void OfferRedeem(Player player, WorldObject npc, WorldObject commission)
        {
            var slot = (CommissionSlot)(commission.GetProperty(PropertyInt.ZcRareCommissionSlot) ?? 0);
            var rareTier = (ZoneRareTier)(commission.GetProperty(PropertyInt.ZcRareCommissionTier) ?? 0);
            var slotName = SlotName(slot);
            if (slotName == null || (rareTier != ZoneRareTier.Pristine && rareTier != ZoneRareTier.Ascendant))
            {
                log.Warn($"[RareExchange] {player.Name} handed {commission.Name} (wcid {commission.WeenieClassId}) with slot {(int)slot} / tier {(int)rareTier}: not a valid commission");
                Say(player, npc, "I can't read this commission. Please tell an admin.");
                return;
            }

            var tier = RedeemTier(player);
            if (tier < ZoneRare.MinTier)
            {
                Say(player, npc, $"I make these only for those who hunt tier {ZoneRare.MinTier} or higher. Give the commission to someone who does, or come back when you can.");
                return;
            }

            var fee = CommissionFee(rareTier);
            var refusal = CheckInPack(player, commission) ?? CheckFee(player, fee) ?? (player.GetFreeInventorySlots() < 1 ? NoRoom : null);
            if (refusal != null)
            {
                Say(player, npc, refusal);
                return;
            }

            var word = ZoneRare.TierName(rareTier);
            var ascendantNote = rareTier == ZoneRareTier.Ascendant
                ? $" It is made at tier {ZoneRare.AscendantTier(tier, ServerConfig.zc_rare_ascendant_tier_bonus.Value)} and wielded with the requirements of tier {tier}."
                : "";
            var price = fee > 0 ? $" for {fee:N0} pyreals" : "";
            var question = $"Redeem your {commission.Name}{price}?\n\nYou get a {word} {slotName} for tier {tier}.{ascendantNote} Its properties are chosen at random, each at its maximum.\n\nThe commission is used up.";
            var commissionGuid = commission.Guid.Full;
            var quotedItemTier = rareTier == ZoneRareTier.Ascendant ? ZoneRare.AscendantTier(tier, ServerConfig.zc_rare_ascendant_tier_bonus.Value) : tier;

            Ask(player, npc, question, "commission", () =>
            {
                var c = player.FindObject(commissionGuid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems);
                var why = c == null ? "the commission is gone." : RedeemTier(player) != tier ? "your tier changed." : (rareTier == ZoneRareTier.Ascendant ? ZoneRare.AscendantTier(tier, ServerConfig.zc_rare_ascendant_tier_bonus.Value) : tier) != quotedItemTier ? "the tier of the item changed." : CheckInPack(player, c) ?? CheckFee(player, fee) ?? (player.GetFreeInventorySlots() < 1 ? NoRoom : null);
                if (why != null)
                {
                    Say(player, npc, $"Nothing was done: {why}");
                    return;
                }
                ExecuteRedeem(player, npc, c, slot, rareTier, tier, fee);
            });
        }

        private static void ExecuteRedeem(Player player, WorldObject npc, WorldObject commission, CommissionSlot slot, ZoneRareTier rareTier, int tier, long fee)
        {
            var one = CountsFor(slot);
            if (one == null)
            {
                Say(player, npc, "I can't read this commission. Please tell an admin.");
                return;
            }

            // the rare is made in memory first; the fee, the commission and the rare then change in one run
            Minted minted;
            try
            {
                var slayer = IsWeaponSlot(slot) ? ZoneSlayerPool.PickForTier(tier, ACE.Common.ThreadSafeRandom.Next(0.0f, 1.0f)) : null;
                minted = Mint(player, rareTier, one, tier, slayer, "Commissioned by");
            }
            catch (Exception ex)
            {
                log.Error($"[RareExchange] {player.Name}: minting a {rareTier} {slot} at tier {tier} threw: {ex}");
                minted = new Minted { Error = "an error" };
            }

            if (minted.Item == null)
            {
                log.Error($"[RareExchange] {player.Name}: could not make a {rareTier} {slot} at tier {tier}: {minted.Error}; nothing charged, commission kept");
                Say(player, npc, "The forge failed me. Nothing was used. Please tell an admin.");
                return;
            }

            var wo = minted.Item;
            var commissionName = commission.Name;
            var commissionWcid = commission.WeenieClassId;

            if (!ForgeService.ChargeFee(player, fee, "RareCommission"))
            {
                wo.Destroy();
                Say(player, npc, "Nothing was done: you could not pay the fee.");
                return;
            }

            if (!player.CanAddToInventory(wo))
            {
                wo.Destroy();
                RefundFee(player, fee, "RareCommission");
                Say(player, npc, "Nothing was done: you cannot carry it. Make room first.");
                return;
            }

            // written before anything changes, so a stop mid-way still leaves a record to settle by hand
            log.Info($"[RareExchange] COMMISSION START {player.Name} (0x{player.Guid.Full:X8}): {commissionName} (0x{commission.Guid.Full:X8}) -> {wo.NameWithMaterial} (0x{wo.Guid.Full:X8}), fee {fee}");

            // the commission goes first (durable before done): a stop after this costs the player, never duplicates
            if (!player.TryConsumeFromInventoryWithNetworking(commission, 1))
            {
                wo.Destroy();
                RefundFee(player, fee, "RareCommission");
                log.Error($"[RareExchange] {player.Name}: could not use up {commissionName}; fee returned, nothing made");
                Say(player, npc, "Something went wrong. Please tell an admin.");
                return;
            }

            if (!commission.IsDestroyed)
                commission.SaveBiotaToDatabase();   // a stack that is left keeps its new count

            if (!player.TryCreateInInventoryWithNetworking(wo))
            {
                wo.Destroy();
                var back = GiveStack(player, commissionWcid, 1);
                if (back)
                    RefundFee(player, fee, "RareCommission");
                log.Error($"[RareExchange] {player.Name}: no room for the new rare; commission {(back ? "given back, fee returned" : "NOT given back - OWED BY HAND with the fee")}");
                Say(player, npc, back ? "Nothing was done: make room in your pack first." : "Something went wrong. Please tell an admin.");
                return;
            }

            player.SavePlayerToDatabase();   // the fee and the used-up commission go to the database with the new rare
            var word = ZoneRare.TierName(rareTier);
            log.Info($"[RareExchange] COMMISSION {player.Name} (0x{player.Guid.Full:X8}, account {player.Account?.AccountName ?? "?"}): {commissionName} -> {word} {wo.NameWithMaterial} (0x{wo.Guid.Full:X8}, wcid {wo.WeenieClassId}), "
                + $"item tier {minted.ItemTier}, gate tier {minted.GateTier}, {minted.ProfileNote}, slayer {wo.SlayerCreatureType?.ToString() ?? "none"}, fee {fee}. Record: {wo.GetProperty(PropertyString.ZcModifiers)}");
            Audit(player, $"[RARE] {player.Name} redeemed {commissionName} for the {wo.NameWithMaterial} ({word}, tier {minted.ItemTier}, 0x{wo.Guid.Full:X8}).");
            Say(player, npc, $"It is done. Wear your {wo.NameWithMaterial} well.");
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Opens a Yes / No popup under the forge's one-popup-per-character lock and runs <paramref name="onYes"/> on Yes.</summary>
        private static void Ask(Player player, WorldObject npc, string question, string what, Action onYes)
        {
            if (!ForgeService.TryLock(player.Guid.Full, PopupSeconds, DateTime.UtcNow))
            {
                Say(player, npc, "Answer the popup you already have open first.");
                return;
            }

            var sent = player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (yes, timedOut) =>
            {
                try
                {
                    if (!yes || timedOut)
                    {
                        Say(player, npc, npc != null ? "As you wish. Nothing was done." : "Nothing was done.");
                        return;
                    }
                    if (!ServerConfig.rare_exchange_enabled.Value)
                    {
                        Say(player, npc, npc != null ? "My forge is banked for now. Nothing was done." : "The Sunforge is closed for now. Nothing was done.");
                        return;
                    }
                    onYes();
                }
                catch (Exception ex)
                {
                    log.Error($"[RareExchange] {player.Name}: {what} failed: {ex}");
                    Say(player, npc, "Something went wrong. Please tell an admin.");
                }
                finally
                {
                    ForgeService.Unlock(player.Guid.Full);
                }
            }), question, PopupSeconds);

            if (!sent)
            {
                ForgeService.Unlock(player.Guid.Full);
                Say(player, npc, "Answer the popup you already have open first.");
            }
        }

        /// <summary>One new stack of <paramref name="count"/> of <paramref name="wcid"/>, not placed. Null when it cannot be made.</summary>
        private static WorldObject MakeStack(uint wcid, int count)
        {
            var wo = WorldObjectFactory.CreateNewWorldObject(wcid);
            if (wo == null)
            {
                log.Error($"[RareExchange] weenie {wcid} is missing from the world database - import the rare exchange SQL");
                return null;
            }
            if (count > (wo.MaxStackSize ?? 1))
            {
                wo.Destroy();
                log.Error($"[RareExchange] {count} of {wcid} is more than one stack");
                return null;
            }
            wo.SetStackSize(count);
            return wo;
        }

        /// <summary>Creates one stack of <paramref name="count"/> of <paramref name="wcid"/> in the player's pack. False (and
        /// nothing created) when it does not fit.</summary>
        private static bool GiveStack(Player player, uint wcid, int count)
        {
            if (count <= 0)
                return true;
            var wo = WorldObjectFactory.CreateNewWorldObject(wcid);
            if (wo == null)
            {
                log.Error($"[RareExchange] weenie {wcid} is missing from the world database - import the rare exchange SQL");
                return false;
            }
            var maxStack = wo.MaxStackSize ?? 1;
            if (count > maxStack)
            {
                wo.Destroy();
                log.Error($"[RareExchange] {count} of {wcid} is more than one stack ({maxStack})");
                return false;
            }
            wo.SetStackSize(count);
            if (player.TryCreateInInventoryWithNetworking(wo))
                return true;
            wo.Destroy();
            return false;
        }

        private static void Audit(Player player, string text)
        {
            try { PlayerManager.BroadcastToAuditChannel(player, text); }
            catch (Exception ex) { log.Error($"[RareExchange] audit line failed: {ex}"); }
        }

        private static void Say(Player player, WorldObject npc, string text)
        {
            if (npc != null)
                player.Session.Network.EnqueueSend(new GameEventTell(npc, text, player, ChatMessageType.Tell));
            else
                player.Session.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.System));
        }
    }
}
