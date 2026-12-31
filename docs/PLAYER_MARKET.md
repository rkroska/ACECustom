# Player Market - core design (build notes)

Status file for feature/player-market. Mockup: https://claude.ai/artifact/CBbe71zuEw7U6p5HcpPktn

## Production rollout

Short version of `Source/ACE.Server/readme_server_operations.md` section 6 with the market steps added. The market
ships switched off (`market_enabled` defaults to FALSE), so the deploy itself changes nothing for players.

0. Pre-check on prod (read-only): both queries must return nothing, or only Tamsin's own row
   (`npc-market-broker`). Anything else means the id is taken: stop and pick a new wcid or guid.
   ```sql
   SELECT class_Id, class_Name FROM ace_world.weenie WHERE class_Id = 78781900;
   SELECT guid, weenie_Class_Id FROM ace_world.landblock_instance WHERE guid = 0x7016C0B0;
   ```
1. Pull: `cd /ace/Server && git pull` (after PR 687 is merged).
2. Build: the usual `dotnet publish ... -o /ace/serverbuildstaging` (it builds the portal too).
3. Link Config.js into staging.
4. Maintenance on: `sudo touch /run/ace/maintenance`.
5. Stop the old server and confirm it has exited BEFORE any SQL: `sudo systemctl stop ace-watchdog`, then
   `pgrep -f ACE.Server` must print nothing (see readme_server_operations if it hangs). Maintenance mode alone
   only stops watchdog restarts. The old build treats Tamsin as an ordinary vendor, so if Marketplace loaded
   her while it still ran, a player using her sell tab could sell a stack for a pyreal instead of stashing it.
6. Backup: `sudo /usr/local/bin/backup-mysql-all.sh`.
7. SQL, both files are safe to re-run:
   ```bash
   mysql ace_shard < /ace/Server/Database/Updates/Shard/2026-12-08-00-Player-Market.sql
   mysql ace_world < /ace/Server/Database/Updates/World/2026-12-10-00-Market-Broker-NPC.sql
   ```
   The shard file is optional: the server creates the market tables at startup if they are missing, and adds the
   `unpaid` column to an older `market_wallet`. The world file adds Tamsin and places her in the Marketplace.
8. Swap the build in and `sudo systemctl start ace-watchdog`.
9. Check the log is clean (`tail -n 50 /ace/logs/ace.console.log`). In game as an admin:
   - Tamsin (Market Stash) stands in the Marketplace entry room.
   - `@marketadmin books` reports the books balanced.
   - `@showprops` shows: market_enabled False, market_withdraw_enabled True, market_tax_rate 0,
     market_max_listings_per_account 25, market_max_stash_per_account 100, market_min_level 50,
     market_max_listing_days 14, market_new_listing_delay_seconds 60. Change any of these now if wanted.
10. Turn it on: `@modifybool market_enabled true`.
11. Maintenance off: `sudo rm -f /run/ace/maintenance`.
12. Smoke test with two accounts that share no address: the same-IP rule compares each account's last login IP
    and every online session of both, so log out any other session either account has on a shared network
    (`account.last_Login_I_P_ntoa` in the auth database shows each account's last login address). Hand Tamsin two cheap items and list each for a few pyreals:
    one buy uses up a listing, so each purchase path needs its own. Wait out market_new_listing_delay_seconds
    (60 s by default) after listing, or the buy is refused as too soon. On the buying account, run `/market wallet`
    and `/market withdraw` anything in the pyreal wallet first: the website only pays from the bank when the wallet
    can't cover the price. Then buy one in game and the other on the website, check the buy box says it pays from
    the bank, collect both from a Market Broker, and check the seller's bank was paid twice. Keep a character on the seller's
    account logged in: sale money only pays into a bank while one is online.

Rollback:
- To stop trading, use `@modifybool market_enabled false`. Withdrawals and claims keep working as long as
  `market_withdraw_enabled` is true (`@modifybool market_withdraw_enabled true`), so nothing gets stuck.
  `@marketadmin freeze` stops everything, withdrawals and claims included.
- If the code itself must go back, swap `/ace/serverbuildold` back in. Do not drop the market tables. Stashed items and wallet
  money stay in the shard DB (items sit in the escrow holder, money in `market_wallet`) and come back when the market
  build is redeployed. Remove Tamsin's placement BEFORE the old build starts: the old vendor code ignores the broker
  flag, so her sell tab would buy items for 1 pyreal and destroy them. In the world DB:
  `DELETE FROM landblock_instance WHERE guid = 0x7016C0B0 AND weenie_Class_Id = 78781900;`
  (her weenie row can stay). Re-run `2026-12-10-00-Market-Broker-NPC.sql` to place her again when the market build
  comes back.

## Rulings (Caleb, 2026-12-08)
Later rulings replaced three of these (marked "now"); the rest still hold.
- Market wallet: currency moves bank <-> wallet only in game. Now (2026-12-13): sale money pays straight into the
  seller's bank, and buys pay from the bank (in game, or on the website from a logged-in character's bank).
