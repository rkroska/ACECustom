using System;
using System.Collections.Generic;
using System.Linq;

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
                    throw new SiteRefusedException($"You have no Strongbox {number}.");
                SortRule rule = null;
                if (!string.IsNullOrWhiteSpace(text) && (rule = ParseRule(text, out var why)) == null)
                    throw new SiteRefusedException($"Strongbox {number}: {why}");
                newRules[number] = rule;
            }
            var online = OnlineOf(accountId);
            var site = new SiteSort();
            lock (Sync)
            {
                if (IsSorting(accountId))
                    throw new SiteRefusedException("The Quartermaster is sorting your strongboxes - one moment.");
                if (!AskSort(accountId, online, online?.Name ?? "the website", site, newOrder, newRules, out var answer))
                    throw new SiteRefusedException(answer);
                SiteSorts[accountId] = site;
            }
            log.Info($"[VAULT] account {accountId} asked for a sort (website), {newRules.Count} new rule(s)");
            return SiteSortState(accountId);
        }
    }
}
