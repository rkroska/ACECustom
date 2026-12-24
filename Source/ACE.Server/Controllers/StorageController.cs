using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Mvc;

using ACE.Database;
using ACE.Server.Managers;

namespace ACE.Server.Web.Controllers
{
    /// <summary>
    /// The Storage page: the strongboxes of an account, what is in them, and an item's details. Everybody sees their own account; staff with the Player
    /// List page see the account of any character (?character=guid). Names, places, moves and the sort: only ever the own account.
    /// </summary>
    public class StorageController : BaseController
    {
        public sealed record CharacterDto(uint Guid, string Name, bool IsOnline);
        /// <param name="CanRename">it is the own account</param>
        /// <param name="CanMove">... and moving and sorting on the website are switched on</param>
        public sealed record OverviewDto(bool Enabled, List<VaultManager.SiteBox> Boxes, List<CharacterDto> Characters, bool CanRename, bool CanMove);
        public sealed record RenameRequest(string Name);
        /// <param name="Icon">the picture, null = the strongbox's own (its Storage Pack's) again</param>
        public sealed record LookRequest(uint? Icon);
        /// <param name="Boxes">the ids of all strongboxes of one kind, first to last</param>
        public sealed record OrderRequest(List<uint> Boxes);
        /// <param name="Onto">the item it goes right before, or after</param>
        public sealed record PlaceRequest(uint Item, uint Onto, bool After);
        /// <param name="From">as the page names a place: "b" + a strongbox's id, "c" + a character's guid (its packs)</param>
        public sealed record MoveRequest(string From, string To, List<uint> Items);
        /// <param name="Rules">strongbox number -> what it takes from now on, empty = no rule any more</param>
        public sealed record SortRequest(string Order, Dictionary<int, string> Rules);

        /// <param name="Show">the strongbox whose items after the sort are wanted, 0 = none</param>
        /// <param name="Fresh">something changed since the last look</param>
        public sealed record PreviewRequest(string Order, Dictionary<int, string> Rules, uint Show, bool Fresh);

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
                    characters.Select(c => new CharacterDto(c.Guid, c.Name, PlayerManager.GetOnlinePlayer(c.Guid) != null)).ToList(),
                    MayChangeStorageOf(account), MayChangeStorageOf(account) && ServerConfig.vault_site_move.Value);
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

        private const int MostBytes = 32 * 1024;

        // ---- changes: the own account only ------------------------------------------------------------------------------------

