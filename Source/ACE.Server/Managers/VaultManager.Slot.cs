using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

using Biota = ACE.Database.Models.Shard.Biota;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The storage slot (owner 2026-12-12: "the last pack slot, should show a pack in that slot. But when clicked on, it either: A. Opens
    /// the storage plugin, or B. Opens the storage in a loot window ... We are just using this 9th bag slot as the conduit to getting to
    /// our new system" - "No more opening on the ground ever").
    ///
    /// From login every client is told of one more pack slot than the server counts (Player.ClientContainerCapacity), and of a pack named
    /// "Storage" in it. Only the client believes in that pack: it is never in Player.Inventory, takes no real pack slot and holds nothing.
    /// - With the storage plugin, a click on it also opens the plugin's window ([[VSO]]): the client asks the server about the mana of
    ///   whatever is clicked (QueryItemMana), which is how the click is seen here.
    /// - With or without it, the client lists the player's strongboxes as icons, sent as the pack's contents (Personal ones first). A double-click on
    ///   one is a Use: its items are sent and the client shows them in its loot window, with nothing on the ground. The window's close
    ///   button is a second Use. Items are dragged with the normal handlers, which find the strongbox through Player.OpenStrongbox.
    ///
    /// What the retail client needs for that (measured 12-12): a strongbox it lists has no container (else it counts as carried), and a
    /// use radius larger than any distance (the client closes a loot window whose object is out of reach, and it has no place at all).
    ///
    /// Thwargle's AC:Unreal client (read in v180, 12-13) lists no container inside a pack, and opens a loot window only for one that stands
    /// in the world. Its Lua storage plugin says so ("hello plain"), and from then on (StorageSlot.Plain) that client is told of plain
    /// items as the strongbox icons, with guids of their own, and of an opened strongbox as an unseen chest at the player's feet.
    /// </summary>
    public static partial class VaultManager
    {
        public const uint SlotWcid = 777730006;

        /// <summary>One strongbox icon in the slot. A free first strongbox nobody opened yet has no row: it is made, with this guid, on
        /// its first open.</summary>
        internal sealed class SlotBox
        {
            public Container Shown;    // only the client knows it; it wears the strongbox's guid (not for a Plain client)
            public uint Guid;          // the strongbox's
            public PageKind Kind;
            public int Number;
            public bool IsNew;
        }

        /// <summary>What a player's client was told about its storage slot (Player.StorageSlot).</summary>
        public sealed class StorageSlot
        {
            internal readonly Container Icon;
            /// <summary>In the order shown. Replaced as a whole on the world queue, so any thread may read it.</summary>
            internal volatile SlotBox[] Boxes = Array.Empty<SlotBox>();
            internal int Reads;        // the newest list read wins
            internal double NextRefresh;   // under the slot's lock: at most one list in 0.5 s, the last one asked for always comes
            internal bool RefreshTimer;
            internal uint NewBoundGuid, NewAccountGuid;
            internal PendingLook Look;   // /storage copy look: the picture the next double-clicked strongbox gets
            internal double ToldAt;      // OnExamine
            internal double QuietUntil;
            internal uint QuietAbout;
            internal uint HeldItem;      // OverStorageWindow
            internal double HeldUntil;
            internal volatile bool Plain;   // see the top of this file
            private readonly ConcurrentDictionary<uint, uint> plainIcons = new();

            internal StorageSlot(Container icon) { Icon = icon; }

            /// <summary>By the strongbox's guid or its icon's.</summary>
            internal SlotBox Find(uint guid) => Boxes.FirstOrDefault(b => b.Guid == guid || b.Shown.Guid.Full == guid);

            /// <summary>The guid the client knows a strongbox's icon by.</summary>
            internal uint IconOf(uint guid) => Plain ? plainIcons.GetOrAdd(guid, _ => GuidManager.NewDynamicGuid().Full) : guid;
        }

        /// <summary>Asked once, before the client is told about the character: does this login get the slot?</summary>
        public static bool SlotAvailable(Player player)
        {
            if (!ServerConfig.vault_enabled.Value || player.IsOlthoiPlayer || player.Account == null)
                return false;
            if (DatabaseManager.World.GetCachedWeenie(SlotWcid)?.WeenieType == WeenieType.Container && DatabaseManager.World.GetCachedWeenie(VaultPageWcid) != null)
                return true;
            log.Warn($"[VAULT] weenie {SlotWcid} or {VaultPageWcid} is missing - no storage slot for {player.Name}");
            return false;
        }

        /// <summary>Login, after the character's own packs were sent: the slot, then its strongboxes.</summary>
        public static void SendSlot(Player player)
        {
            if (!player.HasStorageSlot || player.StorageSlot != null)
                return;
            if (WorldObjectFactory.CreateNewWorldObject(SlotWcid) is not Container icon)
                return;
            icon.ContainerId = player.Guid.Full;
            icon.PlacementPosition = PlaceAfterPacks(player);
            icon.ItemCapacity = SlotSize;
            player.StorageSlot = new StorageSlot(icon) { Plain = player.PlainStorageSlot };
            player.Session.Network.EnqueueSend(
                new GameMessageCreateObject(icon),
                new GameEventItemServerSaysContainId(player.Session, icon, player),
                new GameEventViewContents(player.Session, icon.Guid, Array.Empty<ObjectGuid>()));
            RefreshSlot(player);
        }

        /// <summary>The squares the client draws in the slot: 21 rows of 6, more than the strongboxes an account may hold - the retail client
        /// hides whatever does not fit. Above 127 it hides nothing, but draws as many squares as the pack shown before had (measured 12-12).
        /// Told once, at login: a pack updated later jumps to the top of the column.</summary>
        private static byte SlotSize => MaxPages <= 126 ? (byte)126 : (byte)255;

        /// <summary>The place below the player's own packs.</summary>
        private static int PlaceAfterPacks(Player player) => (player.ContainerCapacity ?? 0) - player.GetFreeContainerSlots();

        /// <summary>The client was just told of a pack that came to the player or was moved: the slot goes back below all of them (owner
        /// 12-12: "lock to always be bottom"). The client would leave it above a pack dropped on the last place.</summary>
        public static void KeepSlotLast(Player player, WorldObject moved, Container container)
        {
            var slot = player.StorageSlot;
            if (slot == null || container != player || !moved.UseBackpackSlot)
                return;
            slot.Icon.PlacementPosition = PlaceAfterPacks(player);
            player.Session.Network.EnqueueSend(new GameEventItemServerSaysContainId(player.Session, slot.Icon, player));
        }

        /// <summary>Strongboxes added, renamed, reordered, sorted or given a look: the plugin and the slot show it.</summary>
        private static void ListChanged(Player player)
        {
            WireChangedAll(player);
            RefreshSlot(player);
        }

        /// <summary>Sends the slot's strongbox icons again (only what changed). With the plugin too (owner 12-13: "sometimes they may want to
        /// use the storage without the use of the plugin").</summary>
        private static void RefreshSlot(Player player)
        {
            var slot = player?.StorageSlot;
            if (slot == null || player.Account == null)
                return;
            lock (slot)
            {
                if (slot.RefreshTimer)
                    return;
                var wait = slot.NextRefresh - Time.GetUnixTime();
                if (wait > 0)
                {
                    slot.RefreshTimer = true;
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(Math.Min(wait, 1));
                    chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
                    {
                        lock (slot)
                        {
                            slot.RefreshTimer = false;
                            slot.NextRefresh = 0;
                        }
                        if (!Gone(player))
                            RefreshSlot(player);
                    });
                    chain.EnqueueChain();
                    return;
                }
                slot.NextRefresh = Time.GetUnixTime() + 0.5;
            }
            var read = Interlocked.Increment(ref slot.Reads);
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e)
                {
                    log.Error($"[VAULT] strongbox list for {player.Name}'s storage slot failed: {e}");
                    // the slot keeps what it shows; at login that is nothing, so it is read again
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(10);
                    chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
                    {
                        if (read == Volatile.Read(ref slot.Reads) && !Gone(player))
                            RefreshSlot(player);
                    });
                    chain.EnqueueChain();
                    return;
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => ShowBoxes(player, slot, read, pages)));
            });
        }

        private static void ShowBoxes(Player player, StorageSlot slot, int read, List<PageRow> pages)
        {
            if (read != Volatile.Read(ref slot.Reads) || Gone(player))
                return;
            var messages = new List<OutboundGameMessage>();
            var boxes = new List<SlotBox>();
            var madePlain = false;
            foreach (var kind in new[] { PageKind.Attuned, PageKind.Account })
            {
                var mine = pages.Where(p => p.Attuned == (kind == PageKind.Attuned)).OrderBy(ListOrder).ThenBy(p => p.Number).ToList();
                // what its text tells the player to type: its name, unless another strongbox has the same one
                string Called(PageRow p)
                {
                    var label = LabelOf(p);
                    return string.IsNullOrEmpty(label) || pages.Count(o => string.Equals(LabelOf(o), label, StringComparison.OrdinalIgnoreCase)) > 1
                        ? PageName(p.Attuned, p.Number, null) : label.Contains(' ') ? $"\"{label}\"" : label;
                }
                foreach (var p in mine)
                {
                    VaultPage loaded;
                    lock (Sync)
                        Instances.TryGetValue(p.Id, out loaded);   // a name or look just given may not be in the database yet
                    boxes.Add(Box(p.Id, kind, p.Number, false, Called(p), loaded != null ? loaded.GetProperty(PropertyString.VaultPageRule) : p.Rule,
                        loaded != null ? PageName(loaded) : PageName(p.Attuned, p.Number, p.Label),
                        loaded != null ? LookOf(loaded) : LookOf(p)));
                }
                if (mine.Count == 0 && CheckTotal(player.Account.AccountId, out _))   // at the account's limit it can never be made
                {
                    // the free first one, made when it is first opened - with the guid the client was told
                    ref var guid = ref (kind == PageKind.Attuned ? ref slot.NewBoundGuid : ref slot.NewAccountGuid);
                    if (guid == 0)
                        guid = GuidManager.NewDynamicGuid().Full;
                    boxes.Add(Box(guid, kind, 1, true, PageName(kind == PageKind.Attuned, 1, null), null, PageName(kind == PageKind.Attuned, 1, null), new BoxLook(StyleOf(null).Icon)));
                }
            }
            foreach (var old in slot.Boxes)
                if (boxes.All(b => b.Shown.Guid.Full != old.Shown.Guid.Full))
                    messages.Add(new GameMessageDeleteObject(old.Shown));
            slot.Boxes = boxes.ToArray();
            messages.Add(new GameEventViewContents(player.Session, slot.Icon.Guid, boxes.Select(b => b.Shown.Guid).ToList()));
            slot.QuietUntil = Time.GetUnixTime() + 5;
            player.Session.Network.EnqueueSend(messages.ToArray());
            if (madePlain && WireSubscribed(player))
                WireAsk(player, (boxes[0].Kind == PageKind.Attuned, boxes[0].Number));   // any one: the list of strongboxes, with these icons, comes with it

            SlotBox Box(uint guid, PageKind kind, int number, bool isNew, string called, string rule, string name, BoxLook look)
            {
                var iconGuid = slot.IconOf(guid);
                var shown = slot.Boxes.FirstOrDefault(b => b.Shown.Guid.Full == iconGuid)?.Shown;
                var known = shown != null;
                if (!known)
                {
                    shown = new Container(DatabaseManager.World.GetCachedWeenie(VaultPageWcid), new ObjectGuid(iconGuid))
                    {
                        // 255 = "no limit" to the retail client: it reads the size as a signed byte, -1 = none, and 128-254 as negative = "completely
                        // full" whatever is inside (12-13, 250 refused every drag). The server keeps the real limit (VaultPage.PageItems)
                        ItemCapacity = 255,
                        ContainerCapacity = 0,
                        UseRadius = 1000000f,   // it has no place: the client must never find it too far away
                        EncumbranceVal = 0
                    };
                    if (iconGuid != guid)
                    {
                        madePlain = true;
                        shown.ItemCapacity = 0;
                        shown.ItemType = ItemType.Misc;
                        shown.Biota.WeenieType = WeenieType.Generic;   // else it is flagged openable (UpdateObjectDescriptionFlags)
                    }
                }
                // read when the player examines it, so a new name is in it at once
                shown.LongDesc = "Double-click to open it. Drag items into or out of its window.\n\n"
                    + $"To rename it, type /storage rename {called} \"new name\".\n"
                    + $"To move it in the list, type /storage move {called} followed by a place (1 = first).\n"
                    + "To change its picture, examine any item, type /storage copy look, then double-click this strongbox."
                    + (kind == PageKind.Attuned ? "" : string.IsNullOrEmpty(rule)
                        ? $"\nTo choose what /storage sort puts in it, type for example /storage rule {called} t16 bows."
                        : $"\n\n/storage sort puts in it: {rule}");
                // an open strongbox gets its new name or look when it closes (Retire): the client closes the window of one that is updated
                if (!known || ((shown.Name != name || !look.IsOn(shown)) && player.OpenStrongbox?.Guid.Full != guid))
                {
                    shown.Name = name;
                    look.PutOn(shown);
                    messages.Add(known ? new GameMessageUpdateObject(shown) : new GameMessageCreateObject(shown));
                }
                return new SlotBox { Shown = shown, Guid = guid, Kind = kind, Number = number, IsNew = isNew };
            }
        }

        /// <summary>The name its player gave it, from the copy in memory first (a name just given may not be in the database yet).</summary>
        private static string LabelOf(PageRow p)
        {
            VaultPage loaded;
            lock (Sync)
                Instances.TryGetValue(p.Id, out loaded);
            return loaded != null ? loaded.GetProperty(PropertyString.VaultPageLabel) : p.Label;
        }

        // ---- what the client asks about the slot -----------------------------------------------------------------------------

        /// <summary>Player.HandleActionQueryItemMana: the slot was clicked. True = the guid is the slot.</summary>
        public static bool OnSelect(Player player, uint guid)
        {
            var slot = player.StorageSlot;
            if (slot == null || guid != slot.Icon.Guid.Full)
                return false;
            if (WireSubscribed(player))
                OpenStorage(player, packClicked: true);
            return true;
        }

        /// <summary>Player.HandleActionUseItem: the slot (the hand button, a quick slot) or a strongbox in it. True = handled, the use is
        /// answered from here - always, or the client stays busy until a relog.</summary>
        public static bool OnUse(Player player, uint guid)
        {
            var slot = player.StorageSlot;
            if (slot == null)
                return false;
            if (guid == slot.Icon.Guid.Full)
            {
                OpenStorage(player);
                player.SendUseDoneEvent();
                return true;
            }
            var box = slot.Find(guid);
            if (box == null && player.OpenStrongbox?.Guid.Full != guid)
                return false;
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => UseBox(player, box, guid)));
            return true;
        }

        /// <summary>The pack an item is asked into. A double-click on loot (a corpse, a chest, the open strongbox, the ground) asks for the
        /// pack on screen in the AC:Unreal client, always at its first place. With the storage slot on screen it goes into the player's own
        /// packs then, the main pack first. The same for an item of the open strongbox and a pack of the player's that is full (owner 12-14).</summary>
        public static uint LootPack(Player player, uint itemGuid, uint containerGuid, ref int placement)
        {
            var slot = player.StorageSlot;
            if (slot == null)
                return containerGuid;
            WorldObject item;
            if (containerGuid == slot.Icon.Guid.Full)
            {
                if (placement != 0)
                    return containerGuid;
                item = player.FindObject(itemGuid, Player.SearchLocations.LocationsICanMove, out _, out var owner, out _);
                if (item == null || owner == player)   // one of the player's own, dragged there: OnDrag tells what to do
                    return containerGuid;
            }
            else
            {
                if (player.OpenStrongbox is not VaultPage page || !page.Inventory.TryGetValue(new ObjectGuid(itemGuid), out item))
                    return containerGuid;
                if (!IsFullPack(player, containerGuid))
                    return containerGuid;
                placement = 0;   // its place was one in the full pack
            }
            if (item.UseBackpackSlot ? player.GetFreeContainerSlots() > 0 : player.GetFreeInventorySlots(false) > 0)
                return player.Guid.Full;
            var side = item.UseBackpackSlot ? null : player.Inventory.Values.OfType<Container>().OrderBy(c => c.PlacementPosition ?? 0).FirstOrDefault(c => c.GetFreeInventorySlots(false) > 0
                && !(player.IsTrading && player.ItemsInTradeWindow.Contains(c.Guid)));
            return side?.Guid.Full ?? containerGuid;   // no room: OnDrag says so
        }

        private static bool IsFullPack(Player player, uint guid) =>
            (guid == player.Guid.Full ? player : player.Inventory.GetValueOrDefault(new ObjectGuid(guid)) as Container)?.GetFreeInventorySlots(false) <= 0;

        /// <summary>Player.HandleActionPutItemInContainer, before anything is looked up. True = not a move of an item: the slot and its
        /// strongboxes stay where they are, and the slot itself holds nothing.
        /// The caller tells the client that its item stays.</summary>
        public static bool OnDrag(Player player, uint itemGuid, uint containerGuid, int placement)
        {
            var slot = player.StorageSlot;
            if (slot == null)
                return false;
            if (TellInStorage(player, itemGuid, slotOnly: true))
                return true;
            if (containerGuid == slot.Icon.Guid.Full)
            {
                var own = player.FindObject(itemGuid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out _) != null;
                player.SendTransientError(own || placement != 0 ? "Double-click a strongbox, then drag items into its window" : "Your packs are full");
                return true;
            }
            // LootPack found no other pack. Said before the item leaves the strongbox: put back, it would come first in it
            if (player.OpenStrongbox is VaultPage page && page.Inventory.ContainsKey(new ObjectGuid(itemGuid)) && IsFullPack(player, containerGuid))
            {
                player.SendTransientError("Your packs are full");
                return true;
            }
            var target = slot.Find(containerGuid);
            if (target != null && player.OpenStrongbox?.Guid.Full != containerGuid)
            {
                player.SendTransientError($"Double-click {target.Shown.Name}, then drag items into its window");
                return true;
            }
            return false;
        }

        /// <summary>An item dragged from the game's own inventory onto the storage plugin's window is let go over whatever lies under that
        /// window too: the ground, an NPC, another pack. So the plugin says which item is over its window (/storage wire hold), and the
        /// game's own move of it is not done: the plugin asks for the right one. True = the client was told that its item stays.</summary>
        public static bool OverStorageWindow(Player player, uint itemGuid)
        {
            if (!IsHeld(player, itemGuid))
                return false;
            player.Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(player.Session, itemGuid));
            return true;
        }

        /// <summary>The same for the trade window, which wants an answer of its own.</summary>
        public static bool IsHeld(Player player, uint itemGuid) =>
            player.StorageSlot is StorageSlot slot && itemGuid != 0 && slot.HeldItem == itemGuid && Time.GetUnixTime() <= slot.HeldUntil;

        private static void EndHold(Player player)
        {
            if (player.StorageSlot is StorageSlot slot)
                slot.HeldItem = 0;
        }

        /// <summary>The slot or one of its strongboxes, for an appraisal (Player.HandleActionIdentifyObject); null for anything else.</summary>
        public static WorldObject SlotObject(Player player, uint guid)
        {
            var slot = player.StorageSlot;
            if (slot == null)
                return null;
            return guid == slot.Icon.Guid.Full ? slot.Icon : slot.Find(guid)?.Shown;
        }

        /// <summary>The player examines one of the strongboxes. The retail client closes the text after a second unless that strongbox is open:
        /// the icon is in no pack it knows. (Told that it is in one, the client keeps the text but no longer opens the strongbox, 12-14.) So
        /// the text goes to chat too. Decal plugins ask as well: about each strongbox the player clicks, and about several once the list was sent
        /// again (after a sort, one each 0.6 s: owner 12-14, "spam while sorting"). So it comes once in 10 minutes - it is nearly the same for
        /// every strongbox - and not just after the list.</summary>
        public static void OnExamine(Player player, WorldObject shown)
        {
            var slot = player.StorageSlot;
            if (slot == null || slot.Plain || shown == slot.Icon || player.OpenStrongbox?.Guid.Full == shown.Guid.Full)
                return;
            var now = Time.GetUnixTime();
            if (now < slot.QuietUntil)
            {
                if (slot.QuietAbout != shown.Guid.Full)
                    slot.QuietUntil = Math.Max(slot.QuietUntil, now + 3);   // until it has been through all of them
                slot.QuietAbout = shown.Guid.Full;
                return;
            }
            if (now - slot.ToldAt < 600)
                return;
            slot.ToldAt = now;
            Say(player, $"{shown.Name}: {shown.LongDesc.Replace("\n\n", "\n")}");
        }

        /// <summary>An item to be used, given or dropped that is not the player's: in the open strongbox, or the slot itself. The player is
        /// told. True = it was one of those.</summary>
        public static bool TellInStorage(Player player, uint guid, bool slotOnly = false)
        {
            if (SlotObject(player, guid) is WorldObject shown)
            {
                player.SendTransientError($"{shown.Name} stays in your storage slot");
                return true;
            }
            var page = player.OpenStrongbox;
            if (slotOnly || page == null || !page.Inventory.TryGetValue(new ObjectGuid(guid), out var item))
                return false;
            player.SendTransientError($"{item.Name} is in {page.Name} - drag it into your own pack first");
            return true;
        }

        // ---- a strongbox in the loot window ----------------------------------------------------------------------------------

        /// <summary>Why a strongbox may not be open right now, or null.</summary>
        private static string WhyNotOpen(Player player) =>
            !ServerConfig.vault_enabled.Value ? "Storage is closed right now." : WhyNoDirectMove(player) ?? (player.CombatMode != CombatMode.NonCombat ? "Go to peace mode first - strongboxes stay closed during combat." : null);

        private static void UseBox(Player player, SlotBox box, uint guid)
        {
            if (Gone(player))
                return;
            // the loot window's close button sends the same Use again. Not so a Plain client, whose icons have other guids: its double-click
            // shows the next part, or opens the strongbox again (OpenBox closes it first)
            if (player.OpenStrongbox is VaultPage shown && shown.Guid.Full == guid)
            {
                ClosePage(shown, player);
                player.SendUseDoneEvent();
                return;
            }
            if (box != null && TakeLook(player) is PendingLook picked)
            {
                ChangeLook(player, box.Kind, box.Number, page => SetLook(page, picked.Look), page => $"{PageName(page)} now has {picked.What}.");
                player.SendUseDoneEvent();
                return;
            }
            if (box != null && player.OpenStrongbox is VaultPage parts && parts.Chest != null && parts.Guid.Full == box.Guid && parts.Inventory.Count > PartItems)
            {
                var last = parts.Inventory.Count - PartItems;   // the last part is the last 120, not what is left and then the first ones again
                parts.ShownFrom = parts.ShownFrom >= last ? 0 : Math.Min(parts.ShownFrom + PartItems, last);
                ShowPart(parts, tell: true);
                player.SendUseDoneEvent();
                return;
            }
            var why = box == null ? "Your strongboxes changed - try it again." : null;
            if (why != null || !CanUseVault(player, out why) || (why = WhyNotOpen(player)) != null)
            {
                Say(player, why);
                player.SendUseDoneEvent();
                return;
            }
            var accountId = player.Account.AccountId;
            var now = Time.GetUnixTime();
            lock (Sync)
            {
                if (OpenByAccount.TryGetValue(accountId, out var open) && open.PendingViewer == player && open.Guid.Full == box.Guid)
                    why = "";   // already on its way: that open answers
                else if (LastOpenByAccount.TryGetValue(accountId, out var last) && now - last < 0.25)
                    why = "One strongbox at a time - a moment.";
                else
                    LastOpenByAccount[accountId] = now;
            }
            if (why != null)
            {
                if (why.Length > 0)
                    Say(player, why);
                player.SendUseDoneEvent();
                return;
            }
            LookupPage(player, box.Kind, box.Number, failed: () => player.SendUseDoneEvent(),
                then: (pageId, biota) => OpenBox(player, box, accountId, pageId, biota));
        }

        private static void OpenBox(Player player, SlotBox box, uint accountId, uint? pageId, Biota biota)
        {
            if (Gone(player))
                return;
            var opening = false;
            try
            {
                // a sort or a plugin move that began while the strongbox was looked up: it moves items with no word to an open window
                bool moving;
                VaultPage previous;
                lock (Sync)
                {
                    moving = WireMoving.Contains(accountId);
                    OpenByAccount.TryGetValue(accountId, out previous);
                }
                if (moving || IsSorting(accountId))
                {
                    Say(player, "Your strongboxes are busy - try again in a moment.");
                    return;
                }
                if (OpenElsewhere(player, previous, out var other))
                {
                    Say(player, other);
                    return;
                }
                if (previous != null)
                    ClosePage(previous, player);   // one open strongbox per account

                var page = ResolvePage(player, box.Kind, accountId, box.Number, pageId, biota, newGuid: box.IsNew ? box.Guid : 0);
                if (page == null)
                    return;   // told why
                if (page.Guid.Full != box.Guid)
                {
                    // the free first strongbox was made another way meanwhile: the slot still showed the one never made
                    lock (Sync)
                        KeepLoadedLocked(page);
                    RefreshSlot(player);
                    Say(player, "Your strongboxes changed - double-click it again.");
                    return;
                }
                page.Name = PageName(page);
                page.IconId = LookOf(page).Icon;
                page.PendingViewer = player;
                lock (Sync)
                {
                    OpenByAccount[accountId] = page;
                    ClosedAt.Remove(page.Biota.Id);
                }
                opening = true;
                if (box.IsNew)
                    RefreshSlot(player);
                if (page.InventoryLoaded)
                {
                    ShowBox(page);
                    return;
                }
                // its items are on their way (OnPageLoaded shows it); never a client left waiting for an answer that does not come
                var chain = new ActionChain();
                chain.AddDelaySeconds(30);
                chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
                {
                    if (page.PendingViewer != player || page.InventoryLoaded)
                        return;
                    log.Error($"[VAULT] page 0x{page.Biota.Id:X8} of {player.Name} did not load its items in 30 s");
                    if (!Gone(player))
                        Say(player, $"{page.Name} took too long to load - try it again.");
                    ClosePage(page, null);
                    ForgetUnloaded(page);
                });
                chain.EnqueueChain();
            }
            finally
            {
                if (!opening)
                    player.SendUseDoneEvent();
            }
        }

        /// <summary>The strongbox's items are loaded: its window opens (OpenBox, OnPageLoaded).</summary>
        private static void ShowBox(VaultPage page)
        {
            var player = page.PendingViewer;
            if (player == null || page.IsOpen)
                return;
            var why = Gone(player) || player.CurrentLandblock == null ? "" : WhyNotOpen(player);
            if (why != null)
            {
                if (why.Length > 0)
                    Say(player, why);
                ClosePage(page, null);   // -> Retire answers the use
                return;
            }

            // a chest the player still has open closes (as Container.ActOnUse does)
            if (player.LastOpenedContainerId != ObjectGuid.Invalid
                && player.CurrentLandblock.GetObject(player.LastOpenedContainerId) is Container chest && chest.IsOpen && chest.Viewer == player.Guid.Full)
                chest.Close(player);

            page.PendingViewer = null;
            page.IsOpen = true;
            page.Viewer = player.Guid.Full;
            page.ShownTo = player;
            page.ShownFrom = 0;
            player.OpenStrongbox = page;

            var messages = new List<OutboundGameMessage>();
            var plain = player.StorageSlot?.Plain == true;
            var opened = ++page.Opened;
            if (plain)
                messages.Add(new GameMessageCreateObject(page.Chest = InTheWorld(page, player)));
            foreach (var item in page.Inventory.Values)
                messages.Add(new GameMessageCreateObject(item));
            if (!plain)
                messages.Add(new GameEventViewContents(player.Session, page));
            messages.Add(new GameEventUseDone(player.Session));
            player.Session.Network.EnqueueSend(messages.ToArray());
            if (plain)
            {
                // Its window opens only if the chest is there first, and what is sent together leaves UIQueue (the contents) before
                // SmartboxQueue (the chest)
                var chain = new ActionChain();
                chain.AddDelaySeconds(0.15);
                chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
                {
                    if (page.Opened == opened)
                        ShowPart(page, tell: page.Inventory.Count > PartItems);
                });
                chain.EnqueueChain();
            }

            log.Info($"[VAULT] {player.Name} opened {(page.IsAttunedPage ? "attuned" : $"account {page.VaultAccount}")} page {page.VaultPageNumber} (0x{page.Biota.Id:X8}), {page.Inventory.Count} item(s)");
            WatchBox(page, player, opened, player.LastTeleportTime);
        }

        /// <summary>The loot window of a Plain client ends at 120 squares, in the order it is told of the items (read in v181, 12-14).</summary>
        public const int PartItems = 120;

        /// <summary>For a Plain client: what its loot window shows of the open strongbox. All items are named, those from ShownFrom on first.</summary>
        internal static void ShowPart(VaultPage page, bool tell = false)
        {
            var player = page.ShownTo;
            if (page.Chest == null || !page.IsOpen || Gone(player))
                return;
            var items = page.Inventory.Values.OrderBy(i => i.PlacementPosition ?? 0).Select(i => i.Guid).ToList();
            page.ShownFrom = Math.Clamp(page.ShownFrom, 0, Math.Max(0, items.Count - PartItems));
            player.Session.Network.EnqueueSend(new GameEventViewContents(player.Session, page.Guid, items.Skip(page.ShownFrom).Concat(items.Take(page.ShownFrom)).ToList()));
            if (tell)
                Say(player, $"{page.Name}: items {page.ShownFrom + 1} to {Math.Min(page.ShownFrom + PartItems, items.Count)} of {items.Count}. "
                    + (page.ShownFrom + PartItems < items.Count ? "Double-click the strongbox again for the next ones." : "That is the end - double-click the strongbox again for the first ones."));
        }

        /// <summary>The place in the strongbox for a place in the loot window (ShowPart).</summary>
        public static int PlaceInBox(Player player, uint containerGuid, int placement)
        {
            if (player.OpenStrongbox is not VaultPage page || page.Guid.Full != containerGuid || page.ShownFrom <= 0 || placement < 0)
                return placement;
            var place = page.ShownFrom + placement;
            return place <= page.Inventory.Count ? place : place % Math.Max(1, page.Inventory.Count);   // items were taken out of the last part: the first ones follow in it
        }

        /// <summary>For a Plain client: the open strongbox as a chest at the player's feet, that nobody can see or click. The client is told to
        /// forget it when the strongbox closes (Retire).</summary>
        private static Container InTheWorld(VaultPage page, Player player)
        {
            var chest = new Container(DatabaseManager.World.GetCachedWeenie(VaultPageWcid), page.Guid)
            {
                Name = page.Name,
                Location = new Position(player.Location),
                ItemCapacity = 255,
                ContainerCapacity = 0,
                UseRadius = 1000000f,   // the player walks away from it: never too far
                Stuck = true,
                UiHidden = true,
                RadarBehavior = RadarBehavior.ShowNever
            };
            chest.SetProperty(PropertyInt.PhysicsState, (int)(PhysicsState.Ethereal | PhysicsState.IgnoreCollisions | PhysicsState.NoDraw | PhysicsState.Hidden));
            LookOf(page).PutOn(chest);
            return chest;
        }

        /// <summary>An open strongbox stays open until its player closes it or opens another - through a portal too, but not into combat, a
        /// player fight or death, and not past a logout.</summary>
        private static void WatchBox(VaultPage page, Player player, int opened, DateTime lastTeleport)
        {
            var chain = new ActionChain();
            chain.AddDelaySeconds(1);
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
            {
                if (page.Opened != opened || page.ShownTo != player || !page.IsOpen)
                    return;
                if (Gone(player))
                {
                    ClosePage(page, null);
                    return;
                }
                string why = null;
                if (!ServerConfig.vault_enabled.Value)
                    why = "storage is closed right now";
                else if (player.IsDead || player.suicideInProgress)
                    why = "you are dying";
                else if (player.PKTimerActive)
                    why = "you are in a fight with another player";
                else if (player.CombatMode != CombatMode.NonCombat)
                    why = "you went into combat mode";
                else if (page.Chest != null && (player.Teleporting || player.LastTeleportTime != lastTeleport))
                    why = "you went through a portal";   // that client closes its window by itself, and tells nobody
                if (why == null)
                {
                    if (page.Chest != null && page.Chest.Location.Cell != player.Location.Cell)
                    {
                        // it stays with the player: that client forgets what is out of sight for 25 s, and closes the window with it
                        page.Chest.Location = new Position(player.Location);
                        player.Session.Network.EnqueueSend(new GameMessageUpdatePosition(page.Chest));
                    }
                    WatchBox(page, player, opened, lastTeleport);
                    return;
                }
                ClosePage(page, player);
                Say(player, $"{page.Name} closed ({why}).");
            });
            chain.EnqueueChain();
        }

        /// <summary>The client closed the loot window, or opened something else (Player.HandleActionNoLongerViewingContents).</summary>
        public static void OnWindowClosed(Player player, uint guid)
        {
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
            {
                if (player.OpenStrongbox is VaultPage page && page.Guid.Full == guid)
                    ClosePage(page, player);
            }));
        }
    }
}