- Listings start in game OR on the website. Now (2026-12-10): items enter only through Tamsin (Market Stash); listing
  a stashed item works in game or on the website.
- No listing fee. Buyouts at launch, auctions later. Tax was 1%; now 0 (2026-12-10, `market_tax_rate`). If tax is
  ever turned on, record it as an economy sink (EconomyLedger): tax leaves the wallets, so the Economy page would
  otherwise show it as an unexplained supply drop.
- Suggested price from comparable sales, per currency.
- Currencies at launch: pyreals, luminance, Enlightened Coins. Market lum payouts are always banked (only kill luminance can be switched off, per zone).

## Invariant
The item's own biota row is the truth for where an item is. A listing row never moves an item; it only
records intent. Every state change that depends on a save happens in that save's callback.

## Escrow holder (revised after Fable review 2026-12-08)
One container biota (`market_escrow_guid` in `market_config`) with NO Location and Container = its own guid.
- Orphan purge keeps it (its container "exists") and keeps its contents (container exists).
- No landblock can load it (landblock loads need a PositionType 1 row). A Location would be a trap: @televariant into
  that landblock would load the holder and every escrowed item as live objects (Landblock.cs:929, Container.cs:97).
- Escrowed items: Container = holder, no Location/Wielder. Character loads match Container/Wielder = character only.
- Chain walkers in the DB (ItemSearchController) are depth-bounded, so the self-loop is harmless.

## Rules from the Fable review
- Online move: refuse if item.SaveInProgress or player.SaveInProgress. Remove with ConsumeItem + deferSave (client gets
  DeleteObject). TryRemoveFromInventory clears Owner/Container/Placement; set ContainerId = holder and use the callback
  save overload. NEVER Destroy() the item (deletes row, recycles guid). On save failure put it back in the pack and fail
  the listing. Saves with the same key replace each other in the queue (callback never fires): a timer re-reads the item
  row for listings stuck in pending_escrow, not only the startup sweep.
