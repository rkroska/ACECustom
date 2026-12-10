using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Mvc;

using ACE.Database;
using ACE.Server.Managers;
using ACE.Server.Market;

namespace ACE.Server.Web.Controllers
{
    /// <summary>
    /// Player market for the web portal: browse, listing detail, sold history, wallet, my listings, list from the website
    /// (online or offline character), buy, cancel and suggested prices. Deposits, withdrawals and claims stay in game,
    /// because they change a character's bank or pack.
    /// </summary>
    [Route("api/market")]
    public class MarketController : BaseController
    {
        // 409, not 503: the portal client treats any 503 as the whole portal being offline.
        private IActionResult ReadFailed(uint charId, Exception ex)
        {
            Log.Error($"{MarketService.Tag} item read for 0x{charId:X8} failed: {ex}");
            return StatusCode(409, new { message = "Could not read that character's items right now." });
        }

        private IActionResult Busy() => StatusCode(409, new { message = "That character is busy in game. Try again in a moment." });

        private IActionResult Closed() => StatusCode(409, new { message = MarketService.Ready ? "The market is closed right now." : "The market is not available." });

        public sealed class ListingDto
        {
            public long Id { get; set; }
            public uint Wcid { get; set; }
            public string Name { get; set; }
            public int StackSize { get; set; }
            public int ItemType { get; set; }
            public int? Tier { get; set; }
            public int? WieldReq { get; set; }
            public int? SetId { get; set; }
            public string SetName { get; set; }
            public string Seller { get; set; }
            public string Currency { get; set; }
            public long Price { get; set; }
            public string State { get; set; }
            public DateTime CreatedAt { get; set; }
            public DateTime EndsAt { get; set; }
            public DateTime? SoldAt { get; set; }
            public string Buyer { get; set; }
            public long? Tax { get; set; }
            public string Note { get; set; }
            public bool Mine { get; set; }
            public bool BoughtByMe { get; set; }
            public uint Icon { get; set; }
            public uint IconUnderlay { get; set; }
            public uint IconOverlay { get; set; }
            public MarketSnapshot Item { get; set; }
        }

        private static ListingDto Dto(MarketListing l, uint? me, bool withItem)
        {
            var snap = MarketSnapshot.FromJson(l.SnapshotJson);
            var dto = new ListingDto
            {
                Id = l.Id,
                Wcid = l.Wcid,
                Name = l.Name,
                StackSize = l.StackSize,
                ItemType = l.ItemType,
                Tier = l.Tier,
                WieldReq = l.WieldReq,
                SetId = l.SetId,
                SetName = SetName(l.SetId),
                Seller = l.SellerName,
                Currency = MarketCurrencies.Unit(l.Currency),
                Price = l.Price,
                State = l.State,
                CreatedAt = DateTime.SpecifyKind(l.CreatedAt, DateTimeKind.Utc),
                EndsAt = DateTime.SpecifyKind(l.EndsAt, DateTimeKind.Utc),
                SoldAt = l.SoldAt.HasValue ? DateTime.SpecifyKind(l.SoldAt.Value, DateTimeKind.Utc) : null,
                Note = l.Note,
                Mine = me.HasValue && l.SellerAccount == me.Value,
                BoughtByMe = me.HasValue && l.BuyerAccount == me.Value,
                Icon = snap?.Icon ?? 0,
                IconUnderlay = snap?.IconUnderlay ?? 0,
                IconOverlay = snap?.IconOverlay ?? 0,
                Item = withItem ? snap : null,
            };
            // Buyer names and tax are shown only to the two sides of the sale.
            if (dto.Mine || dto.BoughtByMe) { dto.Buyer = l.BuyerName; dto.Tax = dto.Mine ? l.Tax : null; }
            return dto;
        }

        /// <summary>"Soldier's Set" style name from the EquipmentSet enum, or null.</summary>
        public static string SetName(int? id)
        {
            if (!id.HasValue || !Enum.IsDefined(typeof(ACE.Entity.Enum.EquipmentSet), id.Value)) return null;
            var raw = ((ACE.Entity.Enum.EquipmentSet)id.Value).ToString();
            return System.Text.RegularExpressions.Regex.Replace(raw, "(?<=[a-z0-9])(?=[A-Z])", " ");
        }

        private static bool TryCurrency(string s, out MarketCurrency c)
        {
            c = MarketCurrency.Pyreals;
            return string.IsNullOrEmpty(s) || MarketCurrencies.TryParse(s, out c);
        }

