using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Mvc;

using ACE.Database;
using ACE.Server.Managers;

namespace ACE.Server.Web.Controllers
{
    /// <summary>
    /// The Storage page: the strongboxes of an account, what is in them, and an item's details. Looking only. Everybody sees their own account; staff
    /// with the Player List page see the account of any character (?character=guid).
    /// </summary>
    public class StorageController : BaseController
    {
        public sealed record CharacterDto(uint Guid, string Name, bool IsOnline);
        public sealed record OverviewDto(bool Enabled, List<VaultManager.SiteBox> Boxes, List<CharacterDto> Characters);

        private const int RequestsPerMinute = 240;   // every click is one; only a script asks for more
        private static readonly ConcurrentDictionary<uint, (DateTime Start, int Count)> requests = new();

        /// <summary>One more request by this account in its current minute; false = too many.</summary>
        private static bool Admit(uint accountId)
        {
            var now = DateTime.UtcNow;
            return requests.AddOrUpdate(accountId, _ => (now, 1), (_, r) => now - r.Start > TimeSpan.FromMinutes(1) ? (now, 1) : (r.Start, r.Count + 1)).Count <= RequestsPerMinute;
        }

        /// <summary>The account's characters by name, as the site writes them.</summary>
        internal static List<(uint Guid, string Name)> CharactersOf(uint accountId) =>
            DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId, false).Select(c => (Guid: c.Id, Name: c.IsPlussed && !c.Name.StartsWith('+') ? "+" + c.Name : c.Name))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Every strongbox of the account with its count, and the account's characters.</summary>
        [HttpGet]
        public Task<IActionResult> GetOverview([FromQuery] uint? character) =>
            Answer(() => character is uint guid ? PlayerManager.FindByGuid(guid)?.Account?.AccountId : CurrentAccountId, "the strongboxes", async account =>
            {
                var characters = CharactersOf(account);
                var enabled = ServerConfig.vault_enabled.Value;
                return new OverviewDto(enabled, enabled ? await VaultManager.SiteBoxes(account, characters) : new(),
                    characters.Select(c => new CharacterDto(c.Guid, c.Name, PlayerManager.GetOnlinePlayer(c.Guid) != null)).ToList());
            });

        /// <summary>What is in one strongbox.</summary>
        [HttpGet("box/{id}")]
        public Task<IActionResult> GetBox(uint id) => Answer(() => AccountOfBox(id), $"strongbox 0x{id:X8}", _ => VaultManager.SiteItems(id));

        [HttpGet("box/{id}/item/{guid}")]
        public Task<IActionResult> GetStoredItem(uint id, uint guid) =>
            Answer(() => AccountOfBox(id), $"item 0x{guid:X8} in strongbox 0x{id:X8}", account => VaultManager.SiteStoredItem(account, id, guid));

        /// <summary>An item a character carries or wears.</summary>
        [HttpGet("character/{id}/item/{guid}")]
        public Task<IActionResult> GetCarriedItem(uint id, uint guid) =>
            Answer(() => PlayerManager.FindByGuid(id)?.Account?.AccountId, $"item 0x{guid:X8} of character 0x{id:X8}", _ => VaultManager.SiteCarriedItem(id, guid));

        private static uint? AccountOfBox(uint id) => ServerConfig.vault_enabled.Value ? VaultManager.SiteAccountOf(id) : null;

        /// <summary>Checks who asks before anything is read. An account this user may not see and one that does not exist get the same answer.</summary>
        private async Task<IActionResult> Answer<T>(Func<uint?> accountOf, string what, Func<uint, Task<T>> read) where T : class
        {
            if (CurrentAccountId is not uint user)
                return Unauthorized();
            if (!Admit(user))
                return StatusCode(429, new { message = "That is a lot of requests in a minute. Wait a moment and try again." });
            try
            {
                if (accountOf() is not uint owner || !MaySeeStorageOf(owner))
                    return NotFound(new { message = "There is no such storage." });
                var answer = await read(owner);
                return answer != null ? Ok(answer) : NotFound(new { message = "That item is not there any more." });
            }
            catch (Exception e)
            {
                Log.Error($"[VAULT] site: {what} could not be read: {e}");
                return StatusCode(500, new { message = "The storage could not be read. Try again in a moment." });
            }
        }
    }
}