- Offline move (superseded: offline moves and this gate were removed; items enter only through Tamsin's stash): two-way in-memory gate taken at the top of WorldManager.PlayerEnterWorld (before GetCharacter) and held
  until the player is online or login failed. A move refuses while a login is in flight or the character is online or
  logging out or has SaveInProgress. The UPDATE accepts Container = character or a side pack the character holds,
  refuses wielded items, and runs on the serialized shard queue after queued saves.
- Claim: refuse Container-type items at listing time. Before creating, check the player has no possession with that
  guid. If the save fails after the item entered the pack, keep `claiming`, set ChangesDetected = true and retry;
  `claiming -> sold` only if the item never entered a pack, or in the startup sweep. If the pack refuses it, drop the
  WorldObject without Destroy.

## Tables (shard DB, created on first use + Database/Updates/Shard SQL)
- market_config(k, v)
- market_wallet(account_id, currency, free, held) PK(account_id, currency)
- market_wallet_op(id, account_id, char_id, currency, kind deposit|withdraw, amount, state pending|done|cancelled, created_at, finished_at, note)
- market_listing(id, item_guid, wcid, seller_account, seller_char, seller_name, currency, price, state, created_at, ends_at, buyer_account, buyer_char, sold_at, snapshot_json, search cols: name, item_type, tier, wield_req, set_id, note)
- market_journal(id, at, account_id, currency, delta_free, delta_held, reason, ref_id)  -- every wallet change
- market_tax(currency, total)

Listing states: pending_escrow -> active -> sold -> claimed; active -> cancelled/expired -> returned.
`claiming` is a short in-flight state for a claim (sold->claiming->claimed, or expired->returning->returned).

## Flows
Deposit (in game): insert op(pending) -> debit bank in memory under balanceLock, stamp PropertyInt64 MarketLastOpId = op
-> save player biota with callback -> callback ok: tx { wallet.free += amt; op done; journal }.
Startup sweep: pending deposit whose character row has MarketLastOpId >= op id (saved) -> finish; else cancel.

Withdraw (in game): tx { wallet.free -= amt (conditional free >= amt); op pending; journal } -> credit bank in memory,
stamp op -> save with callback -> op done. Sweep: stamp saved -> done; else refund wallet (tx) and cancel.

Stash (in game, Market Broker NPC; superseded the direct "list from inventory" flows, including the offline web move,
which were removed): game thread validates the item (refusal list), inserts listing(pending_escrow), removes it from
inventory (deferSave), sets Container = escrow guid, saves item with callback -> stashed. List (game or web) then only
changes the listing row: stashed -> active.
Sweep: pending_escrow -> check the item row's container: escrow -> stashed, else failed. A failed row whose item later
shows up in escrow moves to stashed (at startup, or at runtime once nobody on the account is online).

Buy (web or game): one DB tx: listing active (FOR UPDATE), buyer wallet free >= price, buyer -= price,
seller += price - tax, tax += tax, listing sold, journal rows. No character row touched.

Claim (in game, buyer; or seller for a stash take-back): conditional UPDATE sold->claiming (buyer) or
stashed/expired/cancelled->returning (seller); load the item biota skipping cache; refuse unless its Container is still
the escrow guid; create the WorldObject, add to pack, save item with callback -> claimed (buyer) or returned (seller).
Failure before the item reaches the pack -> back to where it was. If it is in the pack but will not save, the claim
retries and stays claiming/returning; after 5 tries the copy is taken out of the pack in memory and the listing stays
claiming/returning: only the sweep reopens it (the item flag can't prove no save is still in flight). If it can't be taken out, or a save reported success but its read-back
failed (it may have landed), the item stays in the pack and the listing stays claiming/returning for the sweep and
staff. Sweep: claiming/returning -> item container == escrow ? back to sold/stashed (only once nobody on the account
is online) : claimed/returned; no item row at all -> frozen for staff.
Broker shop (Caleb, 2026-12-12): the broker NPC is a Vendor (weenie type 12, buys nothing). Use opens her window with
only the viewer's items: GiveBackItems(Claimable) = bought and waiting, plus the account's own stash (unlisted,
expired or never listed), first 100, only rows whose container is escrow. They are display copies made from the
escrow biotas (a guid of their own per listing - never the item's, see the note at ShopView: an object created under
a guid the window lists stays unknown to Decal - Value 0, never saved or placed), kept per character in
MarketService.shopViews (pruned after 30 min, guids given back) so appraisal works. Buying one runs ShopBuy -> ClaimEach -> Claim, which re-checks the listing and
the escrow row as /market claim does; the window refreshes afterwards. Her sell tab is the hand-in (Caleb,
2026-12-13: dragging an item onto a vendor opens the sell tab): "selling" pays nothing and runs StashEach -> Stash
for each item, one at a time, with the same refusals as a drag (BrokerTakeRefusal), then refreshes her window.
Players collect only here: `/market claim` refuses them and stays for staff (access level above Player).

Bank first (Caleb, 2026-12-13: "use the bank as long as it's safe"): market_wallet.unpaid is sale money owed to a
bank (Credit proceeds; spending caps it at free). PayOut withdraws min(unpaid, free) per currency to an online
character of the account (CreateWithdrawOp payout: pays unpaid down; CancelOp owes it again), on login, right
after a sale, and from Tick (retry at most every 5 min per account). Lum waits for a luminance-flagged character;
a bank lock waits. In-game /market buy that the wallet can't cover: BuyWithBank = Deposit(shortfall), Buy, and on a
failed buy Withdraw(shortfall) back. Deposited money (website buys) is never paid out by itself. Every bank change
still goes through Deposit / Withdraw ops (saved, stamped, swept). Hand-ins also refuse retained items and earned
augmentation gems; currencies other than py/lum/ec say they can't be sold. The sell tab always releases the client's
sell lock (InventoryServerSaveFailed) so a refused sale can't leave "You can only move one item at a time".

Website buys from the bank (Caleb, 2026-12-13, option B): the buy box lists the account's online characters; when the
wallet is short, POST /api/market/buy with payFromBank and charId runs BuyWithBank on that character's action queue
(BuyWithBankFromWeb) and waits up to 20 s for the outcome (202 if it is still running). An offline character's bank is
never touched, because the server owns a bank only while the character is loaded; with nobody online the website
falls back to the wallet and /market deposit.

## Same-IP block + review log (Caleb, 2026-12-11)

Ruling: no same-IP buying and selling between players; keep price logging for admins; flag very cheap or otherwise
suspicious prices; track everything so it can be reviewed later.

- Buy (chat and web): if the seller's and buyer's known addresses overlap (last login of each account plus every
  online session; loopback ignored), the buy is refused with BuyResult.SameIp and a plain-ASCII message. The check
  fails closed: if the addresses can't be read, the buy is refused as "could not do that right now".
- Review log: table `market_flag` (kind, listing, seller and buyer accounts, price, detail), also in ACE_Log as
  `[BLOCKED]` / `[FLAG kind]`. Kinds: same_ip_blocked (shared address in detail), cheap_sale (under a fifth of the
  usual; "very cheap" under a tenth), dear_sale (over five times), repeat_pair (3+ sales between the same two
  accounts in 7 days), cheap_listing (listed under a fifth of the usual, before anyone buys).
- Staff: `@marketadmin flags [kind]` shows the newest 25 (`outliers` still works as an alias).

## Open
- Suggested price: comps by same wcid/item type/tier, same currency, 60 days, ranked by set and spell overlap.
- Economy supply: add wallets + escrow to supply snapshots.
- Web pages (React) after the core.

## Build state (2026-12-10, session "Marketplace feature analysis [5a4997]")
Done and compiling (Release x64), tests passing (17 unit in MarketTests, 10 DB in MarketDatabaseTests):
- Core: settings (market_*), PropertyInt64.MarketLastOpId = 59600, MarketCurrency, MarketDb, MarketSnapshot, MarketRules,
  MarketService (holder, login/move gate, deposit, withdraw, list online/offline, buy, claim, sweeps, books freeze),
  Player_Market.cs, SerializedShardDatabase.EnqueueWork, WorldManager login gate, Program.cs init.
- MarketPricing: comps (same wcid; tiered gear widens to item type + tier), 60 days, ranked by set + spell overlap,
  quick/fair/high = 25/50/75th percentile per unit; < 5 sales = no prices; PriceWarning < 30% or > 3x fair.
- /market commands (Command/Handlers/MarketCommands.cs): wallet, deposit, withdraw, price, list (item you last
  appraised), search, buy (in game: first call shows the price, repeat with the price to buy), claim [id|all] (staff only), cancel,
  mine. Staff: @marketadmin books | freeze | open | listing <id>.
- MarketController (api/market): status, search, listing/{id} (+ price), history, wallet, mine, characters,
  characters/{id}/items (refusal per item), price, POST list (online via player thread, offline via ListOffline),
  POST buy, POST cancel/{id}. Deposits, withdrawals and claims stay in game.
- Database/Updates/Shard/2026-12-08-00-Player-Market.sql (same as MarketDb.CreateSql; server also creates on start).
- DB tests: ACE_MARKET_DB_TESTS=1 and ACE_CONFIG=<a Config.js>; they use scratch schema ace_market_test only.
Known minors: claim reads the listing on the player thread (short DB read).
- Ledgers: bank <-> wallet moves run under PyrealLedger.SrcMarket ("Market"), an internal source in EconomyLedger, so
  they show as moves, not faucets or sinks. Supply snapshots still count banks only (so flow_net checks stay
  consistent); money sitting in wallets and the tax pool is reported by @marketadmin books, not the economy page.
  Currency items (pyreal notes, lum tokens, coins, keys) can't be listed: they trade through the wallet.
- EconomyLedgerTests (29) fail in this worktree before and after the ledger edit (NRE in test Setup); check against
  upstream master before the PR.
Next, in order:
1. (done 12-10, commit 1819c4165) React pages: components/market (Browse, Listing, Sell, My market, Sold history).
   docs/MOD_WEB_PAGES.md first (portal page, not a mod).
2. Roll-out request to Orchestrator for a local test on Schneenanigans (market_enabled true there only); in-game test of
   deposit, list, buy from a second account, claim, cancel, withdraw, and a crash mid-deposit.
Claims: res hold tree/ACECustom-market (renew). Board item player-market stage build.

## CodeRabbit round 1 (2026-12-10, commit cdefc2dda: 6 major, 8 minor) - all fixed
Full log: C:\Scripting\coord\crlocal-records\cdefc2dda3c114e6cc34684ea4d2cd482f6bb5e6.log
Do not commit while a crlocal run is going (HEAD moving aborts it). After fixes: ONE confirming crlocal run, then /code-review medium.
Major:
1. App.tsx: /market and /market/listing/:id are only in the guest route table; move into the authenticated table
   wrapped in ProtectedRoute pageKey="market" (signed-in players are redirected to /characters today).
2. Claim: MarketDb.SetState(from->to) can throw and leave the character busy; try/catch -> NotBusy + message.
3. Busy gate: make busy[charId] carry the listing/op id + start time; sweep recovery of a pending_escrow listing
   releases only its own reservation (lost save callback otherwise leaves the character busy forever); treat
   entries older than ~5 min as stale.
4. Offline listing: Tick can fail a pending_escrow listing (>10 min) while its queued move can still run. Track
   in-flight offline moves (listing ids) and skip them in the sweep; in the worker, if Pending->Active fails after a
   successful move, try Failed->Active.
5. Claim/startup sweep: a MISSING item row must not close the listing as delivered. Claim: undo to previous state,
   log error for staff. Startup/Tick: missing row (ReadItemContainer null) -> Frozen + log error; only a row that
   exists outside escrow means delivered.
6. Market.tsx browse row: add a real <Link> around the item name (keyboard access); keep row click.
Minor: MarketCurrency.TryParseAmount empty string after suffix strip; MarketPricing.Suggest filter tier before the
limit; CheckBooksAndFreeze sets lastBooks only after a completed check; ListOnline restore-failed message should say
the item could not be put back (staff); MarketService.Web timeout message vs queued; marketUtil trailing zeros only
after a decimal point; MarketTabs stale history/suggestion responses (ignore responses for an old currency).
Done as planned, plus: busy gate entries are owned by a token (a late callback can't release a newer action),
stale after 3 min; tags are op:<id>, listing:<id>, claim:<id>. Claim/return sweep in Tick only acts on rows that left
escrow (or vanished -> frozen). MarketDb.Now is whole seconds (DATETIME rounding put active_at in the future and
made Buy say TooSoon at delay 0: flaky DB tests). 27/27 market tests x4.
Orchestrator: roll-out queued (use SHA of the fixed commit; tell it the new SHA). Test chars +Admin Test Two/Three
(claim with charlease when it says go). Scratch checkout C:\Scripting\ACECustom-marketcheck (detached; its
ClientApp\node_modules is a JUNCTION to the market tree: remove with `cmd /c rmdir`, never rm -rf). Holding
res tree/ACECustom-marketcheck. Do not build in C:\Scripting\ACECustom-market once the server runs it.

## Tax 0% + same-IP filter (Caleb, 2026-12-10)
Caleb: "0% + IP filter" - make trading seamless. market_tax_rate default is now 0 (live setting; a server that
already stored 0.01 needs `@modifydouble market_tax_rate 0`). Each sale stores same_ip=1 when the buyer's and seller's
accounts share an address (last login IP, online session IPs, the buyer's current game/web IP; loopback ignored).
Same-IP sales still show in sold history but are left out of price suggestions (RecentSales forPricing).
EnsureSchema adds the same_ip column to tables made before this change.

## In-game test slot (state 2026-12-10 15:50)
HEAD 0433681c7 (all reviews fixed, 29/29 tests). Orchestrator: option (b) - I switch the server myself from 19:40
local after the QB farm's use ends (19:37). Steps: `coord res list` (no other use on server/Schneenanigans) ->
`coord res hold server/Schneenanigans` -> `coord server switch ACECustom-market` -> test -> switch back to
C:\Scripting\ACECustom-lumwork, release claims, one line to Orchestrator. Background waiter
scratchpad/waitslot.sh wakes me when the slot is free. The market tree is already built (15:41, portal included);
AceManager shows it "selected" (reset refused 423 while others use the server; Orchestrator told).
Test chars: +Admin Test Two / Three (charlease claim --server Schneenanigans, check separate accounts).
Pilot: `pilot call act.chat text="/market wallet"`, `raw.appraise id=<item>` before `/market list`, `chat.recent`,
`inventory`; pass --holder. Market starts disabled: `coord server cmd "modifybool market_enabled true"`.
Pass: deposit, list (game + web), buy, claim, cancel/return, withdraw, offline web listing, restart mid-deposit,
same-IP sale excluded from price data (loopback ignored locally, so expect same_ip=0), leave chars idle in peace.

## In-game test result (2026-12-10 16:35-16:51, Schneenanigans on the market tree, HEAD 0433681c7)
All passed, no bugs found. +Admin Test Two (acct 9363) / Three (acct 9361), separate accounts.
- Wallet, deposit py/lum/ec, withdraw, over-withdraw refused ("You don't have 1 py free").
- /market price (0 of 5 sales -> no suggestion), attuned item refused, list in game (py and lum).
- Search, brand-new delay (TooSoon), own-listing buy refused, stale price refused, price-less buy shows the confirm line,
  buy, claim to pack, second buy refused ("no longer for sale"). Tax 0 in the log.
- Cancel -> returned -> claim back. Books [OK] in all three currencies before and after the restart.
- Restart: deposit 777 sent ~6 s before `coord server stop`; op 7 done, wallet 777 after restart, books balanced.
- Web (curl, local account bonustest 9364 with +Admin Test One moved onto it while offline, then moved back):
  status/wallet/characters/items (refusals for attuned, timers, currency items), offline web list -> item in escrow
  0xF00006C1, double list refused, Two bought it in game and claimed, 3 EC landed in the seller wallet; web cancel ->
  "collect in game". same_ip = 0 on every sale (loopback, as expected).
- Not done: portal UI click-through (classifier blocked moving the portal cookie into the browser pane).
- Leftover local state: listing 4 (Lead Scarab, cancelled) waits for +Admin Test One to `/market claim 4`
  (seller_account set back to 9362); bonustest wallet holds 3 EC.

## CodeRabbit rounds 2-4 (2026-12-10 evening) - for the PR notes
Fixed: late escrow save reopens a failed listing (online path + startup FailedButInEscrow), wallet rows locked in
account order with an exclusive lock and expiry rechecked after the locks, portal item-type values, "1,5M" refused,
a listing that sold before its save callback counts as listed, fresh online check before reopening an abandoned claim.
Known minors left (not fixed, each run finds new ones):
- Inventory read that timed out can still run later on the player thread (cost only).
- Claim recovery waits while any character of the account is online, so a second character can't collect an
  abandoned claim until the first logs out (no loss). An attempt id per claim would close the remaining ms race fully.
- Sort tie-breakers on paginated lists, one timestamp per pricing window, same-wcid sales ahead of substitutes in pricing.
- Extreme config values (market_max_listing_days beyond TimeSpan, reconciliation sum overflow) are not clamped.
- Market DB connection copies ACE's own SslMode=Disabled setting (same as the shard context).
- Portal: amounts are parsed with exact integer maths and the server's rules (no rounding of large suffixed amounts).
Before push: /code-review on the whole branch (HARD RULE), then the PR_CHECKLIST.

## Broker stash redesign (Caleb, 2026-12-10: "should it be deposited manually into an NPC?")
Goal: items enter the market only in person, through a Market Broker NPC; everything else works without moving items.
- Give an item to the Market Broker (PropertyBool MarketBroker, hooked in GiveObjectToNPC like ForgeSmith /
  ParagonCollector: the client is told the give failed, MarketService.Stash moves it). Same refusals as listing today.
  The item is saved into escrow as a listing row in state `stashed` (no price). Broker says what to do next.
- List / re-price / unlist from chat (`/market list <stash#> <price> <cur> [days]`, `/market unlist <#>`) or the web.
  No item moves: only the row state changes (stashed <-> active). Works for offline characters with no row moves.
- Expired or unlisted -> back to `stashed` (relist in one step). Take an item home by
  using the broker (claims as today: online, item created in the pack).
- Removed: offline web listing (DB row move, login lock, offlineMovesInFlight), web pack reads (CharacterItems),
  appraise-and-list from the pack. Online escrow save stays (one path: the broker).
- Stash cap per account (market_max_stash_per_account, default 100) on top of the listing cap.
- Open: broker spawn spots (start with one; easy to add more via landblock_instance SQL).

## Exploit + usability review (Fable, 2026-12-10) - work list
No player-triggered dupe found (buy tx, double claim, deposit/withdraw crash, web IDOR all checked safe).
To do (status in brackets):
1. [ ] Web buy stores the buyer's LOGIN NAME (User.Identity.Name) and shows it to the seller. Use a character name.
2. [ ] Free transfer / RMT channel (0% tax, account-wide wallet). Policy is Caleb's; add a warning log on same-IP or
   far-above-fair sales and `@marketadmin outliers`. Report to Caleb.
3. [ ] Wash trades: pricing counts one sale per item_guid and per buyer/seller pair, needs >= 3 distinct sellers.
4. [ ] Unclaimed purchases eat the seller's listing slots (Open includes sold/claiming). Count seller-owned only.
5. [ ] Listing spam from throwaway accounts: market_min_level gate (live setting).
6. [ ] No rate limit; search/history select snapshot_json. Per-account cooldown; drop snapshot from list queries.
7. [ ] Refusal list separate from trade rules: broker give must apply the give path's own checks.
8. [ ] Claim give-up after save failures leaves a live item: take it back out of the pack.
9. [ ] Cancel refused while market_enabled=false: gate cancel on exits.
10. moot with the broker (offline web listing removed).
Usability: confirm/echo on list, help explains py/lum/ec, short price in buy hint (1.5b), "bank them first" hint,
split "already listed / 25 open", say how long "still finishing" lasts, claim all stops at first full-pack error,
login line "N sold, M waiting", search paging hint + unknown-subcommand message, clearer queued message.

## Build state (2026-12-10 20:00) - resume here

651f7f81a: wash-trade pricing (one sale per item and per seller/buyer pair, 3+ sellers), /market 1 per second,
web API burst 10 then 2/s (429), [OUTLIER] log + @marketadmin outliers, login line, race tests. 34 market tests
pass; built in the market tree itself (the server left it for lumwork). Portal dist built.
snapshot_json kept in list queries (the list icons need it); the rate limit covers the flood risk. Finding 9: unlisting
moves no item, but it is an exit (the item can then be collected), so /market unlist and the web Unlist follow
market_withdraw_enabled like claims and stay open while market_enabled is off.

Next: end-to-end test. Slot asked of the Orchestrator 2026-12-10 20:00. Then: hold db/local, apply
2026-12-10-00-Market-Broker-NPC.sql, restart, and test with +Admin Test One/Two/Three (claim them and
server/Schneenanigans). Check the broker spot in game. Then /code-review, CodeRabbit, and report.

## Build state (2026-12-10 19:30) - superseded

Done in c06fba5ca (built and 31 market tests pass in ACECustom-marketcheck):
- MarketDb stash states, ListFromStash, stash cap via SellerOwned (finding 4), open_item_guid migration.
- MarketService.Stash (broker give), ListStashed, Stashed transitions in the sweeps, claim give-up fix (finding 8);
  ListOffline, the login gate and the WorldManager hook are gone; MarketService.Web.cs deleted.
- Broker: PropertyBool 56400 MarketBroker hooked in GiveObjectToNPC (packs and part stacks refused);
  world SQL 2026-12-10-00-Market-Broker-NPC.sql, wcid 78781900, placed at 0x7016C0B0 (Marketplace entry room,
  coordinates unverified in game).
- Web: GET price/{id}, POST list/{id}; Sell tab lists the stash; web buyer shown by character name (finding 1).
- Chat: /market stash, list <#> <price> <cur> [days] [note], unlist <#>, price <#>, help rewrite, short buy
  price, claim all stops on a full pack and only collects bought items, unknown-subcommand reply.
- Settings: market_max_stash_per_account (100), market_min_level (50).

Still to do: findings 2 (outlier log + @marketadmin outliers), 3 (wash-trade pricing), 6 (1 s cooldown, no
snapshot_json in list queries), 9 (cancel gated on ExitsEnabled?); login line "N sold, M waiting"; forced race
tests; then the end-to-end test (apply the world SQL locally, server slot via the Orchestrator).

## Build state (2026-12-10 18:40) - superseded
Nothing of the broker build is in the code yet (first edit attempt did not apply). Helper for safe edits:
scratchpad ed.py: `from ed import edit; edit(path, [(old, new), ...])` keeps BOM/CRLF, exits on 0 or 2+ matches.
Order:
1. MarketDb: add ListingState.Stashed ("stashed"), add it to Open; SellerOwned = {PendingEscrow, Stashed, Active,
   Expired, Cancelled, Returning, Frozen}; ReturnsToSeller/Listable = Stashed|Expired|Cancelled; InsertListing counts
   SellerOwned (stash cap, finding 4); new ListFromStash(id, account, currency, price, endsAt, note, maxActive) in one tx
   (lock seller pyreal wallet row with INSERT..ON DUPLICATE KEY UPDATE, row FOR UPDATE, count Active vs cap, UPDATE
   state=active, currency, price, active_at, ends_at, note); CancelBySeller and ExpireDue -> Stashed; Claimable adds Stashed.
2. MarketService: ListOnline -> Stash(p, itemGuid, done) (no price; pending_escrow -> Stashed on save; late-save
   reconcile Failed -> Stashed); ResolvePendingEscrow escrow -> Stashed; FailedButInEscrow -> Stashed; ResolveClaimRow
   abandoned Returning -> Stashed; new ListStashed(account, id, req) wrapping ListFromStash + PriceProblem + caps;
   SaveClaim give-up: remove wo from pack in memory (ConsumeItem, deferSave) and set ContainerId=Escrow, no save
   (finding 8); delete ListOffline, offlineMovesInFlight, login gate (TryBeginLogin/EndLogin, movesInFlight) and the
   WorldManager diff; Buy name: never User.Identity.Name (finding 1).
3. Broker: new PropertyBool MarketBroker (pick a free id near ForgeSmith/ParagonCollector), hook in
   Player_Inventory.GiveObjectToNPC like ParagonCollector (send InventoryServerSaveFailed, refuse partial stacks,
   then MarketService.Stash). World SQL weenie + one landblock_instance (spot = ask #56, default Marketplace 0x016C).
4. MarketService.Web: delete CharacterItems + ListFromWeb; controller: drop characters/items + list(char) endpoints,
   add POST list/{id} (from stash), stash = Claimable seller rows; buy records the account's latest character name.
5. Chat: /market stash (list stash), /market list <#> <price> <cur> [days] [note], /market unlist <#>,
   /market price <#>; remove appraise-based listing; help explains py/lum/ec + broker; usability list above.
6. Other findings: 3 pricing dedupe (one per item_guid and buyer/seller pair, >= 3 distinct sellers), 5
   market_min_level, 6 per-account 1 s cooldown + no snapshot_json in list/search/history, 9 cancel gated on exits,
   2 outlier warn log + @marketadmin outliers. Portal: stash tab with list form, remove pack picker.
7. Tests: update DB tests for stashed flow; forced race tests (crossing buys on two threads; late escrow save).
8. Build in scratch C:\Scripting\ACECustom-marketcheck (server runs the market tree!), E2E slot via Orchestrator.

## E2E test on test/caleb-1211 (2026-12-11 01:55-02:20) - resume here

Branch feature/player-market at f871515dc (upstream/master incl. #681 merged; market menu entry is `menu: 'tools'`).
Combined build test/caleb-1211 (bagsim + market) runs on local Schneenanigans until 09:00 for Caleb.
Broker NPC SQL applied to local world DB (78781900 at 0x7016C0B0, visible at 59.5,-36.5 in 0x016C01C3).

Passed in game (+Admin Test Two seller, Three buyer):
- give to broker -> stash with tell; part stack refused with tell; whole stack (46) accepted
- /market stash, price (no comps -> "not enough sales"), list, unlist -> stash, relist other currency, search, 14d default
- buy needs price + currency; wrong currency/price -> "price changed"; brand-new listing delay works
- seller "sold" notice + wallet credit; claim all; take-back claim of a stash item
- chat throttle ("One market command a second")
- restart: stash, listings, wallets intact and consistent; buy/claim work after restart

Not covered:
- pack give: client/Pilot never sent the give (server hook has a message for it)
- login line: needs a relog with a sale waiting
- any signed-in web call: all /api/market endpoints need auth; Caleb's click-through
- late escrow-save / claim give-up paths (would need fault injection)
- graceful restart finished the in-flight deposit and give before shutdown, so recovery sweeps were not exercised

Open:
- confirming local CodeRabbit run (rate limited twice; retry queued), then /code-review on the whole branch
- push / PR need Caleb's OK (ask #55)
