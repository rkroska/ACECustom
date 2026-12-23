using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

using ACE.Database;
using ACE.Server.Managers;
using ACE.Server.Market;

namespace ACE.Server.Web.Controllers
{
    /// <summary>
    /// Player market for the web portal: browse, listing detail, sold history, wallet, my stash and listings, listing a
    /// stashed item, buy, unlist and suggested prices. Items enter only through the Market Broker in game; deposits,
    /// withdrawals and claims stay in game, because they change a character's bank or pack.
    /// </summary>
    [Route("api/market")]
    [MarketThrottle]
    public class MarketController : BaseController
    {
        /// <summary>Rate limit per account (or per address when signed out): a burst of 10, then 2 a second.</summary>
        private sealed class MarketThrottleAttribute : ActionFilterAttribute
        {
            public override void OnActionExecuting(ActionExecutingContext context)
            {
                var user = context.HttpContext.User;
                var idStr = user?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? user?.FindFirst("AccountId")?.Value;
                var key = uint.TryParse(idStr, out var id) ? $"web:{id}" : $"ip:{context.HttpContext.Connection.RemoteIpAddress}";
                if (!MarketThrottle.Allow(key, 10, 2))
                    context.Result = new ObjectResult(new { message = "Too many market requests. Wait a moment and try again." }) { StatusCode = 429 };
            }
        }

        // 409, not 503: the portal client treats any 503 as the whole portal being offline.

        private IActionResult Closed() => StatusCode(409, new { message = MarketService.Ready ? "The market is closed right now." : "The market is not available." });

        private IActionResult ReadFailed(string what, Exception ex)
        {
            Log.Error($"{MarketService.Tag} web {what} failed: {ex.Message}");
            return StatusCode(409, new { message = "The market could not do that right now." });
        }

        /// <summary>States anyone may look at; everything else (the stash, returns, staff holds) is the seller's own.</summary>
        private static readonly HashSet<string> PublicStates = new() { ListingState.Active, ListingState.Sold, ListingState.Claiming, ListingState.Claimed };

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
            /// <summary>The item's ID panel as the game shows it (MarketIdText), on the detail view only.</summary>
            public string IdText { get; set; }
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
                IdText = withItem ? MarketIdText.Build(snap, MarketService.SpellText) : null,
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
            [FromQuery] long? maxPrice, [FromQuery] int? maxWieldReq, [FromQuery] string sort,
            [FromQuery] int? slayer, [FromQuery] uint? imbue, [FromQuery] uint? damageType, [FromQuery] int? weaponSkill, [FromQuery] int? setId,
            [FromQuery] int? minWork, [FromQuery] string spell, [FromQuery] int offset = 0, [FromQuery] int limit = 50)
        {
            if (!MarketService.Ready) return Closed();
            MarketCurrency? cur = null;
            if (!string.IsNullOrEmpty(currency)) { if (!MarketCurrencies.TryParse(currency, out var c)) return BadRequest(new { message = "Unknown currency." }); cur = c; }
            var f = new MarketDb.SearchFilter
            {
                Text = q, ItemType = itemType, Tier = tier, Currency = cur, MaxPrice = maxPrice, MaxWieldReq = maxWieldReq,
                Slayer = slayer, Imbue = imbue, DamageType = damageType, WeaponSkill = weaponSkill, SetId = setId, MinWorkmanship = minWork,
                Spell = spell is { Length: > 64 } ? spell[..64] : spell,
                Sort = sort, Offset = Math.Max(0, offset), Limit = Math.Clamp(limit, 1, 100),
            };
            List<MarketListing> rows;
            int total;
            try { rows = MarketDb.SearchActive(f, out total); }
            catch (Exception ex) { return ReadFailed("search", ex); }
            var me = CurrentAccountId;
            return Ok(new { total, items = rows.Select(l => Dto(l, me, false)) });
        }

        /// <summary>The slayers, weapon skills and sets found on listings for sale, named, for the search filters.</summary>
        [HttpGet("filters")]
        public IActionResult Filters()
        {
            if (!MarketService.Ready) return Closed();
            try
            {
                var (slayers, skills, sets) = MarketDb.FilterValues();
                // CreatureType is a uint enum: IsDefined throws on an int. ToList runs the queries here, inside the try,
                // not later while the response is written
                static string Spaced(string s) => System.Text.RegularExpressions.Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", " ");
                return Ok(new
                {
                    slayers = slayers.Where(v => Enum.IsDefined(typeof(ACE.Entity.Enum.CreatureType), (uint)v))
                        .Select(v => new { id = v, name = Spaced(((ACE.Entity.Enum.CreatureType)v).ToString()) }).OrderBy(x => x.name).ToList(),
                    skills = skills.Where(v => Enum.IsDefined(typeof(ACE.Entity.Enum.Skill), v))
                        .Select(v => new { id = v, name = ACE.Entity.Enum.SkillExtensions.ToSentence((ACE.Entity.Enum.Skill)v) }).OrderBy(x => x.name).ToList(),
                    sets = sets.Select(v => new { id = v, name = SetName(v) ?? $"Set {v}" }).OrderBy(x => x.name).ToList(),
                });
            }
            catch (Exception ex) { return ReadFailed("filters", ex); }
        }

