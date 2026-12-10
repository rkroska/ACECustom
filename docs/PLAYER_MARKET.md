# Player Market - core design (build notes)

Status file for feature/player-market. Mockup: https://claude.ai/artifact/CBbe71zuEw7U6p5HcpPktn

## Rulings (Caleb, 2026-12-08)
- Market wallet: currency moves bank <-> wallet only in game; buys, holds and payouts touch market tables only.
- Listings start in game OR on the website.
- 1% tax, no listing fee. Buyouts at launch, auctions later.
- Suggested price from comparable sales, per currency.
- Currencies at launch: pyreals, luminance, Enlightened Coins. Market lum payouts are NOT subject to the T16+ bank cap.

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
- Offline move: two-way in-memory gate taken at the top of WorldManager.PlayerEnterWorld (before GetCharacter) and held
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

List (in game or web, online char): game thread validates the item (refusal list), inserts listing(pending_escrow),
removes it from inventory (deferSave), sets Container = escrow guid, saves item with callback -> active.
List (web, offline char): under the market login lock for that character and only if not online: one conditional
UPDATE of the item's Container IID (value = char guid -> escrow guid), invalidate the biota cache for the item,
listing active. Login is refused while the lock is held.
Sweep: pending_escrow -> check the item row's container: escrow -> active, else cancelled.

Buy (web or game): one DB tx: listing active (FOR UPDATE), buyer wallet free >= price, buyer -= price,
seller += price - tax, tax += tax, listing sold, journal rows. No character row touched.

Claim (in game, buyer; or seller for expired/cancelled): conditional UPDATE state sold->claiming; load the item biota
skipping cache; refuse unless its Container is still the escrow guid; create the WorldObject, add to pack, save item
with callback -> claimed. Failure -> back to sold. Sweep: claiming -> item container == escrow ? sold : claimed.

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
  appraised), search, buy (in game: first call shows the price, repeat with the price to buy), claim [id|all], cancel,
  mine. Staff: @marketadmin books | freeze | open | listing <id>.
- MarketController (api/market): status, search, listing/{id} (+ price), history, wallet, mine, characters,
  characters/{id}/items (refusal per item), price, POST list (online via player thread, offline via ListOffline),
  POST buy, POST cancel/{id}. Deposits, withdrawals and claims stay in game.
- Database/Updates/Shard/2026-12-08-00-Player-Market.sql (same as MarketDb.CreateSql; server also creates on start).
- DB tests: ACE_MARKET_DB_TESTS=1 and ACE_CONFIG=<a Config.js>; they use scratch schema ace_market_test only.
Known minors: per-account listing cap can be overrun by two simultaneous posts from an account with no wallet row (the
FOR UPDATE on market_wallet takes no row lock then); claim reads the listing on the player thread (short DB read).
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
