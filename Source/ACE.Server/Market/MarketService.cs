using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using log4net;

using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;

namespace ACE.Server.Market
{
    /// <summary>
    /// The player market's moving parts: the escrow holder, deposits and withdrawals, listing an item (online or offline),
    /// buying, claiming, and the sweeps that finish anything a crash or a lost save left half done. See docs/PLAYER_MARKET.md.
    ///
    /// Rule everywhere: the item's own row and the character's own row are the truth. A market row changes only after the
    /// save it depends on has reported success, or after a sweep has read the saved row back.
    /// </summary>
    public static partial class MarketService
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(MarketService));
        public const string Tag = "[Market]";

        public const string EscrowGuidKey = "market_escrow_guid";

        /// <summary>The escrow holder's guid, or 0 until <see cref="Initialize"/> has found or made it.</summary>
        public static uint EscrowGuid { get; private set; }

        private static Timer tickTimer;
        private static int ticking;

        public static bool Ready => EscrowGuid != 0;

        public static bool Enabled => Ready && ServerConfig.market_enabled.Value;

        public static bool ExitsEnabled => Ready && ServerConfig.market_withdraw_enabled.Value;

        // ---------------------------------------------------------------------------------------------------------
        // start-up

        /// <summary>Finds or makes the escrow holder and runs the start-up sweep. Called once, after the world is up.</summary>
        public static void Initialize()
        {
            try
            {
                MarketDb.EnsureSchema();
                var stored = MarketDb.GetConfig(EscrowGuidKey);
                if (stored != null && uint.TryParse(stored, out var g) && g != 0)
                {
                    var container = MarketDb.ReadItemContainer(g);
                    if (container != g)
                    {
                        log.Error($"{Tag} escrow holder 0x{g:X8} is missing or no longer holds itself (Container = {(container.HasValue ? "0x" + container.Value.ToString("X8") : "none")}). The market stays closed until staff look at it.");
                        return;
                    }
                    EscrowGuid = g;
                }
                else
                {
                    EscrowGuid = CreateHolder();
                    if (EscrowGuid == 0)
                        return;
                }
                log.Info($"{Tag} escrow holder 0x{EscrowGuid:X8} ready");
                StartupSweep();
                tickTimer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} initialize failed; the market stays closed: {ex}");
                EscrowGuid = 0;
            }
        }

        /// <summary>Makes the holder: a container with no Location whose Container is itself (no landblock can load it, and
        /// the orphan purge keeps it and everything in it).</summary>
        private static uint CreateHolder()
        {
            var wo = WorldObjectFactory.CreateNewWorldObject("backpack");
            if (wo is not Container)
            {
                log.Error($"{Tag} could not make the escrow holder (no 'backpack' container weenie)");
                return 0;
            }
            wo.Name = "Market Escrow";
            wo.Location = null;
            wo.ContainerId = wo.Guid.Full;
            // not disposed: a save that lands after the wait gives up still calls Set
            var done = new ManualResetEventSlim(false);
            var ok = false;
            var gaveUp = 0;
            wo.SaveBiotaToDatabase(true, r =>
            {
                ok = r;
                done.Set();
                // late but saved: register it, so the next start uses this holder instead of making another
                if (r && Volatile.Read(ref gaveUp) == 1)
                {
                    try
                    {
                        var kept = MarketDb.SetConfigIfAbsent(EscrowGuidKey, wo.Guid.Full.ToString());
                        log.Warn($"{Tag} escrow holder 0x{wo.Guid.Full:X8} saved late; registered {kept}. Restart to open the market.");
                    }
                    catch (Exception ex) { log.Error($"{Tag} late escrow holder 0x{wo.Guid.Full:X8} could not be registered: {ex.Message}"); }
                }
            });
            if (!done.Wait(TimeSpan.FromSeconds(60)))
            {
                Interlocked.Exchange(ref gaveUp, 1);
                if (!done.IsSet)
                {
                    log.Error($"{Tag} escrow holder save is taking too long; the market stays closed this run");
                    return 0;
                }
            }
            if (!ok)
            {
                log.Error($"{Tag} escrow holder save failed; the market stays closed");
                return 0;
            }
            var stored = MarketDb.SetConfigIfAbsent(EscrowGuidKey, wo.Guid.Full.ToString());
            if (stored != wo.Guid.Full.ToString())
                log.Warn($"{Tag} another holder was stored first ({stored}); using it");
            return uint.Parse(stored);
        }

        // ---------------------------------------------------------------------------------------------------------
        // login / move gate

        private static readonly object gateLock = new();
        private static readonly Dictionary<uint, DateTime> loginsInFlight = new();
        private static readonly HashSet<uint> movesInFlight = new();
        private static readonly ConcurrentDictionary<long, byte> offlineMovesInFlight = new();
        // a login normally takes seconds; this only matters when one died before EndLogin ran
        private static readonly TimeSpan StaleLogin = TimeSpan.FromSeconds(60);

        /// <summary>WorldManager.PlayerEnterWorld: false while the market is moving one of this character's items offline.</summary>
        public static bool TryBeginLogin(uint charId)
        {
            lock (gateLock)
            {
                if (movesInFlight.Contains(charId)) return false;
                loginsInFlight[charId] = DateTime.UtcNow;
                return true;
            }
        }

        public static void EndLogin(uint charId)
        {
            lock (gateLock) loginsInFlight.Remove(charId);
        }

        private static bool TryBeginMove(uint charId)
        {
            lock (gateLock)
            {
                if (loginsInFlight.TryGetValue(charId, out var at) && DateTime.UtcNow - at < StaleLogin) return false;
                if (PlayerManager.GetOnlinePlayer(charId) != null) return false;
                return movesInFlight.Add(charId);
            }
        }

        private static void EndMove(uint charId)
        {
            lock (gateLock) movesInFlight.Remove(charId);
        }

        // per-character "one market action at a time" (deposit, withdraw, list, claim)
        private sealed class BusyEntry { public long Token; public DateTime At; public volatile string Tag; }
        private static readonly ConcurrentDictionary<uint, BusyEntry> busy = new();
        private static long busySeq;
        private static readonly TimeSpan BusyStale = TimeSpan.FromMinutes(3);

        private static bool TryBusy(uint charId, out long token)
        {
            var mine = new BusyEntry { Token = Interlocked.Increment(ref busySeq), At = DateTime.UtcNow };
            token = 0;
            while (true)
            {
                if (busy.TryAdd(charId, mine)) { token = mine.Token; return true; }
                if (!busy.TryGetValue(charId, out var cur)) continue;
                if (DateTime.UtcNow - cur.At < BusyStale) return false;
                // a save callback that never came (same-key save replaced it) must not lock the character for good
                if (((ICollection<KeyValuePair<uint, BusyEntry>>)busy).Remove(new KeyValuePair<uint, BusyEntry>(charId, cur)))
                    log.Warn($"{Tag} 0x{charId:X8}: market action {cur.Tag ?? "(untagged)"} never reported back; releasing it after {BusyStale.TotalMinutes} minutes");
            }
        }

        /// <summary>Releases the gate only if it still belongs to the action holding <paramref name="token"/>.</summary>
        private static void NotBusy(uint charId, long token)
        {
            if (busy.TryGetValue(charId, out var cur) && cur.Token == token)
                ((ICollection<KeyValuePair<uint, BusyEntry>>)busy).Remove(new KeyValuePair<uint, BusyEntry>(charId, cur));
        }

        /// <summary>Names what the gate is waiting for (e.g. "listing:42"), so a sweep that finishes it can release it.</summary>
        private static void TagBusy(uint charId, long token, string tag)
        {
            if (busy.TryGetValue(charId, out var cur) && cur.Token == token) cur.Tag = tag;
        }

        /// <summary>Sweep: releases whichever character's gate waits for <paramref name="tag"/> (any character on the account may claim).</summary>
        private static void NotBusyTagAnywhere(string tag)
        {
            foreach (var kv in busy)
                if (kv.Value.Tag == tag)
                    ((ICollection<KeyValuePair<uint, BusyEntry>>)busy).Remove(kv);
        }

        /// <summary>True while a live (not stale) action is waiting for <paramref name="tag"/>.</summary>
        private static bool BusyWithTag(string tag) => busy.Values.Any(e => e.Tag == tag && DateTime.UtcNow - e.At < BusyStale);

        /// <summary>Sweep: releases the gate only if it is still waiting for <paramref name="tag"/>.</summary>
        private static void NotBusyTag(uint charId, string tag)
        {
            if (busy.TryGetValue(charId, out var cur) && cur.Tag == tag)
                ((ICollection<KeyValuePair<uint, BusyEntry>>)busy).Remove(new KeyValuePair<uint, BusyEntry>(charId, cur));
        }

        // ---------------------------------------------------------------------------------------------------------
        // helpers

        private static void Reply(Player p, string msg)
        {
            if (p?.Session == null || string.IsNullOrEmpty(msg)) return;
            p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                p.Session?.Network.EnqueueSend(new Network.GameMessages.Messages.GameMessageSystemChat($"{Tag} {MarketText.Ascii(msg, 400)}", ChatMessageType.Broadcast))));
        }

        /// <summary>Runs <paramref name="work"/> off the save thread (save callbacks must never block the save queue).</summary>
        private static void Background(string what, Action work)
        {
            Task.Run(() =>
            {
                try { work(); }
                catch (Exception ex) { log.Error($"{Tag} {what} failed: {ex}"); }
            });
        }

        internal static string SpellName(int id)
        {
            try { return new Entity.Spell(id, false).Name; }
            catch { return null; }
        }

        public static uint AccountOf(Player p) => p?.Account?.AccountId ?? 0;

        // ---------------------------------------------------------------------------------------------------------
        // wallet: deposit / withdraw (in game only, on the player's thread)

        /// <summary>Bank -> wallet. The wallet is credited only after the character row with the debit is saved.</summary>
        public static void Deposit(Player p, MarketCurrency c, long amount, Action<string> done = null)
        {
            void Say(string m) { if (done != null) done(m); else Reply(p, m); }
            if (!Enabled) { Say("The market is closed."); return; }
            if (amount <= 0) { Say("The amount must be more than 0."); return; }
            if (BankLock.IsLocked(p)) { Say("Your bank is locked."); return; }
            if (p.SaveInProgress) { Say("Your character is saving. Try again in a moment."); return; }
            var account = AccountOf(p);
            if (account == 0) { Say("No account."); return; }
            var have = p.GetProperty(MarketCurrencies.BankProperty(c)) ?? 0;
            if (have < amount) { Say($"You only have {MarketCurrencies.Format(have, c)} banked."); return; }
            if (!TryBusy(p.Guid.Full, out var busyToken)) { Say("Your last market action is still finishing."); return; }

            long opId;
            try
            {
                if (MarketDb.HasPendingOp(p.Guid.Full)) { NotBusy(p.Guid.Full, busyToken); Say("Your last deposit or withdrawal is still finishing."); return; }
                opId = MarketDb.CreateDepositOp(account, p.Guid.Full, c, amount);
                TagBusy(p.Guid.Full, busyToken, $"op:{opId}");
            }
            catch (Exception ex)
            {
                NotBusy(p.Guid.Full, busyToken);
                log.Error($"{Tag} deposit op for {p.Name} failed: {ex.Message}");
                Say("The market could not take that right now.");
                return;
            }

            if (!p.MarketAdjustBank(c, -amount, opId))
            {
                Background("cancel deposit", () => MarketDb.CancelOp(opId, "bank refused the debit"));
                NotBusy(p.Guid.Full, busyToken);
                Say("Your bank refused that.");
                return;
            }

            p.SaveBiotaToDatabase(true, ok =>
            {
                Background("finish deposit", () =>
                {
                    try
                    {
                        if (ok && MarketDb.FinishDeposit(opId))
                            Say($"Deposited {MarketCurrencies.Format(amount, c)} into your market wallet.");
                        else if (!ok)
                            Say($"Deposit of {MarketCurrencies.Format(amount, c)} is waiting for your character to save; it lands in your wallet within a few minutes.");
                    }
                    finally { NotBusy(p.Guid.Full, busyToken); }
                });
            });
        }

        /// <summary>Wallet -> bank. The wallet is debited first (in one transaction with the op), then the bank credit is saved.</summary>
        public static void Withdraw(Player p, MarketCurrency c, long amount, Action<string> done = null)
        {
            void Say(string m) { if (done != null) done(m); else Reply(p, m); }
            if (!ExitsEnabled) { Say("Withdrawals are paused."); return; }
            if (amount <= 0) { Say("The amount must be more than 0."); return; }
            if (BankLock.IsLocked(p)) { Say("Your bank is locked."); return; }
            if (p.SaveInProgress) { Say("Your character is saving. Try again in a moment."); return; }
            if (c == MarketCurrency.Luminance && (p.MaximumLuminance ?? 0) == 0) { Say("You need to be luminance flagged to hold luminance."); return; }
            var account = AccountOf(p);
            if (account == 0) { Say("No account."); return; }
            if (!TryBusy(p.Guid.Full, out var busyToken)) { Say("Your last market action is still finishing."); return; }

            long? opId;
            try
            {
                if (MarketDb.HasPendingOp(p.Guid.Full)) { NotBusy(p.Guid.Full, busyToken); Say("Your last deposit or withdrawal is still finishing."); return; }
                opId = MarketDb.CreateWithdrawOp(account, p.Guid.Full, c, amount);
                if (opId != null) TagBusy(p.Guid.Full, busyToken, $"op:{opId}");
            }
            catch (Exception ex)
            {
                NotBusy(p.Guid.Full, busyToken);
                log.Error($"{Tag} withdraw op for {p.Name} failed: {ex.Message}");
                Say("The market could not do that right now.");
                return;
            }
            if (opId == null) { NotBusy(p.Guid.Full, busyToken); Say($"You don't have {MarketCurrencies.Format(amount, c)} free in your market wallet."); return; }

            var id = opId.Value;
            if (!p.MarketAdjustBank(c, amount, id))
            {
                Background("cancel withdraw", () => MarketDb.CancelOp(id, "bank refused the credit"));
                NotBusy(p.Guid.Full, busyToken);
                Say("Your bank refused that; the money goes back to your market wallet shortly.");
                return;
            }

            p.SaveBiotaToDatabase(true, ok =>
            {
                Background("finish withdraw", () =>
                {
                    try
                    {
                        if (ok && MarketDb.FinishWithdraw(id))
                            Say($"Withdrew {MarketCurrencies.Format(amount, c)} to your bank.");
                        else if (!ok)
                            Say($"Withdrawal of {MarketCurrencies.Format(amount, c)} is in your bank and saves within a few minutes.");
                    }
                    finally { NotBusy(p.Guid.Full, busyToken); }
                });
            });
        }

        // ---------------------------------------------------------------------------------------------------------
        // listing

        public sealed class ListRequest
        {
            public uint ItemGuid;
            public MarketCurrency Currency;
            public long Price;
            public int Days;
            public string Note;
        }

        private static MarketItemFacts FactsFrom(WorldObject wo, bool equipped, bool inTrade)
        {
            return new MarketItemFacts
            {
                Name = wo.Name,
                WeenieType = wo.WeenieType,
                ItemType = (int)wo.ItemType,
                Attuned = wo.Attuned ?? AttunedStatus.Normal,
                ContainsAttuned = wo.IsAttunedOrContainsAttuned && (wo.Attuned ?? AttunedStatus.Normal) == AttunedStatus.Normal,
                IsEquipped = equipped,
                InTradeWindow = inTrade,
                CooldownId = wo.CooldownId,
                Lifespan = wo.Lifespan,
                StackSize = wo.StackSize ?? 1,
                MaxStackSize = wo.MaxStackSize,
                Structure = wo.Structure,
                MaxStructure = wo.MaxStructure,
                SaveInProgress = wo.SaveInProgress,
                IsDestroyed = wo.IsDestroyed,
                Blocked = Blocked(wo.WeenieClassId, wo.GetProperty(PropertyString.Quest)),
            };
        }

        private static MarketItemFacts FactsFrom(ACE.Entity.Models.Biota b, ReaderWriterLockSlim rw)
        {
            int? I(PropertyInt p) => b.PropertiesInt != null && b.PropertiesInt.TryGetValue(p, out var v) ? v : null;
            string S(PropertyString p) => b.PropertiesString != null && b.PropertiesString.TryGetValue(p, out var v) ? v : null;
            rw.EnterReadLock();
            try
            {
                return new MarketItemFacts
                {
                    Name = S(PropertyString.Name),
                    WeenieType = b.WeenieType,
                    ItemType = I(PropertyInt.ItemType) ?? 0,
                    Attuned = (AttunedStatus)(I(PropertyInt.Attuned) ?? 0),
                    CooldownId = I(PropertyInt.SharedCooldown),
                    Lifespan = I(PropertyInt.Lifespan),
                    StackSize = I(PropertyInt.StackSize) ?? 1,
                    MaxStackSize = I(PropertyInt.MaxStackSize),
                    Structure = I(PropertyInt.Structure),
                    MaxStructure = I(PropertyInt.MaxStructure),
                    Blocked = Blocked(b.WeenieClassId, S(PropertyString.Quest)),
                };
            }
            finally { rw.ExitReadLock(); }
        }

        /// <summary>Weenies the market never takes (quest items with a stamp to give).</summary>
        private static string Blocked(uint wcid, string quest)
        {
            if (!string.IsNullOrEmpty(quest)) return "Quest items can't be listed.";
            // currencies trade through the wallet; as items they would vanish from the economy ledger's supply count
            if (EconomyLedger.Currencies.Any(c => c.Items != null && c.Items.Contains(wcid))) return "Currency is traded through your market wallet, not listed.";
            return null;
        }

        private static MarketListing Draft(ListRequest r, MarketSnapshot snap, uint account, uint charId, string charName)
        {
            return new MarketListing
            {
                ItemGuid = r.ItemGuid,
                Wcid = snap.Wcid,
                StackSize = snap.StackSize,
                Name = snap.Name,
                ItemType = snap.ItemType,
                Tier = snap.Tier,
                WieldReq = snap.WieldReq,
                SetId = snap.SetId,
                Spells = snap.SpellList(),
                SellerAccount = account,
                SellerChar = charId,
                SellerName = charName,
                Currency = r.Currency,
                Price = r.Price,
                EndsAt = DateTime.UtcNow + MarketRules.Duration(r.Days, (int)ServerConfig.market_max_listing_days.Value),
                Note = MarketText.Ascii(r.Note?.Trim(), 200),
                SnapshotJson = snap.ToJson(),
            };
        }

        /// <summary>Lists an item from an online character's pack. Runs on the player's thread. <paramref name="done"/> gets
        /// (listing id or 0, message).</summary>
        public static void ListOnline(Player p, ListRequest r, Action<long, string> done)
        {
            if (!Enabled) { done(0, "The market is closed."); return; }
            var priceProblem = MarketRules.PriceProblem(r.Price);
            if (priceProblem != null) { done(0, priceProblem); return; }
            if (p.SaveInProgress) { done(0, "Your character is saving. Try again in a moment."); return; }

            var item = p.FindObject(r.ItemGuid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out var wasEquipped);
            if (item == null) { done(0, "That item isn't in your pack."); return; }
            var inTrade = p.IsTrading && p.ItemsInTradeWindow.Contains(item.Guid);
            var refusal = MarketRules.RefusalReason(FactsFrom(item, wasEquipped, inTrade));
            if (refusal != null) { done(0, refusal); return; }

            var account = AccountOf(p);
            if (account == 0) { done(0, "No account."); return; }
            if (!TryBusy(p.Guid.Full, out var busyToken)) { done(0, "Your last market action is still finishing."); return; }

            long listingId;
            try
            {
                var snap = MarketSnapshot.From(item.Biota, item.BiotaDatabaseLock, SpellName);
                var id = MarketDb.InsertListing(Draft(r, snap, account, p.Guid.Full, p.Name), (int)ServerConfig.market_max_listings_per_account.Value);
                if (id == null)
                {
                    NotBusy(p.Guid.Full, busyToken);
                    done(0, $"That item is already listed, or you have {ServerConfig.market_max_listings_per_account.Value} listings open.");
                    return;
                }
                listingId = id.Value;
                TagBusy(p.Guid.Full, busyToken, $"listing:{listingId}");
            }
            catch (Exception ex)
            {
                NotBusy(p.Guid.Full, busyToken);
                log.Error($"{Tag} listing insert for {p.Name} failed: {ex.Message}");
                done(0, "The market could not take that right now.");
                return;
            }

            if (!p.TryRemoveFromInventoryWithNetworking(item.Guid, out var removed, Player.RemoveFromInventoryAction.ConsumeItem, deferSave: true) || removed != item)
            {
                Background("fail listing", () => MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed));
                NotBusy(p.Guid.Full, busyToken);
                done(0, "That item could not be moved.");
                return;
            }

            // TryRemoveFromInventory cleared Owner, Container and Placement. The callback save keeps ContainerId as set here.
            item.ContainerId = EscrowGuid;
            item.WielderId = null;
            item.Location = null;
            item.SaveBiotaToDatabase(true, ok =>
            {
                if (ok)
                {
                    Background("activate listing", () =>
                    {
                        try
                        {
                            // Failed -> Active covers a sweep that gave up on a slow save before it committed: the item is
                            // in escrow now, so the listing must be open (same rule as the offline move)
                            var open = MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Active)
                                    || MarketDb.SetState(listingId, ListingState.Failed, ListingState.Active)
                                    || MarketDb.GetListing(listingId)?.State is string st
                                       && st != ListingState.PendingEscrow && st != ListingState.Failed && st != ListingState.Frozen;
                            if (open)
                                done(listingId, $"{item.Name} is listed for {MarketCurrencies.Format(r.Price, r.Currency)} (listing {listingId}).");
                            else
                            {
                                log.Error($"{Tag} listing {listingId}: {item.Name} (0x{item.Guid.Full:X8}) saved into escrow but the listing could not be opened");
                                done(0, "Listed, but the listing could not be opened; staff will check it.");
                            }
                        }
                        finally { NotBusy(p.Guid.Full, busyToken); }
                    });
                    return;
                }

                // the row still says this character: put the item back in the pack and fail the listing
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                {
                    try
                    {
                        item.ContainerId = null;
                        var back = p.Session != null && p.TryCreateInInventoryWithNetworking(item);
                        if (back)
                            item.SaveBiotaToDatabase();
                        else
                            log.Error($"{Tag} listing {listingId}: escrow save failed and {item.Name} (0x{item.Guid.Full:X8}) could not go back into {p.Name}'s pack in memory; its row still names the character");
                        Background("fail listing", () => MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed));
                        done(0, back
                            ? "The market could not save that; the item is back in your pack."
                            : "The market could not save that, and the item could not be put back in your pack right now. Relog to get it back; staff have been told.");
                    }
                    finally { NotBusy(p.Guid.Full, busyToken); }
                }));
            });
        }

        /// <summary>
        /// Lists an item from an OFFLINE character (web). Refused while the character is online, logging in or saving. The
        /// item row moves into escrow with one conditional update run on the save queue, after any save of it still queued.
        /// </summary>
        public static Task<(long Id, string Message)> ListOffline(uint account, uint charId, ListRequest r)
        {
            var tcs = new TaskCompletionSource<(long, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Enabled) { tcs.SetResult((0, "The market is closed.")); return tcs.Task; }
            var priceProblem = MarketRules.PriceProblem(r.Price);
            if (priceProblem != null) { tcs.SetResult((0, priceProblem)); return tcs.Task; }

            var offline = PlayerManager.GetOfflinePlayer(charId);
            if (offline == null || (offline.Account?.AccountId ?? 0) != account) { tcs.SetResult((0, "That character isn't yours or is online.")); return tcs.Task; }
            if (offline.SaveInProgress) { tcs.SetResult((0, "That character is still saving. Try again in a moment.")); return tcs.Task; }
            if (!TryBeginMove(charId)) { tcs.SetResult((0, "That character is online or logging in. List from the game, or try again.")); return tcs.Task; }

            var handedOff = false;
            try
            {
                var possessed = DatabaseManager.Shard.BaseDatabase.GetPossessedBiotasInParallel(charId);
                var dbItem = possessed.Inventory.FirstOrDefault(b => b.Id == r.ItemGuid);
                if (dbItem == null)
                {
                    var worn = possessed.WieldedItems.Any(b => b.Id == r.ItemGuid);
                    tcs.SetResult((0, worn ? "Take that item off first." : "That item isn't in that character's pack."));
                    return tcs.Task;
                }
                var biota = ACE.Database.Adapter.BiotaConverter.ConvertToEntityBiota(dbItem);
                var rw = new ReaderWriterLockSlim();
                var refusal = MarketRules.RefusalReason(FactsFrom(biota, rw));
                if (refusal != null) { tcs.SetResult((0, refusal)); return tcs.Task; }

                var currentContainer = biota.PropertiesIID != null && biota.PropertiesIID.TryGetValue(PropertyInstanceId.Container, out var cont) ? cont : 0u;
                var packIds = possessed.Inventory.Where(b => b.WeenieType == (int)WeenieType.Container).Select(b => b.Id).ToHashSet();
                if (currentContainer != charId && !packIds.Contains(currentContainer)) { tcs.SetResult((0, "That item isn't in that character's pack.")); return tcs.Task; }

                var snap = MarketSnapshot.From(biota, rw, SpellName);
                var id = MarketDb.InsertListing(Draft(r, snap, account, charId, offline.Name), (int)ServerConfig.market_max_listings_per_account.Value);
                if (id == null) { tcs.SetResult((0, $"That item is already listed, or you have {ServerConfig.market_max_listings_per_account.Value} listings open.")); return tcs.Task; }
                var listingId = id.Value;

                handedOff = true;
                offlineMovesInFlight[listingId] = 0;
                DatabaseManager.Shard.EnqueueWork($"MarketMove: {r.ItemGuid}", () =>
                {
                    try
                    {
                        var moved = MarketDb.MoveOfflineItemToEscrow(r.ItemGuid, currentContainer, EscrowGuid);
                        (DatabaseManager.Shard.BaseDatabase as ShardDatabaseWithCaching)?.InvalidateBiotaCache(r.ItemGuid);
                        // Failed -> Active covers a sweep that gave up on the listing before the queue reached the move
                        if (moved && (MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Active)
                                      || MarketDb.SetState(listingId, ListingState.Failed, ListingState.Active)))
                            tcs.TrySetResult((listingId, $"{snap.Name} is listed for {MarketCurrencies.Format(r.Price, r.Currency)} (listing {listingId})."));
                        else
                        {
                            if (!moved) MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed);
                            tcs.TrySetResult((0, moved ? "Listed, but the listing could not be opened; staff will check it." : "That item moved before the market could take it."));
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Error($"{Tag} offline move of 0x{r.ItemGuid:X8} for listing {listingId} failed: {ex.Message}");
                        tcs.TrySetResult((0, "The market could not move that item; the sweep will check it."));
                    }
                    finally { offlineMovesInFlight.TryRemove(listingId, out _); EndMove(charId); }
                });
                return tcs.Task;
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} offline listing for 0x{charId:X8} failed: {ex.Message}");
                tcs.TrySetResult((0, "The market could not take that right now."));
                return tcs.Task;
            }
            finally
            {
                if (!handedOff) EndMove(charId);
            }
        }

        // ---------------------------------------------------------------------------------------------------------
        // buy / cancel (market tables only)

        public static string BuyMessage(BuyResult r, MarketListing l) => r switch
        {
            BuyResult.Ok => $"You bought {l.Name} for {MarketCurrencies.Format(l.Price, l.Currency)}. Collect it with /market claim.",
            BuyResult.NotFound => "No such listing.",
            BuyResult.NotActive => "That listing is no longer for sale.",
            BuyResult.Ended => "That listing has ended.",
            BuyResult.TooSoon => "That listing is brand new. Try again in a minute.",
            BuyResult.OwnListing => "You can't buy your own listing.",
            BuyResult.NotEnoughMoney => $"Your market wallet doesn't have {MarketCurrencies.Format(l?.Price ?? 0, l?.Currency ?? MarketCurrency.Pyreals)} free. Deposit with /market deposit.",
            _ => "The market could not do that right now.",
        };

        public static BuyResult Buy(long listingId, uint buyerAccount, uint buyerChar, string buyerName, long? expectedPrice, out MarketListing listing, System.Net.IPAddress buyerIp = null)
        {
            listing = null;
            if (!Enabled) return BuyResult.Failed;
            var sameIp = false;
            try
            {
                var seller = MarketDb.GetListing(listingId)?.SellerAccount ?? 0;
                if (seller != 0) sameIp = AccountIps(seller).Overlaps(AccountIps(buyerAccount, buyerIp));
            }
            catch (Exception ex) { log.Warn($"{Tag} same-IP check for listing {listingId} failed: {ex.Message}"); }
            var r = MarketDb.Buy(listingId, buyerAccount, buyerChar, buyerName, ServerConfig.market_tax_rate.Value,
                TimeSpan.FromSeconds(Math.Max(0, ServerConfig.market_new_listing_delay_seconds.Value)), expectedPrice, out listing, sameIp);
            if (r == BuyResult.Ok)
            {
                log.Info($"{Tag} listing {listingId} {listing.Name} sold to {buyerName} for {listing.Price} {listing.Currency} (tax {listing.Tax})");
                var seller = PlayerManager.GetOnlinePlayer(listing.SellerChar);
                if (seller != null)
                    Reply(seller, $"Your {listing.Name} sold for {MarketCurrencies.Format(listing.Price, listing.Currency)}; {MarketCurrencies.Format(listing.Price - (listing.Tax ?? 0), listing.Currency)} is in your market wallet.");
            }
            return r;
        }

        /// <summary>
        /// The addresses an account is known by: its last login (game or portal) and any online character's session, plus
        /// <paramref name="extra"/>. Loopback is left out (local tests, and a proxy in front of the portal).
        /// </summary>
        internal static HashSet<string> AccountIps(uint accountId, System.Net.IPAddress extra = null)
        {
            var set = new HashSet<string>();
            void Add(System.Net.IPAddress a)
            {
                if (a == null) return;
                if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
                if (!System.Net.IPAddress.IsLoopback(a)) set.Add(a.ToString());
            }
            Add(extra);
            var last = DatabaseManager.Authentication.GetAccountById(accountId)?.LastLoginIP;
            if (last != null && (last.Length == 4 || last.Length == 16)) Add(new System.Net.IPAddress(last));
            foreach (var p in PlayerManager.GetAllOnline())
                if (AccountOf(p) == accountId) Add(p.Session?.EndPoint?.Address);
            return set;
        }

        // ---------------------------------------------------------------------------------------------------------
        // claim (in game, on the player's thread)

        /// <summary>Delivers one item waiting for this player's account (bought, or own listing back) into the pack.</summary>
        public static void Claim(Player p, long listingId, Action<string> done)
        {
            if (!ExitsEnabled) { done("Claims are paused."); return; }
            var account = AccountOf(p);
            MarketListing l;
            try { l = MarketDb.GetListing(listingId); }
            catch (Exception ex) { log.Error($"{Tag} claim read failed: {ex.Message}"); done("The market could not do that right now."); return; }
            if (l == null) { done("No such listing."); return; }

            string from, to, final;
            if (l.State == ListingState.Sold && l.BuyerAccount == account) { from = ListingState.Sold; to = ListingState.Claiming; final = ListingState.Claimed; }
            else if (ListingState.ReturnsToSeller(l.State) && l.SellerAccount == account) { from = l.State; to = ListingState.Returning; final = ListingState.Returned; }
            else { done("Nothing to collect on that listing."); return; }

            if (p.FindObject(l.ItemGuid, Player.SearchLocations.Everywhere, out _, out _, out _) != null) { done("You already have that item."); return; }
            if (!TryBusy(p.Guid.Full, out var busyToken)) { done("Your last market action is still finishing."); return; }
            TagBusy(p.Guid.Full, busyToken, $"claim:{listingId}");
            bool started;
            try { started = MarketDb.SetState(listingId, from, to); }
            catch (Exception ex)
            {
                NotBusy(p.Guid.Full, busyToken);
                log.Error($"{Tag} claim {listingId}: state change failed: {ex.Message}");
                done("The market could not do that right now.");
                return;
            }
            if (!started) { NotBusy(p.Guid.Full, busyToken); done("That listing changed; try again."); return; }

            void Undo(string why)
            {
                Background("undo claim", () => { try { MarketDb.SetState(listingId, to, from); } finally { NotBusy(p.Guid.Full, busyToken); } });
                done(why);
            }

            ACE.Database.Models.Shard.Biota dbBiota;
            try { dbBiota = DatabaseManager.Shard.BaseDatabase.GetBiota(l.ItemGuid, true); }
            catch (Exception ex) { log.Error($"{Tag} claim {listingId}: read failed: {ex.Message}"); Undo("The market could not read that item right now."); return; }

            if (dbBiota == null)
            {
                log.Error($"{Tag} claim {listingId}: item 0x{l.ItemGuid:X8} has no row; listing put back to '{from}' for staff (@marketadmin listing {listingId})");
                Undo("That item could not be found; staff will look at it.");
                return;
            }
            var container = dbBiota.BiotaPropertiesIID?.FirstOrDefault(x => x.Type == (ushort)PropertyInstanceId.Container)?.Value;
            if (container != EscrowGuid)
            {
                // the row has already left escrow: a claim saved earlier but its state change was lost
                log.Warn($"{Tag} claim {listingId}: item 0x{l.ItemGuid:X8} is not in escrow (row container 0x{(container ?? 0):X8}); closing the listing");
                Background("close claim", () => { try { MarketDb.SetState(listingId, to, final); } finally { NotBusy(p.Guid.Full, busyToken); } });
                done("That item was already delivered.");
                return;
            }

            var wo = WorldObjectFactory.CreateWorldObject(dbBiota);
            if (wo == null) { Undo("That item could not be made; staff will look at it."); return; }
            if (!p.CheckUniques(wo)) { Undo("You can't carry another one of those."); return; }
            if (!p.TryCreateInInventoryWithNetworking(wo)) { Undo("Your pack is full or too heavy. Make room and try again."); return; }

            SaveClaim(p, wo, listingId, to, final, 0, busyToken, done);
        }

        private static void SaveClaim(Player p, WorldObject wo, long listingId, string to, string final, int attempt, long busyToken, Action<string> done)
        {
            wo.SaveBiotaToDatabase(true, ok =>
            {
                if (ok)
                {
                    Background("finish claim", () =>
                    {
                        try
                        {
                            MarketDb.SetState(listingId, to, final);
                            done($"{wo.Name} is in your pack.");
                        }
                        finally { NotBusy(p.Guid.Full, busyToken); }
                    });
                    return;
                }
                // the item is in the pack in memory: never hand the listing back (that would allow a second claim). Retry.
                wo.ChangesDetected = true;
                if (attempt >= 5)
                {
                    log.Error($"{Tag} claim {listingId}: {wo.Name} (0x{wo.Guid.Full:X8}) is in {p.Name}'s pack but would not save after {attempt + 1} tries; the listing stays '{to}' for the sweep");
                    NotBusy(p.Guid.Full, busyToken);
                    done($"{wo.Name} is in your pack; it finishes saving shortly.");
                    return;
                }
                var chain = new ActionChain();
                chain.AddDelaySeconds(2 + attempt * 2);
                chain.AddAction(p, ActionType.Market_PlayerAction, () => SaveClaim(p, wo, listingId, to, final, attempt + 1, busyToken, done));
                chain.EnqueueChain();
            });
        }

        // ---------------------------------------------------------------------------------------------------------
        // sweeps

        /// <summary>At start-up, before any player is online: finish or undo everything half done.</summary>
        private static void StartupSweep()
        {
            // wallet ops: the character row says whether the bank change was saved
            foreach (var op in MarketDb.PendingOps(DateTime.UtcNow.AddYears(1)))
                ResolveOp(op, startup: true);

            foreach (var l in MarketDb.ListingsInState(ListingState.PendingEscrow))
                ResolvePendingEscrow(l);

            // a failed listing whose item reached escrow after all: open it (ExpireDue below returns it if its time is up)
            foreach (var l in MarketDb.FailedButInEscrow(EscrowGuid))
            {
                try
                {
                    if (MarketDb.SetState(l.Id, ListingState.Failed, ListingState.Active))
                        log.Warn($"{Tag} startup: listing {l.Id} was failed but item 0x{l.ItemGuid:X8} is in escrow; listing opened");
                }
                catch (Exception ex) { log.Error($"{Tag} startup: could not reopen listing {l.Id}: {ex.Message}"); }
            }

            // claims in flight: no WorldObjects exist yet, so the row decides
            foreach (var state in new[] { ListingState.Claiming, ListingState.Returning })
            {
                foreach (var l in MarketDb.ListingsInState(state))
                    ResolveClaimRow(l, state, startup: true);
            }
            var expired = MarketDb.ExpireDue();
            if (expired > 0) log.Info($"{Tag} startup: {expired} listings expired");
            CheckBooksAndFreeze();
        }

        private static void ResolvePendingEscrow(MarketListing l)
        {
            var c = MarketDb.ReadItemContainer(l.ItemGuid);
            if (c == null && !MarketDb.ItemRowExists(l.ItemGuid))
            {
                // no item row at all: never guess; park it for staff
                if (MarketDb.SetState(l.Id, ListingState.PendingEscrow, ListingState.Frozen))
                    log.Error($"{Tag} listing {l.Id}: item 0x{l.ItemGuid:X8} has no row; listing frozen for staff (@marketadmin listing {l.Id})");
                NotBusyTag(l.SellerChar, $"listing:{l.Id}");
                return;
            }
            var to = c == EscrowGuid ? ListingState.Active : ListingState.Failed;
            if (MarketDb.SetState(l.Id, ListingState.PendingEscrow, to))
                log.Info($"{Tag} listing {l.Id} pending_escrow -> {to} (item container {(c.HasValue ? "0x" + c.Value.ToString("X8") : "none")})");
            NotBusyTag(l.SellerChar, $"listing:{l.Id}");
        }

        /// <summary>Accounts with a character online or still saving; built once per sweep.</summary>
        private static HashSet<uint> LiveAccounts()
        {
            var set = PlayerManager.GetAllOnline().Select(AccountOf).ToHashSet();
            foreach (var p in PlayerManager.GetAllOffline())
                if (p.SaveInProgress) set.Add(p.Account?.AccountId ?? 0);
            return set;
        }

        private static bool ClaimAbandoned(MarketListing l, string state, HashSet<uint> liveAccounts)
        {
            if (BusyWithTag($"claim:{l.Id}")) return false;
            var account = state == ListingState.Claiming ? l.BuyerAccount ?? 0 : l.SellerAccount;
            if (account == 0 || liveAccounts == null || liveAccounts.Contains(account)) return false;
            // the set was built at the start of the sweep: look again now, so a login since then keeps the claim alone
            if (BusyWithTag($"claim:{l.Id}") || PlayerManager.GetAllOnline().Any(p => AccountOf(p) == account)) return false;
            log.Warn($"{Tag} listing {l.Id}: {state} was abandoned with the item still in escrow; putting it back to collect");
            return true;
        }

        /// <summary>A claim/return in flight whose row is no longer in escrow is delivered; a missing row is frozen for staff.</summary>
        private static void ResolveClaimRow(MarketListing l, string state, bool startup, Lazy<HashSet<uint>> liveAccounts = null)
        {
            var c = MarketDb.ReadItemContainer(l.ItemGuid);
            string to;
            if (c == EscrowGuid)
            {
                // still in escrow: the claim may be saving right now. At runtime it is abandoned only when no claim is
                // running for it, and nobody on the claiming account is online or still saving (so no copy is in memory).
                if (!startup && !ClaimAbandoned(l, state, liveAccounts?.Value)) return;
                to = state == ListingState.Claiming ? ListingState.Sold : ListingState.Expired;
            }
            else if (c == null && !MarketDb.ItemRowExists(l.ItemGuid))
            {
                to = ListingState.Frozen;
                log.Error($"{Tag} listing {l.Id}: item 0x{l.ItemGuid:X8} has no row during {state}; listing frozen for staff (@marketadmin listing {l.Id})");
            }
            else
                to = state == ListingState.Claiming ? ListingState.Claimed : ListingState.Returned;
            if (MarketDb.SetState(l.Id, state, to))
                log.Info($"{Tag} listing {l.Id} {state} -> {to}");
            NotBusyTagAnywhere($"claim:{l.Id}");
        }

        /// <summary>Finishes or cancels a pending deposit / withdrawal from the saved character row.</summary>
        private static void ResolveOp(MarketOp op, bool startup)
        {
            var saved = MarketDb.ReadSavedStamp(op.CharId) ?? 0;
            if (saved >= op.Id)
            {
                var ok = op.Kind == MarketDb.OpDeposit ? MarketDb.FinishDeposit(op.Id) : MarketDb.FinishWithdraw(op.Id);
                if (ok) log.Info($"{Tag} op {op.Id} {op.Kind} {op.Amount} {op.Currency} finished from the saved character row");
                NotBusyTag(op.CharId, $"op:{op.Id}");
                return;
            }
            if (!startup)
            {
                var online = PlayerManager.GetOnlinePlayer(op.CharId);
                if (online != null && online.MarketStampInMemory == op.Id)
                {
                    // the change is in memory, not yet saved: ask for a save and look again next sweep
                    online.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => { if (!online.SaveInProgress) online.SaveBiotaToDatabase(); }));
                    return;
                }
                if (online == null && PlayerManager.GetOfflinePlayer(op.CharId)?.SaveInProgress == true)
                    return; // a logout save is still on its way
            }
            if (MarketDb.CancelOp(op.Id, startup ? "not saved before restart" : "never saved"))
            {
                log.Warn($"{Tag} op {op.Id} {op.Kind} {op.Amount} {op.Currency} for 0x{op.CharId:X8} cancelled: the character row never saved it");
                NotBusyTag(op.CharId, $"op:{op.Id}");
            }
        }

        /// <summary>Runs every minute or so: expiry, stuck ops, stuck escrow moves, and the books.</summary>
        public static void Tick()
        {
            if (!Ready) return;
            if (Interlocked.Exchange(ref ticking, 1) == 1) return;
            try
            {
                MarketDb.ExpireDue();
                foreach (var op in MarketDb.PendingOps(DateTime.UtcNow.AddMinutes(-2)))
                    ResolveOp(op, startup: false);
                foreach (var l in MarketDb.ListingsInState(ListingState.PendingEscrow).Where(l => DateTime.UtcNow - l.CreatedAt > TimeSpan.FromMinutes(2)))
                {
                    if (offlineMovesInFlight.ContainsKey(l.Id)) continue; // the save queue has not run the move yet
                    // a lost save callback (same-key replacement) leaves pending_escrow behind; the row decides, unless the
                    // seller is online and the item could still be in their pack in memory
                    if (MarketDb.ReadItemContainer(l.ItemGuid) == EscrowGuid)
                        ResolvePendingEscrow(l);
                    else if (PlayerManager.GetOnlinePlayer(l.SellerChar) == null && DateTime.UtcNow - l.CreatedAt > TimeSpan.FromMinutes(10))
                        ResolvePendingEscrow(l);
                }
                var live = new Lazy<HashSet<uint>>(LiveAccounts);
                foreach (var state in new[] { ListingState.Claiming, ListingState.Returning })
                    foreach (var l in MarketDb.ListingsInState(state))
                        ResolveClaimRow(l, state, startup: false, live);
                CheckBooksAndFreeze();
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} tick failed: {ex.Message}");
            }
            finally { Interlocked.Exchange(ref ticking, 0); }
        }

        private static DateTime lastBooks = DateTime.MinValue;

        /// <summary>Hourly (and at start-up): if the books don't balance, freeze the market and say so loudly.</summary>
        private static void CheckBooksAndFreeze(bool force = false)
        {
            if (!force && DateTime.UtcNow - lastBooks < TimeSpan.FromHours(1)) return;
            var bad = MarketDb.CheckBooks().Where(b => !b.Balanced).ToList();
            lastBooks = DateTime.UtcNow;
            if (bad.Count == 0) return;
            foreach (var b in bad)
                log.Error($"{Tag} BOOKS DO NOT BALANCE for {b.Currency}: deposits {b.DepositsDone}, withdrawals {b.WithdrawsNotCancelled}, wallets {b.Wallets}, tax {b.Tax}, journal {b.Journal} (gap {b.Gap}, journal gap {b.JournalGap}). Freezing the market.");
            ServerConfig.SetValue("market_enabled", false);
            ServerConfig.SetValue("market_withdraw_enabled", false);
        }

        public static List<MarketDb.BookLine> Books() => MarketDb.CheckBooks();
    }
}
