using System;
using System.Collections.Concurrent;
using System.Threading;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// Keeps one answer per account for a short while, so a dashboard left open (or reloaded over and over) does not repeat its
    /// database reads. Requests of the same account that arrive together share one computation. A failed one is not kept.
    /// </summary>
    internal sealed class AccountCache<T>
    {
        private sealed class Entry
        {
            public Lazy<T> Value;
            /// <summary>Set once the answer is ready; one still being built is shared however long it takes.</summary>
            public long ExpiresTicks = long.MaxValue;
            public bool Expired(DateTime time) => Interlocked.Read(ref ExpiresTicks) <= time.Ticks;
        }

        private readonly ConcurrentDictionary<uint, Entry> entries = new();
        private readonly TimeSpan life;
        private readonly Func<DateTime> now;

        public AccountCache(TimeSpan life, Func<DateTime> now = null)
        {
            this.life = life;
            this.now = now ?? (() => DateTime.UtcNow);
        }

        public T Get(uint accountId, Func<T> build)
        {
            var time = now();
            // Accounts that never come back must not be held for good.
            foreach (var other in entries)
                if (other.Value.Expired(time))
                    entries.TryRemove(other);

            var fresh = new Entry();
            fresh.Value = new Lazy<T>(() =>
            {
                var value = build();
                Interlocked.Exchange(ref fresh.ExpiresTicks, (now() + life).Ticks);
                return value;
            }, LazyThreadSafetyMode.ExecutionAndPublication);
            var entry = entries.GetOrAdd(accountId, fresh);
            try
            {
                return entry.Value.Value;
            }
            catch
            {
                entries.TryRemove(new System.Collections.Generic.KeyValuePair<uint, Entry>(accountId, entry));
                throw;
            }
        }
    }
}
