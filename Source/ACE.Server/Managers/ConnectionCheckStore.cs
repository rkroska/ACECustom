using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ACE.Server.Managers
{
    /// <summary>
    /// One-time links for the downloadable connection check (public source: github.com/Schneebs/LeaftideConnectionCheck).
    /// A signed-in player gets a link; the file downloaded with it carries the token in its name only (every player gets
    /// the same bytes); the program may then read its test plan and send one report, which only that player can read.
    /// A token can do nothing else. Everything is held in memory and expires, so a server restart forgets it.
    /// </summary>
    public sealed class ConnectionCheckStore
    {
        public static readonly ConnectionCheckStore Instance = new ConnectionCheckStore(cleanUpEvery: TimeSpan.FromMinutes(10));

        public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(30);
        public static readonly TimeSpan ReportLifetime = TimeSpan.FromHours(24);
        public static readonly TimeSpan IssueWindow = TimeSpan.FromMinutes(10);
        public const int MaxIssuesPerWindow = 5;
        public const int MaxDownloadsPerLink = 3;
        public const int MaxReportChars = 8000;
        public const int MaxLinks = 2000;

        private sealed class Link
        {
            public uint AccountId;
            public DateTime ExpiresUtc;
            public int Downloads;
        }

        public sealed class StoredReport
        {
            public DateTime Utc { get; set; }
            public string Text { get; set; }
        }

        private readonly object sync = new object();
        private readonly Dictionary<string, Link> links = new Dictionary<string, Link>(StringComparer.Ordinal);
        private readonly Dictionary<uint, StoredReport> reports = new Dictionary<uint, StoredReport>();
        private readonly Dictionary<uint, List<DateTime>> issues = new Dictionary<uint, List<DateTime>>();
        private readonly Timer cleanUp;

        public ConnectionCheckStore(TimeSpan? cleanUpEvery = null)
        {
            // expired links and reports are dropped on a timer, not only when a player asks, so report text never stays in
            // memory past its lifetime (also while the feature is switched off)
            if (cleanUpEvery.HasValue)
                cleanUp = new Timer(_ => { lock (sync) Prune(DateTime.UtcNow); }, null, cleanUpEvery.Value, cleanUpEvery.Value);
        }

        /// <summary>A new link for the account, replacing any earlier one. Null: asked too often, or too many are open.</summary>
        public string Issue(uint accountId, DateTime now)
        {
            lock (sync)
            {
                Prune(now);
                if (!issues.TryGetValue(accountId, out var times))
                    issues[accountId] = times = new List<DateTime>();
                if (times.Count >= MaxIssuesPerWindow)
                    return null;
                // a refused request must leave the player's existing link alone: only once a new token is certain is the old one removed
                var own = links.Where(kv => kv.Value.AccountId == accountId).Select(kv => kv.Key).ToList();
                if (links.Count - own.Count >= MaxLinks)
                    return null;
                foreach (var old in own)
                    links.Remove(old);
                times.Add(now);
                var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                links[token] = new Link { AccountId = accountId, ExpiresUtc = now + LinkLifetime };
                return token;
            }
        }

        /// <summary>The account an open link belongs to, or null.</summary>
        public uint? Owner(string token, DateTime now)
        {
            lock (sync)
                return Find(token, now)?.AccountId;
        }

        /// <summary>Whether the link can still be downloaded. Counts nothing.</summary>
        public bool CanDownload(string token, DateTime now)
        {
            lock (sync)
                return Find(token, now) is { } link && link.Downloads < MaxDownloadsPerLink;
        }

        /// <summary>Counts a download of the link; false when it is unknown, expired or used up.</summary>
        public bool TryDownload(string token, DateTime now)
        {
            lock (sync)
            {
                var link = Find(token, now);
                if (link == null || link.Downloads >= MaxDownloadsPerLink)
                    return false;
                link.Downloads++;
                return true;
            }
        }

        /// <summary>Takes the one report a link allows and closes the link.</summary>
        public bool TrySubmit(string token, string report, DateTime now)
        {
            var text = Clean(report);
            if (text == null)
                return false;
            lock (sync)
            {
                var link = Find(token, now);
                if (link == null)
                    return false;
                reports[link.AccountId] = new StoredReport { Utc = now, Text = text };
                links.Remove(token);
                return true;
            }
        }

        public StoredReport ReportFor(uint accountId, DateTime now)
        {
            lock (sync)
            {
                Prune(now);
                return reports.TryGetValue(accountId, out var r) ? r : null;
            }
        }

        /// <summary>Plain text only: line feeds kept, other control characters dropped. Null if empty or too long.</summary>
        public static string Clean(string report)
        {
            if (string.IsNullOrWhiteSpace(report) || report.Length > MaxReportChars)
                return null;
            var s = new StringBuilder(report.Length);
            foreach (var c in report)
                if (c == '\n' || !char.IsControl(c))
                    s.Append(c);
            var text = s.ToString().Trim();
            return text.Length == 0 ? null : text;
        }

        private Link Find(string token, DateTime now) =>
            !string.IsNullOrEmpty(token) && links.TryGetValue(token, out var l) && now < l.ExpiresUtc ? l : null;

        private void Prune(DateTime now)
        {
            foreach (var k in links.Where(kv => now >= kv.Value.ExpiresUtc).Select(kv => kv.Key).ToList())
                links.Remove(k);
            foreach (var k in reports.Where(kv => now - kv.Value.Utc >= ReportLifetime).Select(kv => kv.Key).ToList())
                reports.Remove(k);
            foreach (var kv in issues.ToList())
            {
                kv.Value.RemoveAll(t => now - t >= IssueWindow);
                if (kv.Value.Count == 0)
                    issues.Remove(kv.Key);
            }
        }

        // ---------------------------------------------------------------- the program file

        private static readonly object fileSync = new object();
        private static (string Path, DateTime Written, long Length, string Sha, byte[] Bytes) cached;
        // a file that did not match is remembered too, so a wrong hash is worked out once, not on every page load
        private static (string Path, DateTime Written, long Length, string Sha, string Problem) rejected;

        /// <summary>
        /// The released program, only if it matches the published SHA-256: what players download is exactly what the public
        /// repository built. Null (with the reason) otherwise.
        /// </summary>
        public static byte[] LoadProgram(string path, string sha256, out string problem)
        {
            problem = null;
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(sha256))
            {
                problem = "connection_check_exe_path and connection_check_exe_sha256 are not both set";
                return null;
            }
            try
            {
                var info = new FileInfo(path.Trim());
                if (!info.Exists)
                {
                    problem = "the file does not exist";
                    return null;
                }
                var want = sha256.Trim().ToLowerInvariant();
                lock (fileSync)
                {
                    if (cached.Bytes != null && cached.Path == info.FullName && cached.Written == info.LastWriteTimeUtc
                        && cached.Length == info.Length && cached.Sha == want)
                        return cached.Bytes;
                    if (rejected.Problem != null && rejected.Path == info.FullName && rejected.Written == info.LastWriteTimeUtc
                        && rejected.Length == info.Length && rejected.Sha == want)
                    {
                        problem = rejected.Problem;
                        return null;
                    }
                    if (info.Length > 100 * 1024 * 1024)
                    {
                        problem = "the file is larger than 100 MB";
                        return null;
                    }
                    var bytes = File.ReadAllBytes(info.FullName);
                    if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != want)
                    {
                        problem = "the file's SHA-256 does not match connection_check_exe_sha256";
                        rejected = (info.FullName, info.LastWriteTimeUtc, info.Length, want, problem);
                        return null;
                    }
                    cached = (info.FullName, info.LastWriteTimeUtc, info.Length, want, bytes);
                    rejected = default;
                    return bytes;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                problem = ex.Message;
                return null;
            }
        }
    }
}
