using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;

namespace ACE.Server.Market
{
    public static partial class MarketService
    {
        /// <summary>One item a character could list, with the reason it can't when it can't.</summary>
        public sealed class ItemChoice
        {
            public uint Guid { get; set; }
            public string Name { get; set; }
            public int StackSize { get; set; }
            public bool Equipped { get; set; }
            public string Refusal { get; set; }
            public MarketSnapshot Snapshot { get; set; }
        }

        private static readonly TimeSpan PlayerThreadTimeout = TimeSpan.FromSeconds(10);

        /// <summary>Runs <paramref name="work"/> on an online player's thread and waits for its result (web requests).</summary>
        public static async Task<T> OnPlayerThread<T>(Player p, Func<T> work, T onTimeout)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
            {
                try { tcs.TrySetResult(work()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }));
            var done = await Task.WhenAny(tcs.Task, Task.Delay(PlayerThreadTimeout));
            return done == tcs.Task ? await tcs.Task : onTimeout;
        }

        /// <summary>
        /// Every item a character holds (packs and worn), each with its refusal reason or null. Online characters are read
        /// on their own thread; offline ones from their saved rows. Null when the character isn't on this account;
        /// throws <see cref="TimeoutException"/> when an online character's thread doesn't answer in time.
        /// </summary>
        public static async Task<List<ItemChoice>> CharacterItems(uint account, uint charId)
        {
            var online = PlayerManager.GetOnlinePlayer(charId);
            if (online != null)
            {
                if (AccountOf(online) != account) return null;
                return await OnPlayerThread<List<ItemChoice>>(online, () =>
                {
                    var list = new List<ItemChoice>();
                    var equipped = online.EquippedObjects.Keys.ToHashSet();
                    foreach (var wo in online.GetAllPossessions().Distinct())
                    {
                        if (wo is Container) continue;
                        var isEquipped = equipped.Contains(wo.Guid);
                        var inTrade = online.IsTrading && online.ItemsInTradeWindow.Contains(wo.Guid);
                        list.Add(new ItemChoice
                        {
                            Guid = wo.Guid.Full,
                            Name = MarketText.Ascii(wo.Name, 128),
                            StackSize = wo.StackSize ?? 1,
                            Equipped = isEquipped,
                            Refusal = MarketRules.RefusalReason(FactsFrom(wo, isEquipped, inTrade)),
                            Snapshot = MarketSnapshot.From(wo.Biota, wo.BiotaDatabaseLock, SpellName),
                        });
                    }
                    return list;
                }, null) ?? throw new TimeoutException("character busy");
            }

            var offline = PlayerManager.GetOfflinePlayer(charId);
            if (offline == null || (offline.Account?.AccountId ?? 0) != account) return null;
            return await Task.Run(() =>
            {
                var list = new List<ItemChoice>();
                var possessed = DatabaseManager.Shard.BaseDatabase.GetPossessedBiotasInParallel(charId);
                void Add(ACE.Database.Models.Shard.Biota dbItem, bool worn)
                {
                    if (dbItem.WeenieType == (int)WeenieType.Container) return;
                    var biota = ACE.Database.Adapter.BiotaConverter.ConvertToEntityBiota(dbItem);
                    var rw = new ReaderWriterLockSlim();
                    var facts = FactsFrom(biota, rw);
                    facts.IsEquipped = worn;
                    var snap = MarketSnapshot.From(biota, rw, SpellName);
                    list.Add(new ItemChoice
                    {
                        Guid = biota.Id,
                        Name = snap.Name,
                        StackSize = snap.StackSize,
                        Equipped = worn,
                        Refusal = MarketRules.RefusalReason(facts),
                        Snapshot = snap,
                    });
                }
                foreach (var b in possessed.Inventory) Add(b, false);
                foreach (var b in possessed.WieldedItems) Add(b, true);
                return list;
            });
        }

        /// <summary>Lists from the website: online characters list on their own thread, offline ones by a guarded row move.</summary>
        public static async Task<(long Id, string Message)> ListFromWeb(uint account, uint charId, ListRequest r)
        {
            var online = PlayerManager.GetOnlinePlayer(charId);
            if (online == null)
                return await ListOffline(account, charId, r);
            if (AccountOf(online) != account) return (0, "That character isn't yours.");

            var tcs = new TaskCompletionSource<(long, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = 0;
            online.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
            {
                Interlocked.Exchange(ref started, 1);
                try { ListOnline(online, r, (id, msg) => { tcs.TrySetResult((id, msg)); if (id > 0) Reply(online, msg); }); }
                catch (Exception ex) { log.Error($"{Tag} web listing for online 0x{charId:X8} failed: {ex}"); tcs.TrySetResult((0, "The market could not take that right now.")); }
            }));
            // The save that finishes an online listing can take a while under load; the sweep finishes it either way.
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(30)));
            if (done == tcs.Task) return await tcs.Task;
            return Volatile.Read(ref started) == 1
                ? (0, "The listing is still saving. Check My market in a minute.")
                : (0, "Your character is busy in game; the listing is queued and may still go through. Check My market in a minute.");
        }
    }
}