        /// <summary>A strongbox's new name (0 = the free first strongbox); empty = none.</summary>
        [HttpPost("box/{id}/name"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> Rename(uint id, [FromBody] RenameRequest request) =>
            Change($"the name of strongbox 0x{id:X8}", account => id == 0 || AccountOfBox(id) == account, async account => new { id = await VaultManager.SiteRename(account, id, request?.Name) });

        /// <summary>A strongbox's picture (0 = the free first strongbox), as /storage copy look.</summary>
        [HttpPost("box/{id}/look"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> SetLook(uint id, [FromBody] LookRequest request) => request == null
            ? Task.FromResult<IActionResult>(BadRequest(new { message = "Pick a picture." }))
            : Change($"the picture of strongbox 0x{id:X8}", account => id == 0 || AccountOfBox(id) == account, async account => new { id = await VaultManager.SiteSetLook(account, id, request.Icon) });

        /// <summary>The pictures a strongbox can have, a page at a time, found by the names of the items that wear them.</summary>
        [HttpGet("icons")]
        public Task<IActionResult> GetIcons([FromQuery] string q, [FromQuery] int page = 1) =>
            Change("the pictures", _ => true, _ => VaultManager.SiteIconList(q, page));

        /// <summary>An item to another place in its strongbox.</summary>
        [HttpPost("box/{id}/place"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> Place(uint id, [FromBody] PlaceRequest request) => request == null
            ? Task.FromResult<IActionResult>(BadRequest(new { message = "There is nothing to put in order." }))
            : Change($"the place of item 0x{request.Item:X8} in strongbox 0x{id:X8}", account => AccountOfBox(id) == account, async account =>
            {
                await VaultManager.SitePlaceItem(account, id, request.Item, request.Onto, request.After);
                return new { done = true };
            });

        /// <summary>The place of the strongboxes in the list, as the plugin's drag.</summary>
        [HttpPost("order"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> Order([FromBody] OrderRequest request) => request?.Boxes is not { Count: > 0 } boxes
            ? Task.FromResult<IActionResult>(BadRequest(new { message = "There is nothing to put in order." }))
            : Change("the order of the strongboxes", account => boxes.All(id => AccountOfBox(id) == account), async account =>
            {
                await VaultManager.SiteOrder(account, boxes);
                return new { done = true };
            });

        /// <summary>Items between two strongboxes, or a strongbox and the packs of a character that is in the game.</summary>
        [HttpPost("move"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> Move([FromBody] MoveRequest request)
        {
            if (PlaceOf(request?.From) is not { } from || PlaceOf(request.To) is not { } to || request.Items == null || request.Items.Count is 0 or > VaultManager.SiteMostAtOnce)
                return Task.FromResult<IActionResult>(BadRequest(new { message = $"Pick 1 to {VaultManager.SiteMostAtOnce} items and a place for them." }));
            bool Own(uint account, VaultManager.SitePlace place) =>
                place.IsBox ? place.Id == 0 || AccountOfBox(place.Id) == account : PlayerManager.FindByGuid(place.Id)?.Account?.AccountId == account;
            return Change($"a move from {request.From} to {request.To}", account => Own(account, from) && Own(account, to), account => VaultManager.SiteMove(account, from, to, request.Items));
        }

        private static VaultManager.SitePlace? PlaceOf(string text) =>
            text?.Length > 1 && text[0] is 'b' or 'c' && uint.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? new VaultManager.SitePlace(text[0] == 'b', id) : null;

        /// <summary>How the account's sort goes, its order, and the words there are for rules.</summary>
        [HttpGet("sort")]
        public Task<IActionResult> GetSort() => Change("the state of the sort", _ => true, account => Task.FromResult(VaultManager.SiteSortState(account)));

        [HttpPost("sort"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> Sort([FromBody] SortRequest request) =>
            Change("a sort", _ => true, account => Task.FromResult(VaultManager.SiteAskSort(account, request?.Order, request?.Rules)));

        /// <summary>What a sort with these rules would do; it changes nothing.</summary>
        [HttpPost("sort/preview"), RequestSizeLimit(MostBytes)]
        public Task<IActionResult> PreviewSort([FromBody] PreviewRequest request) =>
            Change("a look at a sort", _ => true, account => VaultManager.SitePreviewSort(account, request?.Order, request?.Rules, request?.Show ?? 0, request?.Fresh == true, HttpContext.RequestAborted));

        private static uint? AccountOfBox(uint id) => ServerConfig.vault_enabled.Value ? VaultManager.SiteAccountOf(id) : null;

        private bool MayChangeStorageOf(uint account) => CurrentAccountId == account && HasPortalAccess(PortalPages.Storage);

        /// <summary>Only the own account, whatever rights the user has. What the game refuses comes back as a 409 with its reason.</summary>
        private async Task<IActionResult> Change<T>(string what, Func<uint, bool> own, Func<uint, Task<T>> change) where T : class
        {
            if (CurrentAccountId is not uint account)
                return Unauthorized();
            if (!Admit(account))
                return StatusCode(429, new { message = "That is a lot of requests in a minute. Wait a moment and try again." });
            try
            {
                if (!ServerConfig.vault_enabled.Value)   // said as it is: own() finds nothing then
                    return Conflict(new { message = "Storage is closed right now." });
                if (!MayChangeStorageOf(account) || !own(account))
                    return NotFound(new { message = "There is no such storage." });
                return Ok(await change(account));
            }
            catch (VaultManager.SiteRefusedException e)
            {
                return Conflict(new { message = e.Message });
            }
            catch (Exception e)
            {
                Log.Error($"[VAULT] site: {what} for account {account} failed: {e}");
                return StatusCode(500, new { message = "That could not be done. Look at your storage again before you try it once more." });
            }
        }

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
