using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// /storage sort (owner 10-28: "Full sort command", retail first): every item in the account's strongboxes is re-filed. A strongbox the
    /// player gave a rule ("t16 bows", VaultManager.SortRules) takes what fits it; the rest goes BY LOOK (11-14): a strongbox's look (its
    /// Storage Pack) is its category, and what has no box of its kind goes to the General (plain) ones. The sort never makes or names
    /// a strongbox. A strongbox the player named themselves and gave no rule is left out (its items stay); Personal Strongboxes are not touched.
    ///
    /// One sort at a time on the whole server, the others wait in line (owner 12-13: 200 players, "any type of que or limits"):
    ///  1. the strongboxes load a few at a time, and wait until nothing of theirs is unwritten;
    ///  2. a worker works out where everything goes - nothing is touched, the world runs on;
    ///  3. one short step on the world queue puts every item in its place: its container changes from one strongbox to the other, and is
    ///     never nothing in between;
    ///  4. the database takes all the new places in one transaction, or none. A server that stops at any moment has every item in exactly one
    ///     strongbox: where it was, or where it belongs. Refused by the database = everything goes back in memory too.
    /// The account's storage is closed from 1 to 4, so nothing can be taken out of a strongbox before its new place is written.
    /// </summary>
    public static partial class VaultManager
    {
        private static readonly HashSet<uint> SortingAccounts = new();
        private static readonly Dictionary<uint, double> LastSortByAccount = new();

        private sealed class SortRun
        {
            public Player Player;   // null = asked for on the website with no character in the game
            public SiteSort Site;   // asked for on the website: what it answers there
            public uint AccountId;
            public string Name;
            public readonly List<VaultPage> Pages = new();
            /// <summary>What was in each strongbox when the plan was made, in its order.</summary>
            public Dictionary<VaultPage, List<WorldObject>> Before;
            public double Began;
            public double GoneSince;
            public TierOrder? NewOrder;   // /storage sort high | low | kind: the account's order from now on
            public readonly Dictionary<int, SortRule> NewRules = new();   // the plugin's: strongbox number -> its rule from now on, null = none
            public bool Writing;   // the new places are on their way to the database: never given up on

            public void Take(Dictionary<int, SortRule> rules)
            {
                foreach (var (number, rule) in rules ?? new Dictionary<int, SortRule>())
                    NewRules[number] = rule;
            }
        }

        /// <summary>A line about this sort, to whoever asked: the player, the website, or both.</summary>
        private static void SortSay(SortRun run, string text)
        {
            if (!Gone(run.Player))
                Say(run.Player, text);
            if (run.Site != null)
                lock (Sync)
                    run.Site.Lines.Add(text);
        }

        private static void SortSiteDone(SortRun run)
        {
            if (run.Site != null)
                lock (Sync)
                    run.Site.Done = true;
        }

        private static readonly LinkedList<SortRun> SortLine = new();
        private static SortRun sortRunning;
        private const double SortGivesUpSeconds = 180;
        private const string RulesLost = " Your new rules were not saved.";
        private const int SortLoadsAtOnce = 4;

        public static bool IsSorting(uint accountId)
        {
            lock (Sync)
                return SortingAccounts.Contains(accountId);
        }

        /// <summary>/storage sort, the plugin's Sort. <paramref name="order"/> = the order in the strongboxes from now on, null = as before.
        /// <paramref name="rules"/> = new rules, saved when the sort is done (null for one = it has none any more).</summary>
        public static void Sort(Player player, TierOrder? order = null, Dictionary<int, SortRule> rules = null)
        {
            void Refuse(string text)
            {
                if (rules?.Count > 0)
                    WireRefuse(player, text + RulesLost);
                else
                    Say(player, text);
            }
            if (!CanUseVault(player, out var why))
            {
                Refuse(why);
                return;
            }
            if (!ServerConfig.vault_sort_enabled.Value)
            {
                Refuse("Sorting is switched off right now.");
                return;
            }
            var refused = !AskSort(player.Account.AccountId, player, player.Name, null, order, rules, out var answer);
            if (refused)
            {
                Refuse(answer);
                return;
            }
            if (answer != null)
                Say(player, answer);
        }

        /// <summary>Into the line. False = not, <paramref name="answer"/> says why. <paramref name="player"/> null = the account has no character in the game.</summary>
        private static bool AskSort(uint accountId, Player player, string name, SiteSort site, TierOrder? order, Dictionary<int, SortRule> rules, out string answer)
        {
            var now = Time.GetUnixTime();
            var refused = false;
            lock (Sync)
            {
                if (site == null && OpenByAccount.TryGetValue(accountId, out var open) && OpenElsewhere(player, open, out answer))
                {
                    refused = true;   // (answer says where it is open)
                }
                else if (SortLine.FirstOrDefault(r => r.AccountId == accountId) is SortRun waiting)
                {
                    waiting.NewOrder = order ?? waiting.NewOrder;
                    waiting.Take(rules);
                    waiting.Player = player ?? waiting.Player;   // logged in again since, or another character of the account
                    waiting.Name = name;
                    if (site != null)
                        waiting.Site = site;
                    var place = SortLine.TakeWhile(r => r != waiting).Count() + 1;
                    answer = place == 1 ? "Your sort is next." : $"Your sort is already waiting: number {place} in line.";
                }
                else
                {
                    var wait = LastSortByAccount.TryGetValue(accountId, out var last) ? last + ServerConfig.vault_sort_cooldown_minutes.Value * 60 - now : 0;
                    if (wait > 0)
                    {
                        refused = true;
                        var minutes = (int)Math.Ceiling(wait / 60);
                        answer = $"You sorted a moment ago. You can sort again in {minutes} minute{(minutes == 1 ? "" : "s")}.";
                    }
                    else
                    {
                        var ahead = SortLine.Count + (sortRunning != null ? 1 : 0);
                        var run = new SortRun { Player = player, Site = site, AccountId = accountId, Name = name, NewOrder = order };
                        run.Take(rules);
                        SortLine.AddLast(run);
                        answer = ahead == 0 ? null : $"The Quartermaster is sorting for {ahead} other player{(ahead == 1 ? "" : "s")} first. You can go on using your strongboxes - they close when it is your turn.";
                    }
                }
            }
            if (!refused)
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, NextSort));
            return !refused;
        }

        /// <summary>World queue: starts the next waiting sort if none runs.</summary>
        private static void NextSort()
        {
            while (true)
            {
                SortRun run;
                string refused = null;
                lock (Sync)
                {
                    if (sortRunning != null || SortLine.First == null)
                        return;
                    // one whose player is off keeps its place for two minutes (a relog: TakeOver)
                    var now = Time.GetUnixTime();
                    foreach (var off in SortLine.Where(r => r.Site == null && Gone(r.Player)).ToList())
                        if (off.GoneSince == 0)
                            off.GoneSince = now;
                        else if (now - off.GoneSince > 120)
                            SortLine.Remove(off);
                    run = SortLine.FirstOrDefault(r => r.Site != null || !Gone(r.Player));
                    if (run == null)
                        return;
                    SortLine.Remove(run);
                    if (run.Site == null && OpenByAccount.TryGetValue(run.AccountId, out var open) && OpenElsewhere(run.Player, open, out var other))
                        refused = other + " Then sort again.";
                    else if (!ServerConfig.vault_enabled.Value || !ServerConfig.vault_sort_enabled.Value || (run.Site != null && !ServerConfig.vault_site_move.Value))
                        refused = "Sorting is switched off right now.";
                    else
                    {
                        sortRunning = run;
                        run.Began = Time.GetUnixTime();
                        SortingAccounts.Add(run.AccountId);
                        LastSortByAccount[run.AccountId] = run.Began;
                    }
                }
                if (refused != null)
                {
                    SortSay(run, refused + (run.NewRules.Count > 0 ? RulesLost : ""));
                    SortSiteDone(run);
                    continue;
                }
                BeginSort(run);
                return;
            }
        }

        /// <summary>One step of a sort on the world queue. A step that throws, or one that comes after the sort was given up, ends it: the
        /// line always moves on.</summary>
        private static void SortStep(SortRun run, double delay, Action step)
        {
            void Guarded()
            {
                if (sortRunning != run)
                    return;
                try
                {
                    if (!run.Writing && Time.GetUnixTime() - run.Began > SortGivesUpSeconds)
                    {
                        log.Error($"[VAULT] sort for {run.Name} took longer than {SortGivesUpSeconds} s before it moved anything - given up");
                        EndSort(run, "Your strongboxes took too long to load, so nothing was moved. Try again in a moment.");
                        return;
                    }
                    step();
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] sort for {run.Name} failed: {e}");
                    EndSort(run, "The sort stopped - please tell a GM.");
                }
            }
            if (delay <= 0)
            {
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, Guarded));
                return;
            }
            var chain = new ActionChain();
            chain.AddDelaySeconds(delay);
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, Guarded);
            chain.EnqueueChain();
        }

        /// <summary>Work for a sort off the world thread; a failure ends the sort with nothing moved.</summary>
        private static void SortWork(SortRun run, Action work)
        {
            Task.Run(() =>
            {
                try
                {
                    work();
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] sort for {run.Name} failed before anything moved: {e}");
                    SortStep(run, 0, () => EndSort(run, "The sort could not be done. Nothing was moved."));
                }
            });
        }

        /// <summary>World queue. <paramref name="message"/> = why it did not sort (a minute's cooldown then: the next try would load it all again); null = it did.
        /// <paramref name="wait"/>: the cooldown stays, the next try would hold up the line just as long.</summary>
        private static void EndSort(SortRun run, string message, bool wait = false)
        {
            lock (Sync)
            {
                SortingAccounts.Remove(run.AccountId);
                var cooldown = ServerConfig.vault_sort_cooldown_minutes.Value * 60;
                if (message != null && !wait && cooldown > 60)
                    LastSortByAccount[run.AccountId] = Time.GetUnixTime() - cooldown + 60;
                foreach (var p in run.Pages)
                    KeepLoadedLocked(p, KeepSortedPageSeconds);
                if (sortRunning == run)
                    sortRunning = null;
            }
            if (message != null)
            {
                SortSay(run, message + (run.NewRules.Count > 0 ? RulesLost : ""));
                SortSiteDone(run);
            }
            if (!Gone(run.Player))
            {
                if (WireSubscribed(run.Player))
                    WireState(run.Player);   // its "sorting" is over
                ListChanged(run.Player);
            }
            var chain = new ActionChain();
            chain.AddDelaySeconds(1);   // other saves and reads get their turn
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, NextSort);
            chain.EnqueueChain();
        }

        // ---- 1. load ---------------------------------------------------------------------------------------------------------

        private static void BeginSort(SortRun run)
        {
            SortStep(run, 0, () =>
            {
                // the strongbox the account has open closes first - nothing is open while the sort runs
                VaultPage mineOpen;
                lock (Sync)
                    OpenByAccount.TryGetValue(run.AccountId, out mineOpen);
                if (mineOpen != null)
                    ClosePage(mineOpen, mineOpen.ShownTo ?? run.Player);

                if (!Gone(run.Player))
                {
                    Say(run.Player, "The Quartermaster is sorting your strongboxes...");
                    WireState(run.Player);
                }
                SortWork(run, () =>
                {
                    ReadBoxes();
                    var rows = Pages(BoxesOf(PageKind.Account, run.AccountId));
                    SortStep(run, 0, () => LoadForSort(run, rows, 0));
                });
            });
        }

        /// <summary>A few strongboxes at a time: 100 at once held the world for 0.2 s and every processor for 0.4 s (12-13).</summary>
        private static void LoadForSort(SortRun run, List<PageRow> rows, int next)
        {
            if (next >= rows.Count)
            {
                // everything in them is written before the plan is made: the database then has one whole state to go from
                foreach (var p in run.Pages.Where(p => p.Inventory.Values.Prepend(p).Any(Unwritten)))
                    SaveChangedItems(p, 20);
                WaitForWrites(run, Time.GetUnixTime() + 30);
                return;
            }
            SortWork(run, () =>
            {
                var group = rows.Skip(next).Take(SortLoadsAtOnce).ToList();
                var biotas = new Dictionary<uint, ACE.Database.Models.Shard.Biota>();
                foreach (var r in group)
                    if (!StaysInMemory(r.Id))
                        biotas[r.Id] = DatabaseManager.Shard.BaseDatabase.GetBiota(r.Id);
                SortStep(run, 0, () =>
                {
                    var loading = new List<VaultPage>();
                    foreach (var r in group)
                    {
                        var page = LoadedPage(r.Id, biotas.GetValueOrDefault(r.Id));
                        if (page == null || page.VaultAccount != run.AccountId)
                        {
                            EndSort(run, "A strongbox could not be opened, so nothing was moved. Please tell a GM.");
                            return;
                        }
                        lock (Sync)
                            KeepLoadedLocked(page);
                        loading.Add(page);
                    }
                    WaitForItems(run, loading, Time.GetUnixTime() + 30, () => LoadForSort(run, rows, next + SortLoadsAtOnce));
                });
            });
        }

        /// <summary>A strongbox made from its row loads its items in the background.</summary>
        private static void WaitForItems(SortRun run, List<VaultPage> loading, double deadline, Action then)
        {
            if (loading.All(p => p.InventoryLoaded))
            {
                run.Pages.AddRange(loading);
                then();
                return;
            }
            if (Time.GetUnixTime() > deadline)
            {
                foreach (var p in loading)
                    ForgetUnloaded(p);
                EndSort(run, "Your strongboxes took too long to load, so nothing was moved. Try again in a moment.");
                return;
            }
            SortStep(run, 0.1, () => WaitForItems(run, loading, deadline, then));
        }

        private static void WaitForWrites(SortRun run, double deadline)
        {
            if (!run.Pages.Any(p => p.Inventory.Values.Prepend(p).Any(Unwritten)))
            {
                run.Before = run.Pages.ToDictionary(p => p, p => p.Inventory.Values.OrderBy(i => i.PlacementPosition ?? 0).ToList());
                SortWork(run, () =>
                {
                    var plan = PlanSort(run);
                    SortStep(run, 0, () => ApplySort(run, plan));
                });
                return;
            }
            if (Time.GetUnixTime() > deadline)
            {
                EndSort(run, "Your strongboxes are still being saved, so nothing was moved. Try again later - and tell a GM if it happens again.", wait: true);
                return;
            }
            SortStep(run, 0.5, () => WaitForWrites(run, deadline));
        }

        // ---- 2. plan ---------------------------------------------------------------------------------------------------------

        private sealed class SortPlan
        {
            public readonly Dictionary<uint, List<WireItem>> Places = new();   // strongbox id -> what is in it then, in order; the ones left alone are not here
            public readonly Dictionary<VaultPage, List<WorldObject>> After = new();   // the same as objects: the real sort's
            public readonly Dictionary<string, int> NoBox = new();   // kind -> items in a plain chest: no strongbox of their own kind
            public readonly Dictionary<string, int> FullBox = new();   // ... or it was full
            public readonly Dictionary<string, int> NoChest = new();   // ... and there is no plain chest either
            public int Sorted, Misfiled, Kept;
        }

        /// <param name="Packs">things in it that stay where they are (a pack or focus cannot be put in one)</param>
        private sealed record PlanBox(uint Id, int Number, string Category, SortRule Rule, bool LeftAlone, int Packs);

        /// <param name="label">the name its player gave it</param>
        private static PlanBox PlanBoxOf(uint id, int number, string category, string label, string ruleText, Dictionary<int, SortRule> newRules, int packs = 0)
        {
            var isNew = newRules.TryGetValue(number, out var rule);
            if (!isNew && !string.IsNullOrEmpty(ruleText))
                rule = ParseRule(ruleText, out _);
            // a strongbox the player named stays as it is, unless they also said what goes in it - as does one whose rule this server cannot read
            var leftAlone = rule == null && ((!isNew && !string.IsNullOrEmpty(ruleText)) || !string.IsNullOrEmpty(label));
            return new PlanBox(id, number, category, rule, leftAlone, packs);
        }

        /// <summary>Where everything goes (worker thread; reads only - the account's storage is closed, nobody else changes these items).</summary>
        private static SortPlan PlanSort(SortRun run)
        {
            var boxes = run.Pages.Select(p => PlanBoxOf(p.Biota.Id, p.VaultPageNumber, CategoryOf(p), p.GetProperty(PropertyBool.VaultPageAutoLabel) == true ? null : p.GetProperty(PropertyString.VaultPageLabel),
                p.GetProperty(PropertyString.VaultPageRule), run.NewRules, run.Before[p].Count(i => i.UseBackpackSlot))).ToList();
            var items = run.Before.Values.SelectMany(i => i).Where(i => !i.UseBackpackSlot).ToDictionary(i => i.Guid.Full);
            var plan = Plan(boxes, run.Before.SelectMany(b => b.Value.Where(i => !i.UseBackpackSlot).Select(i => FromObject(i, b.Key.Biota.Id))), run.NewOrder ?? OrderOf(run.Pages));
            foreach (var p in run.Pages)
                if (plan.Places.TryGetValue(p.Biota.Id, out var inIt))
                    plan.After[p] = run.Before[p].Where(i => i.UseBackpackSlot).Concat(inIt.Select(i => items[i.Guid])).ToList();
            return plan;
        }

        /// <summary>The rules of the sort, for the sort itself and for the website's look at what it would do.</summary>
        private static SortPlan Plan(List<PlanBox> all, IEnumerable<WireItem> stored, TierOrder order)
        {
            var plan = new SortPlan();
            var boxes = all.Where(b => !b.LeftAlone).OrderBy(b => b.Number).ToList();
            plan.Kept = all.Count - boxes.Count;
            foreach (var b in boxes)
                plan.Places[b.Id] = new List<WireItem>();
            var items = stored.Where(i => plan.Places.ContainsKey(i.PageId)).ToList();
            plan.Sorted = items.Count;

            bool Put(PlanBox box, WireItem item)
            {
                var inIt = plan.Places[box.Id];
                if (inIt.Count + box.Packs >= VaultPage.PageItems)
                    return false;
                inIt.Add(item);
                return true;
            }

            // the strongboxes with a rule: the one that asks for the most comes first ("t16 acid bows" before "bows")
            var ruled = boxes.Where(b => b.Rule != null).OrderByDescending(b => b.Rule.Asks).ThenBy(b => b.Number).ToList();
            var byLook = boxes.Where(b => b.Rule == null).GroupBy(b => b.Category).ToDictionary(g => g.Key, g => g.ToList());
            var general = byLook.GetValueOrDefault(General) ?? new List<PlanBox>();
            var leftover = new List<WireItem>();
            // "kind": what it is comes first; "high" / "low": its tier
            IEnumerable<WireItem> InOrder(IEnumerable<WireItem> some, TierOrder by) => by == TierOrder.ByKind
                ? some.OrderBy(i => i.KindOrder).ThenBy(i => i, ItemOrder.For(by))
                : some.OrderBy(i => i.Tier * (by == TierOrder.HighFirst ? -1 : 1)).ThenBy(i => i.KindOrder).ThenBy(i => i, ItemOrder.For(by));
            foreach (var item in InOrder(items, order))
            {
                var kind = item.Kind;
                var asking = ruled.Where(b => b.Rule.Fits(item)).ToList();
                if (asking.Any(b => Put(b, item)))
                    continue;
                if (byLook.TryGetValue(kind, out var own) && own.Any(b => Put(b, item)))
                    continue;
                if (general.Count == 0 && asking.Count == 0 && own == null)
                {
                    leftover.Add(item);
                    plan.NoChest[kind] = plan.NoChest.GetValueOrDefault(kind) + 1;
                }
                else if (!general.Any(b => Put(b, item)))
                {
                    leftover.Add(item);
                    plan.Misfiled++;
                }
                else if (asking.Count > 0 || own != null)
                    plan.FullBox[kind] = plan.FullBox.GetValueOrDefault(kind) + 1;
                else if (kind != "Other" && kind != "Weapons")
                    plan.NoBox[kind] = plan.NoBox.GetValueOrDefault(kind) + 1;
            }
            // nothing is ever lost: back where it was, else any strongbox with room, else where it was whatever its size (more than 250 items in
            // one come only from before this sort: they fitted there)
            var byId = boxes.ToDictionary(b => b.Id);
            foreach (var item in leftover)
            {
                if (!Put(byId[item.PageId], item) && !boxes.Any(b => Put(b, item)))
                    plan.Places[item.PageId].Add(item);
            }
            // each strongbox in its own order
            foreach (var b in boxes)
                plan.Places[b.Id] = InOrder(plan.Places[b.Id], b.Rule?.Order ?? order).ToList();
            return plan;
        }

        // ---- 3. move, 4. write -----------------------------------------------------------------------------------------------

        /// <summary>World queue: checks that the strongboxes are as they were when the plan was made, then puts everything in its place.</summary>
        private static void ApplySort(SortRun run, SortPlan plan)
        {
            foreach (var (page, items) in run.Before)
            {
                if (!IsLiveCopy(page) || IsOpenPage(page) || page.Inventory.Count != items.Count || Unwritten(page)
                    || items.Any(i => i.IsDestroyed || i.Container != page || Unwritten(i) || !page.Inventory.ContainsKey(i.Guid)))
                {
                    EndSort(run, "Your strongboxes changed meanwhile, so nothing was moved. Sort again in a minute.");
                    return;
                }
            }
            // the same items, each once: the plan may move them, never drop, add or double one
            var planned = new HashSet<uint>();
            foreach (var item in plan.After.Values.SelectMany(i => i))
                if (!planned.Add(item.Guid.Full))
                    throw new InvalidOperationException($"the plan has {item.Name} 0x{item.Guid.Full:X8} twice");
            var before = plan.After.Keys.SelectMany(p => run.Before[p]).Select(i => i.Guid.Full).ToHashSet();
            if (!planned.SetEquals(before))
                throw new InvalidOperationException($"the plan has {planned.Count} items, the strongboxes {before.Count}");

            var moves = new List<(uint item, uint container, int place)>();
            var moved = new List<WorldObject>();
            foreach (var (page, items) in plan.After)
                for (var slot = 0; slot < items.Count; slot++)
                    if (items[slot].Container != page || items[slot].PlacementPosition != slot)
                    {
                        moved.Add(items[slot]);
                        if (!items[slot].SuppressShardPersistence)
                            moves.Add((items[slot].Guid.Full, page.Biota.Id, slot));
                    }
            log.Info($"[VAULT] sort for {run.Name}, account {run.AccountId}: {plan.Sorted} item(s) in {plan.After.Count} strongbox(es), {moves.Count} to move, {plan.Misfiled} without room where they belong, "
                + $"{plan.Kept} named one(s) left as they were, {Time.GetUnixTime() - run.Began:N1} s so far");

            void Back()
            {
                foreach (var page in plan.After.Keys)
                    page.SetContentsForSort(run.Before[page]);
                // whatever the database did: the rows say where everything is again
                foreach (var item in moved)
                    item.ChangesDetected = true;
                foreach (var page in plan.After.Keys)
                    SaveChangedItems(page, 20);
            }
            try
            {
                foreach (var (page, items) in plan.After)
                    page.SetContentsForSort(items);
                foreach (var page in plan.After.Keys.Where(p => p.GetProperty(PropertyBool.VaultPageAutoLabel) == true))
                {
                    page.RemoveProperty(PropertyString.VaultPageLabel);   // a name an earlier sort gave (none since 11-14)
                    page.RemoveProperty(PropertyBool.VaultPageAutoLabel);
                }
                if (moves.Count > 0)
                {
                    foreach (var item in moved)
                        item.ChangesDetected = false;   // written here, all of them in one transaction
                    run.Writing = true;
                    DatabaseManager.Shard.MoveItems(moves, written => SortStep(run, 0, () =>
                    {
                        if (written)
                        {
                            SortDone(run, plan);
                            return;
                        }
                        Back();
                        EndSort(run, "The sort could not be saved, so everything is back where it was. Try again later.");
                    }), $"Vault sort : {Interlocked.Increment(ref saveTogetherSequence)}");
                }
            }
            catch
            {
                Back();
                throw;
            }
            if (moves.Count == 0)
                SortDone(run, plan);
        }

        private static void SortDone(SortRun run, SortPlan plan)
        {
            log.Info($"[VAULT] sort for {run.Name}, account {run.AccountId}: done and written after {Time.GetUnixTime() - run.Began:N1} s");
            if (run.NewOrder is TierOrder order)
                run.Pages.MinBy(p => p.VaultPageNumber)?.SetProperty(PropertyInt.VaultSortOrder, (int)order);
            foreach (var page in run.Pages)
                if (run.NewRules.TryGetValue(page.VaultPageNumber, out var rule))
                    SetRuleText(page, rule);
            EndSort(run, null);
            foreach (var page in run.Pages)
                SaveChangedItems(page, 20);   // its own row, if its name, its rule or the order changed
            if (run.Site == null && Gone(run.Player))
                return;
            var used = plan.After.Where(kv => kv.Value.Count > 0).OrderBy(kv => kv.Key.VaultPageNumber).ToList();
            SortSay(run, $"Sorted {plan.Sorted} item{(plan.Sorted == 1 ? "" : "s")} into {used.Count} strongbox{(used.Count == 1 ? "" : "es")}" +
                (plan.Kept > 0 ? $"; {plan.Kept} you named stayed as they were." : "."));
            foreach (var (page, items) in used)
                SortSay(run, $"{PageName(page)} ({RuleOf(page)?.Text ?? CategoryOf(page)}): {items.Count} item{(items.Count == 1 ? "" : "s")}");
            if (plan.FullBox.Count > 0)
                SortSay(run, "The strongbox they belong in is full: " + string.Join(", ", plan.FullBox.Select(kv => $"{kv.Value} {kv.Key}")) + " - they went to a plain chest.");
            if (plan.NoBox.Count > 0)
                SortSay(run, "No strongbox of their own kind for: " + string.Join(", ", plan.NoBox.Select(kv => $"{kv.Value} {kv.Key}"))
                    + " - they went to a plain chest. /storage rule <box> <what> gives them their own, or a Quartermaster's Storage Pack of that kind.");
            if (plan.NoChest.Count > 0)
                SortSay(run, "None of your strongboxes takes: " + string.Join(", ", plan.NoChest.Select(kv => $"{kv.Value} {kv.Key}"))
                    + " - they stayed where there was room. One strongbox without a rule and without a look of its own takes everything else.");
            if (plan.Misfiled > 0)
                SortSay(run, $"{plan.Misfiled} item{(plan.Misfiled == 1 ? "" : "s")} had no room where {(plan.Misfiled == 1 ? "it belongs" : "they belong")} and went where there was room.");
            SortSiteDone(run);
        }

        // ---- the categories (retail-readable names, up to 24 characters with a number) ----------------------------------------

        private static readonly (WeaponType Type, string Name)[] WeaponNames =
        {
            (WeaponType.Bow, "Bows"), (WeaponType.Crossbow, "Crossbows"), (WeaponType.Thrown, "Thrown Weapons"), (WeaponType.Magic, "Casters"),
            (WeaponType.Sword, "Swords"), (WeaponType.Axe, "Axes"), (WeaponType.Mace, "Maces"), (WeaponType.Spear, "Spears"),
            (WeaponType.Dagger, "Daggers"), (WeaponType.Staff, "Staves"), (WeaponType.Unarmed, "Unarmed"), (WeaponType.TwoHanded, "Two-Handed"),
        };

        private static (int Order, string Name) Classify(WorldObject wo) =>
            ClassifyParts(wo.ItemType, wo.W_WeaponType, wo.ValidLocations, wo.WeenieClassId, wo.WeenieType);

        /// <summary>Classify from the parts a database row has (the storage plugin's item lists, 11-15) - the same rules.</summary>
        private static (int Order, string Name) ClassifyParts(ItemType t, WeaponType weaponType, EquipMask? validLocations, uint wcid, WeenieType weenieType)
        {
            // owner 12-14: "We just need things like Pets, Essence, Bow, Xbow, Missile, Melee, Sword"
            if (weenieType == WeenieType.PetDevice)
                return (85, "Pets");
            if (ACE.Server.Entity.GearEssences.IsGearEssence(wcid))   // the Bags of ... (Vengeance, Fortune ...); Salvage until 12-14
                return (61, "Essences");
            if (t.HasFlag(ItemType.TinkeringMaterial))
                return (60, "Salvage");
            if ((t & (ItemType.MeleeWeapon | ItemType.MissileWeapon | ItemType.Caster)) != 0)
            {
                var type = t.HasFlag(ItemType.Caster) ? WeaponType.Magic : weaponType;
                for (var i = 0; i < WeaponNames.Length; i++)
                    if (WeaponNames[i].Type == type)
                        return (10 + i, WeaponNames[i].Name);
                return (29, "Weapons");
            }
            if (t.HasFlag(ItemType.Armor))
                return (validLocations.HasValue && validLocations.Value.HasFlag(EquipMask.Shield)) ? (31, "Shields") : (30, "Armor");
            if (t.HasFlag(ItemType.Jewelry))
                return (40, "Jewelry");
            if (t.HasFlag(ItemType.Clothing))
                return (45, "Clothing");
            if (ZoneControl.AugGems.IndexOfGem(wcid) >= 0)
                return (64, "Aug Gems");
            if (t.HasFlag(ItemType.Gem))
                return (65, "Gems");
            if ((t & (ItemType.Food | ItemType.ManaStone)) != 0)
                return (70, "Consumables");
            if (t.HasFlag(ItemType.SpellComponents))
                return (75, "Components");
            if ((t & (ItemType.Key | ItemType.PromissoryNote)) != 0)
                return (80, "Keys and Notes");
            return (90, "Other");
        }

        /// <summary>The order inside a strongbox (owner 12-13: "either lowest tier first or highest tier first (users choice)").</summary>
        public enum TierOrder { ByKind = 0, HighFirst = 1, LowFirst = 2 }

        /// <summary>Inside a kind: weapons by element, armor by slot, then the highest tier first. HighFirst / LowFirst: the tier
        /// before those. Then the name.</summary>
        private sealed class ItemOrder : IComparer<WireItem>
        {
            private static readonly ItemOrder[] All = { new(TierOrder.ByKind), new(TierOrder.HighFirst), new(TierOrder.LowFirst) };
            public static ItemOrder For(TierOrder order) => All[(int)order];

            private readonly TierOrder order;
            private ItemOrder(TierOrder order) { this.order = order; }

            public int Compare(WireItem a, WireItem b)
            {
                int c;
                var tiers = b.Tier.CompareTo(a.Tier);   // the highest first
                if (order == TierOrder.HighFirst && tiers != 0) return tiers;
                if (order == TierOrder.LowFirst && tiers != 0) return -tiers;
                if (((ItemType)a.Type & ItemType.WeaponOrCaster) != 0)
                {
                    if ((c = a.Damage.CompareTo(b.Damage)) != 0) return c;
                }
                else if (((ItemType)a.Type & (ItemType.Armor | ItemType.Clothing | ItemType.Jewelry)) != 0)
                {
                    if ((c = a.Slots.CompareTo(b.Slots)) != 0) return c;
                }
                if (tiers != 0) return tiers;
                if ((c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)) != 0) return c;
                return a.Guid.CompareTo(b.Guid);
            }
        }
    }
}
