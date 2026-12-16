using ACE.Database;
using ACE.Database.Adapter;
using ACE.Database.Models.Shard;
using ACE.DatLoader;
using ACE.DatLoader.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Entity;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Web.Controllers;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.Controllers.Resolvers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

using Biota = ACE.Entity.Models.Biota;

namespace ACE.Server.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class CharacterController : BaseController
    {
        /*
         *  THREAD-SAFE DATA EXTRACTION STRATEGY
         *  ------------------------------------
         *  To maintain high performance and avoid complex deep-cloning, we follow a
         *  "Pluck and Release" pattern for character data:
         *  
         *  1. Discrete Locking: Briefly enter the BiotaDatabaseLock to grab raw values.
         *  2. Release Immediately: Drop the lock as soon as the raw parameters are copied.
         *  3. Calculation Pipeline: Heavy math (vitals/skills) is performed outside 
         *     the initial lock using the server's own logic engines, which manage 
         *     their own internal concurrency. This prevents potential deadlocks.
         */

        private class StatValueDto
        {
            public uint Innate { get; set; } = 0;
            public uint Ranks { get; set; } = 0;
            public uint Total { get; set; } = 0;
        }

        private class SkillValueDto
        {
            public string Name { get; set; } = "";
            public string Sac { get; set; } = "";
            public bool isUsable { get; set; } = true;
            public uint Base { get; set; } = 0;
            public uint Total { get; set; } = 0;
        }

        private class WorldLocationDto
        {
            public uint Landblock { get; set; }
            public int? Variation { get; set; }
            public string Coordinates { get; set; }
            public bool IsDungeon { get; set; }
            public string Name { get; set; }
            public string CategoryName { get; set; }
            public int CategoryOrdinal { get; set; }
        }

        private class PlayerStubDto
        {
            public uint Guid { get; set; }
            public string Name { get; set; }
            public bool IsOnline { get; set; }
            public bool IsAdmin { get; set; }
            public WorldLocationDto Location { get; set; }
        }

        private class CharacterStatsDto
        {
            public int Level { get; set; }
            public int Enlightenment { get; set; }
            public StatAttributesDto Attributes { get; set; } = new();
            public StatVitalsDto Vitals { get; set; } = new();
            public StatRatingsDto Ratings { get; set; } = new();
            public Dictionary<string, long> Augmentations { get; set; } = new();
            public Dictionary<string, long> Bank { get; set; } = new();
        }

        private class StatAttributesDto
        {
            public StatValueDto Strength { get; set; } = new();
            public StatValueDto Endurance { get; set; } = new();
            public StatValueDto Quickness { get; set; } = new();
            public StatValueDto Coordination { get; set; } = new();
            public StatValueDto Focus { get; set; } = new();
            public StatValueDto Self { get; set; } = new();
        }

        private class StatVitalsDto
        {
            public StatValueDto Health { get; set; } = new();
            public StatValueDto Stamina { get; set; } = new();
            public StatValueDto Mana { get; set; } = new();
        }

        private class StatRatingsDto
        {
            public uint? Emd { get; set; }
            public int? Damage { get; set; }
            public int? CritDamage { get; set; }
            public int? Dr { get; set; }
            public int? Cdr { get; set; }
        }

        private class InventoryItemDto
        {
            public uint Guid { get; set; }
            public uint ContainerGuid { get; set; }
            public uint WeenieType { get; set; }
            public bool RequiresBackpackSlot { get; set; }
            public bool IsContainer { get; set; }
            public string Name { get; set; }
            public int Wcid { get; set; }
            public int StackSize { get; set; }
            public bool IsEquipped { get; set; }
            public uint IconId { get; set; }
            public uint IconUnderlayId { get; set; }
            public uint IconOverlayId { get; set; }
            public uint IconOverlaySecondaryId { get; set; }
            public uint ItemType { get; set; }
            public uint UiEffects { get; set; }
            public string Kind { get; set; }
            public bool Attuned { get; set; }
            /// <summary>All five imbue slots (ImbuedEffectType bits) and the slayer ("Olthoi Slayer"), for the Storage page's marks.</summary>
            public uint Imbues { get; set; }
            public string Slayer { get; set; }
            /// <summary>A search with keywords (rend, slayer ...): the item fits them and the rest of the words. Read under the owner's lock, never sent.</summary>
            [System.Text.Json.Serialization.JsonIgnore]
            public bool Found { get; set; }
        }

        [HttpGet("list")]
        public async Task<IActionResult> GetList()
        {
            var accountId = CurrentAccountId;
            if (accountId == null) return Unauthorized();

            var characters = DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false);
            var tasks = characters.Select(async c => {
                var isAdmin = c.IsPlussed;
                var charName = isAdmin && !c.Name.StartsWith("+") ? $"+{c.Name}" : c.Name;
                var online = PlayerManager.GetOnlinePlayer(c.Id);
                
                WorldLocationDto location = null;
                if (online != null)
                {
                    var lbRaw = online.Location.LandblockId.Raw;
                    var variation = online.Location.Variation;
                    var coords = online.Location.GetMapCoordStr();
                    var isDungeon = online.CurrentLandblock?.IsDungeon ?? false;

                    var res = await LocationResolver.ResolveLocationAsync(lbRaw, variation, isDungeon);
                    location = new WorldLocationDto
                    {
                        Landblock = lbRaw,
                        Variation = variation,
                        Coordinates = coords,
                        IsDungeon = isDungeon,
                        CategoryName = res.CategoryName,
                        CategoryOrdinal = res.CategoryOrdinal,
                        Name = res.Name,
                    };
                }

                return new PlayerStubDto
                {
                    Guid = c.Id,
                    Name = charName,
                    IsOnline = online != null,
                    IsAdmin = isAdmin,
                    Location = location
                };
            });

            var result = await Task.WhenAll(tasks);
            return Ok(result);
        }

        [HttpGet("all-online")]
        public async Task<IActionResult> GetAllOnline()
        {
            if (!HasPortalAccess(PortalPages.Players))
                return Forbid();

            var online = PlayerManager.GetAllOnline();
            var tasks = online.Select(async p => {
                var isAdmin = (p.Account?.AccessLevel ?? 0) > 0;
                var charName = isAdmin && !p.Name.StartsWith("+") ? $"+{p.Name}" : p.Name;

                var lbRaw = p.Location.LandblockId.Raw;
                var variation = p.Location.Variation;
                var coords = p.Location.GetMapCoordStr();
                var isDungeon = p.CurrentLandblock?.IsDungeon ?? false;

                var res = await LocationResolver.ResolveLocationAsync(lbRaw, variation, isDungeon);
                
                return new PlayerStubDto
                {
                    Guid = p.Guid.Full,
                    Name = charName,
                    IsOnline = true,
                    IsAdmin = isAdmin,
                    Location = new WorldLocationDto
                    {
                        Landblock = lbRaw,
                        Variation = variation,
                        Coordinates = coords,
                        IsDungeon = isDungeon,
                        CategoryName = res.CategoryName,
                        CategoryOrdinal = res.CategoryOrdinal,
                        Name = res.Name,
                    }
                };
            });

            var result = (await Task.WhenAll(tasks)).ToList();
            return Ok(result);
        }

        [HttpGet("lookup/{id}")]
        public async Task<IActionResult> Lookup(uint id)
        {
            if (!HasPortalAccess(PortalPages.Players))
                return Forbid();

            var stub = DatabaseManager.Shard.BaseDatabase.GetCharacterStubByGuid(id);
            if (stub == null)
                return NotFound();

            var player = PlayerManager.FindByGuid(id);
            var isAdmin = (player?.Account?.AccessLevel ?? 0) > 0;
            var charName = stub.Name;
            if (isAdmin && !charName.StartsWith("+"))
                charName = $"+{charName}";

            var online = PlayerManager.GetOnlinePlayer(id);
            WorldLocationDto location = null;
            if (online != null)
            {
                var lbRaw = online.Location.LandblockId.Raw;
                var variation = online.Location.Variation;
                var coords = online.Location.GetMapCoordStr();
                var isDungeon = online.CurrentLandblock?.IsDungeon ?? false;
                var res = await LocationResolver.ResolveLocationAsync(lbRaw, variation, isDungeon);
                location = new WorldLocationDto
                {
                    Landblock = lbRaw,
                    Variation = variation,
                    Coordinates = coords,
                    IsDungeon = isDungeon,
                    CategoryName = res.CategoryName,
                    CategoryOrdinal = res.CategoryOrdinal,
                    Name = res.Name,
                };
            }

            return Ok(new PlayerStubDto
            {
                Guid = stub.Id,
                Name = charName,
                IsOnline = online != null,
                IsAdmin = isAdmin,
                Location = location,
            });
        }

        [HttpGet("search-all/{name}")]
        public async Task<IActionResult> SearchAll(string name)
        {
            if (!HasPortalAccess(PortalPages.Players))
                return Forbid();

            if (string.IsNullOrWhiteSpace(name))
                return Ok(new List<object>());

            // SQL-level search with ShardDatabase
            var stubs = DatabaseManager.Shard.BaseDatabase.GetCharacterStubsByPartialName(name, 100);
            
            var tasks = stubs.Select(async s =>
            {
                var player = PlayerManager.FindByGuid(s.Id);
                var isAdmin = (player?.Account?.AccessLevel ?? 0) > 0;
                var charName = isAdmin && !s.Name.StartsWith("+") ? $"+{s.Name}" : s.Name;
                var online = PlayerManager.GetOnlinePlayer(s.Id);

                WorldLocationDto location = null;
                if (online != null)
                {
                    var lbRaw = online.Location.LandblockId.Raw;
                    var variation = online.Location.Variation;
                    var coords = online.Location.GetMapCoordStr();
                    var isDungeon = online.CurrentLandblock?.IsDungeon ?? false;

                    var res = await LocationResolver.ResolveLocationAsync(lbRaw, variation, isDungeon);
                    location = new WorldLocationDto
                    {
                        Landblock = lbRaw,
                        Variation = variation,
                        Coordinates = coords,
                        IsDungeon = isDungeon,
                        CategoryName = res.CategoryName,
                        CategoryOrdinal = res.CategoryOrdinal,
                        Name = res.Name,
                    };
                }

                return new PlayerStubDto
                {
                    Guid = s.Id,
                    Name = charName,
                    IsOnline = online != null,
                    IsAdmin = isAdmin,
                    Location = location
                };
            });

            var result = await Task.WhenAll(tasks);
            return Ok(result);
        }

        [HttpGet("detail/{guid}")]
        public async Task<IActionResult> GetDetail(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out IPlayer player)) return Forbid();
            
            var isAdmin = (player?.Account?.AccessLevel ?? 0) > 0;
            var charName = isAdmin && !player?.Name.StartsWith("+") == true ? $"+{player?.Name}" : player?.Name;
            var online = player as Player;

            WorldLocationDto location = null;
            if (online != null)
            {
                var lbRaw = online.Location.LandblockId.Raw;
                var variation = online.Location.Variation;
                var coords = online.Location.GetMapCoordStr();
                var isDungeon = online.CurrentLandblock?.IsDungeon ?? false;

                var res = await LocationResolver.ResolveLocationAsync(lbRaw, variation, isDungeon);
                location = new WorldLocationDto
                {
                    Landblock = lbRaw,
                    Variation = variation,
                    Coordinates = coords,
                    IsDungeon = isDungeon,
                    CategoryName = res.CategoryName,
                    CategoryOrdinal = res.CategoryOrdinal,
                    Name = res.Name
                };
            }

            return Ok(new PlayerStubDto
            {
                Guid = guid,
                Name = charName,
                IsOnline = online != null,
                IsAdmin = isAdmin,
                Location = location
            });
        }

        [HttpGet("stats/{guid}")]
        public IActionResult GetStats(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out IPlayer player)) return Forbid();

            if (player is Player online)
                return Ok(GetOnlineStats(online));
            else
                return Ok(GetOfflineStats(RetrieveBiota(player)));
        }

        [HttpGet("skills/{guid}")]
        public IActionResult GetSkills(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out IPlayer player)) return Forbid();

            if (player is Player online)
                return Ok(GetOnlineSkills(online));
            else
                return Ok(GetOfflineSkills(RetrieveBiota(player)));
        }

        [HttpGet("inventory/{guid}")]
        public IActionResult GetInventory(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out IPlayer player)) return Forbid();

            if (player is Player online)
                return Ok(GetOnlineInventory(online));
            else
                return Ok(GetOfflineInventory(guid));
        }
        
        private class AccountItemMatchDto
        {
            public uint CharacterGuid { get; set; }
            public string CharacterName { get; set; }
            public bool CharacterOnline { get; set; }
            public string Location { get; set; }
            public InventoryItemDto Item { get; set; }
        }

        private class AccountItemSearchDto
        {
            public List<AccountItemMatchDto> Matches { get; set; } = new();
            public int TotalMatches { get; set; }
            public int CharactersSearched { get; set; }
            public bool Truncated { get; set; }
            /// <summary>Matches in the strongboxes, with the strongboxes they are in. Null = no storage to search, or it could not be read (StoredFailed).</summary>
            public VaultManager.SiteFound Stored { get; set; }
            public bool StoredFailed { get; set; }
            /// <summary>The words read as keywords (Fire Rend, T16 ...), so the page can say what was looked for.</summary>
            public IReadOnlyList<string> Keywords { get; set; }
            /// <summary>With keywords: what must be in the name as well ("" = any), and whether the whole search was also looked for as a name.</summary>
            public string KeywordName { get; set; }
            public bool AlsoAName { get; set; }
        }

        private const int AccountItemSearchMaxResults = 200;
        private static readonly TimeSpan AccountItemSearchCooldown = TimeSpan.FromSeconds(2);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, DateTime> accountItemSearchLastRun = new();

        /// <summary>
        /// Atomically admits one search per account per cooldown window.
        /// </summary>
        private static bool TryAdmitAccountItemSearch(uint accountId)
        {
            while (true)
            {
                var now = DateTime.UtcNow;
                if (accountItemSearchLastRun.TryAdd(accountId, now))
                    return true;
                if (!accountItemSearchLastRun.TryGetValue(accountId, out var last))
                    continue;
                if (now - last < AccountItemSearchCooldown)
                    return false;
                if (accountItemSearchLastRun.TryUpdate(accountId, now, last))
                    return true;
            }
        }

        /// <summary>
        /// Searches every character on the logged-in account for items whose name contains the query,
        /// or whose WCID equals it when the query is a number. Covers packs, equipped items and the account's
        /// strongboxes; house storage is not included. Staff can search the account of any character.
        /// </summary>
        [HttpGet("inventory-search")]
        public async Task<IActionResult> SearchAccountInventory([FromQuery] string q, [FromQuery] uint? character)
        {
            var user = CurrentAccountId;
            if (user == null) return Unauthorized();
            var accountId = user;
            if (character is uint guid)
            {
                if (!IsAuthorizedForCharacter(guid, out IPlayer whose)) return Forbid();
                accountId = whose.Account.AccountId;
            }

            q = q?.Trim();
            if (string.IsNullOrEmpty(q) || q.Length < 2)
                return BadRequest("Enter at least 2 characters.");
            if (q.Length > VaultManager.SearchWords.MostLetters)   // before the cooldown: a refused search costs nothing
                return BadRequest($"Search for at most {VaultManager.SearchWords.MostLetters} characters.");

            var search = VaultManager.SearchWords.Read(q);   // rend, slayer, t16 ... look at the item; the other words at its name (before the cooldown too)
            if (search.TooMany)
                return BadRequest($"Use at most {VaultManager.SearchWords.MostKeywords} search words like rend or t16 at once.");
            if (!search.HasKeywords && search.WholeText.Length < 2)   // only quotes
                return BadRequest("Enter at least 2 characters.");

            // Each offline character is a database load, so space searches out per account.
            if (!TryAdmitAccountItemSearch(user.Value))
                return StatusCode(429, "Please wait a moment before searching again.");

            var isWcid = uint.TryParse(q, out var wcidQuery);
            var keywords = search.HasKeywords ? search : null;
            bool Matches(InventoryItemDto item) =>
                (isWcid && item.Wcid == wcidQuery) ||
                (keywords != null ? item.Found : item.Name != null && item.Name.Contains(search.WholeText, StringComparison.OrdinalIgnoreCase));

            var result = new AccountItemSearchDto { Keywords = search.Keywords, KeywordName = search.NameText, AlsoAName = search.HasKeywords && search.AlsoAName };
            var characters = DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false);

            foreach (var c in characters.OrderBy(c => c.Name))
            {
                var online = PlayerManager.GetOnlinePlayer(c.Id);
                var items = online != null ? GetOnlineInventory(online, keywords) : GetOfflineInventory(c.Id, keywords);
                result.CharactersSearched++;

                var byGuid = new Dictionary<uint, InventoryItemDto>();
                foreach (var i in items)
                    byGuid[i.Guid] = i;

                var charName = c.IsPlussed && !c.Name.StartsWith("+") ? $"+{c.Name}" : c.Name;

                foreach (var item in items.Where(Matches))
                {
                    result.TotalMatches++;
                    if (result.Matches.Count >= AccountItemSearchMaxResults)
                        continue;

                    string location;
                    if (item.IsEquipped)
                        location = "Equipped";
                    else if (item.ContainerGuid == c.Id || item.ContainerGuid == 0)
                        location = "Main Pack";
                    else if (byGuid.TryGetValue(item.ContainerGuid, out var pack))
                        location = pack.Name;
                    else
                        location = "Pack";

                    result.Matches.Add(new AccountItemMatchDto
                    {
                        CharacterGuid = c.Id,
                        CharacterName = charName,
                        CharacterOnline = online != null,
                        Location = location,
                        Item = item,
                    });
                }
            }

            result.Truncated = result.TotalMatches > result.Matches.Count;

            if (ServerConfig.vault_enabled.Value && MaySeeStorageOf(accountId.Value))
            {
                try
                {
                    result.Stored = await VaultManager.SiteFind(accountId.Value, StorageController.CharactersOf(accountId.Value), q, isWcid ? wcidQuery : null, AccountItemSearchMaxResults);
                    // stored between the two reads: one item, listed once - in the strongbox, where it is now
                    var stored = result.Stored.Items.Select(i => i.Guid).ToHashSet();
                    result.TotalMatches -= result.Matches.RemoveAll(m => stored.Contains(m.Item.Guid));
                    result.Truncated = result.TotalMatches > result.Matches.Count;
                }
                catch (Exception e)
                {
                    Log.Error($"[VAULT] site: the search in the storage of account {accountId} failed: {e}");
                    result.StoredFailed = true;
                }
            }
            return Ok(result);
        }

        [HttpGet("stamps/{guid}")]
        public IActionResult GetStamps(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out IPlayer player)) return Forbid();

            var stamps = DatabaseManager.Authentication.GetAccountQuests(player.Account.AccountId)
                .Where(q => q.NumTimesCompleted >= 1)
                .Select(q => q.Quest)
                .Distinct()
                .OrderBy(q => q)
                .ToList();

            return Ok(stamps);
        }

        /// <summary>
        /// Death/vitae summary from biota snapshot, live position when online, and active player corpses in loaded landblocks.
        /// </summary>
        [HttpGet("status/{guid}")]
        public IActionResult GetPortalStatus(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out var player))
                return Forbid();

            var snapshot = RetrieveBiota(player);
            return Ok(CharacterPortalStatusHelper.BuildStatusJson(guid, snapshot));
        }

        /// <summary>
        /// Player corpses currently in memory (loaded landblocks) for this character.
        /// </summary>
        [HttpGet("corpses/{guid}")]
        public IActionResult GetPortalCorpses(uint guid)
        {
            if (!IsAuthorizedForCharacter(guid, out _))
                return Forbid();

            return Ok(new { corpses = CharacterPortalStatusHelper.FindPlayerCorpses(guid) });
        }

        [HttpPost("logout/{guid}")]
        public async Task<IActionResult> ForceLogout(uint guid)
        {
            if (!IsPortalAdmin)
                return Forbid();

            var player = PlayerManager.GetOnlinePlayer(guid);
            if (player == null) return NotFound(new { message = "Character is not online" });

            player.Session.LogOffPlayer(true);
            player.Session.Network.EnqueueSend(new GameMessageBootAccount(" because the character was forcefully logged out."));
            return Ok(new { message = "Administrative logout signal sent" });
        }

        private bool IsAuthorizedForCharacter(uint guid, out IPlayer player)
        {
            player = null;
            if (CurrentAccountId == null) return false;
            IPlayer p = PlayerManager.FindByGuid(guid);
            if (p == null || p.Account == null) return false;
            if (p.Account.AccountId == CurrentAccountId.Value)
            {
                player = p;
                return true;
            }
            if (HasPortalAccess(PortalPages.Players))
            {
                player = p;
                return true;
            }
            return false;
        }

        private static Dictionary<string, long> GetBankedProperties(Biota biota)
        {
            return new Dictionary<string, long>
            {
                ["Pyreals"] = biota.GetProperty(PropertyInt64.BankedPyreals) ?? 0,
                ["Luminance"] = biota.GetProperty(PropertyInt64.BankedLuminance) ?? 0,
                ["EnlightenedCoins"] = biota.GetProperty(PropertyInt64.BankedEnlightenedCoins) ?? 0,
                ["WeaklyEnlightenedCoins"] = biota.GetProperty(PropertyInt64.BankedWeaklyEnlightenedCoins) ?? 0,
                ["LegendaryKeys"] = biota.GetProperty(PropertyInt64.BankedLegendaryKeys) ?? 0,
                ["MythicalKeys"] = biota.GetProperty(PropertyInt64.BankedMythicalKeys) ?? 0
            };
        }

        private static Dictionary<string, long> GetAugmentations(Biota biota)
        {
            return new Dictionary<string, long>
            {
                ["Creature"] = biota.GetProperty(PropertyInt64.LumAugCreatureCount) ?? 0,
                ["Item"] = biota.GetProperty(PropertyInt64.LumAugItemCount) ?? 0,
                ["Life"] = biota.GetProperty(PropertyInt64.LumAugLifeCount) ?? 0,
                ["War"] = biota.GetProperty(PropertyInt64.LumAugWarCount) ?? 0,
                ["Void"] = biota.GetProperty(PropertyInt64.LumAugVoidCount) ?? 0,
                ["Duration"] = biota.GetProperty(PropertyInt64.LumAugDurationCount) ?? 0,
                ["Specialize"] = biota.GetProperty(PropertyInt64.LumAugSpecializeCount) ?? 0,
                ["Summon"] = biota.GetProperty(PropertyInt64.LumAugSummonCount) ?? 0,
                ["Melee"] = biota.GetProperty(PropertyInt64.LumAugMeleeCount) ?? 0,
                ["Missile"] = biota.GetProperty(PropertyInt64.LumAugMissileCount) ?? 0
            };
        }

        private static Biota RetrieveBiota(IPlayer player)
        {
            if (player is Player online)
                return online.Biota.Clone(online.BiotaDatabaseLock);
            
            if (player is OfflinePlayer offline)
                return offline.Biota.Clone(offline.BiotaDatabaseLock);

            throw new InvalidOperationException("Unknown player type");
        }

        private static StatValueDto GetOnlineAttribute(Player player, PropertyAttribute attr)
        {
            if (!player.Attributes.TryGetValue(attr, out CreatureAttribute creatureAttribute)) return new();
            return new StatValueDto
            {
                Innate = creatureAttribute.StartingValue,
                Ranks = creatureAttribute.Ranks,
                Total = creatureAttribute.Current
            };
        }

        private static StatValueDto GetOfflineAttribute(Biota biota, PropertyAttribute attr)
        {
            if (biota.PropertiesAttribute == null) return new();
            if (!biota.PropertiesAttribute.TryGetValue(attr, out PropertiesAttribute prop)) return new();
            return new StatValueDto
            {
                Innate = prop.InitLevel,
                Ranks = prop.LevelFromCP,
                Total = prop.InitLevel + prop.LevelFromCP
            };
        }

        private static StatValueDto GetOnlineVital(Player player, PropertyAttribute2nd vital)
        {
            if (!player.Vitals.TryGetValue(vital, out CreatureVital creatureVital)) return new();
            uint removeFromBase = creatureVital.Ranks + creatureVital.GearBonus;
            return new StatValueDto
            {
                // Base includes Ranks (which is its own field) and GearBonus (not innate)
                Innate = removeFromBase > creatureVital.Base ? 0 : creatureVital.Base - removeFromBase,
                Ranks = creatureVital.Ranks,
                Total = creatureVital.MaxValue
            };
        }

        private static StatValueDto GetOfflineVital(Biota biota, PropertyAttribute2nd vital)
        {
            StatValueDto statValue = new();
            if (biota.PropertiesAttribute2nd == null) return statValue;
            if (!biota.PropertiesAttribute2nd.TryGetValue(vital, out PropertiesAttribute2nd prop)) return statValue;

            // Innate
            statValue.Innate =
                prop.InitLevel
                + AttributeFormula.GetFormula(biota, vital)
                + ((vital == PropertyAttribute2nd.MaxHealth) ? ((uint)(biota.GetProperty(PropertyInt.Enlightenment) ?? 0) * 2) : 0);

            // Ranks
            statValue.Ranks = prop.LevelFromCP;

            // Total
            statValue.Total =
                statValue.Innate
                + statValue.Ranks
                + ((vital == PropertyAttribute2nd.MaxHealth) ? ((uint)(biota.GetProperty(PropertyInt.GearMaxHealth) ?? 0)) : 0);

            return statValue;
        }

        private static CharacterStatsDto GetOnlineStats(Player online)
        {
            var stats = new CharacterStatsDto();

            // DISCRETE PLUCKING:
            // We use a brief lock for raw property extraction, but release it before
            // calling authoritative engine methods (Attributes, Vitals, Ratings) 
            // to avoid LockRecursionException in ACE's non-recursive locks.
            online.BiotaDatabaseLock.EnterReadLock();
            try
            {
                stats.Level = online.Level ?? 0;
                stats.Enlightenment = online.GetProperty(PropertyInt.Enlightenment) ?? 0;
                stats.Bank = GetBankedProperties(online.Biota);
                stats.Augmentations = GetAugmentations(online.Biota);
            }
            finally { online.BiotaDatabaseLock.ExitReadLock(); }

            // Authoritative engine calls - MUST be outside the lock
            stats.Attributes.Strength = GetOnlineAttribute(online, PropertyAttribute.Strength);
            stats.Attributes.Endurance = GetOnlineAttribute(online, PropertyAttribute.Endurance);
            stats.Attributes.Quickness = GetOnlineAttribute(online, PropertyAttribute.Quickness);
            stats.Attributes.Coordination = GetOnlineAttribute(online, PropertyAttribute.Coordination);
            stats.Attributes.Focus = GetOnlineAttribute(online, PropertyAttribute.Focus);
            stats.Attributes.Self = GetOnlineAttribute(online, PropertyAttribute.Self);
            
            stats.Vitals.Health = GetOnlineVital(online, PropertyAttribute2nd.MaxHealth);
            stats.Vitals.Stamina = GetOnlineVital(online, PropertyAttribute2nd.MaxStamina);
            stats.Vitals.Mana = GetOnlineVital(online, PropertyAttribute2nd.MaxMana);

            stats.Ratings.Emd = online.GetEffectiveDefenseSkill(CombatType.Melee);
            stats.Ratings.Damage = online.GetDamageRating();
            stats.Ratings.CritDamage = online.GetCritDamageRating();
            stats.Ratings.Dr = online.GetDamageResistRating();
            stats.Ratings.Cdr = online.GetCritDamageResistRating();

            return stats;
        }

        private static CharacterStatsDto GetOfflineStats(Biota biota)
        {
            var stats = new CharacterStatsDto();
            stats.Level = biota.GetProperty(PropertyInt.Level) ?? 0;
            stats.Enlightenment = biota.GetProperty(PropertyInt.Enlightenment) ?? 0;
            stats.Attributes.Strength = GetOfflineAttribute(biota, PropertyAttribute.Strength);
            stats.Attributes.Endurance = GetOfflineAttribute(biota, PropertyAttribute.Endurance);
            stats.Attributes.Quickness = GetOfflineAttribute(biota, PropertyAttribute.Quickness);
            stats.Attributes.Coordination = GetOfflineAttribute(biota, PropertyAttribute.Coordination);
            stats.Attributes.Focus = GetOfflineAttribute(biota, PropertyAttribute.Focus);
            stats.Attributes.Self = GetOfflineAttribute(biota, PropertyAttribute.Self);
            
            stats.Vitals.Health = GetOfflineVital(biota, PropertyAttribute2nd.MaxHealth);
            stats.Vitals.Stamina = GetOfflineVital(biota, PropertyAttribute2nd.MaxStamina);
            stats.Vitals.Mana = GetOfflineVital(biota, PropertyAttribute2nd.MaxMana);

            stats.Bank = GetBankedProperties(biota);
            stats.Augmentations = GetAugmentations(biota);

            return stats;
        }

        private static List<SkillValueDto> GetOnlineSkills(Player online)
        {
            var result = new List<SkillValueDto>();
            var pluckedSkills = new List<CreatureSkill>();

            // DISCRETE PLUCKING:
            // We use a brief lock for dictionary safety (to get references to the skill objects), 
            // but we MUST release the lock before calling .Base or .Current.
            // Those properties call into the EnchantmentManager, which attempts to acquire
            // the same BiotaDatabaseLock. Since ACE locks are non-recursive, holding the lock
            // here would cause a LockRecursionException and crash the thread.
            online.BiotaDatabaseLock.EnterReadLock();
            try
            {
                foreach (var skill in SkillHelper.ValidSkills)
                {
                    if (online.Skills.TryGetValue(skill, out var creatureSkill))
                        pluckedSkills.Add(creatureSkill);
                }
            }
            finally { online.BiotaDatabaseLock.ExitReadLock(); }

            foreach (var creatureSkill in pluckedSkills)
            {
                result.Add(new SkillValueDto
                {
                    Name = creatureSkill.Skill.ToSentence(),
                    Sac = creatureSkill.AdvancementClass.ToString(),
                    isUsable = creatureSkill.IsUsable,
                    Base = creatureSkill.Base,
                    Total = creatureSkill.Current
                });
            }
            return result;
        }

        private static List<SkillValueDto> GetOfflineSkills(Biota biota)
        {
            var result = new List<SkillValueDto>();
            if (biota.PropertiesSkill == null) return result;

            foreach (var skill in SkillHelper.ValidSkills)
            {
                if (!biota.PropertiesSkill.TryGetValue(skill, out PropertiesSkill prop))
                    continue;

                SkillValueDto skillValue = new()
                {
                    Name = skill.ToSentence(),
                    Sac = prop.SAC.ToString(),
                    isUsable = true,
                };

                if (prop.SAC == SkillAdvancementClass.Untrained)
                {
                    DatManager.PortalDat.SkillTable.SkillBaseHash.TryGetValue((uint)skill, out SkillBase skillTableRecord);
                    if (skillTableRecord?.MinLevel != 1) skillValue.isUsable = false;
                }

                uint fromAttributes = skillValue.isUsable ? AttributeFormula.GetFormula(biota, skill) : 0;
                uint enlBonus = (prop.SAC >= SkillAdvancementClass.Trained ? (uint)(biota.GetProperty(PropertyInt.Enlightenment) ?? 0) : 0);
                uint augBaseBonus =
                    (uint)(biota.GetProperty(PropertyInt.LumAugAllSkills) ?? 0)
                    + (Player.MeleeSkills.Contains(skill) ? (uint)(10 * (biota.GetProperty(PropertyInt.AugmentationSkilledMelee) ?? 0)) : 0)
                    + (Player.MissileSkills.Contains(skill) ? (uint)(10 * (biota.GetProperty(PropertyInt.AugmentationSkilledMissile) ?? 0)) : 0)
                    + (Player.MagicSkills.Contains(skill) ? (uint)(10 * (biota.GetProperty(PropertyInt.AugmentationSkilledMagic) ?? 0)) : 0);
                uint augTotalBonus =
                    (uint)(5 * (biota.GetProperty(PropertyInt.AugmentationJackOfAllTrades) ?? 0))
                    + (prop.SAC >= SkillAdvancementClass.Specialized ? (uint)(2 * (biota.GetProperty(PropertyInt.LumAugSkilledSpec) ?? 0)) : 0);

                skillValue.Base = prop.InitLevel + fromAttributes + prop.LevelFromPP + augBaseBonus + enlBonus;
                skillValue.Total = skillValue.Base + augTotalBonus;

                result.Add(skillValue);
            }

            return result;
        }

        private static List<InventoryItemDto> GetOnlineInventory(Player online, VaultManager.SearchWords search = null)
        {
            var result = new List<InventoryItemDto>();
            online.BiotaDatabaseLock.EnterReadLock();
            try
            {
                var equippedIds = new HashSet<uint>(online.EquippedObjects.Keys.Select(g => g.Full));
                CollectInventoryRecursive(online, result, equippedIds, search);
            }
            finally { online.BiotaDatabaseLock.ExitReadLock(); }

            return result.OrderBy(i => i.Name).ToList();
        }

        private static List<InventoryItemDto> GetOfflineInventory(uint guid, VaultManager.SearchWords search = null)
        {
            var result = new List<InventoryItemDto>();
            var possessedBiotas = DatabaseManager.Shard.BaseDatabase.GetPossessedBiotasInParallel(guid);
            var equippedIds = new HashSet<uint>(possessedBiotas.WieldedItems.Select(w => w.Id));

            foreach (var dbBiota in possessedBiotas.Inventory.Concat(possessedBiotas.WieldedItems))
            {
                var biota = BiotaConverter.ConvertToEntityBiota(dbBiota);
                result.Add(MapToDto(biota, equippedIds.Contains(biota.Id), null, search, offline: true));
            }

            return result.OrderBy(i => i.Name).ToList();
        }

        /// <param name="offline">the biota is no one's but this request's: read the marks (imbues, slayer) here; an online item gets them in Found, through its own lock</param>
        private static InventoryItemDto MapToDto(Biota biota, bool isEquipped, uint? containerGuid = null, VaultManager.SearchWords search = null, bool offline = false)
        {
            return new InventoryItemDto
            {
                Found = search != null && search.Fits(biota.GetProperty(PropertyString.Name), p => biota.GetProperty(p) ?? 0),
                Guid = biota.Id,
                ContainerGuid = containerGuid ?? biota.GetProperty(PropertyInstanceId.Container) ?? 0,
                WeenieType = (uint)biota.WeenieType,
                RequiresBackpackSlot = biota.RequiresBackpackSlotOrIsContainer(),
                IsContainer = biota.WeenieType == WeenieType.Container,
                Name = biota.GetProperty(PropertyString.Name) ?? "Unknown Item",
                Wcid = (int)biota.WeenieClassId,
                StackSize = biota.GetProperty(PropertyInt.StackSize) ?? 1,
                IsEquipped = isEquipped,
                IconId = biota.GetProperty(PropertyDataId.Icon) ?? 0,
                IconUnderlayId = biota.GetProperty(PropertyDataId.IconUnderlay) ?? 0,
                IconOverlayId = biota.GetProperty(PropertyDataId.IconOverlay) ?? 0,
                IconOverlaySecondaryId = biota.GetProperty(PropertyDataId.IconOverlaySecondary) ?? 0,
                ItemType = (uint)biota.GetItemType(),
                UiEffects = (uint)(biota.GetProperty(PropertyInt.UiEffects) ?? 0),
                Kind = VaultManager.KindOf(biota),
                Attuned = (biota.GetProperty(PropertyInt.Attuned) ?? 0) > 0,
                Imbues = !offline ? 0 : (uint)((biota.GetProperty(PropertyInt.ImbuedEffect) ?? 0) | (biota.GetProperty(PropertyInt.ImbuedEffect2) ?? 0) | (biota.GetProperty(PropertyInt.ImbuedEffect3) ?? 0)
                    | (biota.GetProperty(PropertyInt.ImbuedEffect4) ?? 0) | (biota.GetProperty(PropertyInt.ImbuedEffect5) ?? 0)),
                Slayer = !offline ? null : VaultManager.SlayerName((uint)(biota.GetProperty(PropertyInt.SlayerCreatureType) ?? 0), biota.GetProperty(PropertyBool.SlayerAllCreatures) == true),
            };
        }

        /// <summary>An online item: its properties read through its own lock (WorldObject.GetProperty), not the player's.</summary>
        private static InventoryItemDto Found(InventoryItemDto dto, WorldObject wo, VaultManager.SearchWords search)
        {
            dto.Found = search != null && search.Fits(wo.Name, p => wo.GetProperty(p) ?? 0);
            dto.Imbues = (uint)RecipeManager.GetImbuedEffects(wo);
            dto.Slayer = VaultManager.SlayerName((uint)(wo.GetProperty(PropertyInt.SlayerCreatureType) ?? 0), wo.GetProperty(PropertyBool.SlayerAllCreatures) == true);
            return dto;
        }

        private static void CollectInventoryRecursive(Container container, List<InventoryItemDto> items, HashSet<uint> equippedIds, VaultManager.SearchWords search = null)
        {
            foreach (var wo in container.Inventory.Values)
            {
                items.Add(Found(MapToDto(wo.Biota, equippedIds.Contains(wo.Guid.Full), (uint)container.Guid.Full), wo, search));

                if (wo is Container subContainer)
                    CollectInventoryRecursive(subContainer, items, equippedIds, search);
            }

            if (container is Creature creature)
            {
                foreach (var eq in creature.EquippedObjects.Values)
                    items.Add(Found(MapToDto(eq.Biota, true, (uint)container.Guid.Full), eq, search));
            }
        }

        [HttpGet("admin/corpses")]
        public IActionResult GetAdminCorpses([FromQuery] string query)
        {
            if (!HasPortalAccess(PortalPages.CorpseFinder))
                return Forbid();

            var result = new List<object>();

            using (var shard = new ShardDbContext())
            {
                var queryText = (query ?? "").Trim();
                
                var queryList = (from corpse in shard.Biota
                                 join victim in shard.BiotaPropertiesIID on corpse.Id equals victim.ObjectId
                                 join charName in shard.BiotaPropertiesString on victim.Value equals charName.ObjectId
                                 join ch in shard.Character on victim.Value equals ch.Id
                                 where corpse.WeenieType == (int)WeenieType.Corpse
                                    && victim.Type == (ushort)PropertyInstanceId.Victim
                                    && charName.Type == (ushort)PropertyString.Name
                                    && !ch.IsDeleted
                                 select new
                                 {
                                     CorpseId = corpse.Id,
                                     CharacterId = victim.Value,
                                     CharacterName = charName.Value
                                 });

                if (!string.IsNullOrEmpty(queryText))
                {
                    queryList = queryList.Where(c => c.CharacterName.Contains(queryText));
                }

                var list = queryList.OrderByDescending(c => c.CorpseId).Take(200).ToList();

                var corpseIds = list.Select(c => c.CorpseId).ToList();

                var namesMap = shard.BiotaPropertiesString.AsNoTracking()
                    .Where(s => corpseIds.Contains(s.ObjectId) && s.Type == (ushort)PropertyString.Name)
                    .ToDictionary(s => s.ObjectId, s => s.Value);

                var positionsMap = shard.BiotaPropertiesPosition.AsNoTracking()
                    .Where(p => corpseIds.Contains(p.ObjectId) && p.PositionType == (ushort)PositionType.Location)
                    .ToDictionary(p => p.ObjectId);

                var floatsMap = shard.BiotaPropertiesFloat.AsNoTracking()
                    .Where(f => corpseIds.Contains(f.ObjectId) && f.Type == (ushort)PropertyFloat.TimeToRot)
                    .ToDictionary(f => f.ObjectId, f => f.Value);

                var intsMap = shard.BiotaPropertiesInt.AsNoTracking()
                    .Where(i => corpseIds.Contains(i.ObjectId) && i.Type == (ushort)PropertyInt.CreationTimestamp)
                    .ToDictionary(i => i.ObjectId, i => i.Value);

                var killersMap = shard.BiotaPropertiesIID.AsNoTracking()
                    .Where(i => corpseIds.Contains(i.ObjectId) && i.Type == (ushort)PropertyInstanceId.Killer)
                    .ToDictionary(i => i.ObjectId, i => i.Value);

                foreach (var item in list)
                {
                    var isLoaded = false;
                    ACE.Entity.Position locObj = null;
                    string corpseName = "Corpse";
                    double? timeToRotSeconds = null;
                    int? creationTimestamp = null;
                    uint? killerId = null;

                    var activeCorpse = FindActiveCorpseInMemory(item.CorpseId);
                    if (activeCorpse != null)
                    {
                        try
                        {
                            activeCorpse.BiotaDatabaseLock.EnterReadLock();
                            try
                            {
                                isLoaded = true;
                                locObj = new ACE.Entity.Position(activeCorpse.Location);
                                corpseName = activeCorpse.Name;
                                timeToRotSeconds = activeCorpse.TimeToRot;
                                creationTimestamp = activeCorpse.CreationTimestamp;
                                killerId = activeCorpse.KillerId;
                            }
                            finally
                            {
                                activeCorpse.BiotaDatabaseLock.ExitReadLock();
                            }
                        }
                        catch
                        {
                            isLoaded = false;
                        }
                    }
                    else
                    {
                        if (namesMap.TryGetValue(item.CorpseId, out var nameVal))
                            corpseName = nameVal;

                        if (positionsMap.TryGetValue(item.CorpseId, out var dbPos))
                        {
                            locObj = new ACE.Entity.Position(dbPos.ObjCellId, dbPos.OriginX, dbPos.OriginY, dbPos.OriginZ, dbPos.AnglesX, dbPos.AnglesY, dbPos.AnglesZ, dbPos.AnglesW, false, dbPos.VariationId);
                        }

                        if (floatsMap.TryGetValue(item.CorpseId, out var floatVal))
                            timeToRotSeconds = floatVal;

                        if (intsMap.TryGetValue(item.CorpseId, out var intVal))
                            creationTimestamp = intVal;

                        if (killersMap.TryGetValue(item.CorpseId, out var dbKiller) && dbKiller != 0)
                            killerId = dbKiller;
                    }

                    object serializedPos = null;
                    if (locObj != null)
                    {
                        serializedPos = CharacterPortalStatusHelper.SerializePosition(locObj);
                    }

                    result.Add(new
                    {
                        corpseId = item.CorpseId,
                        characterId = item.CharacterId,
                        characterName = item.CharacterName,
                        name = corpseName,
                        position = serializedPos,
                        timeToRotSeconds = timeToRotSeconds,
                        creationTimestamp = creationTimestamp == 0 ? (int?)null : creationTimestamp,
                        killerId = killerId,
                        isLoaded = isLoaded
                    });
                }
            }

            return Ok(result);
        }

        private static Corpse FindActiveCorpseInMemory(uint corpseGuid)
        {
            var guid = new ObjectGuid(corpseGuid);
            var landblocks = LandblockManager.loadedLandblocks.Values;
            foreach (var lb in landblocks)
            {
                if (lb == null) continue;
                var wo = lb.GetObject(guid, false);
                if (wo is Corpse corpse)
                    return corpse;
            }
            return null;
        }
    }
}