        [HttpGet("listing/{id:long}")]
        public IActionResult Listing(long id)
        {
            if (!MarketService.Ready) return Closed();
            MarketListing l;
            try { l = MarketDb.GetListing(id); }
            catch (Exception ex) { return ReadFailed("listing", ex); }
            var me = CurrentAccountId;
            if (l == null) return NotFound(new { message = "No such listing." });
            // A stash is private: other people see a listing only while it is for sale or once it has sold.
            if (!PublicStates.Contains(l.State) && l.SellerAccount != me && !IsAdmin)
                return NotFound(new { message = "No such listing." });
            var snap = MarketSnapshot.FromJson(l.SnapshotJson);
            MarketPricing.Suggestion price = null;
            if (snap != null)
            {
                try { price = MarketPricing.Suggest(snap, l.Currency, l.Id); }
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
            List<MarketListing> rows;
            try { rows = MarketDb.RecentSales(since, wcid, itemType, cur, Math.Clamp(limit, 1, 500)); }
            catch (Exception ex) { return ReadFailed("history", ex); }
            return Ok(rows.Select(l => Dto(l, me, false)));
        }

        [HttpGet("wallet")]
        public IActionResult Wallet()
        {
            if (!MarketService.Ready) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            Dictionary<MarketCurrency, (long Free, long Held)> w;
            List<MarketListing> waiting;
            try { w = MarketDb.GetWallet(me.Value); waiting = MarketDb.Claimable(me.Value); }
            catch (Exception ex) { return ReadFailed("wallet", ex); }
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
            List<MarketListing> rows;
            try { rows = MarketDb.ListingsForAccount(me.Value, 200); }
            catch (Exception ex) { return ReadFailed("mine", ex); }
            return Ok(rows.Select(l => Dto(l, me, false)));
        }

        [HttpGet("characters")]
        public IActionResult Characters()
        {
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            try
            {
                var chars = DatabaseManager.Shard.BaseDatabase.GetCharacters(me.Value, false)
                    .Where(c => !c.IsDeleted)
                    .Select(c => (c, p: PlayerManager.GetOnlinePlayer(c.Id)))
                    // bank balances only for online characters: only their bank can pay, and only while loaded is it current
                    .Select(x => new
                    {
                        id = x.c.Id, name = x.c.Name, online = x.p != null,
                        bank = x.p == null ? null : MarketCurrencies.All.ToDictionary(MarketCurrencies.Unit, cur => x.p.GetProperty(MarketCurrencies.BankProperty(cur)) ?? 0L),
                    })
                    .OrderBy(c => c.name)
                    .ToList();
                return Ok(chars);
            }
            catch (Exception ex) { return ReadFailed("characters", ex); }
        }

        [HttpGet("price/{id:long}")]
        public IActionResult Price(long id, [FromQuery] string currency)
        {
            if (!MarketService.Ready) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            if (!TryCurrency(currency, out var c)) return BadRequest(new { message = "Unknown currency." });
            try
            {
                var l = MarketDb.GetListing(id);
                if (l == null || l.SellerAccount != me.Value) return NotFound(new { message = "That item isn't in your stash." });
                var snap = MarketSnapshot.FromJson(l.SnapshotJson);
                if (snap == null) return NotFound(new { message = "No price for that item." });
                return Ok(MarketPricing.Suggest(snap, c));
            }
            catch (Exception ex) { return ReadFailed("price", ex); }
        }

        public sealed class ListBody
        {
            public string Currency { get; set; }
            public long Price { get; set; }
            public int Days { get; set; }
            public string Note { get; set; }
        }

        /// <summary>Puts a stashed item up for sale (the item is already with the Market Broker; nothing moves).</summary>
        [HttpPost("list/{id:long}")]
        public IActionResult List(long id, [FromBody] ListBody body)
        {
            if (!MarketService.Enabled) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            if (body == null || !TryCurrency(body.Currency, out var c)) return BadRequest(new { message = "Unknown currency." });
            var (ok, msg) = MarketService.ListStashed(me.Value, id, c, body.Price, body.Days, body.Note);
            return ok ? Ok(new { id, message = msg }) : BadRequest(new { message = msg });
        }

        public sealed class BuyBody
        {
            public long ListingId { get; set; }
            public long ExpectedPrice { get; set; }
            /// <summary>The currency the buyer saw (py, lum, ec); a listing re-priced in another currency is refused.</summary>
            public string ExpectedCurrency { get; set; }
            /// <summary>Optional: the character to record as the buyer (any character on the account can claim).</summary>
            public uint CharId { get; set; }
            /// <summary>Pay what the wallet lacks from the bank of <see cref="CharId"/>, which must be online (Caleb, 2026-12-13).
            /// The server owns an online character's bank, so the buy runs in game; an offline bank is never touched.</summary>
            public bool PayFromBank { get; set; }
        }

        [HttpPost("buy")]
        public async Task<IActionResult> Buy([FromBody] BuyBody body)
        {
            if (!MarketService.Enabled) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            if (body == null || body.ListingId <= 0) return BadRequest(new { message = "No listing." });
            if (!MarketCurrencies.TryParse(body.ExpectedCurrency, out var expectedCurrency)) return BadRequest(new { message = "Say which currency you expect to pay." });

            // the buyer is shown to the seller by character name, never the login name: the chosen character, else the
            // one played last
            List<ACE.Database.Models.Shard.Character> chars;
            try { chars = DatabaseManager.Shard.BaseDatabase.GetCharacters(me.Value, false).Where(x => !x.IsDeleted).ToList(); }
            catch (Exception ex) { return ReadFailed("buy", ex); }
            var ch = body.CharId != 0
                ? chars.FirstOrDefault(x => x.Id == body.CharId)
                : chars.OrderByDescending(x => x.LastLoginTimestamp).FirstOrDefault();
            if (ch == null) return BadRequest(new { message = body.CharId != 0 ? "That character isn't on your account." : "Your account has no characters." });
            var charId = ch.Id;
            var name = ch.Name;
            BuyResult r;
            MarketListing listing;
            try { r = MarketService.Buy(body.ListingId, me.Value, charId, MarketText.Ascii(name, 64), body.ExpectedPrice, out listing, HttpContext.Connection.RemoteIpAddress, expectedCurrency); }
            catch (Exception ex) { return ReadFailed("buy", ex); }
            var priceChanged = listing != null && (listing.Price != body.ExpectedPrice || listing.Currency != expectedCurrency);
            if (r == BuyResult.NotEnoughMoney && body.PayFromBank && listing != null && !priceChanged)
            {
                var p = PlayerManager.GetOnlinePlayer(charId);
                if (p == null || MarketService.AccountOf(p) != me.Value)
                    return BadRequest(new { message = $"{name} isn't logged in, so their bank can't pay. Log them in, or deposit into your market wallet with /market deposit.", result = r.ToString() });
                long free;
                try { free = MarketDb.GetWallet(me.Value).TryGetValue(listing.Currency, out var v) ? v.Free : 0; }
                catch (Exception ex) { return ReadFailed("buy", ex); }
                var shortfall = listing.Price - Math.Max(0, free);
                var done = await MarketService.BuyWithBankFromWeb(p, listing.Id, listing.Price, listing.Currency, shortfall,
                    HttpContext.Connection.RemoteIpAddress, TimeSpan.FromSeconds(20));
                if (done == null)
                    return Accepted(new { pending = true, message = $"Still paying from {name}'s bank. {name} hears the result in game; check My listings and your wallet in a minute." });
                return done.Value.Ok ? Ok(new { message = done.Value.Message }) : BadRequest(new { message = done.Value.Message, result = "BankFailed" });
            }
            var message = r == BuyResult.Failed && priceChanged
                ? "The price changed. Check the listing again."
                : MarketService.BuyMessage(r, listing);
            return r == BuyResult.Ok ? Ok(new { message }) : BadRequest(new { message, result = r.ToString() });
        }

        [HttpPost("cancel/{id:long}")]
        public IActionResult Cancel(long id)
        {
            // unlisting is an exit (it lets the item be collected), so it follows market_withdraw_enabled like claims
            if (!MarketService.ExitsEnabled) return Closed();
            var me = CurrentAccountId;
            if (me == null) return Unauthorized();
            bool cancelled;
            try { cancelled = MarketDb.CancelBySeller(id, me.Value); }
            catch (Exception ex) { return ReadFailed("cancel", ex); }
            return cancelled
                ? Ok(new { message = $"#{id} is no longer for sale; it is back in your stash." })
                : BadRequest(new { message = "That isn't one of your listings for sale." });
        }
    }
}
