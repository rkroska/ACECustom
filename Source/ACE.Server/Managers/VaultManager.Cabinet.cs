using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

using Biota = ACE.Database.Models.Shard.Biota;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The summoned Vault as a chest (owner 2026-12-09: "Why not have the Vault ... just open directly to our chests we pick from?" - "Most
    /// likely Vault with Strongbox list. But lets build out both."). vault_summon_style:
    ///   0 = the Vault creature; using it sets the Quartermaster's Ledger down beside the player (as before).
    ///   1 = the Vault IS the Ledger: double-click it and its window lists the strongboxes; take one to open that strongbox.
    ///   2 = every strongbox is a side pack of the Vault: double-click it, click a pack, its items show. The strongboxes' items load in the
    ///       background (each strongbox reads its own items from the database when made) and each pack fills as its items arrive - the
    ///       retail client asks for nothing when a pack is clicked (TEST 12-09 /storageprobe), so nothing waits for a click.
    /// The chest is a VaultCabinet; retail shows it because the player opened it himself.
    /// </summary>
    public static partial class VaultManager
    {
        public static int SummonStyle => (int)Math.Clamp(ServerConfig.vault_summon_style.Value, 0, 2);

        /// <summary>vault_summon_style 2: the Vault that holds an account's strongboxes as side packs right now.</summary>
        private static readonly Dictionary<uint, VaultCabinet> BoxesHeldBy = new();

        /// <summary>The Vault chest's opens still waiting for their database answer, and since when (a double-click spam makes one).
        /// A query that failed never answers: after 15 s the next double-click tries again.</summary>
        private static readonly Dictionary<uint, double> CabinetOpening = new();

        /// <summary>True while a Vault holds the account's strongboxes as side packs (nothing else may open them then).</summary>
        private static bool CabinetHoldsBoxes(uint accountId, out string name)
        {
            VaultCabinet cabinet;
            lock (Sync)
                BoxesHeldBy.TryGetValue(accountId, out cabinet);
            name = cabinet?.Name;
            return cabinet != null && !cabinet.IsDestroyed && cabinet.Inventory.Values.Any(i => i is VaultPage);
        }

        /// <summary>The player's own summoned Vault chest within vault_butler_range, or null.</summary>
        private static VaultCabinet NearCabinet(Player player)
        {
            WorldObject summoned;
            lock (Sync)
                SummonByPlayer.TryGetValue(player.Guid.Full, out summoned);
            if (summoned is VaultCabinet cabinet && !cabinet.IsDestroyed && cabinet.Location != null && player.Location != null
                && cabinet.Location.Variation == player.Location.Variation && cabinet.Location.DistanceTo(player.Location) <= ServerConfig.vault_butler_range.Value)
                return cabinet;
            return null;
        }

        /// <summary>Summon (vault_summon_style 1 / 2): the Vault chest where the Vault creature would stand, private, not opened - the player
        /// double-clicks it (retail shows only a chest the player opened himself).</summary>
        private static void SummonCabinet(Player player)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(IndexWcid);
            if (weenie == null)
            {
                log.Error($"[VAULT] weenie {IndexWcid} is missing - no Vault chest");
                Say(player, "Storage is not set up on this server yet.");
                return;
            }
            var packs = SummonStyle == 2;
            var cabinet = new VaultCabinet(weenie, GuidManager.NewDynamicGuid()) { OwnerGuid = player.Guid.Full, PacksMode = packs };

            // the Vault's own look (its weenie, as the creature wears it)
            var vault = DatabaseManager.World.GetCachedWeenie(VaultWcid);
            foreach (var look in new[] { PropertyDataId.Setup, PropertyDataId.MotionTable, PropertyDataId.SoundTable, PropertyDataId.Icon })
                if (vault?.PropertiesDID != null && vault.PropertiesDID.TryGetValue(look, out var id))
                    cabinet.SetProperty(look, id);
            cabinet.UseRadius = 3f;
            cabinet.Name = $"{player.Name}'s Vault";
            if (packs)
            {
                cabinet.ItemCapacity = 0;   // only packs: the item row shows the clicked strongbox
                cabinet.ContainerCapacity = (byte)Math.Clamp(ServerConfig.vault_max_pages.Value, 1, 255);
            }

            // where the Vault creature stands: 2.5 m ahead, its face (the model's +X) turned to the player (Summon, TEST 11-14)
            var spot = player.Location.InFrontOf(2.5f, true);
            var q = Quaternion.Normalize(new Quaternion(0, 0, spot.RotationZ, spot.RotationW) * Quaternion.CreateFromYawPitchRoll(0, 0, MathF.PI / 2));
            spot = new Position(spot.LandblockId.Raw, spot.PositionX, spot.PositionY, spot.PositionZ, 0f, 0f, q.Z, q.W, false, spot.Variation);
            spot.LandblockId = new LandblockId(spot.GetCell(), spot.Variation);
            cabinet.Location = spot;
            MakePrivate(cabinet, player);
            if (!cabinet.EnterWorld())
            {
                Say(player, "Your Vault cannot reach you here.");
                PrivateTo.TryRemove(cabinet.Guid.Full, out _);
                cabinet.Destroy();
                return;
            }
            ResendEthereal(cabinet);

            lock (Sync)
            {
                SummonByPlayer[player.Guid.Full] = cabinet;
                SummonedBy[cabinet.Guid.Full] = player.Guid.Full;
            }
            log.Info($"[VAULT] {player.Name} summoned their Vault chest 0x{cabinet.Guid.Full:X8} ({(packs ? "strongboxes as packs" : "strongbox list")})");
            Say(player, $"Your Vault is here. Double-click it {(packs ? "- each strongbox is a pack inside it" : "to see your strongboxes")}; it stays until you walk away.");
            WatchSummon(player, cabinet);
        }

        /// <summary>VaultCabinet.ActOnUse (<paramref name="byUse"/>: retail shows it at once) and a Ledger asked for near it (the server
        /// opens it: retail shows it at the next double-click): fill it with what the account has now, then open it.</summary>
        public static void OpenCabinet(Player player, VaultCabinet cabinet, bool byUse = false)
        {
            if (!CanUseVault(player, out var why))
            {
                Say(player, why);
                return;
            }
            var accountId = player.Account.AccountId;
            lock (Sync)
            {
                if (OpenByAccount.TryGetValue(accountId, out var open) && open.Viewer != 0 && open.Viewer != player.Guid.Full)
                {
                    Say(player, $"Your storage is open on {PlayerManager.GetOnlinePlayer(open.Viewer)?.Name ?? "another character"}. Close it there first.");
                    return;
                }
                if (BoxesHeldBy.TryGetValue(accountId, out var other) && other != cabinet && !other.IsDestroyed && other.Inventory.Values.Any(i => i is VaultPage))
                {
                    Say(player, $"Your strongboxes are in {other.Name}. Close it first.");
                    return;
                }
                var now = Time.GetUnixTime();
                if (CabinetOpening.TryGetValue(cabinet.Guid.Full, out var since) && now - since < 15)
                    return;   // already on its way
                CabinetOpening[cabinet.Guid.Full] = now;
            }
            if (cabinet.IsOpen)
            {
                lock (Sync)
                    CabinetOpening.Remove(cabinet.Guid.Full);
                if (cabinet.Viewer == player.Guid.Full)
                    ShowCabinetAgain(cabinet, player);
                return;
            }

            Query(player, (pages, items) =>
            {
                if (!cabinet.PacksMode)
                {
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => FillCabinetList(player, cabinet, pages, items, byUse)));
                    return;
                }
                // the strongboxes not in memory: their rows, on a worker thread
                var missing = new List<uint>();
                lock (Sync)
                    missing.AddRange(pages.Where(p => !Instances.ContainsKey(p.Id)).Select(p => p.Id));
                Task.Run(() =>
                {
                    var rows = new Dictionary<uint, Biota>();
                    foreach (var id in missing)
                    {
                        try
                        {
                            var biota = DatabaseManager.Shard.BaseDatabase.GetBiota(id);
                            if (biota != null)
                                rows[id] = biota;
                        }
                        catch (Exception e)
                        {
                            log.Error($"[VAULT] strongbox 0x{id:X8} of {player.Name} could not be read: {e}");
                        }
                    }
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => FillCabinetPacks(player, cabinet, pages, items, rows, byUse)));
                });
            }, needButler: true);
        }

        /// <summary>Takes what the cabinet held last time out (tokens are thrown away; strongboxes go back to the stores).</summary>
        private static void EmptyCabinet(VaultCabinet cabinet)
        {
            foreach (var wo in cabinet.Inventory.Values.ToList())
            {
                cabinet.TryRemoveFromInventory(wo.Guid);
                if (wo is VaultPage page)
                {
                    page.Viewer = 0;
                    Retire(page);   // saved, resting nowhere
                }
                else if (!wo.IsDestroyed)
                    wo.Destroy();
            }
            lock (Sync)
                foreach (var k in BoxesHeldBy.Where(kv => kv.Value == cabinet).Select(kv => kv.Key).ToList())
                    BoxesHeldBy.Remove(k);
        }

        /// <summary>The player's open strongbox and Ledger close first: one storage window at a time.</summary>
        private static bool CloseOthers(Player player, uint accountId)
        {
            VaultPage openPage;
            lock (Sync)
                OpenByAccount.TryGetValue(accountId, out openPage);
            if (openPage != null)
            {
                if (openPage.Viewer != 0 && openPage.Viewer != player.Guid.Full)
                {
                    Say(player, "Your storage was opened on another character.");
                    return false;
                }
                ClosePage(openPage, player);
            }
            VaultIndex ledger;
            lock (Sync)
                OpenIndexByPlayer.TryGetValue(player.Guid.Full, out ledger);
            if (ledger != null && ledger is not VaultCabinet)
                CloseIndex(player);
            return true;
        }

        /// <summary>vault_summon_style 1: the Ledger's tokens go in the Vault itself; taking one opens that strongbox (OnTokenTaken).</summary>
        private static void FillCabinetList(Player player, VaultCabinet cabinet, List<PageRow> pages, List<ItemRow> items, bool byUse)
        {
            lock (Sync)
                CabinetOpening.Remove(cabinet.Guid.Full);
            if (cabinet.IsDestroyed || player.Session == null || player.CurrentLandblock == null || cabinet.IsOpen)
                return;
            if (!CloseOthers(player, player.Account.AccountId))
                return;

            EmptyCabinet(cabinet);
            if (!AddTokens(cabinet, player, pages, items))
                return;
            lock (Sync)
                OpenIndexByPlayer[player.Guid.Full] = cabinet;   // OnTokenTaken finds its tokens here
            OpenCabinetFor(cabinet, player);
            cabinet.ClientShown = byUse || WireSubscribed(player);
            Say(player, $"Your storage: {pages.Count(p => !p.Attuned)} strongbox(es), {items.Count(i => !i.Page.Attuned)} item(s). Take a strongbox from your Vault to open it."
                + (byUse || WireSubscribed(player) ? "" : " If no window opened, double-click your Vault."));
        }

        /// <summary>vault_summon_style 2: every strongbox of the account (and this character's Bound ones) goes in as a side pack, in the
        /// Ledger's order; the free first strongbox is made when there is none. Packs whose items are still loading fill when they arrive
        /// (OnPageLoaded -> SendCabinetPack).</summary>
        private static void FillCabinetPacks(Player player, VaultCabinet cabinet, List<PageRow> pages, List<ItemRow> items, Dictionary<uint, Biota> rows, bool byUse)
        {
            lock (Sync)
                CabinetOpening.Remove(cabinet.Guid.Full);
            if (cabinet.IsDestroyed || player.Session == null || player.CurrentLandblock == null || cabinet.IsOpen)
                return;
            var accountId = player.Account.AccountId;
            // checked again now: a sort or a plugin move may have started while the strongboxes were read
            bool moving;
            lock (Sync)
                moving = WireMoving.Contains(accountId);
            if (IsSorting(accountId) || moving)
            {
                Say(player, "Your strongboxes are busy - double-click your Vault again in a moment.");
                return;
            }
            if (!CloseOthers(player, accountId))
                return;
            EmptyCabinet(cabinet);
            try
            {
                FillPacks(player, cabinet, accountId, pages, items, rows, byUse);
            }
            catch (Exception e)
            {
                log.Error($"[VAULT] {player.Name}'s Vault chest 0x{cabinet.Guid.Full:X8} could not be filled: {e}");
                if (cabinet.IsOpen)
                    cabinet.FinishClose(player);   // -> OnCabinetClosed: every strongbox back to the stores
                else
                    EmptyCabinet(cabinet);
                Say(player, "Your Vault could not be opened - try it again.");
            }
        }

        private static void FillPacks(Player player, VaultCabinet cabinet, uint accountId, List<PageRow> pages, List<ItemRow> items, Dictionary<uint, Biota> rows, bool byUse)
        {

            var boxes = new List<VaultPage>();
            foreach (var kind in new[] { PageKind.Attuned, PageKind.Account })
            {
                var mine = pages.Where(p => p.Attuned == (kind == PageKind.Attuned)).OrderBy(p => LedgerOrder(p)).ThenBy(p => p.Number).ToList();
                foreach (var p in mine)
                {
                    var page = ResolvePage(player, kind, accountId, p.Number, p.Id, rows.GetValueOrDefault(p.Id));
                    if (page != null)
                        boxes.Add(page);
                }
                if (kind == PageKind.Account && mine.Count == 0)
                {
                    var first = ResolvePage(player, kind, accountId, 1, null, null);   // the free first strongbox (NewPageAllowed)
                    if (first != null)
                        boxes.Add(first);
                }
            }

            // room for every strongbox (Bound ones count too); past the pack bar's 255 the rest stay in the stores
            cabinet.ContainerCapacity = (byte)Math.Clamp(boxes.Count, 1, 255);
            lock (Sync)
                BoxesHeldBy[accountId] = cabinet;   // from the first pack on: nothing else opens them meanwhile

            var slot = 0;
            var inside = new HashSet<uint>();
            foreach (var page in boxes)
            {
                if (page.CurrentLandblock != null)
                    page.CurrentLandblock.RemoveWorldObject(page.Guid, false);
                PrivateTo.TryRemove(page.Guid.Full, out _);
                page.Location = null;
                page.Name = PageName(page);
                page.IconId = StyleIcon(page);
                page.Viewer = player.Guid.Full;   // attuned items may go in a Bound pack (VaultPage.AcceptsAttunedFrom)
                page.LastActivity = Time.GetUnixTime();
                if (!cabinet.TryAddToInventory(page, slot, false, false))
                {
                    log.Warn($"[VAULT] {player.Name}'s Vault took only {slot} strongbox(es) of {boxes.Count}");
                    page.Viewer = 0;
                    Retire(page);
                    continue;
                }
                slot++;
                inside.Add(page.Biota.Id);
                lock (Sync)
                    ClosedAt.Remove(page.Biota.Id);   // kept in memory while it is a pack (SweepClosedPages skips packs)
            }

            OpenCabinetFor(cabinet, player);
            cabinet.ClientShown = byUse || WireSubscribed(player);
            var loading = boxes.Count(b => !b.InventoryLoaded);
            log.Info($"[VAULT] {player.Name} opened their Vault chest 0x{cabinet.Guid.Full:X8}: {slot} strongbox pack(s), {loading} still loading");
            var left = boxes.Count - slot;
            Say(player, $"Your Vault: {slot} strongbox(es), {items.Count(i => inside.Contains(i.Page.Id))} item(s). Click a strongbox to see what is in it."
                + (left > 0 ? $" {left} more strongbox(es) did not fit - close the Vault and use /storage for them." : "")
                + (byUse || WireSubscribed(player) ? "" : " If no window opened, double-click your Vault."));
        }

        /// <summary>Opens the cabinet for its player (a chest the player still has open closes first, as Container.ActOnUse does).</summary>
        private static void OpenCabinetFor(VaultCabinet cabinet, Player player)
        {
            if (player.LastOpenedContainerId != ObjectGuid.Invalid && player.LastOpenedContainerId != cabinet.Guid
                && player.CurrentLandblock?.GetObject(player.LastOpenedContainerId) is Container other && other.IsOpen && other.Viewer == player.Guid.Full)
                other.Close(player);
            cabinet.Open(player);   // Container.SendInventory: the packs, every item already loaded, a contents list per pack
        }

        /// <summary>A strongbox pack's items arrived from the database after the Vault opened: send them and the pack's contents list.</summary>
        private static void SendCabinetPack(VaultCabinet cabinet, VaultPage page)
        {
            if (!cabinet.IsOpen || page.Container != cabinet)
                return;
            var viewer = PlayerManager.GetOnlinePlayer(cabinet.Viewer);
            if (viewer?.Session == null)
                return;
            var messages = new List<OutboundGameMessage>();
            foreach (var item in page.Inventory.Values)
                messages.Add(new GameMessageCreateObject(item));
            messages.Add(new GameEventViewContents(viewer.Session, page));
            viewer.Session.Network.EnqueueSend(messages.ToArray());
        }

        /// <summary>Everything again: its player's first double-click on a Vault the server opened (retail shows it now), or a Ledger
        /// asked for while it is open.</summary>
        public static void ShowCabinetAgain(VaultCabinet cabinet, Player player)
        {
            if (player.Session == null)
                return;
            if (!cabinet.PacksMode)
            {
                ShowAgain(cabinet, player);
                return;
            }
            player.LastOpenedContainerId = cabinet.Guid;
            var messages = new List<OutboundGameMessage> { new GameEventViewContents(player.Session, cabinet) };
            foreach (var page in cabinet.Inventory.Values.OfType<VaultPage>())
            {
                messages.Add(new GameMessageCreateObject(page));
                foreach (var item in page.Inventory.Values)
                    messages.Add(new GameMessageCreateObject(item));
                messages.Add(new GameEventViewContents(player.Session, page));
            }
            player.Session.Network.EnqueueSend(messages.ToArray());
        }

        /// <summary>VaultIndex.FinishClose on the Vault chest (the client's close, a token taken, the summon going): it stays, empty - its
        /// strongboxes go back to the stores, its tokens are thrown away.</summary>
        private static void OnCabinetClosed(VaultCabinet cabinet)
        {
            lock (Sync)
            {
                CabinetOpening.Remove(cabinet.Guid.Full);
                foreach (var k in OpenIndexByPlayer.Where(kv => kv.Value == cabinet).Select(kv => kv.Key).ToList())
                    OpenIndexByPlayer.Remove(k);
            }
            var packs = cabinet.Inventory.Values.Count(i => i is VaultPage);
            EmptyCabinet(cabinet);
            if (packs > 0)
                log.Info($"[VAULT] Vault chest 0x{cabinet.Guid.Full:X8} closed: {packs} strongbox(es) put away");
        }

        /// <summary>VaultCabinet.Destroy (landblock unload, shutdown): emptied first, the strongboxes saved and back in the stores.</summary>
        public static void ReleaseCabinet(VaultCabinet cabinet)
        {
            PrivateTo.TryRemove(cabinet.Guid.Full, out _);   // its guid is handed out again after Destroy
            try
            {
                OnCabinetClosed(cabinet);
            }
            catch (Exception e)
            {
                // never left inside a destroyed Vault (their own saves are skipped while in one): out, then put away one by one
                log.Error($"[VAULT] Vault chest 0x{cabinet.Guid.Full:X8} could not be emptied the normal way: {e}");
                foreach (var page in cabinet.Inventory.Values.OfType<VaultPage>().ToList())
                {
                    try
                    {
                        cabinet.TryRemoveFromInventory(page.Guid);
                        page.Viewer = 0;
                        Retire(page);
                    }
                    catch (Exception e2)
                    {
                        log.Error($"[VAULT] strongbox 0x{page.Biota.Id:X8} could not be put away: {e2}");
                        try
                        {
                            if (page.Container == cabinet || page.ContainerId == cabinet.Guid.Full)
                            {
                                // never tied to a destroyed Vault (its guid is handed out again): cleared as TryRemoveFromInventory
                                // does, and back on the sweep's list so its changes are written (SweepClosedPages -> SaveChangedItems)
                                page.OwnerId = null;
                                page.ContainerId = null;
                                page.Container = null;
                                page.PlacementPosition = null;
                                lock (Sync)
                                    ClosedAt[page.Biota.Id] = Time.GetUnixTime();
                            }
                        }
                        catch (Exception e3)
                        {
                            log.Error($"[VAULT] strongbox 0x{page.Biota.Id:X8} could not be cut loose from the Vault: {e3}");
                        }
                    }
                }
                lock (Sync)
                    foreach (var k in BoxesHeldBy.Where(kv => kv.Value == cabinet).Select(kv => kv.Key).ToList())
                        BoxesHeldBy.Remove(k);
            }
        }

        /// <summary>Dismiss: the Vault chest goes - closed and emptied first.</summary>
        private static void PutCabinetAway(VaultCabinet cabinet, Player player)
        {
            if (cabinet.IsOpen)
                cabinet.FinishClose(player?.Session != null ? player : null);   // -> OnCabinetClosed
            else
                OnCabinetClosed(cabinet);
            PrivateTo.TryRemove(cabinet.Guid.Full, out _);
        }
    }
}
