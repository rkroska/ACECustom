using System;
using System.Collections.Concurrent;

namespace ACE.Server.Market
{
    /// <summary>
    /// Per-key token buckets that keep one account from flooding the market's database reads and writes. Chat allows one
    /// /market command a second; the website allows a short burst (a page load sends several requests at once).
    /// </summary>
    public static class MarketThrottle
    {
        private sealed class Bucket { public double Tokens; public DateTime At; public bool Removed; }

        private static readonly ConcurrentDictionary<string, Bucket> buckets = new();

        /// <summary>True when the call may go ahead: takes one token from <paramref name="key"/>'s bucket, which holds at
        /// most <paramref name="capacity"/> and refills <paramref name="perSecond"/> a second.</summary>
        public static bool Allow(string key, double capacity, double perSecond, DateTime? now = null)
        {
            while (true)
            {
                var b = buckets.GetOrAdd(key, _ => new Bucket { Tokens = capacity, At = now ?? DateTime.UtcNow });
                lock (b)
                {
                    if (b.Removed) continue; // pruned between the lookup and the lock: use the fresh entry
                    // read the clock under the lock, and never move the refill time backwards
                    var t = now ?? DateTime.UtcNow;
                    if (t > b.At)
                    {
                        b.Tokens = Math.Min(capacity, b.Tokens + (t - b.At).TotalSeconds * perSecond);
                        b.At = t;
                    }
                    if (b.Tokens < 1) return false;
                    b.Tokens -= 1;
                    return true;
                }
            }
        }

        public static bool AllowChat(uint account) => Allow($"chat:{account}", 1, 1);

        /// <summary>Drops buckets idle for over a minute (they are full again by then).</summary>
        public static void Prune()
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            foreach (var kv in buckets)
            {
                lock (kv.Value)
                {
                    if (kv.Value.At >= cutoff) continue;
                    // remove this exact entry, and mark it so an Allow that already holds it starts over
                    if (buckets.TryRemove(new System.Collections.Generic.KeyValuePair<string, Bucket>(kv.Key, kv.Value)))
                        kv.Value.Removed = true;
                }
            }
        }
    }
}
