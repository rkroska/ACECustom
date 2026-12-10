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
    /// /market: wallet, deposit, withdraw, list, price, buy, claim, cancel, mine, search. Database reads and the buy
    /// transaction run off the game thread; anything that moves an item or a bank balance runs on the player's thread.
    /// All output is plain ASCII with "\n" line breaks.
    /// </summary>
    public static class MarketCommands
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(MarketCommands));

        private const string Help =
            "[Market] Commands:\n" +
            "  /market wallet                     - your market wallet\n" +
            "  /market deposit <amount> <py|lum|ec> - move from your bank into the wallet\n" +
            "  /market withdraw <amount> <py|lum|ec> - move from the wallet to your bank\n" +
            "  /market price [py|lum|ec]          - suggested price for the item you last appraised\n" +
            "  /market list <price> <py|lum|ec> [days] - list the item you last appraised\n" +
            "  /market search <words>             - items for sale\n" +
            "  /market buy <listing> [price]      - buy a listing with your wallet\n" +
            "  /market claim [listing|all]        - collect bought or returned items\n" +
            "  /market cancel <listing>           - take your listing down\n" +
            "  /market mine                       - your listings\n" +
            "Amounts take k, m, b and t, e.g. 1.5b.";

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

            switch (sub)
            {
                case "wallet": Wallet(session, p); return;
                case "deposit": Move(session, p, args, deposit: true); return;
                case "withdraw": Move(session, p, args, deposit: false); return;
                case "price": Price(session, p, args); return;
                case "list": case "sell": List(session, p, args); return;
                case "search": case "find": Search(session, args); return;
                case "buy": Buy(session, p, args); return;
                case "claim": case "collect": Claim(session, p, args); return;
                case "cancel": Cancel(session, p, args); return;
                case "mine": case "my": Mine(session, p); return;
                default: Say(session, Help); return;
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
                    sb.Append($"  {MarketCurrencies.Name(c)}: {MarketCurrencies.Format(free, c)}");
                    if (held > 0) sb.Append($" (+{MarketCurrencies.Format(held, c)} held)");
                    sb.Append('\n');
                }
                var claim = MarketDb.Claimable(account).Count;
                if (claim > 0) sb.Append($"  {claim} item(s) waiting: /market claim all\n");
                Say(session, sb.ToString());
            });
        }

        private static bool ReadAmountAndCurrency(Session session, string[] args, out long amount, out MarketCurrency c, string usage)
        {
            amount = 0; c = MarketCurrency.Pyreals;
            if (args.Length < 2 || !MarketCurrencies.TryParseAmount(args[0], out amount) || !MarketCurrencies.TryParse(args[1], out c))
            {
                Tagged(session, usage);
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
            if (args.Length > 0 && !MarketCurrencies.TryParse(args[0], out c)) { Tagged(session, "Usage: /market price [py|lum|ec]"); return; }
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
                sb.Append($"  Not enough sales to suggest a price ({s.Sales} found, {MarketPricing.MinSales} needed).\n");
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
            if (!ReadAmountAndCurrency(session, args, out var price, out var c, "Usage: /market list <price> <py|lum|ec> [days] (lists the item you last appraised)")) return;
            var days = 0;
            if (args.Length > 2 && !int.TryParse(args[2], out days)) { Tagged(session, "Days must be a number."); return; }
            var item = AppraisedOwnItem(p);
            if (item == null) { Tagged(session, "Appraise (ID) the item in your pack first, then /market list."); return; }
            var req = new MarketService.ListRequest { ItemGuid = item.Guid.Full, Currency = c, Price = price, Days = days };
            OnPlayer(p, () => MarketService.ListOnline(p, req, (id, msg) => Tagged(session, msg)));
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
            return $"{l.Name}{stack}{tier} for {MarketCurrencies.Format(l.Price, l.Currency)}";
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
            if (!ReadListingId(session, args, out var id, "Usage: /market buy <listing> [price]")) return;
            long? expected = null;
            if (args.Length > 1)
            {
                if (!MarketCurrencies.TryParseAmount(args[1], out var e)) { Tagged(session, "The price must be a number like 500m."); return; }
                expected = e;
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
                    Tagged(session, $"#{l.Id} {Line(l)} from {l.SellerName}. To buy, type: /market buy {l.Id} {l.Price}");
                    return;
                }
                var r = MarketService.Buy(id, account, charId, name, expected, out var listing, ip);
                if (r == BuyResult.Failed && listing != null && listing.Price != expected)
                    Tagged(session, "The price changed. Check the listing again.");
                else
                    Tagged(session, MarketService.BuyMessage(r, listing));
            });
        }

        private static void Claim(Session session, Player p, string[] args)
        {
            var account = MarketService.AccountOf(p);
            long? only = null;
            if (args.Length > 0 && args[0].ToLowerInvariant() != "all")
            {
                if (!ReadListingId(session, args, out var id, "Usage: /market claim [listing|all]")) return;
                only = id;
            }
            Off(session, "claim", () =>
            {
                var ids = MarketDb.Claimable(account).Select(l => l.Id).Where(x => only == null || x == only).ToList();
                if (ids.Count == 0) { Tagged(session, only == null ? "Nothing is waiting for you." : "Nothing to collect on that listing."); return; }
                ClaimNext(session, p, new Queue<long>(ids));
            });
        }

        /// <summary>Claims one at a time: the next starts when the previous one reports back.</summary>
        private static void ClaimNext(Session session, Player p, Queue<long> ids)
        {
            if (ids.Count == 0) return;
            var id = ids.Dequeue();
            OnPlayer(p, () => MarketService.Claim(p, id, msg =>
            {
                Tagged(session, msg);
                if (ids.Count > 0) ClaimNext(session, p, ids);
            }));
        }

        private static void Cancel(Session session, Player p, string[] args)
        {
            if (!ReadListingId(session, args, out var id, "Usage: /market cancel <listing>")) return;
            if (!MarketService.Enabled) { Tagged(session, "The market is closed."); return; }
            var account = MarketService.AccountOf(p);
            Off(session, "cancel", () =>
            {
                if (MarketDb.CancelBySeller(id, account))
                    Tagged(session, $"Listing #{id} is down. Collect the item with /market claim {id}.");
                else
                    Tagged(session, "That isn't one of your listings for sale.");
            });
        }

        private static void Mine(Session session, Player p)
        {
            var account = MarketService.AccountOf(p);
            Off(session, "mine", () =>
            {
                var rows = MarketDb.ListingsForAccount(account, 40).Where(l => ListingState.Open.Contains(l.State)).ToList();
                if (rows.Count == 0) { Tagged(session, "You have no open listings."); return; }
                var sb = new StringBuilder("[Market] Your listings:\n");
                foreach (var l in rows)
                {
                    var what = l.State switch
                    {
                        ListingState.Active => $"for sale, ends {Ends(l.EndsAt)}",
                        ListingState.PendingEscrow => "going into escrow",
                        ListingState.Sold when l.SellerAccount == account => $"sold to {l.BuyerName}",
                        ListingState.Sold => "bought, waiting for /market claim",
                        ListingState.Expired => "expired, /market claim to get it back",
                        ListingState.Cancelled => "taken down, /market claim to get it back",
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
            "@marketadmin books | freeze | open | listing <id>")]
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
                    ServerConfig.SetValue("market_enabled", false);
                    ServerConfig.SetValue("market_withdraw_enabled", false);
                    log.Warn($"{MarketService.Tag} frozen by {session?.Player?.Name ?? "console"}");
                    Out("[Market] Frozen: no buying, listing, deposits, withdrawals or claims.");
                    return;
                case "open":
                    ServerConfig.SetValue("market_enabled", true);
                    ServerConfig.SetValue("market_withdraw_enabled", true);
                    log.Warn($"{MarketService.Tag} opened by {session?.Player?.Name ?? "console"}");
                    Out("[Market] Open.");
                    return;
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
                    Out("Usage: @marketadmin books | freeze | open | listing <id>");
                    return;
            }
        }
    }
}
