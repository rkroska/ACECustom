using System.Collections.Generic;
using System.Linq;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// Bags of Vengeance stack (owner 2026-12-12), like the other salvage bags, with ONE species per stack: a bag's species
    /// (GearEssenceHuntCreatureType) and the name that shows it live on the item, so
    ///   - every bag is made, or loaded from the database, as a stack of <see cref="VengeanceMaxStack"/> with the current
    ///     use text (<see cref="MakeVengeanceStackable"/>, from WorldObjectFactory). The ones already in packs were saved with
    ///     a limit of 1 and the old text; no world SQL import is needed for either;
    ///   - a merge only joins the same species (<see cref="VengeanceStacksMatch"/>), since it keeps the target's: a loot or
    ///     ground pickup the client aims at a stack by wcid alone goes to a carried stack of the same species
    ///     (<see cref="FindVengeanceStackFor"/>), else into a pack as a stack of its own; any other merge is refused;
    ///   - the client is shown one item number per species (<see cref="ClientWcid"/>), so it and plugins such as VTank don't
    ///     try to put two species together in the first place;
    ///   - a split copies the species and name (<see cref="CopyVengeanceSpecies"/>): the new stack is made from the weenie,
    ///     which names none. Every split that copies an item bounty's terms copies these too;
    ///   - a reward never tops up a carried stack (Player.GetCarriedStacksWithRoom): a bag made from the weenie names no species.
    /// Using a bag takes one off the stack (TryConsumeFromInventoryWithNetworking(essence, 1)).
    /// </summary>
    public static partial class GearEssences
    {
        /// <summary>The stack limit of a Bag of Vengeance: the same as every other salvage bag.</summary>
        public const int VengeanceMaxStack = 100;

        /// <summary>The bag's use text (owner 2026-12-12). Plain ASCII: the client shows it.</summary>
        public const string VengeanceUseText = "Use on a tier 11 or higher zone weapon in your pack to make it a slayer of the kind of monster that "
            + "is imprinted on this bag. A weapon that already has a slayer will be overwritten with the slayer on this bag.";

        /// <summary>
        /// What the client is shown as a Bag of Vengeance's wcid: this plus the bag's species, so 78783001 to 78783999. The
        /// block is reserved in docs/WCID_ALLOCATION_7878.md; these numbers only go to clients, no weenie has one.
        /// </summary>
        public const uint VengeanceClientWcidBase = 78783000;

        /// <summary>The highest species that gets a client wcid of its own. Every CreatureType is below 1,000.</summary>
        public const int VengeanceClientMaxSpecies = 999;

        /// <summary>True for a Bag of Vengeance item.</summary>
        public static bool IsVengeanceBag(WorldObject wo) => wo != null && wo.WeenieClassId == HuntWcid;

        /// <summary>True for the Bag of Vengeance weenie, or a biota made from it, when its class is a stack (CraftTool).</summary>
        public static bool StacksAsVengeance(IWeenie weenie)
            => weenie != null && weenie.WeenieClassId == HuntWcid && weenie.WeenieType == WeenieType.CraftTool;

        /// <summary>A new Bag of Vengeance (WorldObjectFactory), as a stack with the current use text.</summary>
        public static WorldObject NewVengeanceBag(Weenie weenie, ObjectGuid guid) => MakeVengeanceStackable(new CraftTool(weenie, guid));

        /// <summary>A Bag of Vengeance loaded from the database, its saved limit of 1 and old use text replaced.</summary>
        public static WorldObject NewVengeanceBag(Biota biota) => MakeVengeanceStackable(new CraftTool(biota));

        /// <summary>
        /// Raises a Bag of Vengeance's stack limit to <see cref="VengeanceMaxStack"/> and gives it the current use text.
        /// Anything else is left as it is. Returns <paramref name="wo"/>.
        /// </summary>
        public static WorldObject MakeVengeanceStackable(WorldObject wo)
        {
            if (!IsVengeanceBag(wo) || !(wo is Stackable))
                return wo;
            if ((wo.MaxStackSize ?? 1) < VengeanceMaxStack)
                wo.MaxStackSize = (ushort)VengeanceMaxStack;
            if (wo.GetProperty(PropertyString.Use) != VengeanceUseText)
                wo.SetProperty(PropertyString.Use, VengeanceUseText);
            return wo;
        }

        /// <summary>
        /// May <paramref name="source"/> join <paramref name="target"/>'s stack? Anything that isn't a Bag of Vengeance is not
        /// this rule's business (true); nothing joins a missing stack (false). A bag only joins a bag of the same species and
        /// name. Pure, tested.
        /// </summary>
        public static bool VengeanceStacksMatch(WorldObject source, WorldObject target)
        {
            if (source == null || target == null)
                return false;
            var sourceIs = IsVengeanceBag(source);
            var targetIs = IsVengeanceBag(target);
            if (!sourceIs && !targetIs)
                return true;
            if (!sourceIs || !targetIs)
                return false;
            return source.GetProperty(PropertyInt.GearEssenceHuntCreatureType) == target.GetProperty(PropertyInt.GearEssenceHuntCreatureType)
                && string.Equals(source.Name, target.Name, System.StringComparison.Ordinal);
        }

        /// <summary>
        /// The wcid the client is shown for <paramref name="wo"/>: its own, except that a Bag of Vengeance gets one per
        /// species. Why (2026-12-24): the Unreal client's auto-stack picks which two stacks go together by wcid alone (its
        /// source, v188), and VTank players report errors stacking these bags too. With one wcid for every bag, auto-stack
        /// kept trying to put different species together, and each try was refused. Nothing changes on the server: it knows
        /// the bag by WeenieClassId as before, and the client messages that act on an item carry its guid, not this number.
        /// It is worked out as the bag is sent and never saved, so the bags already out there get it too. A bag that names no
        /// species keeps its own wcid. Tested.
        /// </summary>
        public static uint ClientWcid(WorldObject wo)
        {
            if (!IsVengeanceBag(wo))
                return wo.WeenieClassId;

            var species = wo.GetProperty(PropertyInt.GearEssenceHuntCreatureType) ?? 0;
            return species >= 1 && species <= VengeanceClientMaxSpecies ? VengeanceClientWcidBase + (uint)species : wo.WeenieClassId;
        }

        /// <summary>
        /// Gives a stack split off a Bag of Vengeance that bag's species and name, and the stack limit. Nothing happens for
        /// anything else.
        /// </summary>
        public static void CopyVengeanceSpecies(WorldObject from, WorldObject to)
        {
            if (from == null || to == null || ReferenceEquals(from, to) || !IsVengeanceBag(from) || !IsVengeanceBag(to))
                return;

            var species = from.GetProperty(PropertyInt.GearEssenceHuntCreatureType);
            if (species.HasValue)
                to.SetProperty(PropertyInt.GearEssenceHuntCreatureType, species.Value);
            else
                to.RemoveProperty(PropertyInt.GearEssenceHuntCreatureType);
            to.Name = from.Name;
            MakeVengeanceStackable(to);
        }

        /// <summary>
        /// A stack of Bags of Vengeance <paramref name="player"/> carries that can take <paramref name="amount"/> more of
        /// <paramref name="bag"/>, leaving out a stack offered in a trade, on its own or in a side pack that is. Null when none can.
        /// </summary>
        public static WorldObject FindVengeanceStackFor(Player player, WorldObject bag, int amount)
        {
            if (player == null || !IsVengeanceBag(bag))
                return null;

            return PickVengeanceStackFor(player.GetInventoryItemsOfWCID(bag.WeenieClassId), bag, amount,
                stack => player.IsTrading && (player.ItemsInTradeWindow.Contains(stack.Guid)
                    || (stack.Container != null && player.ItemsInTradeWindow.Contains(stack.Container.Guid))));
        }

        /// <summary>
        /// The first of <paramref name="carried"/> that can take <paramref name="amount"/> more of <paramref name="bag"/>: a
        /// Stackable of the same species with room for all of them, not the bag itself, not destroyed, and not
        /// <paramref name="offered"/> in a trade. Null when none can, and for an amount below 1. Pure, tested.
        /// </summary>
        internal static WorldObject PickVengeanceStackFor(IEnumerable<WorldObject> carried, WorldObject bag, int amount, System.Func<WorldObject, bool> offered)
        {
            if (carried == null || amount < 1 || !IsVengeanceBag(bag))
                return null;

            return carried.FirstOrDefault(stack => stack != null && !ReferenceEquals(stack, bag) && !stack.IsDestroyed && stack is Stackable
                && VengeanceStacksMatch(bag, stack)
                && (stack.StackSize ?? 1) + amount <= (stack.MaxStackSize ?? 1)
                && (offered == null || !offered(stack)));
        }
    }
}
