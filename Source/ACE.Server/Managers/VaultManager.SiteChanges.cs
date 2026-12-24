using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// What the website's Storage page changes (owner 12-14): a strongbox's name and its place in the list, an item's place in it, and items moved between strongboxes (no character needed) or to and
    /// from the packs of a character that is in the game. Every move runs the plugin's own code (MoveBetween, TakeOut, PutIn): the same refusals, the
    /// same saves, the same log lines. StorageController has checked that all of it belongs to who asks. The web request waits; every step runs on the
    /// world queue, and looks again there at everything that may have changed since the last one.
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>Not done, and why, as the player reads it.</summary>
        public sealed class SiteRefusedException : Exception
        {
            public SiteRefusedException(string why) : base(why) { }
        }

        /// <summary>A strongbox (0 = the free first one, not made yet) or a character's packs.</summary>
        public readonly record struct SitePlace(bool IsBox, uint Id);

        public sealed record SiteStayed(uint Guid, string Name, string Why);
        /// <param name="BoxId">the strongbox the items went to (the free first one has its id from now on), null = packs</param>
        /// <param name="Stopped">why it ended before all of them were looked at, else null</param>
        public sealed record SiteMoved(uint? BoxId, List<uint> Moved, List<SiteStayed> Stayed, string Stopped);

        public const int SiteMostAtOnce = VaultPage.PageItems;
        private const int SiteItemsPerStep = 25;   // in the packs each one is told to the client: not 250 in one tick
        private static readonly TimeSpan SiteStepGap = TimeSpan.FromMilliseconds(250);

        /// <summary>Runs <paramref name="change"/> on the world queue - or never: when the world does not get to it in time it is called off, so "not
        /// done" is always true.</summary>
        private static async Task<T> OnWorldQueueOrNever<T>(Func<T> change)
        {
            var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = 0;   // 1 = begun, 2 = called off
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
            {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
                    return;
                try { answer.TrySetResult(change()); }
                catch (Exception e) { answer.TrySetException(e); }
            }));
            if (await Task.WhenAny(answer.Task, Task.Delay(SiteWait)) != answer.Task && Interlocked.CompareExchange(ref state, 2, 0) == 0)
                throw new SiteRefusedException("The server is too busy right now. Try it again in a moment.");
            return await answer.Task;
        }

        /// <summary>The account's character in the game, or null. World queue.</summary>
        private static Player OnlineOf(uint accountId) => PlayerManager.GetAllOnline().FirstOrDefault(p => p.Account?.AccountId == accountId && !Gone(p));

        /// <summary>Why nothing of this account's storage may change right now; null = it may.</summary>
        private static string WhySiteClosed(uint accountId) =>
            !ServerConfig.vault_enabled.Value ? "Storage is closed right now."
            : IsSorting(accountId) ? "Your strongboxes are being sorted - one moment." : null;

        private static string WhyNoSiteMove() => ServerConfig.vault_site_move.Value ? null : "Moving items on the website is switched off right now.";

        private static void SiteCheck(string why)
        {
            if (why != null)
                throw new SiteRefusedException(why);
        }

        /// <summary>The strongbox in memory: the copy there is, else one made from its row; its items may still be on their way.</summary>
        private static async Task<VaultPage> SitePage(uint accountId, uint boxId)
        {
            ReadBoxes();
            var id = boxId != 0 ? boxId : BoxId(PageKind.Account, accountId, 0, 1);   // the free first one was made since the website was told
            var biota = id is uint known && !StaysInMemory(known) ? DatabaseManager.Shard.BaseDatabase.GetBiota(known) : null;
            return await OnWorldQueueOrNever(() =>
            {
                SiteCheck(WhySiteClosed(accountId));
                var made = id == null;
                id ??= BoxId(PageKind.Account, accountId, 0, 1);
                VaultPage page;
                if (id is uint pageId)
                {
                    page = LoadedPage(pageId, biota);
                    var owner = page == null ? null : page.IsAttunedPage ? PlayerManager.FindByGuid(page.VaultCharacter.Value)?.Account?.AccountId : (uint?)page.VaultAccount;
                    if (owner != accountId)
                        throw new SiteRefusedException(page == null ? "That strongbox could not be opened. Please tell a GM." : "There is no such strongbox.");
                }
                else
                {
                    if (!NewPageAllowed(0, PageKind.Account, accountId, 1, false, out var refused))
                        throw new SiteRefusedException(refused);
                    page = MakePage(0, PageKind.Account, accountId, 1) ?? throw new SiteRefusedException("Storage is not set up on this server yet.");
                }
                lock (Sync)
                    KeepLoadedLocked(page, KeepAskedPageSeconds);
                if (made && OnlineOf(accountId) is Player online)
                    ListChanged(online);
                return page;
            });
        }

        /// <summary>A strongbox's new name; empty = none. Its id comes back (the free first one is made by this).</summary>
        public static async Task<uint> SiteRename(uint accountId, uint boxId, string label)
        {
            label = (label ?? "").Trim();
            SiteCheck(WhyNotLabel(label));
            var page = await SitePage(accountId, boxId);
            return await OnWorldQueueOrNever(() =>
            {
                SiteCheck(WhySiteClosed(accountId));   // a sort leaves named strongboxes alone, and chose them already
                if (!IsLiveCopy(page))
                    throw new SiteRefusedException("That strongbox was put away meanwhile. Try it again.");
                SetLabel(page, label);
                lock (Sync)
                    KeepLoadedLocked(page, KeepAskedPageSeconds);
                var plain = PageName(page.IsAttunedPage, page.VaultPageNumber, null);
                log.Info($"[VAULT] account {accountId} named {plain} (0x{page.Biota.Id:X8}) '{label}' (website)");
                if (OnlineOf(accountId) is Player online)
                {
                    ListChanged(online);
                    Say(online, label.Length == 0 ? $"{plain} has no name now (changed on the website)." : $"{plain} is now '{label}' (changed on the website).");
                }
                return page.Biota.Id;
            });
        }

        /// <summary>The strongboxes of one kind in a new order, all of them: the account's, or the Personal ones of one character.</summary>
        public static async Task SiteOrder(uint accountId, IReadOnlyList<uint> boxIds)
        {
            ReadBoxes();
            BoxEntry first;
            lock (Sync)
                BoxesById.TryGetValue(boxIds[0], out first);
            if (first == null || boxIds.Count != boxIds.Distinct().Count() || !BoxesOf(first.Kind, first.Owner).Select(b => b.Id).ToHashSet().SetEquals(boxIds))
                throw new SiteRefusedException("Your strongboxes have changed meanwhile. Look at the list and try it again.");
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await OnWorldQueueOrNever(() =>
            {
                SiteCheck(WhySiteClosed(accountId));
                SavePlaces(boxIds.Select((id, i) => (id, i + 1)).ToList(), $"account {accountId} (website)", written =>
                {
                    answer.TrySetResult(written);
                    if (!written)
                        return;
                    log.Info($"[VAULT] account {accountId} {(first.Kind == PageKind.Attuned ? $"Personal (0x{first.Owner:X8})" : "account")} order: {string.Join(",", boxIds.Select(id => $"0x{id:X8}"))} (website)");
                    if (OnlineOf(accountId) is Player online)
                        ListChanged(online);
                });
                return true;
            });
            bool written;
            try
            {
                written = await answer.Task.WaitAsync(SiteWait);
            }
            catch (TimeoutException)   // the write may still be done: not "could not be done"
            {
                throw new SiteRefusedException("The new order is still being saved - look at your storage again in a moment.");
            }
            if (!written)
                throw new SiteRefusedException("The new order could not be saved. Try it again.");
        }

        /// <summary>An item to another place in its strongbox: right before or after <paramref name="onto"/>. As the game shows them, too.</summary>
        public static async Task SitePlaceItem(uint accountId, uint boxId, uint guid, uint onto, bool after)
        {
            SiteCheck(WhyNoSiteMove());
            var page = await SitePage(accountId, boxId);
            await SiteItemsLoaded(new[] { page });
            await OnWorldQueueOrNever(() =>
            {
                SiteCheck(WhySiteClosed(accountId));
                SiteCheck(WhyNoSiteMove());
                if (!IsLiveCopy(page))
                    throw new SiteRefusedException("That strongbox was put away meanwhile. Try it again.");
                var items = page.Inventory.Values.OrderBy(i => i.PlacementPosition ?? 0).ToList();
                var item = items.Find(i => i.Guid.Full == guid);
                var next = items.Find(i => i.Guid.Full == onto);
                if (item == null || next == null || item == next)
                    throw new SiteRefusedException("Something in that strongbox has changed meanwhile. Look at it and try it again.");
                SiteUses(page);
                items.Remove(item);
                items.Insert(items.IndexOf(next) + (after ? 1 : 0), item);
                page.Rearrange(items);
                SaveChangedItems(page, 20);   // one with changes of its own is not in the write of the places
                if (OnlineOf(accountId) is Player online && page.BelongsTo(online))
                    WireChanged(online, page);   // the plugin's list shows the new order too, as after a website move
                return true;
            });
        }

        /// <summary>World queue: it stays in memory for now, and its window in the game, which would not see what is done here, closes.</summary>
        private static void SiteUses(VaultPage page)
        {
            lock (Sync)
                KeepLoadedLocked(page, KeepAskedPageSeconds);
            if (!IsOpenPage(page))
                return;
            var viewer = page.ShownTo ?? page.PendingViewer;
            ClosePage(page, viewer);
            if (!Gone(viewer))
                Say(viewer, $"{PageName(page)} closed (its items are being moved on the website).");
        }

        /// <summary>Moves up to SiteMostAtOnce items, a few in each step. What cannot move stays where it is, with the reason. One move at a time for an
        /// account, the plugin's counted.</summary>
        public static async Task<SiteMoved> SiteMove(uint accountId, SitePlace from, SitePlace to, IReadOnlyCollection<uint> items)
        {
            if (from == to || (!from.IsBox && !to.IsBox) || from is { IsBox: true, Id: 0 })
                throw new SiteRefusedException("Items cannot be moved from there to there.");
            SiteCheck(WhyNoSiteMove());
            var characterId = !from.IsBox ? from.Id : !to.IsBox ? to.Id : 0;
            if (characterId != 0 && PlayerManager.GetOnlinePlayer(characterId) == null)
                throw new SiteRefusedException($"{PlayerManager.FindByGuid(characterId)?.Name ?? "That character"} is not in the game. Only the packs of a character that is logged in can be used.");
            lock (Sync)
                if (!WireMoving.Add(accountId))
                    throw new SiteRefusedException("Another move is still running - a moment.");
            var moved = new List<uint>();
            var stayed = new List<SiteStayed>();
            string stopped = null;
            uint? toId = null;
            try
            {
                var fromPage = from.IsBox ? await SitePage(accountId, from.Id) : null;
                var toPage = to.IsBox ? await SitePage(accountId, to.Id) : null;
                toId = toPage?.Biota.Id;
                if (fromPage != null && fromPage == toPage)
                    throw new SiteRefusedException("Items cannot be moved from there to there.");
                await SiteItemsLoaded(new[] { fromPage, toPage }.Where(p => p != null).ToArray());
                foreach (var few in items.Distinct().Chunk(SiteItemsPerStep))
                {
                    var giveUp = Time.GetUnixTime() + 5;   // a character in a fight is busy most of the time, never for long
                    while (!await OnWorldQueueOrNever(() => SiteMoveStep(accountId, characterId, fromPage, toPage, few, moved, stayed, Time.GetUnixTime() > giveUp)))
                        await Task.Delay(200);
                    await Task.Delay(SiteStepGap);   // still this account's one move: what it makes the server write stays bounded (the plugin has DirectGapOk)
                }
            }
            catch (SiteRefusedException e) when (moved.Count + stayed.Count > 0)
            {
                stopped = e.Message;
            }
            catch (Exception e) when (e is not SiteRefusedException && moved.Count + stayed.Count > 0)
            {
                log.Error($"[VAULT] a move on the website for account {accountId} failed after {moved.Count} item(s): {e}");
                stopped = "The move stopped with an error. Look at both places again, and tell a GM if something is missing.";
            }
            finally
            {
                lock (Sync)
                    WireMoving.Remove(accountId);
            }
            if (moved.Count > 0)
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (OnlineOf(accountId) is Player online)
                        Say(online, $"{moved.Count} item{(moved.Count == 1 ? " was" : "s were")} moved on the website.");
                }));
            return new SiteMoved(toId, moved, stayed, stopped);
        }

        private static async Task SiteItemsLoaded(VaultPage[] pages)
        {
            var deadline = Time.GetUnixTime() + 30;
            while (!await OnWorldQueueOrNever(() => pages.All(p => p.InventoryLoaded)))
            {
                if (Time.GetUnixTime() > deadline)
                {
                    await OnWorldQueueOrNever(() =>
                    {
                        foreach (var page in pages)
                            ForgetUnloaded(page);
                        return true;
                    });
                    throw new SiteRefusedException("Your strongboxes took too long to load. Try it again.");
                }
                await Task.Delay(50);
            }
        }

        /// <summary>World queue: a few items. False = the character is busy, ask again (<paramref name="last"/>: refused then). Adds to
        /// <paramref name="moved"/> and <paramref name="stayed"/> whatever happens.</summary>
        private static bool SiteMoveStep(uint accountId, uint characterId, VaultPage from, VaultPage to, uint[] items, List<uint> moved, List<SiteStayed> stayed, bool last)
        {
            SiteCheck(WhySiteClosed(accountId));
            SiteCheck(WhyNoSiteMove());
            var pages = new[] { from, to }.Where(p => p != null).ToArray();
            if (pages.Any(p => !IsLiveCopy(p)))
                throw new SiteRefusedException("Your strongboxes were put away meanwhile. Try it again.");
            Player player = null;
            if (characterId != 0)
            {
                player = PlayerManager.GetOnlinePlayer(characterId);
                if (Gone(player))
                    throw new SiteRefusedException("That character has left the game.");
                if (player.IsBusy && !last)
                    return false;
                SiteCheck((CanUseVault(player, out var why) ? WhyNoDirectMove(player) : why) is string no ? $"{player.Name}: {no}" : null);
            }
            foreach (var page in pages)
                SiteUses(page);

            var batch = new List<WorldObject>();
            try
            {
                foreach (var guid in items)
                {
                    WorldObject item;
                    string why;
                    if (from != null && to != null)
                    {
                        why = MoveBetween(guid, from, to, from.VaultCharacter ?? 0, $"account {accountId} (website)", out item);
                        if (why == null)
                            batch.Add(item);
                    }
                    else
                    {
                        var page = from ?? to;
                        page.BulkMove = true;   // no plugin notice and no log line for each: below
                        try
                        {
                            why = from != null ? TakeOut(player, guid, page, out item, batch) : PutIn(player, guid, page, out item, batch);
                        }
                        finally
                        {
                            page.BulkMove = false;
                        }
                        if (why == null)
                            LogMove(player.Name, page, item, from == null, " (website)");
                    }
                    if (why != null)
                        stayed.Add(new SiteStayed(guid, item?.Name, why));
                }
            }
            finally
            {
                moved.AddRange(batch.Select(i => i.Guid.Full));
                SaveItems(batch);
                foreach (var page in pages)
                    SaveChangedItems(page, 20);
                if (batch.Count > 0 && OnlineOf(accountId) is Player online)
                    foreach (var page in pages.Where(p => p.BelongsTo(online)))
                        WireChanged(online, page);
            }
            return true;
        }
    }
}
