using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Network;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The storage plugin's wire (owner 11-15 overnight: "a full GUI and plugin for Account Vault" in AC:Unreal - see everything and
    /// search it, move items in / out, manage boxes, buy packs; browse anywhere, moves only near the Vault). "/storage wire &lt;verb&gt;"
    /// in; "[[VS...]]" machine lines out (the client plugin eats every line that starts "[[VS"). Long lines go out as
    /// "[[VS+]]seq/i/n|piece" (600 chars a piece, the Zone Control measure). APPEND-ONLY: new fields go at the END of a row, new
    /// keys anywhere; a plugin ignores what it does not know. Names never contain | ~ ; = (sanitized to spaces).
    ///
    ///   [[VSS]]v=1|near=0/1|anywhere=0/1|range=10|max=50|items=100|total=N|sorting=0/1|open=a~3|coin=1|mmd=1|admin=0/1
    ///   [[VSB]]boxes=kind~number~label~style~order~count~category~icon;...|gen=N   (kind a = strongbox, b = Bound; the Ledger's order)
    ///   [[VSI]]box=kind~number|items=guid~name~stack~tier~itemtype~icon~overlay~underlay~uieffects~category~attuned;...|gen=N
    ///   gen = when the read was taken (rises per read): a plugin keeps the newest per box and drops an older line that arrives late
    ///   (an "all" goes out one box per 0.1 s - a box read after a move can overtake it).
    ///   [[VSL]]looks=key~name~icon~category;...   (the Quartermasters' shop in order; "bound" = the Bound Storage Pack)
    ///   [[VSC]]all | [[VSC]]box=kind~number      (something changed: read it again)
    ///   [[VSE]]text                               (a wire verb was refused - the reason; also said in chat)
    ///   [[VSO]]                                   (open the plugin's window - plain /storage with vault_plugin_anywhere, 12-09)
    ///
    /// Verbs: hello (state + looks + everything, and change notices from now on), all, state, looks, box &lt;k&gt; &lt;n&gt;,
    /// take &lt;guid&gt;, put &lt;guid&gt; &lt;k&gt; &lt;n&gt;, move &lt;guid&gt; &lt;fromK&gt; &lt;fromN&gt; &lt;toK&gt; &lt;toN&gt;, order &lt;k&gt; n1,n2,..., bye.
    /// Reading works anywhere; take / put / move need the Vault within range (CanUseVault), as every storage move does - unless
    /// vault_plugin_anywhere is on: then they move items straight to / from the strongbox in memory (VaultManager.Anywhere).
    /// </summary>
    public static partial class VaultManager
    {
        private const int WireChunk = 600;
        private static int wireSeq;
        private static readonly Dictionary<uint, Session> WireSubs = new();   // players whose plugin said hello (on THAT login) hear [[VSC]] notices
        private static readonly Dictionary<uint, double> WireLastRead = new();  // a whole-account read at most every 1.5 s per player
        private static long wireGen;

        private static string W(string s) =>
            (s ?? "").Replace('|', ' ').Replace('~', ' ').Replace(';', ' ').Replace('=', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();

        private static string K(bool bound) => bound ? "b" : "a";

        private static void WireSend(Player player, string line)
        {
            var session = player?.Session;
            if (session == null)
                return;
            if (line.Length <= WireChunk)
            {
                ChatPacket.SendServerMessage(session, line, ChatMessageType.Broadcast);
                return;
            }
            var seq = Interlocked.Increment(ref wireSeq) & 0xFFFF;
            var n = (line.Length + WireChunk - 1) / WireChunk;
            for (var i = 0; i < n; i++)
                ChatPacket.SendServerMessage(session, $"[[VS+]]{seq}/{i}/{n}|" + line.Substring(i * WireChunk, Math.Min(WireChunk, line.Length - i * WireChunk)), ChatMessageType.Broadcast);
        }

        /// <summary>A refused verb: the reason to the plugin ([[VSE]]) - and in chat for a move the player asked for (a refused READ stays
        /// out of chat: the plugin asks again by itself, review #6).</summary>
        private static void WireRefuse(Player player, string why, bool say = true)
        {
            if (say)
                Say(player, why);
            WireSend(player, "[[VSE]]" + W(why));
        }

        private static bool WireSubscribed(Player player)
        {
            if (player == null)
                return false;
            lock (Sync)
            {
                if (!WireSubs.TryGetValue(player.Guid.Full, out var session))
                    return false;
                if (player.Session == null || session != player.Session)
                {
                    WireSubs.Remove(player.Guid.Full);   // a later login: its client said no hello (yet)
                    return false;
                }
                return true;
            }
        }

        /// <summary>A box's items changed (a deposit / take through its open chest, a quiet move): its viewer's plugin reads it again.</summary>
        public static void WireChanged(Player player, VaultPage page)
        {
            if (page != null && WireSubscribed(player))
                WireSend(player, $"[[VSC]]box={K(page.IsAttunedPage)}~{page.VaultPageNumber}");
        }

        /// <summary>Boxes added, renamed, reordered or sorted: the plugin reads everything again.</summary>
        public static void WireChangedAll(Player player)
        {
            if (WireSubscribed(player))
                WireSend(player, "[[VSC]]all");
        }

        private static bool ParseKind(string text, out bool bound)
        {
            bound = text == "b";
            return text == "a" || text == "b";
        }

        private static bool ParseGuid(string text, out uint guid) =>
            uint.TryParse(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2) : text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out guid);

        /// <summary>/storage wire ... (StorageCommands).</summary>
        public static void Wire(Player player, string args)
        {
            if (player?.Account == null)
                return;
            var p = (args ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var verb = p.Length > 0 ? p[0].ToLowerInvariant() : "";
            switch (verb)
            {
                case "hello":
                    lock (Sync)
                        WireSubs[player.Guid.Full] = player.Session;
                    WireState(player);
                    WireLooks(player);
                    if (WireReadAllowed(player))
                        WireItems(player, null);
                    return;
                case "bye":
                    lock (Sync)
                        WireSubs.Remove(player.Guid.Full);
                    return;
                case "all":
                    if (WireReadAllowed(player))
                        WireItems(player, null);
                    return;
                case "state":
                    WireState(player);
                    return;
                case "looks":
                    WireLooks(player);
                    return;
                case "box":
                    if (p.Length >= 3 && ParseKind(p[1], out var bb) && int.TryParse(p[2], out var bn))
                        WireItems(player, (bb, bn));
                    return;
                case "take":
                    if (p.Length >= 2 && ParseGuid(p[1], out var tg))
                        WireTake(player, tg);
                    return;
                case "put":
                    if (p.Length >= 4 && ParseGuid(p[1], out var pg) && ParseKind(p[2], out var pb) && int.TryParse(p[3], out var pn))
                        WirePut(player, pg, pb, pn);
                    return;
                case "move":
                    if (p.Length >= 6 && ParseGuid(p[1], out var mg) && ParseKind(p[2], out var fb) && int.TryParse(p[3], out var fn)
                        && ParseKind(p[4], out var tb) && int.TryParse(p[5], out var tn))
                        WireMove(player, mg, fb, fn, tb, tn);
                    return;
                case "order":
                    if (!CanUseVault(player, out var orderWhy, needButler: false))
                    {
                        WireRefuse(player, orderWhy);
                        return;
                    }
                    if (CabinetHoldsBoxes(player.Account.AccountId, out var orderHolder))
                    {
                        WireRefuse(player, $"Your strongboxes are in {orderHolder}. Close it first.");
                        return;
                    }
                    if (p.Length >= 3 && ParseKind(p[1], out var ob))
                    {
                        var numbers = p[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var v) ? v : 0).Where(v => v > 0).Distinct().ToList();
                        if (numbers.Count > 0)
                        {
                            log.Info($"[VAULT] {player.Name} plugin order {(ob ? "Bound" : "account")}: {string.Join(",", numbers)}");
                            SaveOrder(player, ob, numbers, () => WireChangedAll(player));
                        }
                    }
                    return;
                default:
                    Say(player, "/storage wire is the storage plugin's - use the Storage window.");
                    return;
            }
        }

        // ---- reading -----------------------------------------------------------------------------------------------------------

        /// <summary>A whole-account read at most every 1.5 s per player (review #7: "all" reads every box from the database).</summary>
        private static bool WireReadAllowed(Player player)
        {
            var now = Time.GetUnixTime();
            lock (Sync)
            {
                if (WireLastRead.TryGetValue(player.Guid.Full, out var last) && now - last < 1.5)
                    return false;
                WireLastRead[player.Guid.Full] = now;
                return true;
            }
        }

        private static void WireState(Player player)
        {
            var anywhere = ServerConfig.vault_anywhere.Value || PluginAnywhere(player);
            var near = anywhere || (player.CurrentLandblock != null && player.Location != null && FindButler(player) != null);
            string open = "";
            lock (Sync)
                if (OpenByAccount.TryGetValue(player.Account.AccountId, out var page) && page.Viewer == player.Guid.Full && page.IsOpen)
                    open = $"{K(page.IsAttunedPage)}~{page.VaultPageNumber}";
            static string Price(uint wcid)
            {
                var w = DatabaseManager.World.GetCachedWeenie(wcid);
                return w != null && w.PropertiesFloat != null && w.PropertiesFloat.TryGetValue(PropertyFloat.SellPrice, out var v)
                    ? Math.Ceiling(v).ToString(CultureInfo.InvariantCulture) : "";
            }
            var admin = player.Session != null && player.Session.AccessLevel >= AccessLevel.Admin;
            WireSend(player, $"[[VSS]]v=1|near={(near ? 1 : 0)}|anywhere={(anywhere ? 1 : 0)}|range={ServerConfig.vault_butler_range.Value:0}" +
                $"|max={ServerConfig.vault_max_pages.Value}|items={VaultPage.PageItems}|total={TotalBoxesSafe(player.Account.AccountId)}" +
                $"|sorting={(IsSorting(player.Account.AccountId) ? 1 : 0)}|open={open}|coin={Price(777730301)}|mmd={Price(777730302)}|admin={(admin ? 1 : 0)}");
        }

        private static int TotalBoxesSafe(uint accountId)
        {
            try { return TotalBoxes(accountId); }
            catch { return -1; }
        }

        private static void WireLooks(Player player)
        {
            var coffer = FindStyle("coffer");
            var rows = new List<string>();
            foreach (var key in VendorOrder)
            {
                if (key == "bound")
                {
                    rows.Add($"bound~Bound Storage Pack~{(coffer?.Icon ?? 0x0600218Du):X8}~Bound");
                    continue;
                }
                var s = FindStyle(key);
                if (s != null)
                    rows.Add($"{s.Key}~{W(s.Name)}~{s.Icon:X8}~{W(CategoryOf(s))}");
            }
            WireSend(player, "[[VSL]]looks=" + string.Join(";", rows));
        }

        private sealed record WireItem(uint Guid, string Name, int Stack, int Tier, uint Type, uint Icon, uint Overlay, uint Underlay, uint Fx,
            string Kind, bool Attuned, uint PageId);

        private static string Row(WireItem i) =>
            $"{i.Guid:X8}~{W(i.Name)}~{i.Stack}~{i.Tier}~{i.Type}~{i.Icon:X8}~{i.Overlay:X8}~{i.Underlay:X8}~{i.Fx}~{W(i.Kind)}~{(i.Attuned ? 1 : 0)}";

        private static WireItem FromObject(WorldObject wo, uint pageId) =>
            new(wo.Guid.Full, wo.Name ?? "?", wo.StackSize ?? 1, wo.GetProperty(PropertyInt.ZcTier) ?? 0, (uint)wo.ItemType, wo.IconId,
                wo.IconOverlayId ?? 0, wo.IconUnderlayId ?? 0, (uint)(wo.UiEffects ?? 0), Classify(wo).Name, (wo.GetProperty(PropertyInt.Attuned) ?? 0) > 0, pageId);

        /// <summary>Items of pages not in memory, with what the plugin draws (icon, overlay, underlay, effects) and sorts by (worker thread).</summary>
        private static List<WireItem> WireDatabaseItems(List<PageRow> pages)
        {
            var rows = new List<WireItem>();
            if (pages.Count == 0)
                return rows;
            using var ctx = new ShardDbContext();
            var pageIds = pages.Select(p => p.Id).ToList();
            var inPage = ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.Container && pageIds.Contains(r.Value))
                .Select(r => new { r.ObjectId, r.Value }).ToList();
            if (inPage.Count == 0)
                return rows;
            var ids = inPage.Select(r => r.ObjectId).ToList();
            var wcids = ctx.Biota.Where(b => ids.Contains(b.Id)).Select(b => new { b.Id, b.WeenieClassId }).ToDictionary(b => b.Id, b => b.WeenieClassId);
            var names = ctx.BiotaPropertiesString.Where(r => r.Type == (ushort)PropertyString.Name && ids.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
            var intTypes = new[] { (ushort)PropertyInt.ItemType, (ushort)PropertyInt.StackSize, (ushort)PropertyInt.ZcTier, (ushort)PropertyInt.UiEffects,
                (ushort)PropertyInt.WeaponType, (ushort)PropertyInt.ValidLocations, (ushort)PropertyInt.Attuned };
            var ints = ctx.BiotaPropertiesInt.Where(r => intTypes.Contains(r.Type) && ids.Contains(r.ObjectId)).Select(r => new { r.ObjectId, r.Type, r.Value }).ToList()
                .GroupBy(r => r.ObjectId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Type, r => r.Value));
            var didTypes = new[] { (ushort)PropertyDataId.Icon, (ushort)PropertyDataId.IconOverlay, (ushort)PropertyDataId.IconUnderlay };
            var dids = ctx.BiotaPropertiesDID.Where(r => didTypes.Contains(r.Type) && ids.Contains(r.ObjectId)).Select(r => new { r.ObjectId, r.Type, r.Value }).ToList()
                .GroupBy(r => r.ObjectId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Type, r => r.Value));
            foreach (var r in inPage)
            {
                var iv = ints.GetValueOrDefault(r.ObjectId) ?? new Dictionary<ushort, int>();
                var dv = dids.GetValueOrDefault(r.ObjectId) ?? new Dictionary<ushort, uint>();
                int I(PropertyInt t, int d = 0) => iv.TryGetValue((ushort)t, out var v) ? v : d;
                uint D(PropertyDataId t) => dv.TryGetValue((ushort)t, out var v) ? v : 0;
                var type = (ItemType)I(PropertyInt.ItemType);
                var kind = ClassifyParts(type, (WeaponType)I(PropertyInt.WeaponType), iv.ContainsKey((ushort)PropertyInt.ValidLocations) ? (EquipMask)I(PropertyInt.ValidLocations) : null,
                    wcids.GetValueOrDefault(r.ObjectId)).Name;
                rows.Add(new WireItem(r.ObjectId, names.GetValueOrDefault(r.ObjectId, "?"), I(PropertyInt.StackSize, 1), I(PropertyInt.ZcTier), (uint)type,
                    D(PropertyDataId.Icon), D(PropertyDataId.IconOverlay), D(PropertyDataId.IconUnderlay), (uint)I(PropertyInt.UiEffects), kind,
                    I(PropertyInt.Attuned) > 0, r.Value));
            }
            return rows;
        }

        /// <summary>Every box (and its items) - or one box - as [[VSB]] + [[VSI]] lines. The page list from the database (worker), the
        /// in-memory pages' items on the world queue, the rest from the database (worker), the lines from the player's queue, one box
        /// every 0.1 s (a whole account in one burst could hitch the client).</summary>
        private static void WireItems(Player player, (bool Bound, int Number)? only)
        {
            if (!CanUseVault(player, out var why, needButler: false))
            {
                WireRefuse(player, why, say: false);
                return;
            }
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            var gen = Interlocked.Increment(ref wireGen);
            void Fail(Exception e) => log.Error($"[VAULT] wire read for {player.Name} failed: {e}");
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e) { Fail(e); return; }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    var items = new List<WireItem>();
                    var notLoaded = new List<PageRow>();
                    foreach (var p in pages)
                    {
                        if (only.HasValue && (p.Attuned != only.Value.Bound || p.Number != only.Value.Number))
                            continue;
                        VaultPage page;
                        lock (Sync)
                            Instances.TryGetValue(p.Id, out page);
                        if (page != null && page.InventoryLoaded)
                            items.AddRange(page.Inventory.Values.Select(i => FromObject(i, p.Id)));
                        else
                            notLoaded.Add(p);
                    }
                    // the box list wants every box's count: a single-box read counts the others from the database (cheap: ids only)
                    var counts = new Dictionary<uint, int>();
                    var others = only.HasValue ? pages.Where(p => p.Attuned != only.Value.Bound || p.Number != only.Value.Number).ToList() : new List<PageRow>();
                    foreach (var p in others)
                    {
                        VaultPage page;
                        lock (Sync)
                            Instances.TryGetValue(p.Id, out page);
                        if (page != null && page.InventoryLoaded)
                            counts[p.Id] = page.Inventory.Count;
                    }
                    var countFromDb = others.Where(p => !counts.ContainsKey(p.Id)).Select(p => p.Id).ToList();
                    Task.Run(() =>
                    {
                        try
                        {
                            items.AddRange(WireDatabaseItems(notLoaded));
                            if (countFromDb.Count > 0)
                            {
                                using var ctx = new ShardDbContext();
                                foreach (var g in ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.Container && countFromDb.Contains(r.Value))
                                    .Select(r => r.Value).ToList().GroupBy(v => v))
                                    counts[g.Key] = g.Count();
                            }
                        }
                        catch (Exception e) { Fail(e); return; }
                        foreach (var g in items.GroupBy(i => i.PageId))
                            counts[g.Key] = g.Count();
                        player.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => WireSendItems(player, pages, items, counts, only, gen)));
                    });
                }));
            });
        }

        private static void WireSendItems(Player player, List<PageRow> pages, List<WireItem> items, Dictionary<uint, int> counts, (bool Bound, int Number)? only, long gen)
        {
            if (player.Session == null)
                return;
            var ordered = pages.Where(p => p.Attuned).OrderBy(LedgerOrder).ThenBy(p => p.Number)
                .Concat(pages.Where(p => !p.Attuned).OrderBy(LedgerOrder).ThenBy(p => p.Number)).ToList();
            var boxRows = ordered.Select(p =>
            {
                VaultPage loaded;
                lock (Sync)
                    Instances.TryGetValue(p.Id, out loaded);
                var label = loaded?.GetProperty(PropertyString.VaultPageLabel) ?? p.Label;
                var style = loaded?.GetProperty(PropertyInt.VaultPageStyle) ?? p.Style;
                var icon = loaded != null ? StyleIcon(loaded) : StyleIcon(style, label);
                return $"{K(p.Attuned)}~{p.Number}~{W(label)}~{style ?? 0}~{LedgerOrder(p)}~{counts.GetValueOrDefault(p.Id)}~{W(CategoryOf(StyleOf(style)))}~{icon:X8}";
            });
            WireSend(player, "[[VSB]]boxes=" + string.Join(";", boxRows) + $"|gen={gen}");

            var send = only.HasValue ? ordered.Where(p => p.Attuned == only.Value.Bound && p.Number == only.Value.Number).ToList() : ordered;
            var byPage = items.GroupBy(i => i.PageId).ToDictionary(g => g.Key, g => g.ToList());
            var delay = 0.0;
            foreach (var p in send)
            {
                var line = $"[[VSI]]box={K(p.Attuned)}~{p.Number}|items=" + string.Join(";", (byPage.GetValueOrDefault(p.Id) ?? new List<WireItem>()).Select(Row)) + $"|gen={gen}";
                if (delay == 0)
                    WireSend(player, line);
                else
                {
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(delay);
                    chain.AddAction(player, ActionType.Vault_Page, () => WireSend(player, line));
                    chain.EnqueueChain();
                }
                delay += 0.1;
            }
        }

        // ---- moving: every move needs the Vault in range, as /storage get / put do -------------------------------------------

        /// <summary>A stored item back to the player's packs: its box opens and the item comes through the normal move (/storage get).</summary>
        /// <summary>The plugin may open one box a second (the Ledger's own clicks skip vault_open_gap_seconds the same way).</summary>
        private static bool WireGapOk(Player player)
        {
            lock (Sync)
                if (LastOpenByAccount.TryGetValue(player.Account.AccountId, out var last) && Time.GetUnixTime() - last < 1.0)
                {
                    WireRefuse(player, "One moment - the Quartermaster is still fetching the last strongbox.");
                    return false;
                }
            return true;
        }

        private static void WireTake(Player player, uint guid)
        {
            var anywhere = PluginAnywhere(player);
            if (!CanUseVault(player, out var why, needButler: !anywhere))
            {
                WireRefuse(player, why);
                return;
            }
            if (anywhere ? !DirectMoveAllowed(player) || !DirectGapOk(player) : !WireGapOk(player))
                return;
            Query(player, (pages, items) =>
            {
                var row = items.FirstOrDefault(i => i.Guid == guid);
                if (row == null)
                {
                    WireRefuse(player, "That item is not in your storage any more.");
                    return;
                }
                if (anywhere)
                    DirectMove(player, guid, true, row.Page.Attuned, row.Page.Number);   // no chest set down (VaultManager.Anywhere)
                else
                    OpenPage(player, row.Page.Attuned ? PageKind.Attuned : PageKind.Account, row.Page.Number, getItem: guid, fromIndex: true);
            }, needButler: !anywhere);
        }

        /// <summary>An item the player carries into box N: the box opens (if it is not the open one) and the item goes in through
        /// /storage put's checks (attuned only to the player's own Bound box, no packs, a full box refused).</summary>
        private static void WirePut(Player player, uint guid, bool bound, int number)
        {
            var anywhere = PluginAnywhere(player);
            if (!CanUseVault(player, out var why, needButler: !anywhere))
            {
                WireRefuse(player, why);
                return;
            }
            var item = player.FindObject(guid, Player.SearchLocations.MyInventory, out _, out _, out var wielded);
            if (item == null || wielded)
            {
                WireRefuse(player, "You are not carrying that item (worn items have to come off first).");
                return;
            }
            if (item is Container)
            {
                WireRefuse(player, $"Packs cannot go into storage - store what is in {item.Name} instead.");
                return;
            }
            if (item.IsAttunedOrContainsAttuned && !bound)
            {
                WireRefuse(player, $"{item.Name} is attuned - it can only go in a Bound Strongbox.");
                return;
            }
            if (anywhere)
            {
                if (DirectGapOk(player))
                    DirectMove(player, guid, false, bound, number);   // no chest set down (VaultManager.Anywhere)
                return;
            }
            bool sameBoxOpen;
            lock (Sync)
                sameBoxOpen = OpenByAccount.TryGetValue(player.Account.AccountId, out var open) && open.IsOpen && open.Viewer == player.Guid.Full
                    && open.IsAttunedPage == bound && open.VaultPageNumber == number;
            if (!sameBoxOpen && !WireGapOk(player))
                return;
            OpenPage(player, bound ? PageKind.Attuned : PageKind.Account, number, fromIndex: true, putItem: guid);
        }

        private static readonly HashSet<uint> WireMoving = new();   // accounts with a box-to-box move under way

        /// <summary>Box to box, in memory (the way the sort moves items): both boxes loaded, the item out of one and into the other,
        /// all three saved. The account's open box closes first (its chest window would not see the change). Refused, and nothing
        /// moves, when the item is no longer there, the target is full, or an attuned item would leave the player's Bound boxes.</summary>
        private static void WireMove(Player player, uint guid, bool fromBound, int fromNumber, bool toBound, int toNumber)
        {
            if (!CanUseVault(player, out var why, needButler: !PluginAnywhere(player)))
            {
                WireRefuse(player, why);
                return;
            }
            if (fromBound == toBound && fromNumber == toNumber)
                return;
            var accountId = player.Account.AccountId;
            if (CabinetHoldsBoxes(accountId, out var holder))
            {
                WireRefuse(player, $"Your strongboxes are in {holder}. Close it first.");
                return;
            }
            var characterId = player.Guid.Full;
            lock (Sync)
            {
                if (OpenByAccount.TryGetValue(accountId, out var open) && open.Viewer != 0 && open.Viewer != player.Guid.Full)
                {
                    WireRefuse(player, $"Your storage is open on {PlayerManager.GetOnlinePlayer(open.Viewer)?.Name ?? "another character"}. Close it there first.");
                    return;
                }
                if (!WireMoving.Add(accountId))
                {
                    WireRefuse(player, "One move at a time - a moment.");
                    return;
                }
            }
            void Done()
            {
                lock (Sync)
                    WireMoving.Remove(accountId);
            }

            CloseIndex(player);
            VaultPage mineOpen;
            lock (Sync)
                OpenByAccount.TryGetValue(accountId, out mineOpen);
            if (mineOpen != null)
                ClosePage(mineOpen, player);

            Task.Run(() =>
            {
                PageRow fromRow, toRow;
                var biotas = new Dictionary<uint, ACE.Database.Models.Shard.Biota>();
                try
                {
                    var pages = Pages(accountId, characterId);
                    fromRow = pages.FirstOrDefault(r => r.Attuned == fromBound && r.Number == fromNumber);
                    toRow = pages.FirstOrDefault(r => r.Attuned == toBound && r.Number == toNumber);
                    foreach (var r in new[] { fromRow, toRow }.Where(r => r != null))
                    {
                        bool inMemory;
                        lock (Sync)
                            inMemory = Instances.ContainsKey(r.Id);
                        if (!inMemory)
                            biotas[r.Id] = DatabaseManager.Shard.BaseDatabase.GetBiota(r.Id);
                    }
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] wire move lookup for {player.Name} failed: {e}");
                    Done();
                    return;
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    try
                    {
                        if (fromRow == null || toRow == null)
                        {
                            Done();
                            WireRefuse(player, "That strongbox is not yours (yet) - a Quartermaster sells Storage Packs.");
                            return;
                        }
                        var from = ResolvePage(player, fromBound ? PageKind.Attuned : PageKind.Account, accountId, fromNumber, fromRow.Id, biotas.GetValueOrDefault(fromRow.Id));
                        var to = from == null ? null : ResolvePage(player, toBound ? PageKind.Attuned : PageKind.Account, accountId, toNumber, toRow.Id, biotas.GetValueOrDefault(toRow.Id));
                        if (from == null || to == null)
                        {
                            Done();
                            return;   // told why
                        }
                        lock (Sync)
                        {
                            KeepLoadedLocked(from);   // loaded for the move: kept in memory from NOW (never a stale stamp - review #1)
                            KeepLoadedLocked(to);
                        }
                        WaitThenMove(player, guid, from, to, Time.GetUnixTime() + 30, Done);
                    }
                    catch (Exception e)
                    {
                        log.Error($"[VAULT] wire move for {player.Name} failed before the move: {e}");
                        Done();
                        WireRefuse(player, "That move could not be done - nothing was moved.");
                    }
                }));
            });
        }

        private static void WaitThenMove(Player player, uint guid, VaultPage from, VaultPage to, double deadline, Action done)
        {
            var waiting = false;   // handed on to the next poll: done() is then that poll's to call
            try
            {
                // review #1: only ever move between THE copies in memory - one the sweep let go is not the box any more
                if (!IsLiveCopy(from) || !IsLiveCopy(to))
                {
                    WireRefuse(player, "Your strongboxes were put away meanwhile - nothing was moved. Try it again.");
                    return;
                }
                if (!from.InventoryLoaded || !to.InventoryLoaded)
                {
                    if (Time.GetUnixTime() > deadline)
                    {
                        WireRefuse(player, "Your strongboxes took too long to load - nothing was moved.");
                        return;
                    }
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(0.25);
                    chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () => WaitThenMove(player, guid, from, to, deadline, done));
                    chain.EnqueueChain();
                    waiting = true;
                    return;
                }
                var key = new ObjectGuid(guid);
                if (IsOpenPage(from) || IsOpenPage(to) || from.Container != null || to.Container != null)
                {
                    // opened in the moment between the lookup and now: its chest window would not see a move made here
                    WireRefuse(player, "Close the open strongbox first, then move it again.");
                    return;
                }
                if (!from.Inventory.TryGetValue(key, out var item))
                {
                    WireRefuse(player, $"That item is no longer in {PageName(from)}.");
                    return;
                }
                if (to.Inventory.Count >= VaultPage.PageItems)
                {
                    WireRefuse(player, $"{PageName(to)} is full.");
                    return;
                }
                if (item.IsAttunedOrContainsAttuned && !(to.IsAttunedPage && to.VaultCharacter == player.Guid.Full))
                {
                    WireRefuse(player, $"{item.Name} is attuned - it can only go in your own Bound Strongbox.");
                    return;
                }
                from.BulkMove = to.BulkMove = true;
                try
                {
                    if (!from.TryRemoveFromInventory(key, out item))
                    {
                        WireRefuse(player, $"{PageName(from)} would not let go of that item - nothing was moved.");
                        return;
                    }
                    if (!to.TryAddToInventory(item, to.Inventory.Count))
                    {
                        // never lost: straight back where it was
                        if (!from.TryAddToInventory(item, from.Inventory.Count))
                            log.Error($"[VAULT] wire move for {player.Name}: {item.Name} 0x{guid:X8} could not go back into 0x{from.Biota.Id:X8} - its saved row still names it");
                        WireRefuse(player, $"{PageName(to)} would not take {item.Name} - nothing was moved.");
                        return;
                    }
                }
                finally
                {
                    from.BulkMove = to.BulkMove = false;
                }
                item.SaveBiotaToDatabase();
                from.SaveBiotaToDatabase();
                to.SaveBiotaToDatabase();
                log.Info($"[VAULT] {player.Name} moved {item.Name} 0x{guid:X8} x{item.StackSize ?? 1} from {(from.IsAttunedPage ? "attuned" : "account")} page {from.VaultPageNumber} " +
                    $"(0x{from.Biota.Id:X8}) to {(to.IsAttunedPage ? "attuned" : "account")} page {to.VaultPageNumber} (0x{to.Biota.Id:X8}) (plugin)");
                Say(player, $"{item.Name} moved to {PageName(to)}.");
                WireChanged(player, from);
                WireChanged(player, to);
            }
            catch (Exception e)
            {
                log.Error($"[VAULT] wire move for {player.Name} failed: {e}");
                WireRefuse(player, "That move could not be done - please tell a GM if the item is missing.");
            }
            finally
            {
                if (!waiting)
                    done();
            }
        }
    }
}
