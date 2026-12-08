using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using ACE.Common;

namespace ACE.Server.Managers.Bonuses
{
    /// <summary>
    /// The hot path of the bonus engine: every hook asks it for a multiplier. Reads one immutable snapshot (swapped as a whole by
    /// BonusManager on every change), compares now to each source's start / end at read time, so a kill costs one small array
    /// scan, no lock. Engine off or nothing live = exactly 1.0, and every hook then takes its old code path unchanged.
    /// </summary>
    public static class BonusEngine
    {
        public sealed class Snapshot
        {
            public bool Enabled { get; init; }
            public double Cap { get; init; } = 3;
            public BonusSourceEntry[] Sources { get; init; } = Array.Empty<BonusSourceEntry>();
            /// <summary>Per-account cap on the extra, indexed by reward (0 = none).</summary>
            public long[] AccountCaps { get; init; } = new long[BonusRewards.Count];
            public HashSet<uint> BountyTokens { get; init; } = new();
            /// <summary>ExclusionSettings.ItemBountyTokens: the Bounty bonus also applies to item bounty token payouts.</summary>
            public bool ItemBountyTokens { get; init; } = true;
        }

        private static volatile Snapshot _snap = new Snapshot();

        public static Snapshot Current => _snap;

        internal static void Publish(Snapshot s) => _snap = s ?? new Snapshot();

        /// <summary>For tests: a clock other than DateTime.UtcNow.</summary>
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;

        /// <summary>For tests: the random roll used by random rounding.</summary>
        internal static Func<double> Roll = () => ThreadSafeRandom.Next(0.0f, 1.0f);

        public static double Mult(BonusReward reward, int tier = 99)
        {
            var s = _snap;
            if (!s.Enabled || s.Sources.Length == 0)
                return 1.0;
            return BonusRules.Mult(s.Sources, s.Enabled, s.Cap, reward, tier, Clock());
        }

        /// <summary>One extra loot roll while a Luck bonus is live (T11+): roll count = 1 + QB 15k deeds luck + this.</summary>
        public static int LuckRolls(bool deedsLuck, int tier) => 1 + (deedsLuck ? 1 : 0) + (Mult(BonusReward.Luck, tier) > 1.0 ? 1 : 0);

        public static bool IsBountyToken(uint wcid) => _snap.BountyTokens.Contains(wcid);

        /// <summary>Whether a completed item bounty's token payout may take the Bounty bonus (Bonuses page setting).</summary>
        public static bool ItemBountyTokensBoosted => _snap.ItemBountyTokens;

        /// <summary>
        /// A coin / token amount after the live multiplier for an account, random-rounded, with the per-account cap on the extra.
        /// Returns the amount unchanged when nothing is live.
        /// </summary>
        public static long Apply(BonusReward reward, int tier, long amount, uint accountId) => ApplyCore(reward, tier, amount, accountId, Roll());

        /// <summary>Luminance: rounded to nearest, halves up (deterministic), same cap and tracking.</summary>
        public static long ApplyLum(BonusReward reward, int tier, long amount, uint accountId) => ApplyCore(reward, tier, amount, accountId, 0.4999999);

        /// <summary>
        /// A fractional amount (Prestige Coins carry their fraction): amount x multiplier, the extra random-rounded for the account
        /// counter and its cap (an exhausted cap pays the plain amount).
        /// </summary>
        public static double ApplyFractional(BonusReward reward, int tier, double amount, uint accountId)
        {
            if (!(amount > 0))
                return amount;
            var s = _snap;
            if (!s.Enabled || s.Sources.Length == 0)
                return amount;
            var now = Clock();
            var mult = BonusRules.Mult(s.Sources, s.Enabled, s.Cap, reward, tier, now);
            if (!(mult > 1.0))
                return amount;
            var extra = amount * (mult - 1.0);
            var cap = s.AccountCaps[(int)reward];
            if (cap > 0 && !PaidSeeded)
                return amount;
            var pk = new PaidKey(EventKey(s, reward, now), accountId, reward);
            lock (_paidLock)
            {
                // the exact fraction paid is kept in memory, so the cap is charged with what the player really got; the stored
                // whole counter is rounded up, so after a restart the cap can only be stricter, never looser
                if (!_exact.TryGetValue(pk, out var already))
                {
                    _paid.TryGetValue(pk, out var whole);
                    already = whole;
                }
                if (cap > 0)
                    extra = Math.Max(0, Math.Min(extra, cap - already));
                if (extra > 0)
                {
                    var total = already + extra;
                    _exact[pk] = total;
                    var stored = (long)Math.Ceiling(total - 1e-9);
                    if (!_paid.TryGetValue(pk, out var cur) || cur != stored)
                    {
                        _paid[pk] = stored;
                        _dirtyPaid.Add(pk);
                    }
                }
            }
            return amount + extra;
        }

