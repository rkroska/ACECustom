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

        /// <summary>The op is still pending (not cancelled by a sweep); false when that can't be read.</summary>
        private static bool OpStillPending(long opId)
        {
            try { return MarketDb.GetOp(opId)?.State == MarketDb.OpPending; }
            catch (Exception ex) { log.Error($"{Tag} op {opId} read failed: {ex.Message}"); return false; }
        }

        /// <summary>The gate taken with <paramref name="token"/> is still held and not stale: past that the sweep may already
        /// have cancelled the op, so the bank must not change for it.</summary>
        private static bool GateLive(uint charId, long token) =>
            busy.TryGetValue(charId, out var cur) && cur.Token == token && DateTime.UtcNow - cur.At < BusyStale;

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

        /// <summary>A spell's name and description from the portal dat, for the ID panel; nulls when unknown.</summary>
        internal static (string Name, string Description) SpellText(int id)
        {
            try { var sp = new Entity.Spell(id, false); return sp._spellBase == null ? (null, null) : (sp.Name, sp.Description); }
            catch { return (null, null); }
        }

        public static uint AccountOf(Player p) => p?.Account?.AccountId ?? 0;

        // ---------------------------------------------------------------------------------------------------------
        // wallet: deposit / withdraw (in game only, on the player's thread)

        /// <summary>Bank -> wallet. The wallet is credited only after the character row with the debit is saved.
        /// <paramref name="landed"/> runs once, after the message: true only when the money is in the wallet now.</summary>
        public static void Deposit(Player p, MarketCurrency c, long amount, Action<string> done = null, Action<bool> landed = null)
        {
            // every path below says exactly one thing, so landed runs exactly once
            void Say(string m, bool ok = false) { if (done != null) done(m); else Reply(p, m); landed?.Invoke(ok); }
            if (!Enabled) { Say("The market is closed."); return; }
            if (amount <= 0) { Say("The amount must be more than 0."); return; }
            if (BankLock.IsLocked(p)) { Say("Your bank is locked."); return; }
            if (p.SaveInProgress) { Say("Your character is saving. Try again in a moment."); return; }
            var account = AccountOf(p);
            if (account == 0) { Say("No account."); return; }
            var have = p.GetProperty(MarketCurrencies.BankProperty(c)) ?? 0;
            if (have < amount) { Say($"You only have {MarketCurrencies.Format(have, c)} banked."); return; }
            if (!TryBusy(p.Guid.Full, out var busyToken)) { Say("Your last market action is still finishing."); return; }

            // the database work runs off the player's thread; the bank change comes back to it
            Background("deposit op", () =>
            {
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
                var pending = OpStillPending(opId);
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => DepositDebit(p, c, amount, opId, busyToken, pending, Say)));
            });
        }

        /// <summary>Deposit, on the player's thread: debit the bank for a pending op and save. If the character logs out
        /// first this never runs; the gate goes stale and the sweep cancels the op, and the bank was never touched.</summary>
        private static void DepositDebit(Player p, MarketCurrency c, long amount, long opId, long busyToken, bool pending, Action<string, bool> Say)
        {
            // the sweep never cancels an op whose gate is still live, and the bank only changes while the op is pending
            var saving = p.SaveInProgress;
            if (!pending || saving || !GateLive(p.Guid.Full, busyToken) || !p.MarketAdjustBank(c, -amount, opId))
            {
                Background("cancel deposit", () => MarketDb.CancelOp(opId, "bank refused the debit"));
                NotBusy(p.Guid.Full, busyToken);
                Say(saving ? "Your character is saving. Try again in a moment." : "Your bank refused that.", false);
                return;
            }

            p.SaveBiotaToDatabase(true, ok =>
            {
                Background("finish deposit", () =>
                {
                    string said;
                    var landedNow = false;
                    try
                    {
                        // a save can report success without writing (a concurrency conflict re-saves later): only the
                        // stamp on the saved row proves the bank debit landed; otherwise the op stays pending for the sweep
                        var saved = ok && (MarketDb.ReadSavedStamp(p.Guid.Full) ?? 0) >= opId;
                        if (saved && MarketDb.FinishDeposit(opId))
                        { said = $"Deposited {MarketCurrencies.Format(amount, c)} into your market wallet."; landedNow = true; }
                        else if (!saved)
                            said = $"Deposit of {MarketCurrencies.Format(amount, c)} is waiting for your character to save; it lands in your wallet within a few minutes.";
                        else
                            said = $"Your bank paid {MarketCurrencies.Format(amount, c)}; the market is still booking it and it reaches your wallet within a few minutes.";
                    }
                    catch (Exception ex)
                    {
                        log.Error($"{Tag} finish deposit {opId} failed: {ex}");
                        said = $"Your bank paid {MarketCurrencies.Format(amount, c)}; the market is still booking it and it reaches your wallet within a few minutes.";
                    }
                    // not busy before anyone hears back, so a follow-up market action (BuyWithBank's refund) isn't refused as busy
                    NotBusy(p.Guid.Full, busyToken);
                    Say(said, landedNow);
                });
            });
        }

        /// <summary>Wallet -> bank. The wallet is debited first (in one transaction with the op), then the bank credit is saved.
        /// <paramref name="payout"/>: sale money paid out by itself (<see cref="PayOut"/>); it pays down what the bank is owed.</summary>
        public static void Withdraw(Player p, MarketCurrency c, long amount, Action<string> done = null, bool payout = false)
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

            // the database work runs off the player's thread; the bank change comes back to it
            Background("withdraw op", () =>
            {
                long? opId;
                try
                {
                    if (MarketDb.HasPendingOp(p.Guid.Full)) { NotBusy(p.Guid.Full, busyToken); Say("Your last deposit or withdrawal is still finishing."); return; }
                    opId = MarketDb.CreateWithdrawOp(account, p.Guid.Full, c, amount, payout);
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
                var pending = OpStillPending(id);
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => WithdrawCredit(p, c, amount, id, busyToken, pending, payout, Say)));
            });
        }

        /// <summary>Withdraw, on the player's thread: credit the bank for a pending op and save. If the character logs out
        /// first this never runs; the gate goes stale and the sweep cancels the op, which refunds the wallet.</summary>
        private static void WithdrawCredit(Player p, MarketCurrency c, long amount, long id, long busyToken, bool pending, bool payout, Action<string> Say)
        {
            if (!pending || p.SaveInProgress || !GateLive(p.Guid.Full, busyToken) || !p.MarketAdjustBank(c, amount, id))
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
                    // release the gate before the callback: a payout callback queues the next currency at once
                    void Fin(string m) { NotBusy(p.Guid.Full, busyToken); Say(m); }
                    try
                    {
                        // only the stamp on the saved row proves the bank credit landed (see Deposit)
                        var saved = ok && (MarketDb.ReadSavedStamp(p.Guid.Full) ?? 0) >= id;
                        var what = payout ? $"{PayoutSaid}{MarketCurrencies.Format(amount, c)} into your bank" : null;
                        if (saved && MarketDb.FinishWithdraw(id))
                            Fin(payout ? what + "." : $"Withdrew {MarketCurrencies.Format(amount, c)} to your bank.");
                        else if (!saved)
                            Fin(payout ? what + " (it saves within a few minutes)." : $"Withdrawal of {MarketCurrencies.Format(amount, c)} is in your bank and saves within a few minutes.");
                        else
                            Fin(payout ? what + "." : $"Withdrawal of {MarketCurrencies.Format(amount, c)} is in your bank; the market finishes its books within a few minutes.");
                    }
                    catch (Exception ex)
                    {
                        log.Error($"{Tag} finish withdraw {id} failed: {ex}");
                        Fin(payout ? $"{PayoutSaid}{MarketCurrencies.Format(amount, c)} into your bank."
                            : $"Withdrawal of {MarketCurrencies.Format(amount, c)} is in your bank; the market finishes its books within a few minutes.");
                    }
                    finally { NotBusy(p.Guid.Full, busyToken); }
                });
            });
        }

        // ---------------------------------------------------------------------------------------------------------
        // bank first (Caleb, 2026-12-13): sale money goes to the bank by itself, and an in-game buy takes what the wallet
        // lacks from the bank. Both use Deposit / Withdraw above, so the bank only changes through their saved, stamped ops.

        private const string PayoutSaid = "Your market sales paid ";
        // account -> when its payout run started; a run older than 10 minutes is treated as lost (a save callback that never
        // came back), so one lost callback can't stop the account's payouts until a restart
        private static readonly ConcurrentDictionary<uint, DateTime> payoutRunning = new();
        private static readonly ConcurrentDictionary<uint, DateTime> payoutTried = new();

        /// <summary>Pays sale money owed to the account into this character's bank, one currency at a time. Quiet unless money
        /// moves. <paramref name="retry"/> (from Tick) tries an account at most every 5 minutes, so a bank that keeps refusing
        /// isn't hammered; a login or a fresh sale always tries.</summary>
        public static void PayOut(Player p, bool retry = false)
        {
            if (!ExitsEnabled || p?.Session == null || BankLock.IsLocked(p)) return;
            var account = AccountOf(p);
            if (account == 0) return;
            if (retry && payoutTried.TryGetValue(account, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(5)) return;
            var now = DateTime.UtcNow;
            if (!payoutRunning.TryAdd(account, now))
            {
                if (!payoutRunning.TryGetValue(account, out var started) || now - started < TimeSpan.FromMinutes(10)
                    || !payoutRunning.TryUpdate(account, now, started)) return;
                log.Warn($"{Tag} payout run for account {account} never finished; starting again");
            }
            payoutTried[account] = DateTime.UtcNow;
            Task.Run(() =>
            {
                Dictionary<MarketCurrency, long> due;
                try { due = MarketDb.PayoutDue(account); }
                catch (Exception ex) { log.Error($"{Tag} payout read for {p.Name} failed: {ex.Message}"); EndPayout(account, now); return; }
                var queue = new Queue<(MarketCurrency C, long Amount)>(due.Where(kv => kv.Value > 0).Select(kv => (kv.Key, kv.Value)));
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => PayNext(p, account, now, queue)));
            });
        }

        /// <summary>Releases the account's payout gate only if run <paramref name="run"/> still holds it (a run replaced as stale
        /// must not free its replacement's gate).</summary>
        private static void EndPayout(uint account, DateTime run) => payoutRunning.TryRemove(new KeyValuePair<uint, DateTime>(account, run));

        private static void PayNext(Player p, uint account, DateTime run, Queue<(MarketCurrency C, long Amount)> queue)
        {
            // a run replaced as stale stops here and leaves the gate to its replacement
            if (!payoutRunning.TryGetValue(account, out var holder) || holder != run) return;
            // a character that can't hold luminance leaves it owed, for one that can
            while (queue.Count > 0 && queue.Peek().C == MarketCurrency.Luminance && (p.MaximumLuminance ?? 0) == 0) queue.Dequeue();
            if (queue.Count == 0 || p.Session == null) { EndPayout(account, run); return; }
            var (c, amount) = queue.Dequeue();
            try
            {
            Withdraw(p, c, amount, msg =>
            {
                // only money that moved is worth a line; anything else stays owed and Tick tries again
                if (msg.StartsWith(PayoutSaid)) Reply(p, msg);
                else log.Info($"{Tag} payout of {amount} {c} to {p.Name} waits: {msg}");
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => PayNext(p, account, run, queue)));
            }, payout: true);
            }
            catch (Exception ex)
            {
                log.Error($"{Tag} payout of {amount} {c} to {p.Name} failed: {ex}");
                EndPayout(account, run);
            }
        }

        /// <summary>From Tick: pays accounts owed sale money that have a character online.</summary>
        private static void PayOutOnline()
        {
            var owed = MarketDb.AccountsOwedPayout();
            if (owed.Count == 0) return;
            foreach (var g in PlayerManager.GetAllOnline().GroupBy(AccountOf))
                if (owed.Contains(g.Key) && PayeeOf(g) is Player p) PayOut(p, retry: true);
        }

        /// <summary>Which of an account's online characters takes its payout: one whose bank isn't locked, and of those one
        /// that can hold luminance (it can take every currency), so the first character online can't keep the payout
        /// from another that could take it. Null if none can.</summary>
        private static Player PayeeOf(IEnumerable<Player> online) =>
            online.Where(x => x?.Session != null && !BankLock.IsLocked(x))
                  .OrderByDescending(x => (x.MaximumLuminance ?? 0) > 0)
                  .FirstOrDefault();

        /// <summary>A sale just booked: pay the seller now if a character of theirs is online.</summary>
        private static void PayOutSeller(uint sellerAccount)
        {
            if (sellerAccount == 0) return;
            var p = PayeeOf(PlayerManager.GetAllOnline().Where(x => AccountOf(x) == sellerAccount));
            if (p != null) PayOut(p);
        }

        /// <summary>An in-game buy the wallet can't cover: take what the wallet lacks from the bank (Deposit), then buy.
        /// If the buy fails after that, the same amount goes back to the bank (Withdraw). <paramref name="shortfall"/> is the
        /// caller's earlier reading and is not trusted: the wallet is read again first. Player thread.</summary>
        public static void BuyWithBank(Player p, long listingId, long price, MarketCurrency c, long shortfall, System.Net.IPAddress ip, Action<string> say,
            Action<bool, string> finished = null)
        {
            // the caller read the wallet before this was queued, and a recovery credit or a sale can fill it meanwhile:
            // read it again, so the bank pays only what is still missing (nothing, if the wallet now covers the price)
            var account = AccountOf(p);
            Background("buy from bank: wallet", () =>
            {
                long fresh;
                try
                {
                    var free = MarketDb.GetWallet(account).TryGetValue(c, out var v) ? v.Free : 0;
                    fresh = price - Math.Max(0, free);
                }
                catch (Exception ex)
                {
                    log.Error($"{Tag} bank-paid buy of {listingId} by {p.Name}: wallet read failed: {ex.Message}");
                    const string no = "The market could not do that right now.";
                    say(no);
                    finished?.Invoke(false, no);
                    return;
                }
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction,
                    () => BuyWithBankFunded(p, listingId, price, c, fresh, ip, say, finished)));
            });
        }

        /// <summary><see cref="BuyWithBank"/> once the wallet has been read again: <paramref name="shortfall"/> is what the
        /// wallet still lacks. Player thread.</summary>
        private static void BuyWithBankFunded(Player p, long listingId, long price, MarketCurrency c, long shortfall, System.Net.IPAddress ip, Action<string> say,
            Action<bool, string> finished, bool retried = false)
        {
            var account = AccountOf(p);
            var charId = p.Guid.Full;
            var name = p.Name;
            if (shortfall <= 0)
            {
                // the wallet covers the price now (a recovery credit, a sale): nothing is due from the bank, so buy from the
                // wallet alone rather than send a zero deposit that fails with a bank warning
                Background("buy from wallet", () =>
                {
                    string said;
                    bool ok;
                    try
                    {
                        var r = Buy(listingId, account, charId, name, price, out var listing, ip, c);
                        ok = r == BuyResult.Ok;
                        said = BuyMessage(r, listing);
                    }
                    catch (Exception ex)
                    {
                        log.Error($"{Tag} wallet buy of {listingId} by {name} failed: {ex.Message}");
                        ok = false;
                        said = $"The market couldn't finish that buy. If #{listingId} isn't waiting at a Market Broker, the money is still in your market wallet (/market wallet).";
                    }
                    say(said);
                    finished?.Invoke(ok, said);
                });
                return;
            }
            string depositSaid = null;
            Deposit(p, c, shortfall, m => depositSaid = m, landed =>
            {
                if (!landed)
                {
                    // the wallet may have filled since it was read (a credit landing just now): try it alone once before
                    // giving up. Buy spends only what the wallet holds, so a wallet that still falls short changes nothing.
                    // If the bank was charged but the market couldn't confirm it, recovery credits the market wallet later:
                    // the money is never lost, so say where it would be rather than refund on a guess.
                    var no = $"Paying from your bank didn't work: {depositSaid} If your bank was charged anyway, the money shows up in your market wallet (/market wallet).";
                    Background("buy from wallet after bank", () =>
                    {
                        try
                        {
                            // a credit that landed meanwhile may cover part of it: once, ask the bank only for what is
                            // still missing (a deposit that was charged but unconfirmed reaches the wallet later; the money
                            // stays the buyer's either way)
                            var free = MarketDb.GetWallet(account).TryGetValue(c, out var w) ? w.Free : 0;
                            var still = price - Math.Max(0, free);
                            if (!retried && still > 0 && still < shortfall)
                            {
                                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction,
                                    () => BuyWithBankFunded(p, listingId, price, c, still, ip, say, finished, retried: true)));
                                return;
                            }
                            var r = Buy(listingId, account, charId, name, price, out var listing, ip, c);
                            if (r == BuyResult.Ok)
                            {
                                var ok = BuyMessage(r, listing);
                                say(ok);
                                finished?.Invoke(true, ok);
                                return;
                            }
                        }
                        catch (Exception ex) { log.Error($"{Tag} wallet retry of {listingId} by {name} failed: {ex.Message}"); }
                        say(no);
                        finished?.Invoke(false, no);
                    });
                    return;
                }
                Background("buy from bank", () =>
                {
                    BuyResult r;
                    MarketListing listing;
                    try { r = Buy(listingId, account, charId, name, price, out listing, ip, c); }
                    catch (Exception ex)
                    {
                        // the buy may or may not have committed: either way the money is the buyer's (the item, or the
                        // wallet), so nothing is refunded on a guess
                        log.Error($"{Tag} bank-paid buy of {listingId} by {name} failed: {ex.Message}");
                        var unsure = $"The market couldn't finish that buy. {MarketCurrencies.Format(shortfall, c)} came from your bank: if #{listingId} isn't waiting at a Market Broker, the money is in your market wallet (/market wallet, /market withdraw).";
                        say(unsure);
                        finished?.Invoke(false, unsure);
                        return;
                    }
                    if (r == BuyResult.Ok)
                    {
                        var ok = $"{BuyMessage(r, listing)} {MarketCurrencies.Format(shortfall, c)} of it came from your bank.";
                        say(ok);
                        finished?.Invoke(true, ok);
                        return;
                    }
                    var failed = BuyMessage(r, listing);
                    say(failed);
                    finished?.Invoke(false, $"{failed} The {MarketCurrencies.Format(shortfall, c)} taken from your bank goes back to it; if the bank can't take it, it stays in your market wallet.");
                    p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                        Withdraw(p, c, shortfall, m => say($"Returning the {MarketCurrencies.Format(shortfall, c)} taken from your bank: {m}"))));
                });
            });
        }

        /// <summary>A website buy the wallet can't cover, paid from the bank of <paramref name="p"/> (an online character on the
        /// buyer's account) through <see cref="BuyWithBank"/>. The character also hears every step in game. Completes with the
        /// outcome, or with null if it hasn't finished within <paramref name="wait"/> (it still finishes in game).</summary>
        public static Task<(bool Ok, string Message)?> BuyWithBankFromWeb(Player p, long listingId, long price, MarketCurrency c, long shortfall,
            System.Net.IPAddress ip, TimeSpan wait)
        {
            var done = new TaskCompletionSource<(bool Ok, string Message)?>(TaskCreationOptions.RunContinuationsAsynchronously);
            p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
            {
                try { BuyWithBank(p, listingId, price, c, shortfall, ip, m => Reply(p, m), (ok, m) => done.TrySetResult((ok, m))); }
                catch (Exception ex)
                {
                    log.Error($"{Tag} web buy from bank for {p.Name} failed: {ex.Message}");
                    done.TrySetResult((false, "The market could not do that right now."));
                }
            }));
            return Task.WhenAny(done.Task, Task.Delay(wait)).ContinueWith(t => done.Task.IsCompleted ? done.Task.Result : null,
                TaskContinuationOptions.ExecuteSynchronously);
        }

        // ---------------------------------------------------------------------------------------------------------
        // listing

        /// <summary>Puts an item from the account's market stash up for sale. Market tables only; no item moves. Returns the
        /// message for the player.</summary>
        public static (bool Ok, string Message) ListStashed(uint account, long id, MarketCurrency currency, long price, int days, string note)
        {
            if (!Enabled) return (false, "The market is closed.");
            if (account == 0) return (false, "No account.");
            var priceProblem = MarketRules.PriceProblem(price);
            if (priceProblem != null) return (false, priceProblem);
            var max = (int)ServerConfig.market_max_listings_per_account.Value;
            var ends = DateTime.UtcNow + MarketRules.Duration(days, (int)ServerConfig.market_max_listing_days.Value);
            MarketDb.ListResult r;
            try { r = MarketDb.ListFromStash(id, account, currency, price, ends, MarketText.Ascii(note?.Trim(), 200), max); }
            catch (Exception ex) { log.Error($"{Tag} list {id} failed: {ex.Message}"); return (false, "The market could not do that right now."); }
            if (r == MarketDb.ListResult.Ok) Background("listing price check", () => CheckListing(id, price, currency));
            return (r == MarketDb.ListResult.Ok, r switch
            {
                MarketDb.ListResult.Ok => $"#{id} is for sale at {MarketCurrencies.Format(price, currency)} until {ends:yyyy-MM-dd HH:mm} UTC. When it sells, the money goes to the bank of whichever of your characters is online, or waits in your market wallet until one logs in.",
                MarketDb.ListResult.NotFound => "No such item.",
                MarketDb.ListResult.NotYours => "That item isn't in your stash.",
                MarketDb.ListResult.NotInStash => "That item isn't in your stash. If it is for sale, unlist it first (/market unlist).",
                MarketDb.ListResult.TooMany => $"You already have {max} items for sale. Unlist one first.",
                _ => "The market could not do that right now.",
            });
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
                Retained = wo.Retained,
                Blocked = EarnedGemRefusal(wo) ?? Blocked(wo.WeenieClassId, wo.GetProperty(PropertyString.Quest)),
            };
        }

        /// <summary>Weenies the market never takes (quest items with a stamp to give).</summary>
        private static string Blocked(uint wcid, string quest)
        {
            if (!string.IsNullOrEmpty(quest)) return "Quest items can't be listed.";
            // currencies never go on the market as items: they would vanish from the economy ledger's supply count. Only the
            // wallet's own (py, lum, ec) have a market route; the rest can't be traded here at all.
            var cur = EconomyLedger.Currencies.FirstOrDefault(c => c.Items != null && c.Items.Contains(wcid));
            if (cur != null)
                return WalletCurrencyKeys.Contains(cur.Key)
                    ? $"{cur.Name} are traded as money: bank them, and the market pays and charges your bank."
                    : $"{cur.Name} can't be sold on the market.";
            return null;
        }

        private static readonly HashSet<string> WalletCurrencyKeys = new(StringComparer.OrdinalIgnoreCase) { "pyreals", "luminance", "enlightened-coins" };

        /// <summary>An earned augmentation gem is bound to its earner (owner 2026-12-05, AugGems.Protect): never on the market,
        /// nor a pack holding one.</summary>
        private static string EarnedGemRefusal(WorldObject wo)
            => ACE.Server.Managers.ZoneControl.AugGems.HoldsEarnedGem(wo) ? "Earned augmentation gems are bound to you and can't be sold." : null;

        private static MarketListing Draft(uint itemGuid, MarketSnapshot snap, uint account, uint charId, string charName)
        {
            return new MarketListing
            {
                ItemGuid = itemGuid,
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
                // a stashed row has no price yet; ListStashed sets currency, price, end time and note
                Currency = MarketCurrency.Pyreals,
                Price = 0,
                EndsAt = DateTime.UtcNow,
                SnapshotJson = snap.ToJson(),
            };
        }

        /// <summary>Takes an item handed to the Market Broker from the player's pack into the account's market stash. Runs on
        /// the player's thread. <paramref name="done"/> gets (stash id or 0, message). Listing it later moves no item.</summary>
        /// <summary><paramref name="done"/> gets the stash number, 0 for a failure that would repeat for any item (market closed,
        /// stash full, save trouble), or -1 for a refusal of this item only (attuned, in use, gone).</summary>
        public static void Stash(Player p, uint itemGuid, Action<long, string> done)
        {
            if (!Enabled) { done(0, "The market is closed."); return; }
            if (p.Level < ServerConfig.market_min_level.Value) { done(0, $"You must be level {ServerConfig.market_min_level.Value} to use the market."); return; }
            if (p.SaveInProgress) { done(0, "Your character is saving. Try again in a moment."); return; }

            var item = p.FindObject(itemGuid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out var wasEquipped);
            if (item == null) { done(-1, "That item isn't in your pack."); return; }
            var inTrade = p.IsTrading && p.ItemsInTradeWindow.Contains(item.Guid);
            var refusal = MarketRules.RefusalReason(FactsFrom(item, wasEquipped, inTrade));
            if (refusal != null) { done(-1, refusal); return; }

            var account = AccountOf(p);
            if (account == 0) { done(0, "No account."); return; }
            if (!TryBusy(p.Guid.Full, out var busyToken)) { done(0, "Your last market action is still finishing."); return; }

            // the snapshot reads the item here, on its own thread; the row is written in the background, and the item
            // moves once that is done, back on this thread (Move), after checking it is still here and still allowed
            MarketListing draft;
            MarketSnapshot snap;
            try
            {
                snap = MarketSnapshot.From(item.Biota, item.BiotaDatabaseLock, SpellName);
                // the game's own appraisal, for the portal's ID panel; a failure here never stops the hand-in
                try { snap.Appraisal = MarketSnapshot.CopyOf(new ACE.Server.Network.Structure.AppraiseInfo(item, p)); }
                catch (Exception ex) { log.Warn($"{Tag} appraisal copy for 0x{item.Guid.Full:X8} failed: {ex.Message}"); }
                draft = Draft(item.Guid.Full, snap, account, p.Guid.Full, p.Name);
            }
            catch (Exception ex)
            {
                NotBusy(p.Guid.Full, busyToken);
                log.Error($"{Tag} snapshot for {p.Name} failed: {ex.Message}");
                done(0, "The market could not take that right now.");
                return;
            }

            long listingId = 0;
            Background("stash insert", () =>
            {
                try
                {
                    var id = MarketDb.InsertListing(draft, (int)ServerConfig.market_max_stash_per_account.Value);
                    if (id == null)
                    {
                        NotBusy(p.Guid.Full, busyToken);
                        done(0, $"I already hold that item, or I hold {ServerConfig.market_max_stash_per_account.Value} items for you, which is the most I can keep. Take some back first (/market stash shows them; a Market Broker gives them back).");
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
                // if the character logs out first this never runs: the gate goes stale and the sweep fails the pending row
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, Move));
            });
            return;

            // on the player's thread again: the item may have moved, been traded or saved meanwhile
            void Move()
            {
                string again;
                var now = p.FindObject(itemGuid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out var nowEquipped);
                if (now != item) again = "That item isn't in your pack.";
                else if (!GateLive(p.Guid.Full, busyToken)) again = "That took too long; hand it to me again.";
                // nothing leaves the pack for the market while an action of this character is still on its way: that action
                // looked its items up before it started
                else if (HasActionUnderWay(p)) again = StashWaitsForAction;
                else if (p.SaveInProgress || item.SaveInProgress) again = "Your character is saving. Try again in a moment.";
                else if (!SameAsSnapshot(item, snap)) again = "That item changed while I was looking at it (split, used or tinkered). Hand it to me again.";
                else again = MarketRules.RefusalReason(FactsFrom(item, nowEquipped, p.IsTrading && p.ItemsInTradeWindow.Contains(item.Guid)));
                if (again != null)
                {
                    Background("fail listing", () => MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed));
                    NotBusy(p.Guid.Full, busyToken);
                    done(-1, again);
                    return;
                }

                if (!p.TryRemoveFromInventoryWithNetworking(item.Guid, out var removed, Player.RemoveFromInventoryAction.ConsumeItem, deferSave: true) || removed != item)
                {
                    Background("fail listing", () => MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed));
                    NotBusy(p.Guid.Full, busyToken);
                    done(-1, "That item could not be moved.");
                    return;
                }

                // TryRemoveFromInventory cleared Owner, Container and Placement. The callback save keeps ContainerId as set here.
                item.ContainerId = EscrowGuid;
                item.WielderId = null;
                item.Location = null;
                item.SaveBiotaToDatabase(true, ok =>
                {
                    // read the row back whatever the save reported: a reported failure can still have written it, and a
                    // reported success can be a conflict that wrote nothing
                    if (!ok) log.Warn($"{Tag} stash {listingId}: escrow save of 0x{item.Guid.Full:X8} reported failure; checking the row");
                    Background("activate listing", () =>
                    {
                        // a save can report success without writing (a concurrency conflict): only the saved row proves the
                        // item is in escrow. If it still names the character, take the failure path.
                        uint? saved;
                        try { saved = MarketDb.ReadItemContainer(item.Guid.Full); }
                        catch (Exception ex)
                        {
                            // the database is down: leave the row pending; the sweep reads the container once it is back
                            log.Error($"{Tag} stash {listingId}: could not read back {item.Name} (0x{item.Guid.Full:X8}): {ex.Message}");
                            NotBusy(p.Guid.Full, busyToken);
                            done(0, "I have it, but the market could not record it yet; it shows in /market stash within a few minutes.");
                            return;
                        }
                        if (saved != EscrowGuid)
                        {
                            // restore the item only while the row is failed (this attempt failing it, or a sweep that gave up on
                            // the save): if the sweep opened the stash instead, the item belongs to the market now and another
                            // character may already have collected it, so putting it back would make a second copy
                            bool failed;
                            try
                            {
                                failed = MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed)
                                    || MarketDb.GetListing(listingId)?.State == ListingState.Failed;
                            }
                            catch (Exception ex)
                            {
                                log.Error($"{Tag} stash {listingId}: could not fail the listing for 0x{item.Guid.Full:X8}: {ex.Message}");
                                NotBusy(p.Guid.Full, busyToken);
                                done(0, "The market could not save that. Relog to get the item back; staff have been told.");
                                return;
                            }
                            // no container row can mean the item was never saved at all: then no one else can own it,
                            // and leaving it out of the pack would lose it. A row that exists but names no container stays
                            // with staff, as does any read error.
                            var neverSaved = false;
                            if (failed && saved == null)
                            {
                                try { neverSaved = !MarketDb.ItemRowExists(item.Guid.Full); }
                                catch (Exception ex) { log.Error($"{Tag} stash {listingId}: could not check the row of 0x{item.Guid.Full:X8}: {ex.Message}"); }
                            }
                            if (failed) PutBack(saved, neverSaved);
                            else
                            {
                                log.Error($"{Tag} stash {listingId}: 0x{item.Guid.Full:X8} row names 0x{(saved ?? 0):X8} but the listing is no longer pending or failed; not restored");
                                NotBusy(p.Guid.Full, busyToken);
                                done(0, "The market could not confirm that hand-in; check /market stash. Staff have been told.");
                            }
                            return;
                        }
                        try
                        {
                            // Failed -> Stashed covers a sweep that gave up on a slow save before it committed: the item is
                            // in escrow now, so the row must be open
                            var open = MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Stashed)
                                    || MarketDb.SetState(listingId, ListingState.Failed, ListingState.Stashed)
                                    || MarketDb.GetListing(listingId)?.State is string st
                                       && st != ListingState.PendingEscrow && st != ListingState.Failed && st != ListingState.Frozen;
                            // release the gate before done(): StashEach queues the next hand-in from it
                            NotBusy(p.Guid.Full, busyToken);
                            if (open)
                                done(listingId, $"I am holding your {MarketText.NoArticle(item.Name)} as #{listingId}. To sell it, type /market list {listingId} <price> <py|lum|ec>, or use the Market page on the website. /market price {listingId} suggests a price.");
                            else
                            {
                                log.Error($"{Tag} stash {listingId}: {item.Name} (0x{item.Guid.Full:X8}) saved into escrow but the row could not be opened");
                                done(0, "I have it, but the market could not record it; staff will check it.");
                            }
                        }
                        catch (Exception ex)
                        {
                            // the database went down after the escrow save: the sweep opens the row later. Still answer, so
                            // StashEach hands in the rest of the queue and the broker window refreshes
                            log.Error($"{Tag} stash {listingId}: could not open the row for {item.Name} (0x{item.Guid.Full:X8}): {ex.Message}");
                            NotBusy(p.Guid.Full, busyToken);
                            done(0, "I have it, but the market could not record it yet; it shows in /market stash within a few minutes.");
                        }
                        finally { NotBusy(p.Guid.Full, busyToken); }
                    });
                });
            }

            // the listing is failed and the row is not in escrow: put the item back in the pack, if the row still names
            // this character (or one of its packs), or there is no row at all; a row naming anyone else is left for staff
            void PutBack(uint? savedContainer, bool neverSaved = false)
            {
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                {
                    try
                    {
                        var mine = neverSaved || savedContainer == p.Guid.Full
                            || savedContainer is uint sc && p.GetInventoryItem(new ObjectGuid(sc)) is Container;
                        if (!mine)
                        {
                            log.Error($"{Tag} listing {listingId}: {item.Name} (0x{item.Guid.Full:X8}) row names 0x{(savedContainer ?? 0):X8}, not {p.Name}; not restored");
                            done(0, "The market could not save that. Staff have been told and will return the item.");
                            return;
                        }
                        item.ContainerId = null;
                        var back = p.Session != null && p.TryCreateInInventoryWithNetworking(item);
                        if (back)
                            item.SaveBiotaToDatabase();
                        else if (neverSaved)
                        {
                            // no row to fall back on: write one that names the character, so the next login loads it
                            item.ContainerId = p.Guid.Full;
                            item.SaveBiotaToDatabase();
                            log.Error($"{Tag} listing {listingId}: escrow save failed and {item.Name} (0x{item.Guid.Full:X8}) could not go back into {p.Name}'s pack; saved it to the character for the next login");
                        }
                        else
                            log.Error($"{Tag} listing {listingId}: escrow save failed and {item.Name} (0x{item.Guid.Full:X8}) could not go back into {p.Name}'s pack in memory; its row still names the character");
                        done(0, back
                            ? "The market could not save that; the item is back in your pack."
                            : "The market could not save that, and the item could not be put back in your pack right now. Relog to get it back; staff have been told.");
                    }
                    finally { NotBusy(p.Guid.Full, busyToken); }
                }));
            }
        }

        // ---------------------------------------------------------------------------------------------------------
        // buy / cancel (market tables only)

        public static string BuyMessage(BuyResult r, MarketListing l) => r switch
        {
            BuyResult.Ok => $"You bought {l.Name} for {MarketCurrencies.Format(l.Price, l.Currency)}. Collect it from a Market Broker.",
            BuyResult.NotFound => "No such listing.",
            BuyResult.NotActive => "That listing is no longer for sale.",
            BuyResult.Ended => "That listing has ended.",
            BuyResult.TooSoon => $"That listing is brand new. You can buy it in {TooSoonSeconds(l)} seconds.",
            BuyResult.OwnListing => "You can't buy your own listing.",
            BuyResult.PriceChanged => "The price of that listing changed. Check it again before you buy.",
            BuyResult.SameIp => "You can't buy this: the seller plays from the same network (IP address) as you, and market trades between players on one network are not allowed.",
            BuyResult.NotEnoughMoney => $"Your market wallet doesn't have {MarketCurrencies.Format(l?.Price ?? 0, l?.Currency ?? MarketCurrency.Pyreals)} free. Deposit with /market deposit.",
            _ => "The market could not do that right now.",
        };

        /// <summary>Seconds until a brand-new listing can be bought (the same rule as MarketDb.Buy), at least 1.</summary>
        private static int TooSoonSeconds(MarketListing l) => l?.ActiveAt == null ? 60 : Math.Max(1, SecondsUntilBuyable(l));

        /// <summary>Seconds until a new listing can be bought (the same rule as MarketDb.Buy), 0 when it already can.</summary>
        public static int SecondsUntilBuyable(MarketListing l)
        {
            if (l?.ActiveAt == null) return 0;
            var delay = TimeSpan.FromSeconds(Math.Max(0, ServerConfig.market_new_listing_delay_seconds.Value));
            var half = TimeSpan.FromTicks(Math.Max(0, (l.EndsAt - l.ActiveAt.Value).Ticks / 2));
            var wait = (delay < half ? delay : half) - (DateTime.UtcNow - l.ActiveAt.Value);
            return wait > TimeSpan.Zero ? (int)Math.Ceiling(wait.TotalSeconds) : 0;
        }

        /// <summary>True when the item still is what its hand-in snapshot advertises: the same stack size and the same
        /// properties and spells. The move runs a moment after the snapshot, and the item stays usable in between.</summary>
        private static bool SameAsSnapshot(WorldObject item, MarketSnapshot snap)
        {
            var now = MarketSnapshot.From(item.Biota, item.BiotaDatabaseLock, SpellName);
            static string J(object o) => Newtonsoft.Json.JsonConvert.SerializeObject(o);
            return now.StackSize == snap.StackSize && J(now.Ints) == J(snap.Ints) && J(now.Int64s) == J(snap.Int64s)
                && J(now.Floats) == J(snap.Floats) && J(now.Bools) == J(snap.Bools) && J(now.Strings) == J(snap.Strings)
                && J(now.Spells.Select(x => x.Id)) == J(snap.Spells.Select(x => x.Id));
        }

        /// <summary>A hand-in the broker refuses whatever the amount (currency), so a part stack of coins is told the real
        /// reason rather than "split the stack". Null when the item may go on to <see cref="Stash"/>.</summary>
        public static string HandInRefusal(WorldObject item)
        {
            if (item == null) return null;
            if (item.WeenieType == WeenieType.Coin) return "Pyreals are traded as money: bank them, and the market pays and charges your bank.";
            if (item.Retained) return $"The {MarketText.Ascii(item.Name ?? "item", 64)} is retained. Un-retain it first if you really want to sell it.";
            return EarnedGemRefusal(item) ?? Blocked(item.WeenieClassId, item.GetProperty(PropertyString.Quest));
        }

        public static BuyResult Buy(long listingId, uint buyerAccount, uint buyerChar, string buyerName, long? expectedPrice, out MarketListing listing, System.Net.IPAddress buyerIp = null, MarketCurrency? expectedCurrency = null)
        {
            listing = null;
            if (!Enabled) return BuyResult.Failed;
            // same-IP trades are blocked (Caleb, 2026-12-11) and every attempt goes in the review log. The check fails
            // closed: if the addresses can't be read, the buy waits rather than risk a free transfer between accounts.
            try
            {
                var pre = MarketDb.GetListing(listingId);
                if (pre != null && pre.SellerAccount != 0 && pre.SellerAccount != buyerAccount)
                {
                    var shared = AccountIps(pre.SellerAccount);
                    shared.IntersectWith(AccountIps(buyerAccount, buyerIp));
                    if (shared.Count > 0)
                    {
                        listing = pre;
                        var detail = $"buyer char {buyerChar}; shared IP {string.Join(", ", shared)}";
                        log.Warn($"{Tag} [BLOCKED] same-IP buy of listing {listingId} {pre.Name} ({MarketCurrencies.Format(pre.Price, pre.Currency)}) by {buyerName} (acct {buyerAccount}) from {pre.SellerName} (acct {pre.SellerAccount}): {detail}");
                        Background("flag same ip", () => MarketDb.AddFlag(FlagKind.SameIpBlocked, pre, buyerAccount, buyerName, detail));
                        return BuyResult.SameIp;
                    }
                }
            }
            catch (Exception ex)
            {
                log.Warn($"{Tag} same-IP check for listing {listingId} failed, buy refused: {ex.Message}");
                return BuyResult.Failed;
            }
            var r = MarketDb.Buy(listingId, buyerAccount, buyerChar, buyerName, ServerConfig.market_tax_rate.Value,
                TimeSpan.FromSeconds(Math.Max(0, ServerConfig.market_new_listing_delay_seconds.Value)), expectedPrice, out listing, false, expectedCurrency);
            if (r == BuyResult.Ok)
            {
                log.Info($"{Tag} listing {listingId} {listing.Name} sold to {buyerName} for {listing.Price} {listing.Currency} (tax {listing.Tax})");
                var seller = PlayerManager.GetOnlinePlayer(listing.SellerChar);
                if (seller != null)
                    Reply(seller, $"Your {MarketText.NoArticle(listing.Name)} sold for {MarketCurrencies.Format(listing.Price, listing.Currency)}; {MarketCurrencies.Format(listing.Price - (listing.Tax ?? 0), listing.Currency)} goes to your bank.");
                PayOutSeller(listing.SellerAccount);
                var sold = listing;
                Background("outlier check", () => CheckOutlier(sold));
            }
            return r;
        }

        /// <summary>At login: one line when anything sold since the last logoff, or bought items wait for collection.</summary>
        public static void LoginNotice(Player p)
        {
            if (!Ready || p == null) return;
            var account = AccountOf(p);
            if (account == 0) return;
            var off = p.GetProperty(PropertyFloat.LogoffTimestamp) ?? 0;
            var since = off > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)off).UtcDateTime : DateTime.UtcNow.AddDays(-1);
            if (since > DateTime.UtcNow) since = DateTime.UtcNow.AddDays(-1); // the PK timer stores a future time there
            PayOut(p);
            Background("login notice", () =>
            {
                var (sold, waiting) = MarketDb.LoginCounts(account, since);
                if (sold == 0 && waiting == 0) return;
                var parts = new List<string>();
                if (sold > 0) parts.Add($"{sold} of your item{(sold == 1 ? "" : "s")} sold while you were away (the money goes to your bank; /market wallet shows which)");
                if (waiting > 0) parts.Add($"{waiting} bought item{(waiting == 1 ? "" : "s")} waiting for you (collect from a Market Broker)");
                Reply(p, string.Join("; ", parts) + ".");
            });
        }

        // ---------------------------------------------------------------------------------------------------------
        // review log (Caleb, 2026-12-11): blocked same-IP buys, sales and listings far from the usual price, and repeat
        // trades between the same two accounts. Kept in market_flag (@marketadmin flags) and in the log.

        public static class FlagKind
        {
            public const string SameIpBlocked = "same_ip_blocked";
            public const string CheapSale = "cheap_sale";
            public const string DearSale = "dear_sale";
            public const string RepeatPair = "repeat_pair";
            public const string CheapListing = "cheap_listing";
        }

        /// <summary>Sales between the same two accounts within this many days before the pair is flagged.</summary>
        public const int RepeatPairSales = 3, RepeatPairDays = 7;

        /// <summary>How far a price is from the usual one, or null when it is within a fifth and five times (or there is no
        /// usual price yet). Decimal so a price exactly on a threshold isn't flagged and one just past it isn't missed.</summary>
        private static (string Kind, string Why)? PriceFlag(MarketListing l, string cheapKind, string dearKind)
        {
            var s = MarketPricing.Suggest(MarketSnapshot.FromJson(l.SnapshotJson), l.Currency, l.Id);
            if (!s.HasPrices) return null;
            var usual = MarketCurrencies.Format(s.Fair, l.Currency);
            if ((decimal)l.Price < s.Fair * 0.1m) return (cheapKind, $"under a tenth of the usual {usual} (very cheap)");
            if ((decimal)l.Price < s.Fair * 0.2m) return (cheapKind, $"under a fifth of the usual {usual}");
            if (dearKind != null && (decimal)l.Price > s.Fair * 5m) return (dearKind, $"over five times the usual {usual}");
            return null;
        }

        private static void Flag(string kind, MarketListing l, uint buyerAccount, string buyerName, string why)
        {
            var line = $"#{l.Id} {l.Name} x{Math.Max(1, l.StackSize)} {MarketCurrencies.Format(l.Price, l.Currency)} from {l.SellerName} (acct {l.SellerAccount})" +
                (buyerAccount != 0 ? $" to {buyerName} (acct {buyerAccount})" : "") + $": {why}";
            log.Warn($"{Tag} [FLAG {kind}] {line}");
            try { MarketDb.AddFlag(kind, l, buyerAccount, buyerName, why); }
            catch (Exception ex) { log.Error($"{Tag} could not record flag {kind} for listing {l.Id}: {ex.Message}"); }
        }

        private static void CheckOutlier(MarketListing l)
        {
            try
            {
                if (PriceFlag(l, FlagKind.CheapSale, FlagKind.DearSale) is { } f) Flag(f.Kind, l, l.BuyerAccount ?? 0, l.BuyerName, f.Why);
            }
            catch (Exception ex) { log.Warn($"{Tag} outlier pricing for listing {l.Id} failed: {ex.Message}"); }
            try
            {
                var n = MarketDb.SalesBetween(l.SellerAccount, l.BuyerAccount ?? 0, RepeatPairDays);
                if (n >= RepeatPairSales) Flag(FlagKind.RepeatPair, l, l.BuyerAccount ?? 0, l.BuyerName, $"{n} sales between these two accounts in {RepeatPairDays} days");
            }
            catch (Exception ex) { log.Warn($"{Tag} repeat-trade check for listing {l.Id} failed: {ex.Message}"); }
        }

        /// <summary>A listing priced far under the usual goes in the review log when it is listed (before anyone buys it).</summary>
        private static void CheckListing(long id, long price, MarketCurrency currency)
        {
            try
            {
                // judge the price that was posted, even if the seller has unlisted and reposted since
                var l = MarketDb.GetListing(id);
                if (l == null) return;
                l.Price = price;
                l.Currency = currency;
                if (PriceFlag(l, FlagKind.CheapListing, null) is { } f) Flag(f.Kind, l, 0, null, f.Why);
            }
            catch (Exception ex) { log.Warn($"{Tag} listing price check for {id} failed: {ex.Message}"); }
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
        // the broker's shop (Caleb, 2026-12-12): her vendor window lists only the viewing account's items (bought and
        // waiting, plus its own stash) at no cost, and "buying" one claims it through Claim. The shown items are
        // display copies made from the escrow rows: never saved, never placed in the world, kept per character.
        //
        // A display copy never carries the guid of the item it shows; it gets one of its own for as long as the window
        // lists it. Decal, which most clients run, keeps what a vendor's window lists apart from the objects it knows,
        // by guid, and keeps that list until another vendor is opened; an object created under a guid on that list never
        // reaches its object list. The collected item was then in the pack on the server and unknown to every plugin
        // until the next login (measured 2026-12-31: with the guid listed it is missing, at an equal and at a higher
        // instance stamp; with the guid not listed it shows at once). So the guid of a held item is only ever sent to a
        // client as the item itself.

        /// <summary>Most items one shop window shows.</summary>
        public const int ShopMaxItems = 100;

        private sealed class ShopView
        {
            public uint Broker;
            public DateTime At;
            /// <summary>The display copy and its listing, by the guid the window shows it under. Read and changed only
            /// under a lock on the view: the player's thread uses it, and the prune (Tick) gives its guids back.</summary>
            public Dictionary<uint, (WorldObject Item, long Listing)> Items;
            /// <summary>Set once the view's guids were given back or passed on to the next view.</summary>
            public bool Closed;
        }

        /// <summary>
        /// What the window shows next: one entry per held listing, keyed by the guid it is shown under. A listing the
        /// window already shows (<paramref name="shown"/>) keeps its entry and guid; a new one gets a guid from
        /// <paramref name="newGuid"/> and a copy from <paramref name="build"/> (null: not shown). Every guid no longer
        /// shown, or taken for a copy that could not be built, goes to <paramref name="giveBack"/>. Pure, for tests.
        /// </summary>
        internal static Dictionary<uint, (T Item, long Listing)> NextShopItems<T>(IReadOnlyDictionary<uint, (T Item, long Listing)> shown,
            IEnumerable<long> held, Func<uint> newGuid, Func<long, uint, T> build, Action<uint> giveBack) where T : class
        {
            var before = new Dictionary<long, (uint Guid, T Item)>();
            if (shown != null)
                foreach (var kv in shown)
                    if (!before.TryAdd(kv.Value.Listing, (kv.Key, kv.Value.Item))) giveBack(kv.Key);

            var next = new Dictionary<uint, (T Item, long Listing)>();
            var listed = new HashSet<long>();
            foreach (var listing in held)
            {
                if (!listed.Add(listing)) continue;
                if (before.Remove(listing, out var kept)) { next[kept.Guid] = (kept.Item, listing); continue; }
                var guid = newGuid();
                // no guid to be had, or one an entry here already uses (which must not be given back): not shown
                if (guid == ObjectGuid.Invalid.Full || guid == NoGuidLeft || next.ContainsKey(guid) || before.Values.Any(e => e.Guid == guid)) continue;
                var item = build(listing, guid);
                if (item == null) { giveBack(guid); continue; }
                next[guid] = (item, listing);
            }
            foreach (var gone in before.Values) giveBack(gone.Guid);
            return next;
        }

        /// <summary>What the guid allocator returns when it has none left (GuidManager.InvalidGuid).</summary>
        internal const uint NoGuidLeft = uint.MaxValue;

        /// <summary>
        /// Gives back the guids of a view that is no longer shown. Safe to call more than once.
        /// A guid given back (here, when its item is collected, or when a later window no longer lists it) may still be
        /// on the list a client keeps of the last vendor window. What bounds that: the allocator hands a returned guid
        /// out again only after its recycle time (six hours), and a client drops the list at the next vendor window it
        /// opens and at login. The same holds for the wares of every other vendor, whose guids come from the same pool.
        /// </summary>
        private static void CloseShopView(ShopView view)
        {
            if (view == null) return;
            lock (view)
            {
                if (view.Closed) return;
                view.Closed = true;
                foreach (var guid in view.Items.Keys) GuidManager.RecycleDynamicGuid(new ObjectGuid(guid));
                view.Items.Clear();
            }
        }

        /// <summary>The shop each character last opened (character guid -> view).</summary>
        private static readonly ConcurrentDictionary<uint, ShopView> shopViews = new();

        /// <summary>Characters whose shop lookup is still running.</summary>
        private static readonly ConcurrentDictionary<uint, byte> shopLookups = new();

        /// <summary>Characters who used a broker again while their lookup ran: that answer is stale, so the newest use
        /// is looked up once it returns.</summary>
        private static readonly ConcurrentDictionary<uint, (Vendor Broker, ObjectGuid Opened, uint Use)> shopAgain = new();

        /// <summary>The items the broker gives back to this account: bought and waiting, plus its own stash
        /// (taken off sale, expired, or handed in and never sold). Pure, for tests.</summary>
        internal static List<MarketListing> GiveBackItems(IEnumerable<MarketListing> claimable, uint account) =>
            claimable.Where(l => (l.State == ListingState.Sold && l.BuyerAccount == account)
                || (ListingState.ReturnsToSeller(l.State) && l.SellerAccount == account)).ToList();

        private static void BrokerTell(Player p, string brokerName, string msg) =>
            p?.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                p.Session?.Network.EnqueueSend(new Network.GameMessages.Messages.GameMessageSystemChat($"{brokerName} tells you, \"{MarketText.Ascii(msg, 400)}\"", ChatMessageType.Tell))));

        /// <summary>A player used the broker: read what she holds for the account off the game thread, then open her shop
        /// window with display copies of those items. Called on the player's thread.</summary>
        public static void OpenShop(Player p, Vendor broker)
        {
            if (p?.Session == null || broker == null) return;
            var brokerName = broker.Name;
            if (!Ready) { BrokerTell(p, brokerName, "The market is not available right now."); return; }
            if (!ExitsEnabled) { BrokerTell(p, brokerName, "The market is paused, so I can't hand anything back right now."); return; }
            var account = AccountOf(p);
            // one lookup at a time per character, so clicking her over and over can't pile up database reads
            var charId = p.Guid.Full;
            // what the player had open and how many uses they had made when they asked: if either changes before the read
            // returns (they used a chest - even the same one again - another vendor or a corpse), the answer is stale and
            // must not replace that window
            var openedBefore = p.LastOpenedContainerId;
            var useBefore = p.UseGeneration;
            if (!shopLookups.TryAdd(charId, 0)) { shopAgain[charId] = (broker, openedBefore, useBefore); return; }
            Task.Run(() =>
            {
                var rows = new List<(MarketListing Listing, ACE.Database.Models.Shard.Biota Biota)>();
                int more;
                // held for the account but not showable now (row missing, or not in escrow: mid-claim or for staff)
                var unshown = new List<long>();
                try
                {
                    var items = GiveBackItems(MarketDb.Claimable(account), account);
                    more = Math.Max(0, items.Count - ShopMaxItems);
                    foreach (var l in items.Take(ShopMaxItems))
                    {
                        var b = DatabaseManager.Shard.BaseDatabase.GetBiota(l.ItemGuid, true);
                        // only what is really in escrow: anything else is mid-claim or for staff
                        var c = b?.BiotaPropertiesIID?.FirstOrDefault(x => x.Type == (ushort)PropertyInstanceId.Container)?.Value;
                        if (b != null && c == EscrowGuid) rows.Add((l, b));
                        else unshown.Add(l.Id);
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"{Tag} broker shop read failed: {ex.Message}");
                    shopAgain.TryRemove(charId, out _);
                    BrokerTell(p, brokerName, "I can't check my books right now. Try again in a moment.");
                    return;
                }
                finally { shopLookups.TryRemove(charId, out _); }

                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                {
                    // used a broker again while this ran: this answer is stale, look up the newest use instead
                    if (shopAgain.TryRemove(charId, out var again))
                    {
                        // only if that newer use is still the latest thing the player did (no chest or vendor since)
                        if (p.Session != null && again.Broker != null && !again.Broker.IsDestroyed
                            && p.UseGeneration == again.Use && p.LastOpenedContainerId == again.Opened)
                            OpenShop(p, again.Broker);
                        return;
                    }
                    if (p.Session == null || broker.IsDestroyed || p.LastOpenedContainerId != openedBefore || p.UseGeneration != useBefore) return;
                    // walked away while the read ran: no window from across the room (the vendor's own close check rule)
                    if (p.CurrentLandblock == null || broker.CurrentLandblock == null || (broker.UseRadius is float radius && broker.GetCylinderDistance(p) > radius)) return;
                    // the view this one replaces hands its entries on: a listing still held keeps its copy and guid
                    Dictionary<uint, (WorldObject Item, long Listing)> shown = null;
                    if (shopViews.TryGetValue(charId, out var last))
                    {
                        lock (last)
                        {
                            if (!last.Closed) { shown = last.Items; last.Closed = true; }
                        }
                    }
                    var biotas = new Dictionary<long, ACE.Database.Models.Shard.Biota>();
                    foreach (var (l, b) in rows) biotas.TryAdd(l.Id, b);
                    Dictionary<uint, (WorldObject Item, long Listing)> view;
                    try
                    {
                    view = NextShopItems(shown, rows.Select(r => r.Listing.Id), () => GuidManager.NewDynamicGuid().Full,
                        (listing, guid) =>
                        {
                            // the copy is built from the item's row under the window's guid, not the item's own
                            // (set on a converted copy: the row object as read is left as it is)
                            WorldObject wo;
                            try
                            {
                                var shownAs = ACE.Database.Adapter.BiotaConverter.ConvertToEntityBiota(biotas[listing]);
                                var itemGuid = shownAs.Id;
                                shownAs.Id = guid;
                                // an essence with no set sex takes it from its guid: the copy shows the item's, not its own
                                if (shownAs.WeenieType == WeenieType.PetDevice)
                                {
                                    shownAs.PropertiesBool ??= new Dictionary<PropertyBool, bool>();
                                    shownAs.PropertiesBool.TryAdd(PropertyBool.PetIsMaleOverride, PetDevice.IsMaleByGuid(itemGuid));
                                }
                                wo = WorldObjectFactory.CreateWorldObject(shownAs);
                            }
                            catch (Exception ex) { log.Error($"{Tag} broker shop: could not show listing {listing}: {ex.Message}"); return null; }
                            if (wo == null) return null;
                            wo.Value = 0; // shown free: taking your own item back costs nothing (display copy only, never saved)
                            return wo;
                        },
                        guid => GuidManager.RecycleDynamicGuid(new ObjectGuid(guid)));
                    }
                    catch (Exception ex)
                    {
                        // the old view was taken over above and no new one stands: its guids go back here
                        log.Error($"{Tag} broker shop: could not build the window for {p.Name}: {ex.Message}");
                        if (shown != null)
                            foreach (var guid in shown.Keys) GuidManager.RecycleDynamicGuid(new ObjectGuid(guid));
                        shopViews.TryRemove(charId, out _);
                        BrokerTell(p, brokerName, "I can't check my books right now. Try again in a moment.");
                        return;
                    }
                    shopViews[charId] = new ShopView { Broker = broker.Guid.Full, At = DateTime.UtcNow, Items = view };
                    broker.ApproachMarketShop(p, view.Values.Select(v => v.Item).ToList());
                    // the window is the only way a player collects: one she holds but can't show is said, never "nothing"
                    var shownListings = new HashSet<long>(view.Values.Select(v => v.Listing));
                    unshown.AddRange(rows.Select(r => r.Listing.Id).Where(id => !shownListings.Contains(id)));
                    if (unshown.Count > 0)
                    {
                        log.Warn($"{Tag} broker shop: {unshown.Count} held listing(s) not shown to {p.Name}: {string.Join(", ", unshown.Take(20))}");
                        BrokerTell(p, brokerName, $"I hold {unshown.Count} of your items that I can't show right now. Talk to me again in a moment; if they still don't show, ask staff for help.");
                    }
                    else if (view.Count == 0) BrokerTell(p, brokerName, "I hold nothing for you right now. Sell me an item to put it on the market: I pay nothing now, I keep it in your market stash.");
                    else if (more > 0) BrokerTell(p, brokerName, $"I hold {more} more for you than fit in my window. Take some back, then talk to me again.");
                }));
            });
        }

        /// <summary>The display copy behind a guid in this character's open shop, for appraisal. Player thread.</summary>
        public static bool TryGetShopItem(Player p, Vendor broker, uint itemGuid, out WorldObject item)
        {
            item = null;
            if (p == null || broker == null || !shopViews.TryGetValue(p.Guid.Full, out var view) || view.Broker != broker.Guid.Full) return false;
            lock (view)
            {
                if (view.Closed || !view.Items.TryGetValue(itemGuid, out var entry)) return false;
                item = entry.Item;
                return true;
            }
        }

        /// <summary>"Buy" in the broker's shop: each chosen item is claimed through <see cref="Claim"/> (which re-checks the
        /// listing and the escrow row), one at a time, then the window is refreshed. Player thread.</summary>
        public static void ShopBuy(Player p, Vendor broker, IEnumerable<uint> itemGuids)
        {
            if (p == null || broker == null) return;
            var brokerName = broker.Name;
            if (!shopViews.TryGetValue(p.Guid.Full, out var view) || view.Broker != broker.Guid.Full)
            {
                BrokerTell(p, brokerName, "Talk to me again to see what I hold for you.");
                return;
            }
            var ids = new List<long>();
            lock (view)
            {
                if (!view.Closed)
                    foreach (var g in itemGuids.Distinct())
                        if (view.Items.Remove(g, out var entry))
                        {
                            ids.Add(entry.Listing);
                            // no longer shown under this guid; the item itself arrives under its own
                            GuidManager.RecycleDynamicGuid(new ObjectGuid(g));
                        }
            }
            if (ids.Count == 0) { BrokerTell(p, brokerName, "That is no longer in my window. Talk to me again to see what I hold for you."); return; }
            ClaimEach(p, new Queue<long>(ids), msg => BrokerTell(p, brokerName, msg), "Make room in your pack and talk to me again.",
                () => { if (p.LastOpenedContainerId == broker.Guid && !broker.IsDestroyed) OpenShop(p, broker); });
        }

        /// <summary>Drops shop views nobody has looked at for a while (they hold display copies). From Tick.</summary>
        private static void PruneShopViews()
        {
            var cutoff = DateTime.UtcNow - TimeSpan.FromMinutes(30);
            foreach (var kv in shopViews)
                if (kv.Value.At < cutoff && shopViews.TryRemove(kv)) CloseShopView(kv.Value); // only this snapshot: a view reopened meanwhile stays
        }

        /// <summary>Why the broker won't take this item as handed over (dragged onto her or put on her sell tab), or null.
        /// <paramref name="amount"/> is how many of a stack were offered: she takes whole stacks only.</summary>
        public static string BrokerTakeRefusal(WorldObject item, int amount)
        {
            if (item is Container) return "I take single items, not packs. Take the items out first.";
            var refusal = HandInRefusal(item);
            if (refusal == null && item.StackSize.HasValue && amount < item.StackSize.Value)
                refusal = "I take whole stacks only. Split off the part you want to sell into its own stack, then give me that stack.";
            return refusal;
        }

        /// <summary>Stashes items put on the broker's sell tab one at a time (one market action at a time per character):
        /// the next starts when the previous one reports back. <paramref name="finished"/> runs on the player's thread
        /// once all are done.</summary>
        public static void StashEach(Player p, Queue<uint> itemGuids, Action<string> report, Action finished = null)
        {
            if (itemGuids.Count == 0) { if (finished != null) p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, finished)); return; }
            var guid = itemGuids.Dequeue();
            p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => Stash(p, guid, (id, msg) =>
            {
                report(msg);
                // a general failure (stash full, market paused, save trouble) would repeat for the rest: stop and say so.
                // A refusal of this one item (-1) moves on to the next; an action under way would refuse the rest too
                if (StashRunStops(id, msg) && itemGuids.Count > 0) { report($"I didn't take the other {itemGuids.Count}. They are still in your pack."); itemGuids.Clear(); }
                StashEach(p, itemGuids, report, finished);
            })));
        }

        /// <summary>True when the reply to one hand-in would be the reply to every later one of the run too: a general
        /// failure (id 0), or an action of the character under way. A refusal of the one item (-1) is not.</summary>
        internal static bool StashRunStops(long id, string msg) => id == 0 || msg == StashWaitsForAction;

        /// <summary>The replies of a claim that stop a run of claims (ClaimEach), and of a hand-in refused for the same reason.</summary>
        internal const string ClaimPackFull = "Your pack is full or too heavy. Make room and try again.";
        internal const string ClaimWaitsForAction = "Finish what you are doing first, then collect it.";
        internal const string StashWaitsForAction = "Finish what you are doing first, then hand it in.";

        /// <summary>Claims one at a time: the next starts when the previous one reports back. A full pack stops the run
        /// (every later one would fail the same way) and <paramref name="whenFull"/> says what to do next.
        /// <paramref name="finished"/> runs once the run ends either way.</summary>
        public static void ClaimEach(Player p, Queue<long> ids, Action<string> report, string whenFull, Action finished = null)
        {
            if (ids.Count == 0) { finished?.Invoke(); return; }
            var id = ids.Dequeue();
            p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => Claim(p, id, msg =>
            {
                report(msg);
                // a full pack or an action under way would refuse every later one the same way
                var waits = msg == ClaimWaitsForAction;
                if (ids.Count > 0 && msg != ClaimPackFull && !waits) { ClaimEach(p, ids, report, whenFull, finished); return; }
                if (ids.Count > 0) report($"{ids.Count} more waiting. {(waits ? "Collect them when you are done." : whenFull)}");
                if (finished != null) p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, finished));
            })));
        }

        // ---------------------------------------------------------------------------------------------------------
        // claim (in game, on the player's thread)

        /// <summary>Delivers one item waiting for this player's account (bought, or own listing back) into the pack.</summary>
        public static void Claim(Player p, long listingId, Action<string> done)
        {
            if (!ExitsEnabled) { done("Claims are paused."); return; }
            var account = AccountOf(p);
            if (!TryBusy(p.Guid.Full, out var busyToken)) { done("Your last market action is still finishing."); return; }
            TagBusy(p.Guid.Full, busyToken, $"claim:{listingId}");

            // the database work runs off the player's thread; the item is made and put in the pack back on it (Deliver)
            string from = null, to = null, final = null;
            MarketListing l = null;
            ACE.Database.Models.Shard.Biota dbBiota = null;
            Background("claim read", () =>
            {
                try { l = MarketDb.GetListing(listingId); }
                catch (Exception ex) { log.Error($"{Tag} claim read failed: {ex.Message}"); NotBusy(p.Guid.Full, busyToken); done("The market could not do that right now."); return; }
                if (l == null) { NotBusy(p.Guid.Full, busyToken); done("No such listing."); return; }

                if (l.State == ListingState.Sold && l.BuyerAccount == account) { from = ListingState.Sold; to = ListingState.Claiming; final = ListingState.Claimed; }
                else if (ListingState.ReturnsToSeller(l.State) && l.SellerAccount == account) { from = l.State; to = ListingState.Returning; final = ListingState.Returned; }
                else { NotBusy(p.Guid.Full, busyToken); done("Nothing to collect on that listing."); return; }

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
                    try { MarketDb.SetState(listingId, to, final); } finally { NotBusy(p.Guid.Full, busyToken); done("That item was already delivered."); }
                    return;
                }
                // if the character logs out first this never runs: the gate goes stale, and the sweep reopens the claim
                // once nobody on the account is online (the item never left escrow)
                p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, Deliver));
            });

            void Deliver()
            {
                if (!GateLive(p.Guid.Full, busyToken)) { Undo("That took too long; try the claim again."); return; }
                // nothing is delivered into the pack while an inventory action of this character is still on its way (a walk
                // to its target, or a pickup motion): that action looked its items up before it started. Nothing has moved
                // yet, so the listing goes back to where it was and can be collected right after.
                if (HasActionUnderWay(p)) { Undo(ClaimWaitsForAction); return; }
                if (p.FindObject(l.ItemGuid, Player.SearchLocations.Everywhere, out _, out _, out _) != null) { Undo("You already have that item."); return; }
                var wo = WorldObjectFactory.CreateWorldObject(dbBiota);
                if (wo == null) { Undo("That item could not be made; staff will look at it."); return; }
                if (!p.CheckUniques(wo)) { Undo("You can't carry another one of those."); return; }
                // built again on the guid the item had when it was handed in. The broker's window never shows an item under
                // that guid (see ShopView), so to the client this is the item it knew coming back, or one it never saw
                if (!p.TryCreateInInventoryWithNetworking(wo)) { Undo(ClaimPackFull); return; }

                SaveClaim(p, wo, listingId, to, final, 0, false, busyToken, done);
            }

            void Undo(string why)
            {
                // done() after NotBusy (and even if the write throws): "claim all" starts the next claim from done()
                // no item reached the pack: retry the write a few times, so a database blip can't leave the listing stuck in
                // claiming while the player is online (the sweep only reopens claims once nobody on the account is)
                Background("undo claim", () =>
                {
                    try
                    {
                        for (var i = 0; ; i++)
                        {
                            try { MarketDb.SetState(listingId, to, from); break; }
                            catch (Exception ex) when (i < 4) { log.Warn($"{Tag} claim {listingId}: undo failed ({ex.Message}); retrying"); Thread.Sleep(2000 * (i + 1)); }
                        }
                    }
                    finally { NotBusy(p.Guid.Full, busyToken); done(why); }
                });
            }
        }

        /// <summary>
        /// True while the character has a walk to a target under way (either movement mode) or is in a pickup motion,
        /// with or without another pickup waiting behind it; also while a walk that was interrupted still has its action
        /// to settle (fast-tick movement keeps it until the character next comes to rest, or starts another move), and
        /// while a turn in place or a drop motion has its delayed action still to run. Each of these ends by itself:
        /// the delayed actions always run, and the kept action is settled by the next tick at rest after any movement
        /// or motion, by the next move-to, and is gone with the character object at logout. Read on the player's thread.
        /// </summary>
        internal static bool HasActionUnderWay(Player p) => ActionUnderWay(p.IsPlayerMovingTo, p.IsPlayerMovingTo2, p.IsBusy, p.NextPickup != null,
            p.MoveToParams?.Callback != null, p.HasDelayedActionPending);

        internal static bool ActionUnderWay(bool walking, bool walkingFastTick, bool busy, bool pickupWaiting, bool moveActionWaiting = false, bool delayedActionWaiting = false) =>
            walking || walkingFastTick || busy || pickupWaiting || moveActionWaiting || delayedActionWaiting;

        private static void SaveClaim(Player p, WorldObject wo, long listingId, string to, string final, int attempt, bool unsure, long busyToken, Action<string> done)
        {
            // the item reached the pack and has been used up since (consumed, handed in, merged into another stack): it was
            // delivered. Saving it again would write a row back for an item that no longer exists - and that save's
            // callback never reports for a destroyed item, so the claim would hang as well.
            if (wo.IsDestroyed) { UsedUp(); return; }

            wo.SaveBiotaToDatabase(true, ok =>
            {
                if (!ok) { Retry(false); return; }
                Background("finish claim", () =>
                {
                    // a save can report success without writing (a concurrency conflict): close the listing only once the
                    // saved row has left escrow. A failed read means the database is down: retry the save, which also waits.
                    bool landed, unreadable = false;
                    // a missing row is not proof of delivery: retry, and the sweep freezes it for staff if it stays gone. A row
                    // that exists with no container is wielded (equipped right after the claim): delivered, as ClaimRecoveryTarget says
                    try
                    {
                        var c = MarketDb.ReadItemContainer(wo.Guid.Full);
                        landed = c != null ? c != EscrowGuid : MarketDb.ItemRowExists(wo.Guid.Full);
                    }
                    catch (Exception ex) { log.Error($"{Tag} claim {listingId}: could not read back 0x{wo.Guid.Full:X8}: {ex.Message}"); landed = false; unreadable = true; }
                    if (!landed) { Retry(unreadable); return; }
                    // the item is saved in the pack: report delivery even if the listing write fails (the sweep sees
                    // the row out of escrow and closes the listing)
                    try { MarketDb.SetState(listingId, to, final); }
                    finally { NotBusy(p.Guid.Full, busyToken); done($"{wo.Name} is in your pack."); }
                });
            });

            void UsedUp()
            {
                // off the caller's thread (a save callback or the player's queue), like every other listing write here
                Background("finish used-up claim", () =>
                {
                    log.Info($"{Tag} claim {listingId}: {wo.Name} (0x{wo.Guid.Full:X8}) was used up in {p.Name}'s pack before its save was confirmed; closing the listing as delivered");
                    try { MarketDb.SetState(listingId, to, final); }
                    finally { NotBusy(p.Guid.Full, busyToken); done($"{wo.Name} was delivered to your pack."); }
                });
            }

            void Retry(bool unreadable)
            {
                // used up while the save was out: nothing left to save, and the listing must not be handed back
                if (wo.IsDestroyed) { UsedUp(); return; }
                // the item is in the pack in memory: never hand the listing back (that would allow a second claim). Retry.
                wo.ChangesDetected = true;
                // a save reported success but its read-back failed: it may have landed, so rolling back could leave the row
                // in the pack while the listing reopens (and sells again). Keep the item in the pack and the listing in
                // flight: the logout save or a later sweep sees where the row is and closes or reopens it from there.
                var maybeSaved = unsure || unreadable;
                // a save still running (e.g. the one TryCreateInInventoryWithNetworking started) can still commit the item
                // to the pack, and saves rejected meanwhile report failure: that is not proof the row stayed in escrow
                if (attempt >= 5 && (maybeSaved || wo.SaveInProgress))
                {
                    log.Error($"{Tag} claim {listingId}: {wo.Name} (0x{wo.Guid.Full:X8}) could not be confirmed in {p.Name}'s pack after {attempt + 1} tries (database unreadable); left in the pack, listing stays '{to}' for the sweep");
                    NotBusy(p.Guid.Full, busyToken);
                    done($"{wo.Name} is in your pack, but the market could not confirm the save yet. It will finish on its own; please don't drop or trade it for a few minutes.");
                    return;
                }
                if (attempt >= 5)
                {
                    // save callbacks run off the player's thread: change the live pack on the player's action queue, like the
                    // stash failure path (if the player logs out first, the logout save decides and the sweep follows the row)
                    p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () =>
                    {
                        if (wo.IsDestroyed) { UsedUp(); return; }   // used up since the give-up was queued: delivered
                        // take the copy out of the pack in memory without saving it: the row still says escrow, so once nobody on
                        // the account is online the sweep hands the listing back to where it was and it can be collected again
                        // a save the player started after the check above (e.g. by moving the item) may still commit the
                        // pack location: keep the item and leave the listing in flight, as for an unconfirmed save
                        if (wo.SaveInProgress)
                        {
                            log.Error($"{Tag} claim {listingId}: {wo.Name} (0x{wo.Guid.Full:X8}) has a save running at give-up; left in {p.Name}'s pack, listing stays '{to}' for the sweep");
                            NotBusy(p.Guid.Full, busyToken);
                            done($"{wo.Name} is in your pack, but the market could not confirm the save yet. It will finish on its own; please don't drop or trade it for a few minutes.");
                            return;
                        }
                        var gone = p.TryRemoveFromInventoryWithNetworking(wo.Guid, out _, Player.RemoveFromInventoryAction.ConsumeItem, deferSave: true);
                        if (gone)
                        {
                            // only the copy just taken out: one still on the player (e.g. wielded) keeps its owner and dirty flag
                            wo.ContainerId = EscrowGuid;
                            wo.ChangesDetected = false;
                        }
                        log.Error($"{Tag} claim {listingId}: {wo.Name} (0x{wo.Guid.Full:X8}) would not save to {p.Name}'s pack after {attempt + 1} tries; {(gone ? "removed from the pack in memory, listing left '" + to + "' for the sweep" : "COULD NOT be removed from the pack in memory, listing stays '" + to + "' for staff")}");
                        if (!gone)
                        {
                            NotBusy(p.Guid.Full, busyToken);
                            done($"The market could not save {wo.Name} to your pack. Staff have been told; please don't drop or trade it until they check.");
                            return;
                        }
                        // never reopen here: the save-in-progress flag is shared by every save of the item (player batches
                        // included), so a clear flag can't prove that no save carrying the pack location is still in
                        // flight. The listing stays claiming/returning; the sweep reopens it (row still in escrow) or closes
                        // it (row in a pack) once nobody on the account is online and no character save is pending.
                        NotBusy(p.Guid.Full, busyToken);
                        done($"The market could not save {wo.Name} to your pack. It is still with the market; recovery runs after you have been logged out for a few minutes. Claim it again after that.");
                        return;
                    }));
                    return;
                }
                var chain = new ActionChain();
                chain.AddDelaySeconds(2 + attempt * 2);
                chain.AddAction(p, ActionType.Market_PlayerAction, () => SaveClaim(p, wo, listingId, to, final, attempt + 1, maybeSaved, busyToken, done));
                chain.EnqueueChain();
            }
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

            // a failed stash whose item reached escrow after all: put it in the stash
            foreach (var l in MarketDb.FailedButInEscrow(EscrowGuid))
            {
                try
                {
                    if (MarketDb.SetState(l.Id, ListingState.Failed, ListingState.Stashed))
                        log.Warn($"{Tag} startup: listing {l.Id} was failed but item 0x{l.ItemGuid:X8} is in escrow; moved to the stash");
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
            var to = c == EscrowGuid ? ListingState.Stashed : ListingState.Failed;
            if (MarketDb.SetState(l.Id, ListingState.PendingEscrow, to))
                log.Info($"{Tag} listing {l.Id} pending_escrow -> {to} (item container {(c.HasValue ? "0x" + c.Value.ToString("X8") : "none")})");
            NotBusyTag(l.SellerChar, $"listing:{l.Id}");
        }

        /// <summary>Accounts with a character online or still saving; built once per sweep.</summary>
        private static HashSet<uint> LiveAccounts()
        {
            // both lists under one lock: a login or logout between two reads could hide a character that is still saving
            var (online, offline) = PlayerManager.GetOnlineAndOffline();
            var set = online.Select(AccountOf).ToHashSet();
            foreach (var p in offline)
                if (p.SaveInProgress) set.Add(p.Account?.AccountId ?? 0);
            return set;
        }

        /// <summary>The same test as <see cref="LiveAccounts"/> for one account, read now: a character of it online, or
        /// offline with a save still running (one that logged in and out during the sweep is missing from the sweep's set).</summary>
        private static bool AccountLiveNow(uint account) => PlayerManager.AccountHasLiveCharacter(account);

        private static bool ClaimAbandoned(MarketListing l, string state, HashSet<uint> liveAccounts)
        {
            if (BusyWithTag($"claim:{l.Id}")) return false;
            var account = state == ListingState.Claiming ? l.BuyerAccount ?? 0 : l.SellerAccount;
            if (account == 0 || liveAccounts == null || liveAccounts.Contains(account)) return false;
            // the set was built at the start of the sweep: look again now, so a login (or a logout still saving) since then
            // keeps the claim alone
            if (BusyWithTag($"claim:{l.Id}") || AccountLiveNow(account)) return false;
            log.Warn($"{Tag} listing {l.Id}: {state} was abandoned with the item still in escrow; putting it back to collect");
            return true;
        }

        /// <summary>
        /// Where a claim/return in flight goes, from its saved item row. <paramref name="quiet"/> means no save of the item
        /// can still be running (start-up, or nobody on the account online or saving and no claim running). Null: wait.
        /// A row in escrow reopens only when quiet (a save still in flight may yet move it into a pack); a row anywhere
        /// else was delivered; a missing row is frozen for staff.
        /// </summary>
        internal static string ClaimRecoveryTarget(string state, uint? container, bool rowExists, bool quiet)
        {
            var claiming = state == ListingState.Claiming;
            if (container == EscrowGuid) return quiet ? (claiming ? ListingState.Sold : ListingState.Stashed) : null;
            if (container == null && !rowExists) return ListingState.Frozen;
            return claiming ? ListingState.Claimed : ListingState.Returned;
        }

        /// <summary>A claim/return in flight whose row is no longer in escrow is delivered; a missing row is frozen for staff.</summary>
        private static void ResolveClaimRow(MarketListing l, string state, bool startup, Lazy<HashSet<uint>> liveAccounts = null)
        {
            var c = MarketDb.ReadItemContainer(l.ItemGuid);
            var quiet = startup;
            if (c == EscrowGuid && !startup)
            {
                // still in escrow: the claim may be saving right now. At runtime it is abandoned only when no claim is
                // running for it, and nobody on the claiming account is online or still saving (so no copy is in memory).
                quiet = ClaimAbandoned(l, state, liveAccounts?.Value);
                // look at the row again now that nobody can be saving it: a claim save may have landed (and its player
                // logged out) between the first read and the abandonment check, and then the item is delivered
                if (quiet) c = MarketDb.ReadItemContainer(l.ItemGuid);
            }
            var to = ClaimRecoveryTarget(state, c, c != null || MarketDb.ItemRowExists(l.ItemGuid), quiet);
            if (to == null) return;
            if (to == ListingState.Frozen)
                log.Error($"{Tag} listing {l.Id}: item 0x{l.ItemGuid:X8} has no row during {state}; listing frozen for staff (@marketadmin listing {l.Id})");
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
                // the call that made the op is still between its database write and its bank change: leave it alone
                if (BusyWithTag($"op:{op.Id}")) return;
                var online = PlayerManager.GetOnlinePlayer(op.CharId);
                if (online != null && online.MarketStampInMemory == op.Id)
                {
                    // the change is in memory, not yet saved: ask for a save and look again next sweep
                    online.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, () => { if (!online.SaveInProgress) online.SaveBiotaToDatabase(); }));
                    return;
                }
                if (online == null && PlayerManager.GetOfflinePlayer(op.CharId)?.SaveInProgress == true)
                    return; // a logout save is still on its way
                // a save may have finished between the first read and the in-progress check above: it clears the flag
                // only after it commits, so a second read now sees it
                if ((MarketDb.ReadSavedStamp(op.CharId) ?? 0) >= op.Id)
                {
                    ResolveOp(op, startup);
                    return;
                }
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
                MarketThrottle.Prune();
                PruneShopViews();
                PayOutOnline();
                MarketDb.ExpireDue();
                foreach (var op in MarketDb.PendingOps(DateTime.UtcNow.AddMinutes(-2)))
                    ResolveOp(op, startup: false);
                foreach (var l in MarketDb.ListingsInState(ListingState.PendingEscrow).Where(l => DateTime.UtcNow - l.CreatedAt > TimeSpan.FromMinutes(2)))
                {
                    // a lost save callback (same-key replacement) leaves pending_escrow behind; the row decides, unless the
                    // seller is online and the item could still be in their pack in memory
                    if (MarketDb.ReadItemContainer(l.ItemGuid) == EscrowGuid)
                        ResolvePendingEscrow(l);
                    else if (PlayerManager.GetOnlinePlayer(l.SellerChar) == null && DateTime.UtcNow - l.CreatedAt > TimeSpan.FromMinutes(10))
                        ResolvePendingEscrow(l);
                }
                var live = new Lazy<HashSet<uint>>(LiveAccounts);
                // a failed stash whose save landed late: the row is in escrow. Only once nobody on the account is online or
                // saving, because until then a copy put back in the pack in memory could still exist.
                foreach (var l in MarketDb.FailedButInEscrow(EscrowGuid))
                {
                    if (live.Value.Contains(l.SellerAccount) || AccountLiveNow(l.SellerAccount)) continue;
                    if (MarketDb.ReadItemContainer(l.ItemGuid) == EscrowGuid && MarketDb.SetState(l.Id, ListingState.Failed, ListingState.Stashed))
                        log.Warn($"{Tag} listing {l.Id} was failed but item 0x{l.ItemGuid:X8} is in escrow; moved to the stash");
                }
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
                log.Error($"{Tag} BOOKS DO NOT BALANCE for {b.Currency}: deposits {b.DepositsDone}, withdrawals {b.WithdrawsNotCancelled}, wallets {b.Wallets}, tax {b.Tax}, journal {b.Journal} (gap {b.Gap}, journal gap {b.JournalGap}, accounts off {b.AccountsOff}). Freezing the market.");
            ServerConfig.SetValue("market_enabled", false);
            ServerConfig.SetValue("market_withdraw_enabled", false);
        }

        public static List<MarketDb.BookLine> Books() => MarketDb.CheckBooks();
    }
}
