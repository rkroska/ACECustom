using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using log4net;

using ACE.Entity.Enum;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Market;
using ACE.Server.Network;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Command.Handlers
{
    /// <summary>
    /// /market: wallet, deposit, withdraw, stash, list, unlist, price, buy, claim, search. Database reads and the buy
    /// transaction run off the game thread; anything that moves an item or a bank balance runs on the player's thread.
    /// All output is plain ASCII with "\n" line breaks.
    /// </summary>
    public static class MarketCommands
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(MarketCommands));

        private const string Help =
            "[Market] Selling: sell an item to Tamsin (Market Stash) in the Marketplace. She pays nothing then: it waits in\n" +
            "your stash, where you list it here or on the website. When it sells, the money goes to your bank by itself (to\n" +
            "whichever character of yours is online). Buying in game pays from your bank. Currencies: py, lum, ec.\n" +
            "The market wallet is only needed to buy on the website: /market deposit fills it from your bank.\n" +
            "  /market wallet                         - your market wallet and your recent sales\n" +
            "  /market deposit <amount> <py|lum|ec>   - move from your bank into the wallet (for website buys while offline)\n" +
            "  /market withdraw <amount> <py|lum|ec>  - move from the wallet to your bank\n" +
            "  /market stash                          - what the broker holds for you (numbers to use below)\n" +
            "  /market price <#> [py|lum|ec]          - suggested price for a stash item (or the item you appraised)\n" +
            "  /market list <#> <price> <py|lum|ec> [days] [note] - put a stash item up for sale\n" +
            "  /market unlist <#>                     - take it off sale; it goes back to your stash\n" +
            "  /market search <words>                 - items for sale\n" +
            "  /market buy <#>                        - shows the price and how to confirm; your bank pays\n" +
            // "/market claim" is left out on purpose: it is for staff only (see Claim)
            "To collect what you bought or take a stash item back, use a Market Broker's window: it lists what she\n" +
            "holds for you that is not up for sale; buy an item there to take it, free.\n" +
            "Amounts: 250000, 250k, 1.5m, 2b (a dot for decimals, no commas). New listings can be bought after a short wait.\n" +
            "She refuses packs, part stacks, currency, attuned, retained, earned gems, quest, timed or partly used items.";

        private static void Say(Session session, string msg)
        {
            if (session?.Network == null || string.IsNullOrEmpty(msg)) return;
            var text = MarketText.Ascii(msg.Replace("\r\n", "\n"), 4000).TrimEnd();
            session.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
        }

        private static void Tagged(Session session, string msg) => Say(session, $"{MarketService.Tag} {msg}");

        /// <summary>Runs DB work off the game thread and reports failures to the player.</summary>
        private static void Off(Session session, string what, Action work)
        {
            Task.Run(() =>
            {
                try { work(); }
                catch (Exception ex)
                {
                    log.Error($"{MarketService.Tag} /market {what} failed: {ex}");
                    Tagged(session, "The market could not do that right now.");
                }
            });
        }

        private static void OnPlayer(Player p, Action work) => p.EnqueueAction(new ActionEventDelegate(ActionType.Market_PlayerAction, work));

        [CommandHandler("market", AccessLevel.Player, CommandHandlerFlag.RequiresWorld, 0,
            "Player market: wallet, listings, buying and collecting.", "/market help")]
        public static void HandleMarket(Session session, params string[] parameters)
        {
            var p = session.Player;
            if (p == null) return;
            var sub = parameters.Length > 0 ? parameters[0].ToLowerInvariant() : "";
            var args = parameters.Skip(1).ToArray();

            if (sub == "" || sub == "help") { Say(session, Help); return; }
            if (!MarketService.Ready) { Tagged(session, "The market is not available."); return; }
            if (!MarketThrottle.AllowChat(MarketService.AccountOf(p))) { Tagged(session, "One market command a second, please."); return; }

            switch (sub)
            {
                case "wallet": Wallet(session, p); return;
                case "deposit": Move(session, p, args, deposit: true); return;
                case "withdraw": Move(session, p, args, deposit: false); return;
                case "price": Price(session, p, args); return;
                case "list": case "sell": List(session, p, args); return;
                case "unlist": case "cancel": Cancel(session, p, args); return;
                case "search": case "find": Search(session, args); return;
                case "buy": Buy(session, p, args); return;
                case "claim": case "collect": Claim(session, p, args); return;
                case "stash": case "mine": case "my": Mine(session, p); return;
                default: Tagged(session, $"Unknown command '{MarketText.Ascii(sub, 20)}'. Type /market help."); return;
            }
        }

        private static void Wallet(Session session, Player p)
        {
            var account = MarketService.AccountOf(p);
            Off(session, "wallet", () =>
            {
                var w = MarketDb.GetWallet(account);
                var sb = new StringBuilder("[Market] Wallet:\n");
                foreach (var c in MarketCurrencies.All)
                {
                    var (free, held) = w.TryGetValue(c, out var v) ? v : (0, 0);
                    // exact digits: a short form like 1.5M would hide a small sale landing in a big wallet
                    sb.Append($"  {MarketCurrencies.Name(c)}: {MarketCurrencies.Exact(free, c)}");
                    if (held > 0) sb.Append($" (+{MarketCurrencies.Exact(held, c)} held)");
                    sb.Append('\n');
                }
                var claim = MarketDb.Claimable(account).Count(l => l.State == ListingState.Sold && l.BuyerAccount == account);
                if (claim > 0) sb.Append($"  {claim} bought item(s) waiting: collect them from a Market Broker.\n");
                // what sold lately (a seller who was offline sees here which item went and for how much)
                var sales = MarketDb.RecentSales(account, 7, 5);
                if (sales.Count > 0)
                {
                    sb.Append("Recent sales (last 7 days; the money was credited to this wallet when each sold):\n");
                    foreach (var l in sales)
                        sb.Append($"  {l.SoldAt:MM-dd HH:mm} UTC #{l.Id} {Line(l)}{(l.Tax > 0 ? $", you got {MarketCurrencies.Format(l.Price - l.Tax.Value, l.Currency)}" : "")}\n");
                }
                Say(session, sb.ToString());
            });
        }

        private static bool ReadAmountAndCurrency(Session session, string[] args, out long amount, out MarketCurrency c, string usage)
        {
            amount = 0; c = MarketCurrency.Pyreals;
            if (args.Length < 2) { Tagged(session, usage); return false; }
            if (!MarketCurrencies.TryParseAmount(args[0], out amount))
            {
                Tagged(session, $"'{MarketText.Ascii(args[0], 20)}' isn't an amount. Use whole numbers or k, m, b, t with a dot for decimals: 250000, 250k, 1.5m, 2b.\n{usage}");
                return false;
            }
            if (!MarketCurrencies.TryParse(args[1], out c))
            {
                Tagged(session, $"'{MarketText.Ascii(args[1], 20)}' isn't a currency. Use py (pyreals), lum (luminance) or ec (Enlightened Coins).\n{usage}");
                return false;
            }
            return true;
        }

        private static void Move(Session session, Player p, string[] args, bool deposit)
        {
            var verb = deposit ? "deposit" : "withdraw";
            if (!ReadAmountAndCurrency(session, args, out var amount, out var c, $"Usage: /market {verb} <amount> <py|lum|ec>")) return;
            void Done(string m) => Tagged(session, m);
            OnPlayer(p, () =>
            {
                if (deposit) MarketService.Deposit(p, c, amount, Done);
                else MarketService.Withdraw(p, c, amount, Done);
            });
        }

        /// <summary>The item the player last appraised, if it is in their own inventory.</summary>
        private static WorldObject AppraisedOwnItem(Player p)
        {
            if (!p.CurrentAppraisalTarget.HasValue) return null;
            return p.FindObject(p.CurrentAppraisalTarget.Value, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out _);
        }

        private static void Price(Session session, Player p, string[] args)
        {
            var c = MarketCurrency.Pyreals;
            const string usage = "Usage: /market price <#> [py|lum|ec] (a stash item), or /market price [py|lum|ec] (the item you appraised)";
            if (args.Length > 0 && long.TryParse(args[0].TrimStart('#'), out var stashId) && stashId > 0)
            {
                if (args.Length > 1 && !MarketCurrencies.TryParse(args[1], out c)) { Tagged(session, usage); return; }
                var account = MarketService.AccountOf(p);
                Off(session, "price", () =>
                {
                    var l = MarketDb.GetListing(stashId);
                    if (l == null || l.SellerAccount != account) { Tagged(session, "That item isn't in your stash."); return; }
                    var s = MarketSnapshot.FromJson(l.SnapshotJson);
                    Say(session, PriceText(s, MarketPricing.Suggest(s, c)));
                });
                return;
            }
            if (args.Length > 0 && !MarketCurrencies.TryParse(args[0], out c)) { Tagged(session, usage); return; }
            var item = AppraisedOwnItem(p);
            if (item == null) { Tagged(session, "Appraise (ID) an item in your pack first."); return; }
            var snap = MarketSnapshot.From(item.Biota, item.BiotaDatabaseLock, MarketService.SpellName);
            Off(session, "price", () => Say(session, PriceText(snap, MarketPricing.Suggest(snap, c))));
        }

        private static string PriceText(MarketSnapshot snap, MarketPricing.Suggestion s)
        {
            var sb = new StringBuilder($"[Market] {snap.Name}");
            if (snap.StackSize > 1) sb.Append($" x{snap.StackSize}");
            sb.Append($" in {MarketCurrencies.Name(s.Currency)}:\n");
            if (!s.HasPrices)
            {
                sb.Append($"  Not enough sales to suggest a price yet (it needs {MarketPricing.MinSales} recent sales from at least {MarketPricing.MinSellers} different sellers; {s.Sales} found). /market search <name> shows what others ask.\n");
            }
            else
            {
                sb.Append($"  Quick {MarketCurrencies.Format(s.Quick, s.Currency)} - Fair {MarketCurrencies.Format(s.Fair, s.Currency)} - High {MarketCurrencies.Format(s.High, s.Currency)}\n");
                sb.Append($"  From {s.Sales} sales in the last {MarketPricing.Window.Days} days ({s.Basis}).\n");
            }
            foreach (var comp in s.Closest.Take(3))
                sb.Append($"  sold {comp.SoldAt:yyyy-MM-dd}: {comp.Name}{(comp.StackSize > 1 ? $" x{comp.StackSize}" : "")} for {MarketCurrencies.Format(comp.Price, s.Currency)}\n");
            return sb.ToString();
        }

        private static void List(Session session, Player p, string[] args)
        {
            const string usage = "Usage: /market list <#> <price> <py|lum|ec> [days] [note]. Give the item to the Market Broker first; /market stash shows the numbers.";
            if (!ReadListingId(session, args, out var id, usage)) return;
            if (!ReadAmountAndCurrency(session, args.Skip(1).ToArray(), out var price, out var c, usage)) return;
            var days = 0;
            var noteFrom = 3;
            if (args.Length > 3 && int.TryParse(args[3], out var d)) { days = d; noteFrom = 4; }
            var note = args.Length > noteFrom ? string.Join(" ", args.Skip(noteFrom)) : null;
            // market_min_level is a hand-in rule (the broker checks it): a stashed item lists from chat or the portal alike
            var account = MarketService.AccountOf(p);
            Off(session, "list", () => Tagged(session, MarketService.ListStashed(account, id, c, price, days, note).Message));
        }

        private static void Search(Session session, string[] args)
        {
            var f = new MarketDb.SearchFilter { Text = string.Join(" ", args), Sort = "new", Limit = 15 };
            Off(session, "search", () =>
            {
                var rows = MarketDb.SearchActive(f, out var total);
                if (rows.Count == 0) { Tagged(session, "Nothing for sale matches that."); return; }
                var sb = new StringBuilder($"[Market] {total} for sale{(string.IsNullOrWhiteSpace(f.Text) ? "" : $" matching \"{MarketText.Ascii(f.Text, 40)}\"")} (newest first):\n");
                foreach (var l in rows)
                    sb.Append($"  #{l.Id} {Line(l)} - {l.SellerName}, ends {Ends(l.EndsAt)}\n");
                if (total > rows.Count) sb.Append("  ... more on the website market page.\n");
                sb.Append("Buy with /market buy <listing>.");
                Say(session, sb.ToString());
            });
        }

        private static string Line(MarketListing l)
        {
            var tier = l.Tier.HasValue ? $" [T{l.Tier}]" : "";
            var stack = l.StackSize > 1 ? $" x{l.StackSize}" : "";
            // a stashed row has no price yet
            var price = l.Price > 0 && !ListingState.ReturnsToSeller(l.State) && l.State != ListingState.PendingEscrow ? $" for {MarketCurrencies.Format(l.Price, l.Currency)}" : "";
            return $"{l.Name}{stack}{tier}{price}";
        }

        private static string Ends(DateTime endsAtUtc)
        {
            var left = endsAtUtc - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return "now";
            if (left.TotalDays >= 1) return $"in {(int)left.TotalDays}d {left.Hours}h";
            if (left.TotalHours >= 1) return $"in {(int)left.TotalHours}h {left.Minutes}m";
            return $"in {Math.Max(1, left.Minutes)}m";
        }

        private static bool ReadListingId(Session session, string[] args, out long id, string usage)
        {
            id = 0;
            if (args.Length < 1 || !long.TryParse(args[0].TrimStart('#'), out id) || id <= 0)
            {
                Tagged(session, usage);
                return false;
            }
            return true;
        }

        private static void Buy(Session session, Player p, string[] args)
        {
            if (!ReadListingId(session, args, out var id, "Usage: /market buy <listing> [price currency]")) return;
            long? expected = null;
            MarketCurrency? expectedCur = null;
            if (args.Length > 1)
            {
                if (!MarketCurrencies.TryParseAmount(args[1], out var e)) { Tagged(session, "The price must be a number like 500m."); return; }
                expected = e;
                if (args.Length < 3 || !MarketCurrencies.TryParse(args[2], out var c)) { Tagged(session, "Add the currency too, like: /market buy 12 500m py"); return; }
                expectedCur = c;
            }
            var account = MarketService.AccountOf(p);
            var charId = p.Guid.Full;
            var name = p.Name;
            var ip = session?.EndPoint?.Address;
            Off(session, "buy", () =>
            {
                if (expected == null)
                {
                    // In game the player confirms by repeating the price, so a listing can't change under them.
                    var l = MarketDb.GetListing(id);
                    if (l == null || l.State != ListingState.Active) { Tagged(session, "That listing is no longer for sale."); return; }
                    var wait = MarketService.SecondsUntilBuyable(l);
                    Tagged(session, $"#{l.Id} {Line(l)} from {l.SellerName}. To confirm, type: /market buy {l.Id} {TypedPrice(l.Price)} {MarketCurrencies.Unit(l.Currency).ToLowerInvariant()}" +
                        (wait > 0 ? $" (it is brand new: you can buy it in {wait} seconds)" : ""));
                    return;
                }
                var r = MarketService.Buy(id, account, charId, name, expected, out var listing, ip, expectedCur);
                if (r == BuyResult.PriceChanged)
                    Tagged(session, MarketService.BuyMessage(r, listing));
                else if (r == BuyResult.NotEnoughMoney && listing != null)
                {
                    // in game the bank pays what the wallet lacks (Caleb, 2026-12-13); the price was confirmed above
                    var free = MarketDb.GetWallet(account).TryGetValue(listing.Currency, out var v) ? v.Free : 0;
                    var shortfall = listing.Price - Math.Max(0, free);
                    var price = listing.Price;
                    var cur = listing.Currency;
                    p.EnqueueAction(new ACE.Server.Entity.Actions.ActionEventDelegate(ACE.Server.Entity.Actions.ActionType.Market_PlayerAction,
                        () => MarketService.BuyWithBank(p, id, price, cur, shortfall, ip, m => Tagged(session, m))));
                }
                else
                    Tagged(session, MarketService.BuyMessage(r, listing));
            });
        }

        /// <summary>The shortest form of a price that still reads back as exactly that price (1.5b, else all digits).</summary>
        private static string TypedPrice(long price)
        {
            var s = MarketCurrencies.Short(price).Replace(",", "");
            return MarketCurrencies.TryParseAmount(s, out var back) && back == price ? s : price.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static void Claim(Session session, Player p, string[] args)
        {
            // players collect at a Market Broker's window; the command stays for staff (test tooling uses it)
            if (session.AccessLevel <= AccessLevel.Player) { Tagged(session, "Collect your items from a Market Broker."); return; }

            var account = MarketService.AccountOf(p);
            long? only = null;
            if (args.Length > 0 && args[0].ToLowerInvariant() != "all")
            {
                if (!ReadListingId(session, args, out var id, "Usage: /market claim <#|all>")) return;
                only = id;
            }
            Off(session, "claim", () =>
            {
                // "all" collects what was bought; stash items stay with the broker unless named
                var ids = MarketDb.Claimable(account)
                    .Where(l => only == null ? l.State == ListingState.Sold && l.BuyerAccount == account : l.Id == only)
                    .Select(l => l.Id).ToList();
                if (ids.Count == 0) { Tagged(session, only == null ? "No bought items are waiting for you." : "Nothing to collect on that number."); return; }
                MarketService.ClaimEach(p, new Queue<long>(ids), msg => Tagged(session, msg), "Make room and /market claim all again.");
            });
        }

        private static void Cancel(Session session, Player p, string[] args)
        {
            if (!ReadListingId(session, args, out var id, "Usage: /market unlist <#>")) return;
            // unlisting is an exit (it lets the item be collected), so it follows market_withdraw_enabled like claims
            if (!MarketService.ExitsEnabled) { Tagged(session, "The market is paused."); return; }
            var account = MarketService.AccountOf(p);
            Off(session, "cancel", () =>
            {
                if (MarketDb.CancelBySeller(id, account))
                    Tagged(session, $"#{id} is no longer for sale; it is back in your stash.");
                else
                {
                    var l = MarketDb.GetListing(id);
                    if (l == null || l.SellerAccount != account) Tagged(session, "That isn't one of your listings. /market stash shows your numbers.");
                    else if (l.SoldAt.HasValue) Tagged(session, $"#{id} already sold for {MarketCurrencies.Format(l.Price, l.Currency)}. The money pays into your bank while you are online; until then it waits in your market wallet (/market wallet).");
                    else if (ListingState.ReturnsToSeller(l.State)) Tagged(session, $"#{id} isn't for sale; it is already in your stash. A Market Broker gives it back to you.");
                    else Tagged(session, $"#{id} isn't for sale right now.");
                }
            });
        }

        private static void Mine(Session session, Player p)
        {
            var account = MarketService.AccountOf(p);
            Off(session, "mine", () =>
            {
                var rows = MarketDb.ListingsForAccount(account, 40).Where(l => ListingState.Open.Contains(l.State)).ToList();
                if (rows.Count == 0) { Tagged(session, "The Market Broker holds nothing for you. Give an item to the broker to sell it."); return; }
                var sb = new StringBuilder("[Market] Your stash and listings:\n");
                foreach (var l in rows)
                {
                    var what = l.State switch
                    {
                        ListingState.Active => $"for sale, ends {Ends(l.EndsAt)}",
                        ListingState.PendingEscrow => "going to the broker",
                        ListingState.Stashed or ListingState.Expired or ListingState.Cancelled => "in stash (/market list, or take it back at a Market Broker)",
                        ListingState.Sold when l.SellerAccount == account => $"sold to {l.BuyerName}",
                        ListingState.Sold => "bought, waiting at a Market Broker",
                        ListingState.Claiming or ListingState.Returning => "being delivered",
                        ListingState.Frozen => "held by staff",
                        _ => l.State,
                    };
                    var line = $"  #{l.Id} {Line(l)} - {what}\n";
                    // send whole rows in chunks so a long list never cuts off listing ids
                    if (sb.Length + line.Length > 3500) { Say(session, sb.ToString()); sb.Clear(); }
                    sb.Append(line);
                }
                if (sb.Length > 0) Say(session, sb.ToString());
            });
        }

        // ---------------------------------------------------------------------------------------------------------
        // staff

        [CommandHandler("marketadmin", AccessLevel.Admin, CommandHandlerFlag.None, 1,
            "Player market staff tools.",
            "@marketadmin books | freeze | open | listing <id> | flags [kind]")]
        public static void HandleMarketAdmin(Session session, params string[] parameters)
        {
            var sub = parameters[0].ToLowerInvariant();
            void Out(string m) => CommandHandlerHelper.WriteOutputInfo(session, MarketText.Ascii(m, 4000), ChatMessageType.Broadcast);
            switch (sub)
            {
                case "books":
                    Task.Run(() =>
                    {
                        try
                        {
                            var sb = new StringBuilder("[Market] Books:\n");
                            foreach (var b in MarketService.Books())
                                sb.Append($"  {MarketCurrencies.Name(b.Currency)}: wallets {b.Wallets}, tax {b.Tax}, in {b.DepositsDone}, out {b.WithdrawsNotCancelled}, gap {b.Gap}, journal gap {b.JournalGap} {(b.Balanced ? "[OK]" : "[ERROR]")}\n");
                            sb.Append($"  market_enabled={ServerConfig.market_enabled.Value} market_withdraw_enabled={ServerConfig.market_withdraw_enabled.Value} escrow=0x{MarketService.EscrowGuid:X8}");
                            Out(sb.ToString());
                        }
                        catch (Exception ex) { Out($"[Market] books failed: {ex.Message}"); }
                    });
                    return;
                case "freeze":
                    // TryChange holds the config flush lock, so a reload can't put the old values back
                    if (!ServerConfig.TryChange(() => { ServerConfig.SetValue("market_enabled", false); ServerConfig.SetValue("market_withdraw_enabled", false); }))
                    { Out("[Market] Settings are being saved or reloaded; try again in a moment."); return; }
                    log.Warn($"{MarketService.Tag} frozen by {session?.Player?.Name ?? "console"}");
                    Out("[Market] Frozen: no buying, listing, deposits, withdrawals or claims." + (ServerConfig.SaveAllNow("market_enabled", "market_withdraw_enabled") ? "" : " [WARNING] Not saved to the database yet: it saves within 5 minutes, and a crash before then undoes it."));
                    return;
                case "open":
                    // TryChange holds the config flush lock, so a reload can't put the old values back
                    if (!ServerConfig.TryChange(() => { ServerConfig.SetValue("market_enabled", true); ServerConfig.SetValue("market_withdraw_enabled", true); }))
                    { Out("[Market] Settings are being saved or reloaded; try again in a moment."); return; }
                    log.Warn($"{MarketService.Tag} opened by {session?.Player?.Name ?? "console"}");
                    Out("[Market] Open." + (ServerConfig.SaveAllNow("market_enabled", "market_withdraw_enabled") ? "" : " [WARNING] Not saved to the database yet: it saves within 5 minutes, and a crash before then undoes it."));
                    return;
                case "flags":
                case "outliers":
                    {
                        // @marketadmin flags [kind]: the review log, newest first (also in the log as [BLOCKED] / [FLAG ...])
                        var kind = parameters.Length > 1 ? parameters[1].ToLowerInvariant() : null;
                        Task.Run(() =>
                        {
                            try
                            {
                                var rows = MarketDb.RecentFlags(25, kind);
                                if (rows.Count == 0) { Out(kind == null ? "[Market] The review log is empty." : $"[Market] No '{MarketText.Ascii(kind, 24)}' entries."); return; }
                                var sb = new StringBuilder($"[Market] Review log, newest {rows.Count} (kinds: same_ip_blocked, cheap_sale, dear_sale, repeat_pair, cheap_listing):\n");
                                foreach (var f in rows)
                                {
                                    var line = $"  {f.At:MM-dd HH:mm} {f.Kind} #{f.ListingId} {MarketCurrencies.Format(f.Price, f.Currency)} seller acct {f.SellerAccount}" +
                                        (f.BuyerAccount != 0 ? $", buyer {f.BuyerName} acct {f.BuyerAccount}" : "") + $": {f.Detail}\n";
                                    // whole rows in chunks under Out's 4000-character cut, so no entry is lost
                                    if (sb.Length + line.Length > 3500) { Out(sb.ToString()); sb.Clear(); }
                                    sb.Append(line);
                                }
                                if (sb.Length > 0) Out(sb.ToString());
                            }
                            catch (Exception ex) { log.Error($"{MarketService.Tag} @marketadmin flags failed: {ex.Message}"); Out("[Market] Could not read the review log."); }
                        });
                        return;
                    }
                case "listing":
                    if (parameters.Length < 2 || !long.TryParse(parameters[1].TrimStart('#'), out var id)) { Out("Usage: @marketadmin listing <id>"); return; }
                    Task.Run(() =>
                    {
                        try
                        {
                            var l = MarketDb.GetListing(id);
                            if (l == null) { Out("[Market] No such listing."); return; }
                            Out($"[Market] #{l.Id} {Line(l)}\n  state {l.State}, item 0x{l.ItemGuid:X8} wcid {l.Wcid}\n" +
                                $"  seller {l.SellerName} (acct {l.SellerAccount}, char 0x{l.SellerChar:X8})\n" +
                                $"  buyer {l.BuyerName ?? "-"} (acct {l.BuyerAccount?.ToString() ?? "-"}), tax {l.Tax?.ToString() ?? "-"}\n" +
                                $"  created {l.CreatedAt:u}, ends {l.EndsAt:u}, sold {l.SoldAt?.ToString("u") ?? "-"}, closed {l.ClosedAt?.ToString("u") ?? "-"}");
                        }
                        catch (Exception ex) { Out($"[Market] listing failed: {ex.Message}"); }
                    });
                    return;
                default:
                    Out("Usage: @marketadmin books | freeze | open | flags [kind] | listing <id>");
                    return;
            }
        }
    }
}
