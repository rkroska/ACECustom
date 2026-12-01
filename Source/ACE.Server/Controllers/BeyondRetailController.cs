using System;
using System.Linq;

using ACE.Database.Models.World;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Web.Controllers;
using ACE.Server.WorldObjects;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// Public data for the "Beyond Retail" showcase page (#/beyond-retail), which tells prospective players what this
    /// server adds to retail Asheron's Call. Like the pet guide, the page hardcodes no tuning numbers: the headline
    /// figures come from the code constants and the effective ServerConfig values, which systems are open comes from
    /// their live switches (a system that is switched off is hidden on the page), and the content counts are read
    /// from the world database.
    ///
    /// Deliberately left out: anything that would help an exploit or a bot (earn odds, kill-rate bands, conversion
    /// ratios, forge odds, zone stat tables). Keep it that way when adding fields; this endpoint needs no login.
    /// </summary>
    [ApiController]
    [Route("api/beyond-retail")]
    public class BeyondRetailController : BaseController
    {
        /// <summary>
        /// Weenie class ids at or above this belong to this server's own content. Below it is retail (to ~53000) and the
        /// shared ACEmulator community content (70000-99999), which every ACE server has.
        /// </summary>
        public const uint ServerContentMinWcid = 100000;

        // Content changes only with a content push; the counts are a few cheap queries, cached so the page stays cheap.
        private static readonly TimeSpan ContentCacheLifetime = TimeSpan.FromMinutes(30);
        private static readonly object contentCacheLock = new();
        private static object contentCache;
        private static DateTime contentCacheBuiltUtc;

        [HttpGet]
        [AllowAnonymous]
        public IActionResult Get()
        {
            return Ok(new
            {
                features = new
                {
                    bank = true,
                    enlightenment = true,
                    questBonus = true,
                    deeds = DeedsTiers.ServerCap > 0,
                    zoneTiers = true,
                    rares = ServerConfig.zc_rare_pristine_odds.Value > 0 || ServerConfig.zc_rare_ascendant_odds.Value > 0,
                    pets = true,
                    petBond = ServerConfig.pet_bond_enabled.Value,
                    petPotency = ServerConfig.pet_potency_enabled.Value,
                    breeding = ServerConfig.pet_breeding_enabled.Value,
                    forge = ServerConfig.forge_enabled.Value,
                    dressingRoom = ServerConfig.dressing_room_enabled.Value,
                    itemRename = ServerConfig.item_rename_enabled.Value,
                    powerball = ServerConfig.powerball_enabled.Value,
                    personalLifestone = ServerConfig.personal_lifestone_enabled.Value,
                    tierDip = ServerConfig.zc_tier_dip_enabled.Value,
                },
                numbers = new
                {
                    // XP: every completed quest on the account and every enlightenment adds this fraction to kill XP.
                    questBonusXpPerQuest = Player.questToBonusRation,
                    enlightenmentXpPerLevel = Player.enlightenmentToBonusRatio,
                    deedsMaxTier = DeedsTiers.ServerCap,
                    deedsQbPerTier = DeedsTiers.QbPerTier,
                    tierMin = ZoneRare.MinTier,
                    tierMax = ZoneRare.MaxTier,
                    petBondLevelCap = ServerConfig.pet_bond_level_cap.Value,
                    powerballTicketLuminance = ServerConfig.powerball_ticket_price.Value,
                },
                content = ContentCounts(),
            });
        }

        /// <summary>How much this server has built on top of retail, counted from the world database.</summary>
        private static object ContentCounts()
        {
            lock (contentCacheLock)
            {
                if (contentCache != null && DateTime.UtcNow - contentCacheBuiltUtc < ContentCacheLifetime)
                    return contentCache;
            }

            object counts;
            try
            {
                using var context = new WorldDbContext();

                var objects = context.Weenie.Count(w => w.ClassId >= ServerContentMinWcid);

                // ItemType 16 = Creature (monsters and NPCs alike).
                var creatures = context.WeeniePropertiesInt.Count(p => p.ObjectId >= ServerContentMinWcid && p.Type == 1 && p.Value == 16);

                // Quests this server's own NPCs and items hand out: quest flags their emotes stamp (StampQuest = 22,
                // also accepting the "@" sub-flag form) that are registered in the quest table.
                var stamped = (from a in context.WeeniePropertiesEmoteAction
                               join e in context.WeeniePropertiesEmote on a.EmoteId equals e.Id
                               where e.ObjectId >= ServerContentMinWcid && a.Type == 22 && a.Message != null
                               select a.Message).Distinct().ToList()
                              .Select(m => m.Split('@')[0])
                              .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var questNames = context.Quest.Select(q => q.Name).ToList();
                var quests = questNames.Count(n => stamped.Contains(n));

                counts = new { objects, creatures, quests };
            }
            catch (Exception)
            {
                // A database hiccup must not break the public page: it simply shows no counts.
                counts = null;
            }

            lock (contentCacheLock)
            {
                contentCache = counts;
                contentCacheBuiltUtc = DateTime.UtcNow;
            }
            return counts;
        }
    }
}
