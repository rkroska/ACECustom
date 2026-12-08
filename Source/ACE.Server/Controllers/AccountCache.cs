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
        private sealed record Entry(DateTime Expires, Lazy<T> Value);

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
            var fresh = new Entry(time + life, new Lazy<T>(build, LazyThreadSafetyMode.ExecutionAndPublication));
            var entry = entries.AddOrUpdate(accountId, fresh, (_, old) => old.Expires > time ? old : fresh);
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