        [HttpGet("status")]
        public IActionResult Status()
        {
            return Ok(new
            {
                ready = MarketService.Ready,
                enabled = MarketService.Enabled,
                exitsEnabled = MarketService.ExitsEnabled,
                taxRate = ServerConfig.market_tax_rate.Value,
                maxDays = ServerConfig.market_max_listing_days.Value,
                maxListings = ServerConfig.market_max_listings_per_account.Value,
                newListingDelaySeconds = ServerConfig.market_new_listing_delay_seconds.Value,
                minSalesForPrice = MarketPricing.MinSales,
                currencies = MarketCurrencies.All.Select(c => new { code = MarketCurrencies.Unit(c), name = MarketCurrencies.Name(c) }),
            });
        }

        [HttpGet("search")]
        public IActionResult Search([FromQuery] string q, [FromQuery] int? itemType, [FromQuery] int? tier, [FromQuery] string currency,
            [FromQuery] long? maxPrice, [FromQuery] int? maxWieldReq, [FromQuery] string sort, [FromQuery] int offset = 0, [FromQuery] int limit = 50)
        {
            if (!MarketService.Ready) return Closed();
            MarketCurrency? cur = null;
            if (!string.IsNullOrEmpty(currency)) { if (!MarketCurrencies.TryParse(currency, out var c)) return BadRequest(new { message = "Unknown currency." }); cur = c; }
            var f = new MarketDb.SearchFilter
            {
                Text = q, ItemType = itemType, Tier = tier, Currency = cur, MaxPrice = maxPrice, MaxWieldReq = maxWieldReq,
                Sort = sort, Offset = Math.Max(0, offset), Limit = Math.Clamp(limit, 1, 100),
            };
            var rows = MarketDb.SearchActive(f, out var total);
            var me = CurrentAccountId;
            return Ok(new { total, items = rows.Select(l => Dto(l, me, false)) });
        }

        [HttpGet("listing/{id:long}")]
        public IActionResult Listing(long id)
        {
            if (!MarketService.Ready) return Closed();
            var l = MarketDb.GetListing(id);
            var me = CurrentAccountId;
            if (l == null) return NotFound(new { message = "No such listing." });
            // Listings that never opened are only visible to their seller.
            if ((l.State == ListingState.PendingEscrow || l.State == ListingState.Failed) && l.SellerAccount != me && !IsAdmin)
                return NotFound(new { message = "No such listing." });
            var snap = MarketSnapshot.FromJson(l.SnapshotJson);
            MarketPricing.Suggestion price = null;
            if (snap != null)
            {
                try { price = MarketPricing.Suggest(snap, l.Currency); }
                catch (Exception ex) { Log.Warn($"{MarketService.Tag} price for listing {id} failed: {ex.Message}"); }
            }
            return Ok(new { listing = Dto(l, me, true), price });
        }

        [HttpGet("history")]
        public IActionResult History([FromQuery] uint? wcid, [FromQuery] int? itemType, [FromQuery] string currency, [FromQuery] int days = 30, [FromQuery] int limit = 100)
        {
            if (!MarketService.Ready) return Closed();
            MarketCurrency? cur = null;
            if (!string.IsNullOrEmpty(currency)) { if (!MarketCurrencies.TryParse(currency, out var c)) return BadRequest(new { message = "Unknown currency." }); cur = c; }
            var since = DateTime.UtcNow - TimeSpan.FromDays(Math.Clamp(days, 1, 365));
            var me = CurrentAccountId;
            var rows = MarketDb.RecentSales(since, wcid, itemType, cur, Math.Clamp(limit, 1, 500));
            return Ok(rows.Select(l => Dto(l, me, false)));
        }

        [HttpGet("wallet")]
        public IActionResult Wallet()
        {
            if (!MarketService.Ready) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            var w = MarketDb.GetWallet(me.Value);
            var waiting = MarketDb.Claimable(me.Value);
            return Ok(new
            {
                balances = MarketCurrencies.All.Select(c => new { code = MarketCurrencies.Unit(c), name = MarketCurrencies.Name(c), free = w[c].Free, held = w[c].Held }),
                waiting = waiting.Select(l => Dto(l, me, false)),
            });
        }

        [HttpGet("mine")]
        public IActionResult Mine()
        {
            if (!MarketService.Ready) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            return Ok(MarketDb.ListingsForAccount(me.Value, 200).Select(l => Dto(l, me, false)));
        }

