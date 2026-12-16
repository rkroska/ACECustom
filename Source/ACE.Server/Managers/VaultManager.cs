using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using log4net;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Account Vault - players see "Storage", /storage (owner 2026-10-28; /vault is the Vaulted Dungeons roster). Plan C:\AI\Vault_Build_Plan_2026-10-28.md): pages of 250 items per account (and a few
    /// attuned pages per character), kept in the shard, never placed in the world: a player reaches them through the storage slot in
    /// their packs (VaultManager.Slot).
    ///
    /// Rules that keep items from doubling:
    /// - a page exists once in memory (Instances): once loaded it is reused until it has been closed for a while, so a reopen
    ///   never reads a page from the database while a save of it (or of an item that just left it) is still on its way;
    /// - one open page per account (OpenByAccount), opened only for a character of that account (or of that attuned page);
    /// - a page is never Destroy()ed (that deletes the row and recycles the guid): closing saves it.
    /// Everything that touches a page runs on the world queue.
    /// </summary>
    public static partial class VaultManager
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public enum PageKind { Account, Attuned }

        /// <summary>The Vault Page weenie (owner item range 7777xxxxx, block 77773xxxx).</summary>
        public const uint VaultPageWcid = 777730001;

        /// <summary>A page left closed this long is dropped from memory (its saves are long done); it loads again on its next open.</summary>
        private const double KeepClosedPageSeconds = 1800;
        /// <summary>One loaded only for a sort: 100 strongboxes are 25,000 items in memory (review 12-13).</summary>
        private const double KeepSortedPageSeconds = 120;
        /// <summary>One somebody is about to use: no less than this.</summary>
        private const double KeepAskedPageSeconds = 120;

        private static readonly object Sync = new();
        private static readonly Dictionary<uint, VaultPage> Instances = new();
        private static readonly Dictionary<uint, double> ClosedAt = new();
        private static readonly Dictionary<uint, VaultPage> OpenByAccount = new();
        private static readonly Dictionary<uint, double> LastOpenByAccount = new();

        /// <summary>Every storage reply is a "[Storage] ..." chat line: an answer to a typed command, and readable by a client plugin.</summary>
        public static void Say(Player player, string text) => player.SendMessage("[Storage] " + text);

        // ---- page objects ----------------------------------------------------------------------------------------------------

        /// <summary>Every VaultPage object registers here when it is made (VaultPage ctor).</summary>
        public static void Track(VaultPage page)
        {
            lock (Sync)
            {
                if (Instances.TryGetValue(page.Biota.Id, out var other) && other != page)
                    log.Error($"[VAULT] a second copy of vault page 0x{page.Biota.Id:X8} was made - the first copy stays in use");
                else
                {
                    Instances[page.Biota.Id] = page;
                    TakeRowPlaceLocked(page);
                    if (PendingOrderRows.ContainsKey(page.Biota.Id))
                        LateCopies.Add(page.Biota.Id);   // a row write of its place is under way: the place it was read with may be passed
                }
            }
        }

        private static bool IsOpenPage(VaultPage page)
        {
            lock (Sync)
                return IsOpenPageLocked(page);
        }

        private static bool IsOpenPageLocked(VaultPage page) => OpenByAccount.ContainsValue(page);

        /// <summary>A page loaded for work (a move, a sort, a name, a pack) and not opened: it stays in memory KeepClosedPageSeconds from
        /// NOW. Always re-stamped (review 11-16: an old stamp kept from an earlier close let SweepClosedPages drop the page while a move
        /// was waiting on it - the move then held an orphan copy and the box could be loaded a second time from its row). Under Sync.</summary>
        private static void KeepLoadedLocked(VaultPage page, double seconds = KeepClosedPageSeconds)
        {
            if (IsOpenPageLocked(page))
                return;
            ClosedAt[page.Biota.Id] = Time.GetUnixTime() - KeepClosedPageSeconds + seconds;
            SweepLaterLocked();
        }

        /// <summary>The player has left the world (or is leaving). Player.Session is set once and never null, so it says nothing about
        /// a logout (review 12-11): the online list holds THIS object only while it is logged in - a relog is a new object.</summary>
        private static bool Gone(Player player) =>
            player == null || player.IsLoggingOut || PlayerManager.GetOnlinePlayer(player.Guid) != player;

        /// <summary>True when <paramref name="page"/> is still THE copy of its box in memory (not one the sweep let go).</summary>
        private static bool IsLiveCopy(VaultPage page)
        {
            lock (Sync)
                return Instances.TryGetValue(page.Biota.Id, out var live) && live == page;
        }

        // ---- open ------------------------------------------------------------------------------------------------------------

        /// <summary>True when another character of the account has its storage open: <paramref name="why"/> says which.</summary>
        private static bool OpenElsewhere(Player player, VaultPage open, out string why)
        {
            why = null;
            if (open == null || open.Viewer == 0 || open.Viewer == player.Guid.Full)
                return false;
            why = $"Your storage is open on {PlayerManager.GetOnlinePlayer(open.Viewer)?.Name ?? "another character"}. Close it there first.";
            return true;
        }

        /// <summary>The page's id (and its row, when it is not in memory) on a worker thread; then <paramref name="then"/> on the world queue.</summary>
        private static void LookupPage(Player player, PageKind kind, int number, Action<uint?, Biota> then, Action failed = null)
        {
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            if (!LookupBegins(player))
            {
                failed?.Invoke();
                return;
            }
            Task.Run(() =>
            {
                uint? pageId = null;
                Biota biota = null;
                try
                {
                    ReadBoxes();
                    pageId = BoxId(kind, accountId, characterId, number);
                    if (pageId.HasValue && !StaysInMemory(pageId.Value))
                        biota = DatabaseManager.Shard.BaseDatabase.GetBiota(pageId.Value);
                }
                catch (Exception e)
                {
                    // never handed on as "no such strongbox": the player was told to buy a box they own (review 12-11)
                    LookupEnds(characterId);
                    log.Error($"[VAULT] page lookup for {player.Name} failed: {e}");
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        failed?.Invoke();
                        if (Gone(player))
                            return;
                        const string why = "Your storage could not be read - nothing was changed. Try it again.";
                        if (WireSubscribed(player))
                            WireRefuse(player, why);
                        else
                            Say(player, why);
                    }));
                    return;
                }
                LookupEnds(characterId);
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => then(pageId, biota)));
            });
        }

        // lookups under way, per character: a macro can ask as fast as it can type (as Query's limit, 12-13)
        private static readonly Dictionary<uint, int> LookupsRunning = new();
        private const int MaxLookupsPerPlayer = 4;

        /// <summary>False = too many at once; the player has been told. Every true needs one LookupEnds.</summary>
        private static bool LookupBegins(Player player)
        {
            lock (Sync)
            {
                var running = LookupsRunning.GetValueOrDefault(player.Guid.Full);
                if (running < MaxLookupsPerPlayer)
                {
                    LookupsRunning[player.Guid.Full] = running + 1;
                    return true;
                }
            }
            const string wait = "One moment - your storage is still being read.";
            if (WireSubscribed(player))
                WireRefuse(player, wait);
            else
                Say(player, wait);
            return false;
        }

        private static void LookupEnds(uint characterId)
        {
            lock (Sync)
            {
                var left = LookupsRunning.GetValueOrDefault(characterId) - 1;
                if (left > 0)
                    LookupsRunning[characterId] = left;
                else
                    LookupsRunning.Remove(characterId);
            }
        }

        private static bool CanUseVault(Player player, out string why)
        {
            why = null;
            if (!ServerConfig.vault_enabled.Value) { why = "Storage is closed right now."; return false; }
            if (player.Account == null || player.CurrentLandblock == null) { why = "Your storage cannot be reached from here."; return false; }
            if (IsSorting(player.Account.AccountId)) { why = "Your strongboxes are being sorted - one moment."; return false; }
            if (player.IsOlthoiPlayer) { why = "Olthoi have no use for storage."; return false; }
            if (player.Teleporting) { why = "Wait until you have arrived."; return false; }
            return true;
        }

        /// <summary>The page object: the copy in memory, else one made from its row, else a new page (world queue). Null = refused
        /// (the player has been told). <paramref name="newGuid"/>: the guid the client was already told for it, if it is made now.</summary>
        private static VaultPage ResolvePage(Player player, PageKind kind, uint accountId, int number, uint? pageId, Biota biota, bool granted = false, uint newGuid = 0)
        {
            VaultPage page = null;
            pageId ??= BoxId(kind, accountId, player.Guid.Full, number);   // made since the lookup: a second request must not make a second one
            if (pageId.HasValue)
            {
                page = LoadedPage(pageId.Value, biota);
                if (page == null)
                {
                    log.Error($"[VAULT] ({kind} {number} of {player.Name})");
                    Say(player, "That strongbox could not be opened. Please tell a GM.");
                    return null;
                }
            }
            else
            {
                // a NEW strongbox: only the free first one, or one a Storage Pack pays for (owner 11-14, VaultManager.Limits)
                if (!NewPageAllowed(player.Guid.Full, kind, accountId, number, granted, out var refused))
                {
                    Say(player, refused);
                    return null;
                }
                page = MakePage(player.Guid.Full, kind, accountId, number, newGuid);
                if (page == null)
                {
                    Say(player, "Storage is not set up on this server yet.");
                    return null;
                }
                if (newGuid == 0)   // the slot lists it under the guid it had made up for it
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => RefreshSlot(player)));
            }

            if (!page.BelongsTo(player))
            {
                log.Error($"[VAULT] {player.Name} was handed page 0x{page.Biota.Id:X8} that is not theirs - refused");
                Say(player, "That strongbox could not be opened. Please tell a GM.");
                return null;
            }

            return page;
        }

        /// <summary>The copy of a strongbox in memory, else one made from its row. Null = neither. World queue.</summary>
        private static VaultPage LoadedPage(uint pageId, Biota biota)
        {
            VaultPage page;
            lock (Sync)
                Instances.TryGetValue(pageId, out page);
            if (page == null && biota != null)
                page = WorldObjectFactory.CreateWorldObject(biota) as VaultPage;
            if (page == null)
                log.Error($"[VAULT] page 0x{pageId:X8} could not be loaded");
            return page;
        }

        /// <summary>A new strongbox that NewPageAllowed allowed (world queue). Null = the storage is not set up.</summary>
        private static VaultPage MakePage(uint characterId, PageKind kind, uint accountId, int number, uint newGuid = 0)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(VaultPageWcid);
            if (weenie == null || WorldObjectFactory.CreateWorldObject(weenie, newGuid != 0 ? new ObjectGuid(newGuid) : GuidManager.NewDynamicGuid()) is not VaultPage page)
            {
                log.Error($"[VAULT] weenie {VaultPageWcid} is missing or not a Storage weenie - the vault cannot make pages");
                return null;
            }
            if (kind == PageKind.Account)
                page.VaultAccount = accountId;
            else
                page.VaultCharacter = characterId;
            page.VaultPageNumber = number;
            lock (Sync)
                AddBoxLocked(new BoxEntry(page.Biota.Id, kind, kind == PageKind.Account ? accountId : characterId, number, accountId));
            SaveItem(page);   // until it is written, and before anything in it is (WithOtherHalves)
            log.Info($"[VAULT] new {(kind == PageKind.Account ? $"account {accountId}" : $"attuned (0x{characterId:X8})")} page {number} = 0x{page.Biota.Id:X8}");
            return page;
        }

        /// <summary>"Bows (#3)", "Arrows (personal #1)": its name, then its number for commands (owner 11-14); one without a name is
        /// "Strongbox (#3)", "Strongbox (personal #1)" - every one the same way (owner 12-14). Owner 10-28: never "page".</summary>
        public static string PageName(VaultPage page) => PageName(page.IsAttunedPage, page.VaultPageNumber, page.GetProperty(PropertyString.VaultPageLabel));

        /// <summary>"Strongbox (#3)", "Strongbox (personal #1)": a strongbox by its number.</summary>
        public static string PlainName(bool bound, int number) => PageName(bound, number, null);

        private static string PageName(bool bound, int number, string label)
        {
            var name = string.IsNullOrEmpty(label) ? "Strongbox" : label;
            return bound ? $"{name} (personal #{number})" : $"{name} (#{number})";
        }

        /// <summary>/storage rename 3 Bows (or with no label: clears it). The page is made if it does not exist yet.</summary>
        public static void NamePage(Player player, PageKind kind, int number, string label)
        {
            if (!CanUseVault(player, out var why))
            {
                Say(player, why);
                return;
            }
            // (a strongbox that exists always opens; a new one is decided by Limits.NewPageAllowed / a Storage Pack - review 12-11)
            if (number < 1 || number > MaxBoxNumber)
            {
                Say(player, $"There is no {(kind == PageKind.Account ? "Strongbox" : "Personal Strongbox")} {number}. /storage boxes lists yours.");
                return;
            }
            label = (label ?? "").Trim();
            if (WhyNotLabel(label) is string bad)
            {
                Say(player, bad);
                return;
            }
            var accountId = player.Account.AccountId;
            LookupPage(player, kind, number, (pageId, biota) =>
            {
                if (Gone(player))
                    return;
                if (IsSorting(accountId))   // begun since it was asked: the sort leaves named strongboxes alone, and chose them already
                {
                    Say(player, "Your strongboxes are being sorted - name it when they are done.");
                    return;
                }
                var page = ResolvePage(player, kind, accountId, number, pageId, biota);
                if (page == null)
                    return;
                SetLabel(page, label);
                lock (Sync)
                    KeepLoadedLocked(page);   // a page loaded only to name it leaves memory like a closed one
                ListChanged(player);   // the storage slot and the plugin show the new name
                var plain = PlainName(kind == PageKind.Attuned, number);
                Say(player, label.Length == 0 ? $"{plain} has no name now."
                    : $"{plain} is now '{label}'. Commands take its name or {(kind == PageKind.Attuned ? "p" : "")}{number}.");
            });
        }

        public const int MaxLabel = 24;
        private static readonly System.Text.RegularExpressions.Regex NumberAtEnd = new(@"\(\s*(personal\s*)?#\s*\d+\s*\)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Why this (trimmed) text cannot be a strongbox's name; null = it can. Empty = no name.</summary>
        internal static string WhyNotLabel(string label)
        {
            if (label.Length > MaxLabel || label.Any(c => c < ' ' || c >= '~' || c == '|' || c == '"' || c == ';' || c == '='))
                return $"A strongbox name is up to {MaxLabel} plain letters, digits and spaces.";
            if (TryBoxNumber(label, out _, out _))
                return "A strongbox name cannot look like another strongbox's number (3, p1, Strongbox (#3)) - commands would take it as that one.";
            return NumberAtEnd.IsMatch(label) ? "A strongbox name cannot end in a number like (#3) - it shows its own number after the name." : null;
        }

        private static void SetLabel(VaultPage page, string label)
        {
            if (label.Length == 0)
                page.RemoveProperty(PropertyString.VaultPageLabel);
            else
                page.SetProperty(PropertyString.VaultPageLabel, label);
            // the player's own name now: /storage sort leaves it (and its items) alone - a sort-given name kept the flag before,
            // so the next sort took the player's name away (11-14)
            page.RemoveProperty(PropertyBool.VaultPageAutoLabel);
            SaveChangedItems(page, 20);
        }

        /// <summary>The page's items finished loading (VaultPage.OnInitialInventoryLoadCompleted).</summary>
        public static void OnPageLoaded(VaultPage page)
        {
            if (page.PendingViewer != null)
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => ShowBox(page)));
        }

        private static uint PackWithRoom(Player player)
        {
            if (player.GetFreeInventorySlots(false) > 0)
                return player.Guid.Full;
            foreach (var pack in player.Inventory.Values.OfType<Container>())
                if (pack.GetFreeInventorySlots(false) > 0)
                    return pack.Guid.Full;
            return 0;
        }

        /// <summary>/storage put: an item the player carries onto their open page, through the normal move (every check of a drag).</summary>
        public static void PutItem(Player player, uint itemGuid)
        {
            var page = player.OpenStrongbox;
            if (page == null || !page.IsOpen || page.Viewer != player.Guid.Full)
            {
                Say(player, "Open a strongbox first (the storage pack beside your inventory).");
                return;
            }
            var item = player.FindObject(itemGuid, Player.SearchLocations.MyInventory, out _, out _, out var wielded);
            if (item == null || wielded)
            {
                Say(player, "You are not carrying that item (worn items have to come off first).");
                return;
            }
            if (item is Container || item.UseBackpackSlot)
            {
                Say(player, WhyNotPack(item) + ".");
                return;
            }
            if (WhyNotStored(item) is string excluded)
            {
                Say(player, $"{excluded}.");
                return;
            }
            if (item.IsAttunedOrContainsAttuned && !page.AcceptsAttunedFrom(player))
            {
                Say(player, $"{item.Name} is attuned - it can only go in your Personal Strongbox.");
                return;
            }
            if (page.Inventory.Count >= VaultPage.PageItems)
            {
                Say(player, $"{page.Name} is full.");
                return;
            }
            player.HandleActionPutItemInContainer(itemGuid, page.Guid.Full, 0);
        }

        // ---- close -----------------------------------------------------------------------------------------------------------

        /// <summary>The window closed, a page change, the watch, a plugin move, a sort: close it and put it away. No player = none to tell.</summary>
        public static void ClosePage(VaultPage page, Player player)
        {
            if (page.IsOpen)
                page.FinishClose(player);
            else
                Retire(page);
        }

        /// <summary>The page was closed (VaultPage.FinishClose).</summary>
        public static void OnPageClosed(VaultPage page, Player player) => Retire(page);

        private static void Retire(VaultPage page)
        {
            var waitingFor = page.PendingViewer;
            var shownTo = page.ShownTo;
            page.PendingViewer = null;
            page.ShownTo = null;
            if (shownTo != null && shownTo.OpenStrongbox == page)
                shownTo.OpenStrongbox = null;
            lock (Sync)
            {
                foreach (var k in OpenByAccount.Where(kv => kv.Value == page).Select(kv => kv.Key).ToList())
                    OpenByAccount.Remove(k);
                ClosedAt[page.Biota.Id] = Time.GetUnixTime();
                SweepLaterLocked();
            }
            if (shownTo != null)
            {
                if (page.Chest != null && !Gone(shownTo))
                    shownTo.Session.Network.EnqueueSend(new GameMessageDeleteObject(page.Chest));
                page.Chest = null;
                log.Info($"[VAULT] page 0x{page.Biota.Id:X8} ({(page.IsAttunedPage ? "attuned" : $"account {page.VaultAccount}")} page {page.VaultPageNumber}) closed, {page.Inventory.Count} item(s)");
                if (!Gone(shownTo) && shownTo.StorageSlot?.Find(page.Guid.Full)?.Shown is Container shown && (shown.Name != PageName(page) || !LookOf(page).IsOn(shown)))
                    RefreshSlot(shownTo);   // renamed or given a look while it was open
            }
            if (!Gone(waitingFor))
                waitingFor.SendUseDoneEvent();   // put away before its window opened: the double-click is answered, or the client stays busy

            SaveChangedItems(page, 20);   // its own row too
        }

        /// <summary>A strongbox's items with changes not yet written, written as it is put away: a save asked for while the item's last
        /// save was still writing is skipped (WorldObject.SaveBiotaToDatabase), and nothing else saves it later - a strongbox is
        /// in no landblock. Tried again every 0.5 s while a
        /// save is still under way (review 12-10: two quick splits / merges could leave a stack at its older size).</summary>
        private static void SaveChangedItems(VaultPage page, int triesLeft, bool alone = false)
        {
            if (!IsLiveCopy(page))
                return;   // a stray second copy: its items are not the ones in use - never written over them
            if (page.PlacesUnsaved)
                PlacesChanged(page);
            var busy = 0;
            var toSave = new List<WorldObject>();
            foreach (var item in page.Inventory.Values.Prepend(page))   // its own row too
            {
                if (!item.ChangesDetected || item.IsDestroyed || item.SuppressShardPersistence)
                    continue;
                if (item.SaveInProgress)
                    busy++;
                else
                    toSave.Add(item);
            }
            SaveTogether(page, toSave, alone);
            if (busy == 0)
                return;
            if (triesLeft <= 0)
            {
                // (a save that never answered - the shared batch save has no answer when it throws - keeps its mark for good: no save of the
                // item would run again)
                log.Warn($"[VAULT] page 0x{page.Biota.Id:X8}: {busy} item(s) still saving after 10 s - written now whatever that save does");
                SaveTogether(page, page.Inventory.Values.Prepend(page).Where(i => i.ChangesDetected && !i.IsDestroyed && !i.SuppressShardPersistence).ToList(), alone);
                return;
            }
            var chain = new ActionChain();
            chain.AddDelaySeconds(0.5);
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () => SaveChangedItems(page, triesLeft - 1, alone));
            chain.EnqueueChain();
        }

        private static long saveTogetherSequence;

        /// <summary>One drop at the front renumbers every item of a strongbox: 250 saves of their own held the shared save queue for over
        /// 10 s (12-13). Written in chunks instead, so other saves get their turn between them. One alone too: a save of its own stamps its
        /// time after it clears "changed" (WorldObject.SaveBiotaToDatabase), so it would stay "changed" and the strongbox never leave
        /// memory (SweepClosedPages).
        /// World queue.</summary>
        private static void SaveTogether(VaultPage page, List<WorldObject> items, bool alone)
        {
            foreach (var chunk in items.Chunk(alone ? 1 : 32))
            {
                var tokens = MarkSaving(chunk);
                // a key of its own each time: the save queue replaces a waiting task that has the same one
                DatabaseManager.Shard.SaveBiotasTogether(() => WithOtherHalves(chunk, 0), saved =>
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        MarkSaved(chunk, tokens, saved);
                        if (saved)
                            return;
                        log.Error($"[VAULT] a batch of {chunk.Length} strongbox item(s) was not written, first 0x{chunk[0].Guid.Full:X8} - kept in memory and tried again");
                        RetrySave(page);
                    })), $"Vault : {System.Threading.Interlocked.Increment(ref saveTogetherSequence)}");
            }
        }

        /// <summary>VaultPage.Destroy: never. The page is put away (saved) and the attempt is logged.</summary>
        public static void RefuseDestroy(VaultPage page, bool fromLandblockUnload)
        {
            log.Error($"[VAULT] refused to destroy storage page 0x{page.Biota.Id:X8} ({(page.IsAttunedPage ? "attuned" : $"account {page.VaultAccount}")} " +
                $"page {page.VaultPageNumber}, {page.Inventory.Count} item(s)){(fromLandblockUnload ? " on landblock unload" : "")} - put away instead{Environment.NewLine}{Environment.StackTrace}");
            if (page.IsOpen)
                page.FinishClose(PlayerManager.GetOnlinePlayer(page.Viewer));
            else
                Retire(page);
        }

        /// <summary>/storage close.</summary>
        public static void CloseFor(Player player)
        {
            var page = player.OpenStrongbox;
            if (page == null)
            {
                Say(player, "You have no strongbox open.");
                return;
            }
            ClosePage(page, player);
            player.SendMessage($"[Storage] {page.Name} closed.");
        }

        public static void LogMove(VaultPage page, WorldObject item, bool deposit)
        {
            if (item == null)
                return;
            var viewer = PlayerManager.GetOnlinePlayer(page.Viewer);
            WireChanged(viewer, page);   // the storage plugin re-reads this box
            LogMove(viewer?.Name ?? $"0x{page.Viewer:X8}", page, item, deposit);
        }

        private static void LogMove(string who, VaultPage page, WorldObject item, bool deposit, string from = "") =>
            log.Info($"[VAULT] {who} {(deposit ? "stored" : "took")} {item.Name} 0x{item.Guid.Full:X8} x{item.StackSize ?? 1} " +
                $"{(deposit ? "on" : "from")} {(page.IsAttunedPage ? "attuned" : $"account {page.VaultAccount}")} page {page.VaultPageNumber} (0x{page.Biota.Id:X8}){from}");

        // ---- the database side: pages and their items without loading them ---------------------------------------------------

        public sealed record PageRow(uint Id, int Number, bool Attuned, string Label, int? Style = null, int? Order = null,
            uint? Icon = null, uint? Overlay = null, uint? Underlay = null, string Rule = null, int? SortOrder = null);
        public sealed record ItemRow(uint Guid, string Name, int Tier, int Stack, PageRow Page);

        public static string WhyNotPack(WorldObject item) => item is Container
            ? $"Packs cannot go into storage - store what is in {item.Name} instead" : $"{item.Name} takes a pack slot, so it cannot go into storage";

        /// <summary>The items of the pages that are in memory (their database rows may still be on their way) - world queue only, the
        /// pages' inventories change there. The pages left over are read from the database.</summary>
        private static List<(PageRow Page, WorldObject[] Items)> MemoryItems(IEnumerable<PageRow> pages, List<PageRow> notLoaded)
        {
            var rows = new List<(PageRow, WorldObject[])>();
            foreach (var p in pages)
            {
                VaultPage page;
                lock (Sync)
                    Instances.TryGetValue(p.Id, out page);
                if (page != null && page.InventoryLoaded)
                    rows.Add((p, page.Inventory.Values.ToArray()));   // what is read from each of them, on a worker: 25,000 after a sort
                else
                    notLoaded.Add(p);
            }
            return rows;
        }

        /// <summary>The stored items of pages that are not in memory, from the database (worker thread).</summary>
        private static List<ItemRow> DatabaseItems(List<PageRow> pages)
        {
            var rows = new List<ItemRow>();
            if (pages.Count == 0)
                return rows;

            using var ctx = new ShardDbContext();
            var pageIds = pages.Select(p => p.Id).ToList();
            var inPage = ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.Container && pageIds.Contains(r.Value))
                .Select(r => new { r.ObjectId, r.Value }).ToList();
            var itemIds = inPage.Select(r => r.ObjectId).ToList();
            var names = ctx.BiotaPropertiesString.Where(r => r.Type == (ushort)PropertyString.Name && itemIds.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
            var tiers = ctx.BiotaPropertiesInt.Where(r => r.Type == (ushort)PropertyInt.ZcTier && itemIds.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
            var stacks = ctx.BiotaPropertiesInt.Where(r => r.Type == (ushort)PropertyInt.StackSize && itemIds.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
            var byId = pages.ToDictionary(p => p.Id);
            foreach (var r in inPage)
                rows.Add(new ItemRow(r.ObjectId, names.GetValueOrDefault(r.ObjectId, "?"), tiers.GetValueOrDefault(r.ObjectId), stacks.GetValueOrDefault(r.ObjectId, 1), byId[r.Value]));
            return rows;
        }

        // whole-account reads under way, per player: a macro on /storage find piled them up without limit (review 12-11)
        private static readonly Dictionary<uint, int> QueriesRunning = new();
        private const int MaxQueriesPerPlayer = 3;

        /// <summary>/storage list, find, boxes, get, the plugin's take: the account's strongboxes and every item in them -
        /// the page list from the database (worker), the in-memory pages' items on the world queue, the rest from the database
        /// (worker). <paramref name="answer"/> runs on the world queue (as every other vault step: an answer handed to the player's
        /// own queue was dropped once the player had left their landblock - review 12-11); not at all for a player who has left.</summary>
        public static void Query(Player player, Action<List<PageRow>, List<ItemRow>> answer)
        {
            if (!CanUseVault(player, out var why))
            {
                Say(player, why);
                return;
            }
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            bool tooMany;
            lock (Sync)
            {
                var running = QueriesRunning.GetValueOrDefault(characterId);
                tooMany = running >= MaxQueriesPerPlayer;
                if (!tooMany)
                    QueriesRunning[characterId] = running + 1;
            }
            if (tooMany)
            {
                Tell("One moment - your storage is still being read.");
                return;
            }
            void Tell(string text)
            {
                if (WireSubscribed(player))
                    WireRefuse(player, text);   // the chat line and the plugin's error line
                else
                    Say(player, text);
            }
            void Done()
            {
                lock (Sync)
                {
                    var left = QueriesRunning.GetValueOrDefault(characterId) - 1;
                    if (left > 0)
                        QueriesRunning[characterId] = left;
                    else
                        QueriesRunning.Remove(characterId);
                }
            }
            void Fail(Exception e)
            {
                log.Error($"[VAULT] query for {player.Name} failed: {e}");
                Done();
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (!Gone(player))
                        Tell("Your storage could not be read - try it again.");
                }));
            }

            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e) { Fail(e); return; }

                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    List<PageRow> notLoaded;
                    List<(PageRow Page, WorldObject[] Items)> inMemory;
                    try
                    {
                        notLoaded = new List<PageRow>();
                        inMemory = MemoryItems(pages, notLoaded);
                    }
                    catch (Exception e) { Fail(e); return; }

                    Task.Run(() =>
                    {
                        List<ItemRow> items;
                        try
                        {
                            items = inMemory.SelectMany(m => m.Items.Select(i => new ItemRow(i.Guid.Full, i.Name ?? "?", i.GetProperty(PropertyInt.ZcTier) ?? 0, i.StackSize ?? 1, m.Page))).ToList();
                            items.AddRange(DatabaseItems(notLoaded));
                            items = items.DistinctBy(i => i.Guid).ToList();   // one moved between the two reads is in both
                        }
                        catch (Exception e) { Fail(e); return; }

                        Done();
                        log.Info($"[VAULT] {player.Name} query: {pages.Count} page(s), {items.Count} item(s)");
                        WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                        {
                            if (!Gone(player))
                                answer(pages, items);
                        }));
                    });
                }));
            });
        }

        /// <summary>Items in words (/storage find, list, get): one line for all of a name and tier in one strongbox.</summary>
        public static IEnumerable<string> Lines(IEnumerable<ItemRow> rows, bool withBox = true) =>
            rows.GroupBy(r => (r.Page.Id, r.Name, r.Tier)).Select(g =>
            {
                var r = g.First();
                var n = g.Sum(i => (long)i.Stack);
                return $"[Storage] {(withBox ? PageName(r.Page.Attuned, r.Page.Number, LabelOf(r.Page)) + ": " : "")}{r.Name}{(r.Tier > 0 ? $", tier {r.Tier}" : "")}{(n > 1 ? $" ({n})" : "")}";
            });
    }
}
