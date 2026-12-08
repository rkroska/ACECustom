using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Database;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Web.Controllers;
using ACE.Server.WorldObjects;

using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The signed-in player's dashboard. Neither request takes any input: the characters are always the ones on the account in
    /// the login, so nothing can be asked about anybody else. Read-only.
    /// </summary>
    [ApiController]
    [Route("api/character")]
    public class DashboardController : BaseController
    {
        private static readonly AccountCache<AccountKillRates.Report> killRates = new(TimeSpan.FromSeconds(60));

        /// <summary>Banked currencies, summed over the account's characters (same names as the character page).</summary>
        private static readonly (string Name, PropertyInt64 Property)[] banked =
        {
            ("Pyreals", PropertyInt64.BankedPyreals),
            ("Luminance", PropertyInt64.BankedLuminance),
            ("EnlightenedCoins", PropertyInt64.BankedEnlightenedCoins),
            ("WeaklyEnlightenedCoins", PropertyInt64.BankedWeaklyEnlightenedCoins),
            ("LegendaryKeys", PropertyInt64.BankedLegendaryKeys),
            ("MythicalKeys", PropertyInt64.BankedMythicalKeys),
        };

        /// <summary>Each of the account's characters with its tier standing, and the account's bank totals.</summary>
        [HttpGet("dashboard")]
        public IActionResult Dashboard()
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();
            if (!HasPortalAccess(PortalPages.Characters))
                return Forbid();

            var characters = new List<object>();
            var bank = banked.ToDictionary(b => b.Name, _ => 0L);

            foreach (var c in DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false))
            {
                // one lookup: a character logging in between two separate ones would be missed by both
                var found = PlayerManager.FindByGuid(c.Id, out var isOnline);
                var online = isOnline ? found as Player : null;

                long creature, item, life;
                int level, enlightenment;
                Func<PropertyInt64, long?> int64;
                if (online != null)
                {
                    (creature, item, life) = (online.EffectiveCreatureAugCount, online.EffectiveItemAugCount, online.EffectiveLifeAugCount);
                    level = online.Level ?? 0;
                    enlightenment = online.Enlightenment;
                    int64 = online.GetProperty;
                }
                else if (found is OfflinePlayer offline)
                {
                    (creature, item, life) = Creature.EffectiveCilCounts(offline.GetProperty);
                    level = offline.GetProperty(PropertyInt.Level) ?? 0;
                    enlightenment = offline.GetProperty(PropertyInt.Enlightenment) ?? 0;
                    int64 = offline.GetProperty;
                }
                else
                    continue;

                foreach (var (name, property) in banked)
                    bank[name] += int64(property) ?? 0;

                var standing = TierGuideController.Standing(creature, item, life, enlightenment);
                characters.Add(new
                {
                    guid = c.Id,
                    name = c.IsPlussed && !c.Name.StartsWith("+") ? $"+{c.Name}" : c.Name,
                    online = online != null,
                    level,
                    enlightenment,
                    ownTier = standing.OwnTier,
                    // Enlightenment holding the reward tier back comes first; otherwise what the next hit tier asks.
                    nextTier = standing.NextReward ?? standing.NextHit,
                });
            }

            return Ok(new { characters, bank });
        }

        /// <summary>The account's own kills per finished hour (see <see cref="AccountKillRates"/>), kept for a minute.</summary>
        [HttpGet("kill-rates")]
        public IActionResult KillRates()
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();
            if (!HasPortalAccess(PortalPages.Characters))
                return Forbid();

            return Ok(killRates.Get(accountId.Value, () =>
            {
                var own = DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false)
                    .ToDictionary(c => c.Id, c => c.Name);
                var report = AccountKillRates.Build(own,
                    hour => KillRateTracker.Store.Snapshot(hour, KillRateTracker.RunId, partial: false),
                    KillRateHistory.LoadFor,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (report.HistoryUnavailable)
                    Log.Warn($"[DASHBOARD] saved kill history unavailable for account {accountId.Value}");
                return report;
            }));
        }
    }
}