        private static long ApplyCore(BonusReward reward, int tier, long amount, uint accountId, double roll)
        {
            if (amount <= 0)
                return amount;
            var s = _snap;
            if (!s.Enabled || s.Sources.Length == 0)
                return amount;
            var now = Clock();
            var mult = BonusRules.Mult(s.Sources, s.Enabled, s.Cap, reward, tier, now);
            if (!(mult > 1.0))
                return amount;

            var key = EventKey(s, reward, now);
            var cap = s.AccountCaps[(int)reward];
            if (cap > 0 && !PaidSeeded)
                return amount;   // the stored counters are not read yet: a capped reward pays x1 until they are
            var pk = new PaidKey(key, accountId, reward);
            long result;
            lock (_paidLock)
            {
                _paid.TryGetValue(pk, out var already);
                result = BonusRules.Apply(amount, mult, cap, already, roll, out var extra);
                if (extra > 0)
                {
                    _paid[pk] = already + extra;
                    _dirtyPaid.Add(pk);
                }
            }
            return result;
        }

        /// <summary>The event an extra is counted against: the earliest live source boosting this reward.</summary>
        private static string EventKey(Snapshot s, BonusReward reward, DateTime now)
        {
            var i = (int)reward;
            foreach (var src in s.Sources)
                if (src.IsLive(now) && src.Mults[i] > 1.0)
                    return src.Key;
            return "none";
        }

        // ------------------------------------------------------------------ extra paid (stats + per-account cap)

        public readonly record struct PaidKey(string EventKey, uint AccountId, BonusReward Reward);

        private static readonly object _paidLock = new();
        private static readonly Dictionary<PaidKey, long> _paid = new();
        private static readonly HashSet<PaidKey> _dirtyPaid = new();
        /// <summary>Fractional rewards (Prestige Coins): the exact extra paid this run, per key.</summary>
        private static readonly Dictionary<PaidKey, double> _exact = new();

        /// <summary>False from startup until bonus_paid is read: capped rewards pay x1 meanwhile (BonusManager retries the read).</summary>
        public static volatile bool PaidSeeded = true;

        /// <summary>Rows changed since the last flush (the tick writes them to bonus_paid).</summary>
        internal static List<(PaidKey key, long extra)> TakeDirtyPaid()
        {
            lock (_paidLock)
            {
                if (_dirtyPaid.Count == 0)
                    return null;
                // A key with no counter (forgotten meanwhile) is skipped, so it can never block the other rows.
                var list = _dirtyPaid.Where(k => _paid.ContainsKey(k)).Select(k => (k, _paid[k])).ToList();
                _dirtyPaid.Clear();
                return list;
            }
        }

        /// <summary>A failed write goes back to the dirty set.</summary>
        internal static void ReturnDirty(IEnumerable<PaidKey> keys)
        {
            lock (_paidLock)
                foreach (var k in keys)
                    if (_paid.ContainsKey(k))
                        _dirtyPaid.Add(k);
        }

        /// <summary>Loaded from bonus_paid at startup: the larger of memory and the database wins.</summary>
        internal static void SeedPaid(IEnumerable<(PaidKey key, long extra)> rows)
        {
            lock (_paidLock)
                foreach (var (k, v) in rows)
                    if (!_paid.TryGetValue(k, out var cur) || cur < v)
                    {
                        _paid[k] = v;
                        _exact.Remove(k);   // the stored (rounded up) total is higher than this run's exact one
                    }
        }

        /// <summary>Extra paid per event per reward: (total, accounts, top account, top amount).</summary>
        public static List<PaidSummary> PaidSummaries()
        {
            lock (_paidLock)
            {
                return _paid.GroupBy(p => (p.Key.EventKey, p.Key.Reward))
                    .Select(g =>
                    {
                        var top = g.OrderByDescending(x => x.Value).First();
                        return new PaidSummary
                        {
                            EventKey = g.Key.EventKey,
                            Reward = g.Key.Reward.ToString(),
                            Total = g.Sum(x => x.Value),
                            Accounts = g.Count(),
                            TopAccountId = top.Key.AccountId,
                            TopExtra = top.Value,
                        };
                    })
                    .OrderBy(x => x.EventKey).ThenBy(x => x.Reward).ToList();
            }
        }

        /// <summary>
        /// Drops the counters of events that are long over (memory only; the table keeps them). A counter not yet written
        /// stays until a flush writes it (a later call drops it).
        /// </summary>
        internal static void ForgetEvents(Func<string, bool> keep)
        {
            lock (_paidLock)
            {
                foreach (var k in _paid.Keys.Where(k => !keep(k.EventKey) && !_dirtyPaid.Contains(k)).ToList())
                {
                    _paid.Remove(k);
                    _exact.Remove(k);
                }
            }
        }

        /// <summary>For tests only.</summary>
        internal static void ResetForTests()
        {
            lock (_paidLock)
            {
                _paid.Clear();
                _dirtyPaid.Clear();
                _exact.Clear();
            }
            PaidSeeded = true;
            _snap = new Snapshot();
            Clock = () => DateTime.UtcNow;
            Roll = () => ThreadSafeRandom.Next(0.0f, 1.0f);
        }

        public sealed class PaidSummary
        {
            public string EventKey { get; set; }
            public string Reward { get; set; }
            public long Total { get; set; }
            public int Accounts { get; set; }
            public uint TopAccountId { get; set; }
            public long TopExtra { get; set; }
        }
    }
}
