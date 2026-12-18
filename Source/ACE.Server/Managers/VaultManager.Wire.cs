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
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The storage plugin's wire (owner 11-15 overnight: "a full GUI and plugin for Account Vault" in AC:Unreal - see everything and
    /// search it, move items in / out, manage boxes, buy packs; browse and move anywhere). "/storage wire &lt;verb&gt;"
    /// in; "[[VS...]]" machine lines out (the client plugin eats every line that starts "[[VS"). Long lines go out as
    /// "[[VS+]]seq/i/n|piece" (600 chars a piece, the Zone Control measure). APPEND-ONLY: new fields go at the END of a row, new
    /// keys anywhere; a plugin ignores what it does not know. Names never contain | ~ ; = (sanitized to spaces).
    ///
    ///   [[VSS]]v=1|near=0/1|anywhere=0/1|range=10|max=50|items=250|total=N|sorting=0/1|open=a~3|coin=1|mmd=1|admin=0/1|cansort=0/1|wait=N|hold=1
    ///   (wait = seconds until the account may sort again)
    ///   [[VSB]]boxes=kind~number~label~style~order~count~category~icon~rule~guid;...|gen=N|sort=kind/high/low   (kind a = strongbox, b = Bound;
    ///   guid = its icon in the storage slot, hex, 0 = none;
    ///   the list's order; rule = what /storage sort puts in it, sort = the order inside a strongbox whose rule names none)
    ///   [[VSI]]box=kind~number|items=guid~name~stack~tier~itemtype~icon~overlay~underlay~uieffects~category~attuned~damage~slots;...|gen=N
    ///   (damage = DamageType, slots = EquipMask, both hex, empty = none)
    ///   [[VSR]]words=word~group~category,category~slots~damage;...   (every word a rule takes; no group = a second word for the same thing)
    ///   gen = when the read was taken (rises per read): a plugin keeps the newest per box and drops an older line that arrives late
    ///   (an "all" goes out one box per 0.1 s - a box read after a move can overtake it).
    ///   [[VSL]]looks=key~name~icon~category;...   (the Storage Keepers' shop in order; "bound" = the Personal Storage Pack)
    ///   [[VSC]]all | [[VSC]]box=kind~number      (something changed: read it again)
    ///   [[VSE]]text                               (a wire verb was refused - the reason; also said in chat)
    ///   [[VSO]] | [[VSO]]pack                     (open the plugin's window - plain /storage | a click on the storage slot)
    ///
    /// Verbs: hello [plain] (state + looks + everything, and change notices from now on; plain = StorageSlot.Plain), all, state, looks, box &lt;k&gt; &lt;n&gt;,
    /// take &lt;guid&gt;, put &lt;guid&gt; &lt;k&gt; &lt;n&gt;, move &lt;guid&gt; &lt;fromK&gt; &lt;fromN&gt; &lt;toK&gt; &lt;toN&gt;, order &lt;k&gt; n1,n2,...,
    /// open &lt;guid&gt; (a strongbox icon, opened as a double-click does),
    /// hold &lt;guid or 0&gt; (a game drag over the plugin's window: OverStorageWindow), sort [high|low|kind] [ ; &lt;n&gt; &lt;rule or clear&gt;] ..., bye.
    /// Everything works anywhere: take / put move items straight to / from the strongbox in memory (VaultManager.Anywhere). near= and
    /// anywhere= are 1 since 12-12 (they said whether a Vault was in range).
    /// </summary>
    public static partial class VaultManager
    {
        private const int WireChunk = 600;
        private const double HoldSeconds = 30;   // the plugin says it again while the item stays over its window
        private static int wireSeq;
        private static readonly Dictionary<uint, Session> WireSubs = new();   // players whose plugin said hello (on THAT login) hear [[VSC]] notices
        private static long wireGen;

        private static string W(string s) =>
            (s ?? "").Replace('|', ' ').Replace('~', ' ').Replace(';', ' ').Replace('=', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();

        private static string K(bool bound) => bound ? "b" : "a";

        /// <summary>The plugins' lines: the retail client prints chat types 0 to 31 only, and hands plugins every line first. A retail plugin
        /// cannot hide them itself - UtilityBelt hides one line per packet, and a hello is answered with a dozen (TEST 12-12).</summary>
        private const ChatMessageType WireChat = (ChatMessageType)32;

        private static void WireSend(Player player, string line)
        {
            var session = player?.Session;
            if (session == null)
                return;
            if (line.Length <= WireChunk)
            {
                ChatPacket.SendServerMessage(session, line, WireChat);
                return;
            }
            var seq = Interlocked.Increment(ref wireSeq) & 0xFFFF;
            var n = (line.Length + WireChunk - 1) / WireChunk;
            for (var i = 0; i < n; i++)
                ChatPacket.SendServerMessage(session, $"[[VS+]]{seq}/{i}/{n}|" + line.Substring(i * WireChunk, Math.Min(WireChunk, line.Length - i * WireChunk)), WireChat);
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

        /// <summary>A box's items changed (a deposit / take through its window, a direct move): its viewer's plugin reads it again.</summary>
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
                    {
                        // those of players who have left go now: each keeps its session, and with it the character, in memory
                        foreach (var id in WireSubs.Where(kv => PlayerManager.GetOnlinePlayer(kv.Key)?.Session != kv.Value).Select(kv => kv.Key).ToList())
                            WireSubs.Remove(id);
                        foreach (var id in WireAsked.Where(kv => Gone(kv.Value.To)).Select(kv => kv.Key).ToList())
                            WireAsked.Remove(id);
                        WireSubs[player.Guid.Full] = player.Session;
                    }
                    if (p.Length >= 2 && p[1].Equals("plain", StringComparison.OrdinalIgnoreCase))
                        player.PlainStorageSlot = true;
                    if (player.PlainStorageSlot && player.StorageSlot is StorageSlot plain && !plain.Plain)
                    {
                        if (player.OpenStrongbox is VaultPage shown)
                            ClosePage(shown, player);
                        // the icons it has go at once: they have the strongboxes' own guids, which an opened one is now shown with
                        player.Session.Network.EnqueueSend(plain.Boxes.Select(b => new GameMessageDeleteObject(b.Shown)).ToArray());
                        plain.Boxes = Array.Empty<SlotBox>();
                        plain.Plain = true;
                        RefreshSlot(player);
                    }
                    WireState(player);
                    WireLooks(player);
                    WireSend(player, "[[VSR]]words=" + RuleWordRows);
                    WireAsk(player, null);
                    EndHold(player);
                    return;
                case "bye":
                    lock (Sync)
                        WireSubs.Remove(player.Guid.Full);
                    EndHold(player);
                    return;
                case "all":
                    WireAsk(player, null);
                    return;
                case "state":
                    WireState(player);
                    return;
                case "looks":
                    WireLooks(player);
                    return;
                case "box":
                    if (p.Length >= 3 && ParseKind(p[1], out var bb) && int.TryParse(p[2], out var bn) && bn is >= 1 and <= MaxBoxNumber)
                        WireAsk(player, (bb, bn));
                    return;
                case "take":
                    if (p.Length >= 2 && ParseGuid(p[1], out var tg))
                        WireTake(player, tg);
                    return;
                case "put":
                    if (p.Length >= 4 && ParseGuid(p[1], out var pg) && ParseKind(p[2], out var pb) && int.TryParse(p[3], out var pn))
                        WirePut(player, pg, pb, pn);
                    return;
                case "open":
                    if (p.Length >= 2 && ParseGuid(p[1], out var og) && player.StorageSlot?.Find(og) is SlotBox toOpen
                        && (og != toOpen.Guid || player.OpenStrongbox?.Guid.Full != og))   // a Use of the strongbox's own guid would close it
                        OnUse(player, og);
                    return;
                case "hold":   // this item is dragged over the plugin's window (0 = not any more)
                    if (p.Length >= 2 && ParseGuid(p[1], out var hg) && player.StorageSlot is StorageSlot held)
                    {
                        held.HeldItem = hg;
                        held.HeldUntil = Time.GetUnixTime() + HoldSeconds;
                    }
                    return;
                case "move":
                    if (p.Length >= 6 && ParseGuid(p[1], out var mg) && ParseKind(p[2], out var fb) && int.TryParse(p[3], out var fn)
                        && ParseKind(p[4], out var tb) && int.TryParse(p[5], out var tn))
                        WireMove(player, mg, fb, fn, tb, tn);
                    return;
                case "sort":   // rules and the sort in one go: a sort right after /storage rule could start before the rule is saved
                    WireSort(player, args);
                    return;
                case "order":
                    if (!CanUseVault(player, out var orderWhy))
                    {
                        WireRefuse(player, orderWhy);
                        WireChangedAll(player);   // its window shows the new order already
                        return;
                    }
                    if (p.Length >= 3 && ParseKind(p[1], out var ob))
                    {
                        var numbers = p[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var v) ? v : 0).Where(v => v > 0).Distinct().ToList();
                        if (numbers.Count > 0)
                        {
                            SaveOrder(player, ob, numbers, () =>
                            {
                                log.Info($"[VAULT] {player.Name} plugin order {(ob ? "Bound" : "account")}: {string.Join(",", numbers)}");
                                ListChanged(player);
                            });
                        }
                    }
                    return;
                default:
                    Say(player, "/storage wire is the storage plugin's - use the Storage window.");
                    return;
            }
        }

        /// <summary>sort [high | low | kind] [; box what] ...   like: sort high ; 3 t16 bows ; 4 clear</summary>
        private static void WireSort(Player player, string args)
        {
            var parts = args.Split(" ;");
            var words = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            TierOrder? order = null;
            if (words.Length > 1)
            {
                if (words.Length > 2 || !OrderWords.TryGetValue(words[1], out var o))
                {
                    WireRefuse(player, "That could not be read, so nothing was sorted.");
                    return;
                }
                order = o;
            }
            var rules = new Dictionary<int, SortRule>();
            foreach (var part in parts.Skip(1).Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                var space = part.IndexOf(' ');
                if (space < 0 || !int.TryParse(part.Substring(0, space), out var number) || number is < 1 or > MaxBoxNumber)
                {
                    WireRefuse(player, "That could not be read, so nothing was sorted.");
                    return;
                }
                var what = part.Substring(space + 1).Trim();
                SortRule rule = null;
                if (!what.Equals("clear", StringComparison.OrdinalIgnoreCase) && (rule = ParseRule(what, out var why)) == null)
                {
                    WireRefuse(player, why);
                    return;
                }
                rules[number] = rule;
            }
            Sort(player, order, rules);
        }

        // ---- reading -----------------------------------------------------------------------------------------------------------

        private static void WireState(Player player)
        {
            if (BoxesKnown)
            {
                WireStateSend(player);
                return;
            }
            Task.Run(() =>
            {
                try { ReadBoxes(); }
                catch (Exception e) { log.Error($"[VAULT] the strongboxes could not be read: {e.Message}"); }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (!Gone(player))
                        WireStateSend(player);
                }));
            });
        }

        private static void WireStateSend(Player player)
        {
            string open = "";
            double wait;
            lock (Sync)
            {
                wait = LastSortByAccount.TryGetValue(player.Account.AccountId, out var last) ? last + ServerConfig.vault_sort_cooldown_minutes.Value * 60 - Time.GetUnixTime() : 0;
                if (OpenByAccount.TryGetValue(player.Account.AccountId, out var page) && page.Viewer == player.Guid.Full && page.IsOpen)
                    open = $"{K(page.IsAttunedPage)}~{page.VaultPageNumber}";
            }
            static string Price(uint wcid)
            {
                var w = DatabaseManager.World.GetCachedWeenie(wcid);
                return w != null && w.PropertiesFloat != null && w.PropertiesFloat.TryGetValue(PropertyFloat.SellPrice, out var v)
                    ? Math.Ceiling(v).ToString(CultureInfo.InvariantCulture) : "";
            }
            var admin = player.Session != null && player.Session.AccessLevel >= AccessLevel.Admin;
            WireSend(player, $"[[VSS]]v=1|near=1|anywhere=1|range=0" +
                $"|max={MaxPages}|items={VaultPage.PageItems}|total={(BoxesKnown ? TotalBoxes(player.Account.AccountId) : -1).ToString(CultureInfo.InvariantCulture)}" +
                $"|sorting={(IsSorting(player.Account.AccountId) ? 1 : 0)}|open={open}|coin={Price(777730301)}|mmd={Price(777730302)}|admin={(admin ? 1 : 0)}" +
                $"|cansort={(ServerConfig.vault_sort_enabled.Value ? 1 : 0)}|wait={(int)Math.Clamp(Math.Ceiling(wait), 0, 86400)}|hold={(player.StorageSlot != null ? 1 : 0)}");
        }

        private static void WireLooks(Player player)
        {
            var coffer = FindStyle("coffer");
            var rows = new List<string>();
            foreach (var key in VendorOrder)
            {
                if (key == "bound")
                {
                    rows.Add($"bound~Personal Storage Pack~{(coffer?.Icon ?? 0x0600218Du):X8}~Bound");
                    continue;
                }
                var s = FindStyle(key);
                if (s != null)
                    rows.Add($"{s.Key}~{W(s.Key == "chest" ? "Storage Pack" : s.Name)}~{s.Icon:X8}~{W(CategoryOf(s))}");   // the item's own name
            }
            WireSend(player, "[[VSL]]looks=" + string.Join(";", rows));
        }

        internal sealed record WireItem(uint Guid, string Name, int Stack, int Tier, uint Type, uint Icon, uint Overlay, uint Underlay, uint Fx,
            string Kind, bool Attuned, uint PageId, uint Damage, uint Slots, uint Wcid, uint Overlay2, int KindOrder, uint Imbues, string Slayer);

        private static string Row(WireItem i) =>
            $"{i.Guid:X8}~{W(i.Name)}~{i.Stack}~{i.Tier}~{i.Type}~{i.Icon:X8}~{i.Overlay:X8}~{i.Underlay:X8}~{i.Fx}~{W(i.Kind)}~{(i.Attuned ? 1 : 0)}~{Hex(i.Damage)}~{Hex(i.Slots)}";

        private static string Hex(uint bits) => bits == 0 ? "" : bits.ToString("X", CultureInfo.InvariantCulture);

        private static WireItem FromObject(WorldObject wo, uint pageId)
        {
            var (order, kind) = Classify(wo);
            return new(wo.Guid.Full, wo.Name ?? "?", wo.StackSize ?? 1, ZoneControl.ZoneCraftGate.TierOf(wo), (uint)wo.ItemType, wo.IconId,
                wo.IconOverlayId ?? 0, wo.IconUnderlayId ?? 0, (uint)(wo.UiEffects ?? 0), kind, (wo.GetProperty(PropertyInt.Attuned) ?? 0) > 0, pageId, (uint)wo.W_DamageType, (uint)(wo.ValidLocations ?? 0),
                wo.WeenieClassId, wo.IconOverlaySecondary ?? 0, order, (uint)RecipeManager.GetImbuedEffects(wo),
                SlayerName((uint)(wo.GetProperty(PropertyInt.SlayerCreatureType) ?? 0), wo.GetProperty(PropertyBool.SlayerAllCreatures) == true));
        }

        /// <summary>Items of pages not in memory, with what the plugin draws (icon, overlay, underlay, effects) and sorts by (worker thread).</summary>
        private static List<WireItem> WireDatabaseItems(List<PageRow> pages)
        {
            if (pages.Count == 0)
                return new List<WireItem>();
            using var ctx = new ShardDbContext();
            var pageIds = pages.Select(p => p.Id).ToList();
            return WireRows(ctx, ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.Container && pageIds.Contains(r.Value))
                .Select(r => new { r.ObjectId, r.Value }).ToList().Select(r => (r.ObjectId, r.Value)).ToList());
        }

        /// <param name="inPage">the items, each with its page</param>
        private static List<WireItem> WireRows(ShardDbContext ctx, List<(uint ObjectId, uint Value)> inPage)
        {
            var rows = new List<WireItem>();
            if (inPage.Count == 0)
                return rows;
            var ids = inPage.Select(r => r.ObjectId).ToList();
            var biotas = ctx.Biota.Where(b => ids.Contains(b.Id)).Select(b => new { b.Id, b.WeenieClassId, b.WeenieType }).ToDictionary(b => b.Id);
            var wcids = biotas.ToDictionary(b => b.Key, b => b.Value.WeenieClassId);
            var names = ctx.BiotaPropertiesString.Where(r => r.Type == (ushort)PropertyString.Name && ids.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
            var intTypes = new[] { (ushort)PropertyInt.ItemType, (ushort)PropertyInt.StackSize, (ushort)PropertyInt.ZcTier, (ushort)PropertyInt.UiEffects,
                (ushort)PropertyInt.WeaponType, (ushort)PropertyInt.ValidLocations, (ushort)PropertyInt.Attuned, (ushort)PropertyInt.DamageType, (ushort)PropertyInt.WeaponAugScaleTier,
                (ushort)PropertyInt.ImbuedEffect, (ushort)PropertyInt.ImbuedEffect2, (ushort)PropertyInt.ImbuedEffect3, (ushort)PropertyInt.ImbuedEffect4, (ushort)PropertyInt.ImbuedEffect5,
                (ushort)PropertyInt.SlayerCreatureType };
            var ints = ctx.BiotaPropertiesInt.Where(r => intTypes.Contains(r.Type) && ids.Contains(r.ObjectId)).Select(r => new { r.ObjectId, r.Type, r.Value }).ToList()
                .GroupBy(r => r.ObjectId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Type, r => r.Value));
            var didTypes = new[] { (ushort)PropertyDataId.Icon, (ushort)PropertyDataId.IconOverlay, (ushort)PropertyDataId.IconUnderlay, (ushort)PropertyDataId.IconOverlaySecondary };
            var dids = ctx.BiotaPropertiesDID.Where(r => didTypes.Contains(r.Type) && ids.Contains(r.ObjectId)).Select(r => new { r.ObjectId, r.Type, r.Value }).ToList()
                .GroupBy(r => r.ObjectId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Type, r => r.Value));
            var allSlayers = ctx.BiotaPropertiesBool.Where(r => r.Type == (ushort)PropertyBool.SlayerAllCreatures && r.Value && ids.Contains(r.ObjectId)).Select(r => r.ObjectId).ToHashSet();
            foreach (var r in inPage)
            {
                var iv = ints.GetValueOrDefault(r.ObjectId) ?? new Dictionary<ushort, int>();
                var dv = dids.GetValueOrDefault(r.ObjectId) ?? new Dictionary<ushort, uint>();
                int I(PropertyInt t, int d = 0) => iv.TryGetValue((ushort)t, out var v) ? v : d;
                uint D(PropertyDataId t) => dv.TryGetValue((ushort)t, out var v) ? v : 0;
                var type = (ItemType)I(PropertyInt.ItemType);
                var (kindOrder, kind) = ClassifyParts(type, (WeaponType)I(PropertyInt.WeaponType), iv.ContainsKey((ushort)PropertyInt.ValidLocations) ? (EquipMask)I(PropertyInt.ValidLocations) : null,
                    wcids.GetValueOrDefault(r.ObjectId), biotas.TryGetValue(r.ObjectId, out var biota) ? (WeenieType)biota.WeenieType : WeenieType.Undef);
                rows.Add(new WireItem(r.ObjectId, names.GetValueOrDefault(r.ObjectId, "?"), I(PropertyInt.StackSize, 1), Math.Max(I(PropertyInt.ZcTier), I(PropertyInt.WeaponAugScaleTier)), (uint)type,
                    D(PropertyDataId.Icon), D(PropertyDataId.IconOverlay), D(PropertyDataId.IconUnderlay), (uint)I(PropertyInt.UiEffects), kind,
                    I(PropertyInt.Attuned) > 0, r.Value, (uint)I(PropertyInt.DamageType), (uint)I(PropertyInt.ValidLocations),
                    wcids.GetValueOrDefault(r.ObjectId), D(PropertyDataId.IconOverlaySecondary), kindOrder,
                    (uint)(I(PropertyInt.ImbuedEffect) | I(PropertyInt.ImbuedEffect2) | I(PropertyInt.ImbuedEffect3) | I(PropertyInt.ImbuedEffect4) | I(PropertyInt.ImbuedEffect5)),
                    SlayerName((uint)I(PropertyInt.SlayerCreatureType), allSlayers.Contains(r.ObjectId))));
            }
            return rows;
        }

        /// <summary>How many items each of these pages has, from the database (worker thread).</summary>
        private static void DatabaseCounts(List<PageRow> pages, Dictionary<uint, int> counts)
        {
            if (pages.Count == 0)
                return;
            var ids = pages.Select(p => p.Id).ToList();
            using var ctx = new ShardDbContext();
            foreach (var g in ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.Container && ids.Contains(r.Value))
                .GroupBy(r => r.Value).Select(g => new { g.Key, Count = g.Count() }))
                counts[g.Key] = g.Count;
        }

        /// <summary>What a plugin still waits to read. One read at a time for a player, the next no sooner than 0.25 s after it began (1.5 s for
        /// everything): a plugin (or a macro) that asks faster gets the newest state a little later, never one read for every time it asked.</summary>
        private sealed class WireReads
        {
            public Player To;
            public bool All, Running, Timer;
            public readonly HashSet<(bool Bound, int Number)> Boxes = new();
            public double Next;
        }

        private static readonly Dictionary<uint, WireReads> WireAsked = new();

        /// <summary><paramref name="only"/> null = everything.</summary>
        private static void WireAsk(Player player, (bool Bound, int Number)? only)
        {
            lock (Sync)
            {
                if (!WireAsked.TryGetValue(player.Guid.Full, out var reads) || reads.To != player)
                    WireAsked[player.Guid.Full] = reads = new WireReads { To = player };
                if (only.HasValue)
                    reads.Boxes.Add(only.Value);
                else
                    reads.All = true;
            }
            WireReadNext(player);
        }

        private static void WireReadNext(Player player)
        {
            (bool Bound, int Number)? only = null;
            lock (Sync)
            {
                if (!WireAsked.TryGetValue(player.Guid.Full, out var reads) || reads.To != player || reads.Running || reads.Timer || (!reads.All && reads.Boxes.Count == 0))
                    return;
                var now = Time.GetUnixTime();
                if (player.Teleporting && reads.Next <= now)
                    reads.Next = now + 1;   // in a portal it would be refused, and the plugin not told of the change
                if (reads.Next > now)
                {
                    reads.Timer = true;
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(Math.Min(reads.Next - now, 2));
                    chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
                    {
                        lock (Sync)
                        {
                            reads.Timer = false;
                            reads.Next = 0;
                        }
                        if (!Gone(player))
                            WireReadNext(player);
                    });
                    chain.EnqueueChain();
                    return;
                }
                reads.Running = true;
                if (reads.All)
                {
                    reads.All = false;
                    reads.Boxes.Clear();
                }
                else
                {
                    only = reads.Boxes.First();
                    reads.Boxes.Remove(only.Value);
                }
                reads.Next = now + (only.HasValue ? 0.25 : 1.5);
            }
            WireItems(player, only, () =>
            {
                lock (Sync)
                    if (WireAsked.TryGetValue(player.Guid.Full, out var reads) && reads.To == player)
                        reads.Running = false;
                if (!Gone(player))
                    WireReadNext(player);
            });
        }

        /// <summary>Every box (and its items) - or one box - as [[VSB]] + [[VSI]] lines. The box list (worker), what is in the boxes in memory (world
        /// queue), the rest from the database and the lines themselves (worker), sent at the pace a client can take (WirePace).
        /// <paramref name="done"/> runs once, however it ends.</summary>
        private static void WireItems(Player player, (bool Bound, int Number)? only, Action done)
        {
            if (!CanUseVault(player, out var why))
            {
                WireRefuse(player, why, say: false);
                done();
                return;
            }
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            var gen = Interlocked.Increment(ref wireGen);
            void Fail(Exception e)
            {
                log.Error($"[VAULT] wire read for {player.Name} failed: {e}");
                done();
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (!Gone(player))
                        WireRefuse(player, "Your storage could not be read - try it again.", say: false);
                }));
            }
            bool Asked(PageRow p) => !only.HasValue || (p.Attuned == only.Value.Bound && p.Number == only.Value.Number);
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e) { Fail(e); return; }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    var notLoaded = new List<PageRow>();
                    var countFromDb = new List<PageRow>();
                    var counts = new Dictionary<uint, int>();   // the box list wants every box's count
                    List<(PageRow Page, WorldObject[] Items)> inMemory;
                    try
                    {
                        inMemory = MemoryItems(pages.Where(Asked), notLoaded);
                        foreach (var (p, inIt) in MemoryItems(pages.Where(p => !Asked(p)), countFromDb))
                            counts[p.Id] = inIt.Length;
                    }
                    catch (Exception e) { Fail(e); return; }
                    Task.Run(() =>
                    {
                        string boxes;
                        List<((bool Bound, int Number) Box, string Line)> lines;
                        try
                        {
                            var items = inMemory.SelectMany(m => m.Items.Select(i => FromObject(i, m.Page.Id))).ToList();
                            items.AddRange(WireDatabaseItems(notLoaded));
                            items = items.DistinctBy(i => i.Guid).ToList();   // one moved between the two reads is in both (as Query, the preview)
                            DatabaseCounts(countFromDb, counts);
                            foreach (var g in items.GroupBy(i => i.PageId))
                                counts[g.Key] = g.Count();
                            (boxes, lines) = WireLines(player.StorageSlot, accountId, pages, items, counts, Asked, gen);
                        }
                        catch (Exception e) { Fail(e); return; }
                        done();
                        WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => WireSendItems(player, boxes, lines, only.HasValue, gen)));
                    });
                }));
            });
        }

        /// <summary>Worker thread.</summary>
        private static (string Boxes, List<((bool Bound, int Number) Box, string Line)> Lines) WireLines(StorageSlot slot, uint accountId, List<PageRow> pages, List<WireItem> items, Dictionary<uint, int> counts,
            Func<PageRow, bool> asked, long gen)
        {
            // the free first strongboxes nobody used yet are shown too (the first put makes them), as the storage slot does - not at the
            // account's limit, where they can never be made
            var roomForMore = CheckTotal(accountId, out _);
            if (roomForMore && pages.All(p => !p.Attuned))
                pages.Add(new PageRow(0, 1, true, null));
            if (roomForMore && pages.All(p => p.Attuned))
                pages.Add(new PageRow(0, 1, false, null));
            var ordered = pages.Where(p => p.Attuned).OrderBy(ListOrder).ThenBy(p => p.Number)
                .Concat(pages.Where(p => !p.Attuned).OrderBy(ListOrder).ThenBy(p => p.Number)).ToList();
            var boxRows = ordered.Select(p => $"{K(p.Attuned)}~{p.Number}~{W(p.Label)}~{p.Style ?? 0}~{ListOrder(p)}~{counts.GetValueOrDefault(p.Id)}~{W(CategoryOf(StyleOf(p.Style)))}~{LookOf(p).Icon:X8}~{W(p.Rule)}~{IconGuid(p):X8}");
            uint IconGuid(PageRow p) => slot?.Boxes.FirstOrDefault(b => b.Number == p.Number && b.Kind == (p.Attuned ? PageKind.Attuned : PageKind.Account)) is SlotBox b ? slot.IconOf(b.Guid) : 0;
            var sort = OrderOf(pages.Where(p => !p.Attuned).MinBy(p => p.Number)?.SortOrder);
            var byPage = items.GroupBy(i => i.PageId).ToDictionary(g => g.Key, g => g.ToList());
            var lines = ordered.Where(asked).Select(p => (Box: (p.Attuned, p.Number), Line:
                $"[[VSI]]box={K(p.Attuned)}~{p.Number}|items=" + string.Join(";", (byPage.GetValueOrDefault(p.Id) ?? new List<WireItem>()).Select(Row)) + $"|gen={gen}")).ToList();
            return ("[[VSB]]boxes=" + string.Join(";", boxRows) + $"|gen={gen}|sort={OrderWords.First(w => w.Value == sort).Key}", lines);
        }

        private static void WireSendItems(Player player, string boxes, List<((bool Bound, int Number) Box, string Line)> lines, bool oneBox, long gen)
        {
            if (Gone(player))
                return;
            if (oneBox)
            {
                lock (Sync)
                    if (WireOut.TryGetValue(player.Guid.Full, out var list) && list.To == player)
                    {
                        if (gen < list.Gen)
                            return;   // a newer full read, with this box in it, is still being sent
                        list.Left.RemoveAll(l => lines.Any(n => n.Box == l.Box));   // an older read of this box
                    }
                WireSend(player, boxes);
                foreach (var (_, line) in lines)
                    WireSend(player, line);
                return;
            }
            WireSend(player, boxes);
            lock (Sync)
            {
                if (WireOut.TryGetValue(player.Guid.Full, out var list) && list.To == player)
                {
                    if (gen < list.Gen)
                        return;   // an older read that took longer
                    // asked again while the last list is still on its way: the newer lines take its place, what was not sent yet first
                    list.Gen = gen;
                    var waiting = list.Left.Select(l => l.Box).ToHashSet();
                    list.Left = lines.OrderBy(l => waiting.Contains(l.Box) ? 0 : 1).ToList();
                    return;
                }
                WireOut[player.Guid.Full] = new WireList { To = player, Gen = gen, Left = lines };
            }
            WirePace(player);
        }

        /// <summary>The boxes of a full list that still go to a plugin. One list at a time for a player.</summary>
        private sealed class WireList
        {
            public Player To;
            public long Gen;
            public List<((bool Bound, int Number) Box, string Line)> Left;
        }

        private static readonly Dictionary<uint, WireList> WireOut = new();

        /// <summary>The next box of the list, then the one after it once the client had time for this one. 100 full strongboxes sent in
        /// 10 s turned the retail client's link chain red (4000 packets behind, 1572 asked for again - 12-13). World queue.</summary>
        private static void WirePace(Player player)
        {
            string line;
            lock (Sync)
            {
                if (!WireOut.TryGetValue(player.Guid.Full, out var list) || list.To != player)
                    return;
                if (Gone(player) || list.Left.Count == 0)
                {
                    WireOut.Remove(player.Guid.Full);
                    return;
                }
                line = list.Left[0].Line;
                list.Left.RemoveAt(0);
            }
            var chain = new ActionChain();   // before the send: an error there does not stop the list
            chain.AddDelaySeconds(Math.Max(0.1, line.Length / (player.PlainStorageSlot ? PlainCharsPerSecond : WireCharsPerSecond)));
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () => WirePace(player));
            chain.EnqueueChain();
            WireSend(player, line);
        }

        private const double WireCharsPerSecond = 60000;   // about 135 packets
        private const double PlainCharsPerSecond = 40000;   // AC:Unreal gives its Lua plugins 32,000 twice a second at best, and drops what waits too long (12-14)

        // ---- moving ----------------------------------------------------------------------------------------------------------

        /// <summary>A stored item back to the player's packs.</summary>
        private static void WireTake(Player player, uint guid)
        {
            if (!CanUseVault(player, out var why))
            {
                WireRefuse(player, why);
                return;
            }
            if (!DirectMoveAllowed(player) || !DirectGapOk(player))
                return;
            if (!LookupBegins(player))
                return;
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            Task.Run(() =>
            {
                List<PageRow> pages;
                uint inBox;   // the strongbox the database has it in; one in memory is asked first
                try
                {
                    pages = Pages(accountId, characterId);
                    using var ctx = new ShardDbContext();
                    inBox = (uint)ctx.BiotaPropertiesIID.Where(r => r.ObjectId == guid && r.Type == (ushort)PropertyInstanceId.Container).Select(r => r.Value).FirstOrDefault();
                }
                catch (Exception e)
                {
                    LookupEnds(characterId);
                    log.Error($"[VAULT] item lookup for {player.Name} failed: {e}");
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        if (!Gone(player))
                            WireRefuse(player, "Your storage could not be read - nothing was moved. Try it again.");
                    }));
                    return;
                }
                LookupEnds(characterId);
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (Gone(player))
                        return;
                    var notLoaded = new List<PageRow>();
                    PageRow box = null;
                    lock (Sync)
                        foreach (var p in pages)
                            if (!Instances.TryGetValue(p.Id, out var page) || !page.InventoryLoaded)
                                notLoaded.Add(p);
                            else if (page.Inventory.ContainsKey(new ObjectGuid(guid)))
                                box = p;
                    box ??= notLoaded.FirstOrDefault(p => p.Id == inBox);
                    if (box == null)
                        WireRefuse(player, "That item is not in your storage any more.");
                    else
                        DirectMove(player, guid, true, box.Attuned, box.Number);
                }));
            });
        }

        /// <summary>An item the player carries into box N (DirectPut checks the item: attuned only to the player's own Personal box, no packs,
        /// a full box refused).</summary>
        private static void WirePut(Player player, uint guid, bool bound, int number)
        {
            if (!CanUseVault(player, out var why))
            {
                WireRefuse(player, why);
                return;
            }
            if (DirectGapOk(player))
                DirectMove(player, guid, false, bound, number);
        }

        private static readonly HashSet<uint> WireMoving = new();   // accounts with a box-to-box move under way

        /// <summary>Box to box, in memory (the way the sort moves items): both boxes loaded, the item out of one and into the other,
        /// all three saved. The account's open box closes first (its chest window would not see the change). Refused, and nothing
        /// moves, when the item is no longer there, the target is full, or an attuned item would leave the player's Personal boxes.</summary>
        private static void WireMove(Player player, uint guid, bool fromBound, int fromNumber, bool toBound, int toNumber)
        {
            if (!CanUseVault(player, out var why))
            {
                WireRefuse(player, why);
                return;
            }
            if ((fromBound == toBound && fromNumber == toNumber) || !DirectGapOk(player))
                return;
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            lock (Sync)
            {
                if (OpenByAccount.TryGetValue(accountId, out var open) && OpenElsewhere(player, open, out var other))
                {
                    WireRefuse(player, other);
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

            try
            {
                VaultPage mineOpen;
                lock (Sync)
                    OpenByAccount.TryGetValue(accountId, out mineOpen);
                if (mineOpen != null)
                    ClosePage(mineOpen, player);
            }
            catch (Exception e)
            {
                // (an exception here left the account at "One move at a time" until a restart, review 12-11)
                log.Error($"[VAULT] wire move for {player.Name}: closing the open box failed: {e}");
                Done();
                WireRefuse(player, "That move could not be done - nothing was moved.");
                return;
            }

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
                        if (!StaysInMemory(r.Id))
                            biotas[r.Id] = DatabaseManager.Shard.BaseDatabase.GetBiota(r.Id);
                    }
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] wire move lookup for {player.Name} failed: {e}");
                    Done();
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                        WireRefuse(player, "Your storage could not be read - nothing was moved. Try it again.")));
                    return;
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    try
                    {
                        if (fromRow == null || toRow == null)
                        {
                            Done();
                            WireRefuse(player, fromRow == null || toNumber != 1 ? "That strongbox is not yours (yet) - a Storage Keeper sells Storage Packs."
                                : CheckTotal(accountId, out var full) ? $"{PlainName(toBound, 1)} is made by your first deposit - put an item in it from your packs."   // the free first one
                                : full);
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
                        ForgetUnloaded(from);
                        ForgetUnloaded(to);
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
                if (IsSorting(player.Account.AccountId))
                {
                    WireRefuse(player, "Your strongboxes are being sorted - move it when they are done.");
                    return;
                }
                if (IsOpenPage(from) || IsOpenPage(to))
                {
                    // opened in the moment between the lookup and now: its chest window would not see a move made here
                    WireRefuse(player, "Close the open strongbox first, then move it again.");
                    return;
                }
                if (MoveBetween(guid, from, to, player.Guid.Full, $"{player.Name} (plugin)", out var item) is string why)
                {
                    WireRefuse(player, why);
                    return;
                }
                SaveItem(item);   // whatever else in them cannot be written
                SaveChangedItems(to, 20);
                SaveChangedItems(from, 20);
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

        /// <summary>One item from one strongbox in memory into another, both closed. Null = done (the caller writes the item and both strongboxes),
        /// else why not (nothing moved). An attuned one goes only into a Personal Strongbox of <paramref name="characterId"/>.</summary>
        private static string MoveBetween(uint guid, VaultPage from, VaultPage to, uint characterId, string who, out WorldObject item)
        {
            var key = new ObjectGuid(guid);
            if (!from.Inventory.TryGetValue(key, out item))
                return $"That item is no longer in {PageName(from)}.";
            if (to.Inventory.Count >= VaultPage.PageItems)
                return $"{PageName(to)} is full.";
            if (item.IsAttunedOrContainsAttuned && !(to.IsAttunedPage && to.VaultCharacter == characterId))
                return $"{item.Name} is attuned - it can only go in its own character's Personal Strongbox.";
            from.BulkMove = to.BulkMove = true;
            try
            {
                if (!from.TryRemoveFromInventory(key, out item))
                    return $"{PageName(from)} would not let go of that item - nothing was moved.";
                if (!to.TryAddToInventory(item, to.Inventory.Count))
                {
                    // never lost: straight back where it was
                    if (!from.TryAddToInventory(item, from.Inventory.Count))
                        log.Error($"[VAULT] move by {who}: {item.Name} 0x{guid:X8} could not go back into 0x{from.Biota.Id:X8} - its saved row still names it");
                    return $"{PageName(to)} would not take {item.Name}.";
                }
            }
            finally
            {
                from.BulkMove = to.BulkMove = false;
            }
            log.Info($"[VAULT] {who} moved {item.Name} 0x{guid:X8} x{item.StackSize ?? 1} from {(from.IsAttunedPage ? "attuned" : "account")} page {from.VaultPageNumber} " +
                $"(0x{from.Biota.Id:X8}) to {(to.IsAttunedPage ? "attuned" : "account")} page {to.VaultPageNumber} (0x{to.Biota.Id:X8})");
            return null;
        }
    }
}
