# Web portal review: navigation, mobile, and joining the server

Reviewed 2026-12-07/08 against the live site and upstream master 95346262d.
Branch `feature/portal-howto-mobile`. Portal (client-side) changes only: no server behaviour or database changes.

## The short version

- A new player had no way to learn how to join. The front page was a login box, with no Discord link.
- On a phone the menu took about two thirds of the screen, so guide pages were one word wide.
- Visitors who were not signed in saw player pages listed under "Admin Tools".
- All of the above is fixed on the branch. The biggest thing still open is load size: every visitor downloads the whole portal, staff tools included (2.7 MB, 717 kB compressed).

## What changed on the branch

### How to Play page (`#/how-to-play`, open to everyone)

Server address and port (with copy buttons) and the server's Discord at the top, then a client picker. Each client shows where to get it, its own Discord, its setup steps, and its plugins and problems if it has any. Clients are grouped by what they are. The original game with add-ons: ThwargLauncher (optional Decal) and Rynth. Full replacements: AC:Unreal, Vitaeum and ACGodot. Each card says what it replaces and what you still need. `#/how-to-play?client=unreal` links straight to one. It is linked from the menu, the login page and Beyond Retail.

The page top has only the Infinite Leaftide Discord. Each client has at most one extra help link, named after the Discord server it opens: none for ThwargLauncher + Decal, AC-NewStuff (`discord.gg/VpnYCsGZr6`) for Rynth, Vitaeum and ACGodot, and AC Unreal and VR (`discord.gg/Jb7r59GCjS`) for AC:Unreal. Rynth, AC:Unreal, Vitaeum and ACGodot carry a note that we have not walked through their steps.

To add a client, add an entry to `CLIENTS` in `components/how-to-play/content.ts`. Changing the text needs a portal rebuild.

### Menu

| Group | Pages |
|---|---|
| Start here | How to Play, Beyond Retail, Patch Notes |
| My account | Characters, Leaderboards, Connection History |
| Guides | T11+ Guide, Pet Guide, Dressing Room, Recipes |
| Tools | Player Tools, 3D Showroom, Pet Breeding, Active Bonuses |
| Staff Tools (staff only) | Players, Economy and logs, Events and zones, Content tools, Website, Server |

Every heading is a panel that opens and closes. The panel holding the current page is open, "Start here" starts open, and the portal remembers what you open.

Each visitor sees only the pages they can open. Mod pages still join a group when their heading matches. Discord is in the menu footer. The "Server Status: Online" light was removed because it was always green.

### Phones and tablets

- Below 1024px the menu is a slide-out drawer behind a button, with the page title in a top bar.
- One frame for visitors on How to Play, Recipes and Patch Notes (there were several different ones).
- Stopped guide pages scrolling sideways.
- 3D Showroom stacks the model above the controls (the model had about 15px of width before).
- Lookup Tables stacks its two columns.
- Tapping a text field no longer zooms the whole page on iPhones.
- The login page scrolls on short screens.

## How it was checked

TypeScript check and production build pass. Pages were viewed in a browser at 375px and 1366px wide.

Not checked:
- No real phone, and no rebuilt game server.
- Signed-in and staff pages were checked with a simulated sign-in, so many had no data. They did not scroll sideways, but their layout with real data on a phone is unverified.

## Suggestions not built, in the order I would do them

| # | Suggestion | Why | Size |
|---|---|---|---|
| 1 | Load heavy pages only when opened (3D Showroom, Quest Builder, Zone Control, ledger and economy). Reload once if a page file is missing after a deploy. | First visit on phone data is 717 kB compressed, mostly pages players cannot open. | Half a day |
| 2 | Hide the curation tools and "Content Developer Suite" in the 3D Showroom from non-staff. | Visitors see buttons that will refuse them. The server already blocks the writes. | Small |
| 3 | Give visitors a home page instead of the login box: what the server is, How to Play, Discord, sign in. | Most adverts and links land on the root address. | 1 day |
| 4 | Set a title per page and add a link-preview description and image. | Links pasted into Discord show nothing useful. Hash-style addresses limit what search engines see. | Small to medium |
| 5 | Tidy the menu: move Leaderboards out of "My account" (it is not about your account) and Dressing Room into Tools. | Matches where people look. | Small |
| 6 | Add a search box to Staff Tools and hide the two placeholder pages (Weenie Editor, Console). | About 25 entries. | Small |
| 7 | Show a "use a computer for this" note on Quest Builder on narrow screens. | Its fixed side panel does not fit a phone. | Small |
| 8 | Test signed-in pages on a real phone and turn wide tables into cards where they are hard to read. Start with Characters and Leaderboards. | These are what players open on a phone. | 1 to 2 days |
| 9 | Make How to Play editable from the portal, like Player Tools. | Links and launcher advice change without a release. | 1 day |

## Please confirm before it goes live

1. **Discord invite.** The portal uses `discord.gg/hXqeXuX472`. Your ThwargLauncher server entry has `discord.gg/KtNxP8CaZt`. The page uses the portal one.
2. **Accounts.** The page says an account is created the first time you log in. That is true of the local configuration; production was not checked.
3. **DAT files.** The page assumes stock End of Retail DATs and no custom download.
4. **Plugin and macro rules.** The page only says to ask in Discord. Add your rules if you have them.
5. **Downloads.** The page has direct buttons for the game installer (Archive.org) and the End of Retail files (MEGA), the links emulator.ac publishes. Those are third-party copies of the game files, and if either moves the page needs a new link.
6. **Server address.** `infiniteleaftide.online`, port `9000`, taken from your ThwargLauncher server list.
7. **Approved clients.** The page lists ThwargLauncher + Decal, Rynth, AC:Unreal, Vitaeum and ACGodot. Nobody has walked through the last four on this server for this page, and some of their server field names were not documented. ACGodot's install steps and game-file needs are only in the README inside its zip, which was not downloaded.
8. **Public server list.** ThwargLauncher's list shows InfiniteLeaftide as `game.infiniteleaftide.online:9000` (same machine as the page's address), with Discord `discord.gg/KtNxP8CaZt` and status Development. Check that entry is how you want it, since the classic steps now send players to it.

## Merging with other portal work

A trial merge with `fix/portal-ux-review` has no conflicts. Other open portal branches (armour preview, recipe guide, Beyond Retail, bounties page, menu layout) may touch the menu and were not trial merged. A branch that adds a page now needs a `menu` field in `portalRoutes.ts` if players should see it; without it the page is listed under Staff Tools.