        [HttpGet("characters")]
        public IActionResult Characters()
        {
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            var chars = DatabaseManager.Shard.BaseDatabase.GetCharacters(me.Value, false)
                .Where(c => !c.IsDeleted)
                .Select(c => new { id = c.Id, name = c.Name, online = PlayerManager.GetOnlinePlayer(c.Id) != null })
                .OrderBy(c => c.name);
            return Ok(chars);
        }

        [HttpGet("characters/{charId}/items")]
        public async Task<IActionResult> CharacterItems(uint charId)
        {
            if (!MarketService.Ready) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            List<MarketService.ItemChoice> items;
            try { items = await MarketService.CharacterItems(me.Value, charId); }
            catch (TimeoutException) { return Busy(); }
            catch (Exception ex) { return ReadFailed(charId, ex); }
            if (items == null) return NotFound(new { message = "That character isn't on your account." });
            return Ok(items.OrderBy(i => i.Refusal != null).ThenBy(i => i.Name));
        }

        [HttpGet("price")]
        public async Task<IActionResult> Price([FromQuery] uint charId, [FromQuery] uint itemGuid, [FromQuery] string currency)
        {
            if (!MarketService.Ready) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            if (!TryCurrency(currency, out var c)) return BadRequest(new { message = "Unknown currency." });
            List<MarketService.ItemChoice> items;
            try { items = await MarketService.CharacterItems(me.Value, charId); }
            catch (TimeoutException) { return Busy(); }
            catch (Exception ex) { return ReadFailed(charId, ex); }
            var item = items?.FirstOrDefault(i => i.Guid == itemGuid);
            if (item == null) return NotFound(new { message = "That item isn't on that character." });
            return Ok(MarketPricing.Suggest(item.Snapshot, c));
        }

        public sealed class ListBody
        {
            public uint CharId { get; set; }
            public uint ItemGuid { get; set; }
            public string Currency { get; set; }
            public long Price { get; set; }
            public int Days { get; set; }
            public string Note { get; set; }
        }

        [HttpPost("list")]
        public async Task<IActionResult> List([FromBody] ListBody body)
        {
            if (!MarketService.Enabled) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            if (body == null || !TryCurrency(body.Currency, out var c)) return BadRequest(new { message = "Unknown currency." });
            var (id, msg) = await MarketService.ListFromWeb(me.Value, body.CharId,
                new MarketService.ListRequest { ItemGuid = body.ItemGuid, Currency = c, Price = body.Price, Days = body.Days, Note = body.Note });
            return id > 0 ? Ok(new { id, message = msg }) : BadRequest(new { message = msg });
        }

        public sealed class BuyBody
        {
            public long ListingId { get; set; }
            public long ExpectedPrice { get; set; }
            /// <summary>Optional: the character to record as the buyer (any character on the account can claim).</summary>
            public uint CharId { get; set; }
        }

        [HttpPost("buy")]
        public IActionResult Buy([FromBody] BuyBody body)
        {
            if (!MarketService.Enabled) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            if (body == null || body.ListingId <= 0) return BadRequest(new { message = "No listing." });

            uint charId = 0;
            string name = User?.Identity?.Name ?? $"account {me}";
            if (body.CharId != 0)
            {
                var ch = DatabaseManager.Shard.BaseDatabase.GetCharacters(me.Value, false).FirstOrDefault(x => x.Id == body.CharId && !x.IsDeleted);
                if (ch == null) return BadRequest(new { message = "That character isn't on your account." });
                charId = ch.Id;
                name = ch.Name;
            }
            var r = MarketService.Buy(body.ListingId, me.Value, charId, MarketText.Ascii(name, 64), body.ExpectedPrice, out var listing, HttpContext.Connection.RemoteIpAddress);
            var message = r == BuyResult.Failed && listing != null && listing.Price != body.ExpectedPrice
                ? "The price changed. Check the listing again."
                : MarketService.BuyMessage(r, listing);
            return r == BuyResult.Ok ? Ok(new { message }) : BadRequest(new { message, result = r.ToString() });
        }

        [HttpPost("cancel/{id:long}")]
        public IActionResult Cancel(long id)
        {
            if (!MarketService.Enabled) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            return MarketDb.CancelBySeller(id, me.Value)
                ? Ok(new { message = $"Listing {id} is down. Collect the item in game with /market claim {id}." })
                : BadRequest(new { message = "That isn't one of your listings for sale." });
        }
    }
}
