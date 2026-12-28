using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The sort asked for on the website (owner 12-14: "a way to sort via the website also"): the game's own sort in the same line with the same wait
    /// between two, with or without a character in the game. The page asks how it goes (SiteSortState) instead of being told in chat.
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>What a sort asked for on the website says. Under Sync.</summary>
        private sealed class SiteSort
        {
            public readonly List<string> Lines = new();
            public bool Done;
        }

        private static readonly Dictionary<uint, SiteSort> SiteSorts = new();   // an account's last one

        public sealed record SiteRuleWord(string Word, string Group);

        /// <param name="Place">in the line, 0 = not waiting</param>
        /// <param name="Wait">seconds until the account may sort again</param>
        /// <param name="Lines">what the last sort asked for on the website said; null = it is not done, or there was none since the server started</param>
        /// <param name="Order">high, low or kind: the order in the strongboxes whose rule names none</param>
        public sealed record SiteSortStatus(bool Enabled, bool Sorting, int Place, int Wait, List<string> Lines, string Order, List<SiteRuleWord> Words);

        private static string WhyNoSiteSort() =>
            !ServerConfig.vault_enabled.Value ? "Storage is closed right now."
            : !ServerConfig.vault_site_move.Value || !ServerConfig.vault_sort_enabled.Value ? "Sorting is switched off right now." : null;

        public static SiteSortStatus SiteSortState(uint accountId)
        {
            ReadBoxes();
            var order = OrderOf(Pages(BoxesOf(PageKind.Account, accountId)).MinBy(p => p.Number)?.SortOrder);
            lock (Sync)
            {
                var place = SortLine.TakeWhile(r => r.AccountId != accountId).Count() + 1;
                var site = SiteSorts.GetValueOrDefault(accountId);
                var waiting = place <= SortLine.Count;
                var wait = LastSortByAccount.TryGetValue(accountId, out var last) ? last + ServerConfig.vault_sort_cooldown_minutes.Value * 60 - Time.GetUnixTime() : 0;
                return new SiteSortStatus(WhyNoSiteSort() == null, SortingAccounts.Contains(accountId) || (!waiting && site is { Done: false }), waiting ? place : 0,
                    (int)Math.Clamp(Math.Ceiling(wait), 0, 86400), site is { Done: true } ? site.Lines.ToList() : null, OrderWords.First(w => w.Value == order).Key, SiteRuleWords);
            }
        }

        /// <summary><paramref name="rules"/>: strongbox number -> its rule from now on, empty = none. Saved when the sort is done, as the plugin's.</summary>
        public static SiteSortStatus SiteAskSort(uint accountId, string order, IReadOnlyDictionary<int, string> rules)
        {
            SiteCheck(WhyNoSiteSort());
            var (newOrder, newRules) = SiteRules(accountId, order, rules);
            var online = OnlineOf(accountId);
            var site = new SiteSort();
            lock (Sync)
            {
                if (IsSorting(accountId))
                    throw new SiteRefusedException("Your strongboxes are being sorted - one moment.");
                if (!AskSort(accountId, online, online?.Name ?? "the website", site, newOrder, newRules, out var answer))
                    throw new SiteRefusedException(answer);
                SiteSorts[accountId] = site;
            }
            log.Info($"[VAULT] account {accountId} asked for a sort (website), {newRules.Count} new rule(s)");
            return SiteSortState(accountId);
        }

        /// <summary>What the website sends for a sort, read and checked.</summary>
        private static (TierOrder? Order, Dictionary<int, SortRule> Rules) SiteRules(uint accountId, string order, IReadOnlyDictionary<int, string> rules)
        {
            TierOrder? newOrder = null;
            if (!string.IsNullOrEmpty(order))
                newOrder = OrderWords.TryGetValue(order, out var o) ? o : throw new SiteRefusedException("Pick one order: high, low or kind.");
            ReadBoxes();
            var boxes = BoxesOf(PageKind.Account, accountId).Select(b => b.Number).ToHashSet();
            if (boxes.Count == 0)
                throw new SiteRefusedException("There is nothing to sort yet.");
            var newRules = new Dictionary<int, SortRule>();
            foreach (var (number, text) in rules ?? new Dictionary<int, string>())
            {
                if (!boxes.Contains(number))
                    throw new SiteRefusedException($"You have no {PlainName(false, number)}.");
                SortRule rule = null;
                if (!string.IsNullOrWhiteSpace(text) && (rule = ParseRule(text, out var why)) == null)
                    throw new SiteRefusedException($"{PlainName(false, number)}: {why}");
                newRules[number] = rule;
            }
            return (newOrder, newRules);
        }

        // ---- what a sort would do, shown while the rules are picked -----------------------------------------------------------

        public sealed record SitePreviewBox(uint Id, int Count);
        public sealed record SitePreviewItem(SiteItem Item, int Tier);
        public sealed record SiteOwned(int Count);

        /// <param name="Boxes">how many items each account strongbox has after the sort</param>
        /// <param name="Moves">items that go to another strongbox</param>
        /// <param name="NoPlace">items no strongbox takes, or has room for</param>
        /// <param name="Own">rule word -> the stored items it means</param>
        /// <param name="Items">what is in the strongbox asked for after the sort; null = none was asked for</param>
        public sealed record SitePreview(List<SitePreviewBox> Boxes, int Moves, int NoPlace, Dictionary<string, SiteOwned> Own, List<SitePreviewItem> Items);

        private sealed record PreviewItems(double Read, List<WireItem> Items, Dictionary<string, SiteOwned> Own);

        private static readonly Dictionary<uint, PreviewItems> Previews = new();   // by account, under Sync: the next click does not read it all again
        private const double PreviewKeeps = 30;
        private static readonly SemaphoreSlim PreviewsAtOnce = new(3);             // an account can have 25,000 items: the others wait a moment
        private static readonly HashSet<uint> PreviewsRunning = new();             // under Sync. One at a time for an account: it never takes every place

        /// <summary>Where a sort with these rules would put everything: the sort's own plan, nothing is changed.</summary>
        /// <param name="show">the strongbox whose items are shown, 0 = none</param>
        /// <param name="fresh">something changed since the last look: read the items again</param>
        /// <param name="gone">nobody waits for the answer any more: the page asked again</param>
        public static async Task<SitePreview> SitePreviewSort(uint accountId, string order, IReadOnlyDictionary<int, string> rules, uint show, bool fresh, CancellationToken gone)
        {
            SiteCheck(WhyNoSiteSort());
            var (newOrder, newRules) = SiteRules(accountId, order, rules);
            bool MyTurn()
            {
                lock (Sync)
                    return PreviewsRunning.Add(accountId);
            }
            var since = Time.GetUnixTime();
            while (!MyTurn())
            {
                if (gone.IsCancellationRequested || Time.GetUnixTime() - since > SiteWait.TotalSeconds)
                    throw new SiteRefusedException("Storage is busy sorting - one moment.");
                await Task.Delay(50);
            }
            var mayRead = false;
            try
            {
                try
                {
                    mayRead = await PreviewsAtOnce.WaitAsync(SiteWait, gone);   // a preview nobody waits for any more leaves the line
                }
                catch (OperationCanceledException)
                {
                    throw new SiteRefusedException("Storage is busy sorting - one moment.");
                }
                if (!mayRead)
                    throw new SiteRefusedException("Storage is busy sorting - one moment.");
                var pages = Pages(BoxesOf(PageKind.Account, accountId));
                var stored = await ItemsForPreview(accountId, pages, fresh);
                var boxes = pages.Select(p => PlanBoxOf(p.Id, p.Number, CategoryOf(StyleOf(p.Style)), LabelOf(p), p.Rule, newRules)).ToList();
                var plan = Plan(boxes, stored.Items, newOrder ?? OrderOf(pages.MinBy(p => p.Number)?.SortOrder));
                var before = stored.Items.ToLookup(i => i.PageId);
                var after = pages.ToDictionary(p => p.Id, p => plan.Places.GetValueOrDefault(p.Id) ?? before[p.Id].ToList());
                return new SitePreview(pages.Select(p => new SitePreviewBox(p.Id, after[p.Id].Count)).ToList(), after.Sum(a => a.Value.Count(i => i.PageId != a.Key)),
                    plan.NoChest.Values.Sum() + plan.Misfiled, stored.Own, after.GetValueOrDefault(show)?.Select(i => new SitePreviewItem(ToSite(i), i.Tier)).ToList());
            }
            finally
            {
                if (mayRead)
                    PreviewsAtOnce.Release();
                lock (Sync)
                    PreviewsRunning.Remove(accountId);
            }
        }

        private static async Task<PreviewItems> ItemsForPreview(uint accountId, List<PageRow> pages, bool fresh)
        {
            var now = Time.GetUnixTime();
            lock (Sync)
            {
                foreach (var old in Previews.Where(p => now - p.Value.Read > PreviewKeeps).Select(p => p.Key).ToList())
                    Previews.Remove(old);
                if (Previews.TryGetValue(accountId, out var kept) && !fresh)   // fresh = the page saw a change: it gets one read after it
                    return kept;
            }
            var notLoaded = new List<PageRow>();
            var inMemory = await OnWorldQueue(() => MemoryItems(pages, notLoaded).Select(m => (m.Page, Items: m.Items.OrderBy(i => i.PlacementPosition ?? 0).ToList())).ToList());
            var items = inMemory.SelectMany(m => m.Items.Select(i => FromObject(i, m.Page.Id))).ToList();
            items.AddRange(DatabaseItemsInOrder(notLoaded));
            // memory once more after the database (CodeRabbit #699): an item moved out of a box read from the database into one read
            // from memory before it is in neither read - the second memory read has it. A box in memory now is taken from this read
            // alone, in the game's order; an item seen twice counts once. The world queue only copies the lists; the items are read
            // here, on a worker (as the first read)
            var again = await OnWorldQueue(() => MemoryItems(pages, new List<PageRow>()).Select(m => (m.Page, Items: m.Items.OrderBy(i => i.PlacementPosition ?? 0).ToList())).ToList());
            var loadedNow = again.Select(m => m.Page.Id).ToHashSet();
            items = again.SelectMany(m => m.Items.Select(i => FromObject(i, m.Page.Id))).Concat(items.Where(i => !loadedNow.Contains(i.PageId))).DistinctBy(i => i.Guid).ToList();
            SiteOwned Owned(SortRule rule) => new(items.Count(rule.Fits));
            var read = new PreviewItems(now, items, SiteRuleWords.ToDictionary(w => w.Word, w => Owned(ParseRule(w.Word, out _))));
            lock (Sync)
                Previews[accountId] = read;
            return read;
        }
    }
}
