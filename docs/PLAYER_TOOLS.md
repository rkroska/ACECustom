# Player Tools: the portal page for calculators, planners and guides

The web portal has a **Player Tools** page at `#/tools`, listed in the menu under **Pet Guide**. It shows a card for
each tool, with search and a filter for each heading. Anyone can open it, including guests who are not signed in;
each login sees only the tools meant for it.

Tools come from three places:

| Source | What it is | Who changes it |
|---|---|---|
| Built in | An HTML page that ships inside `ACE.Server`. The first one is the **Aug Planner**. | Developers, in code. Admins can rename, re-group, re-level, feature, hide, re-order and reset it. |
| Added here | An admin uploads one HTML page, or adds a link, on **Manage Player Tools**. | Admins, on the portal. |
| From mods | A server mod calls `ModWeb.RegisterTool` (see [MOD_WEB_PAGES.md](MOD_WEB_PAGES.md#player-tools-entries)). | The mod. Admins can change it like a built-in tool. |

The source of truth is [PlayerTools.cs](../Source/ACE.Server/Web/PlayerTools.cs),
[PlayerToolStore.cs](../Source/ACE.Server/Web/PlayerToolStore.cs) and
[PlayerToolsController.cs](../Source/ACE.Server/Controllers/PlayerToolsController.cs).

## Managing the tools

**Staff Tools > Server Management > Manage Player Tools** (`#/tools/manage`, or **Manage tools** on the Player Tools
page). It is open to Admin accounts by default; **Portal Security** can open it to another level.

- **Add a tool**: give it a title and an id. The id is its address (`#/tools/<id>`): lower case letters, digits and
  dashes, at most 48, and it cannot be changed later. Then either:
  - **Upload a page**: one self-contained `.html` file, at most 2 MB. Its scripts and styles must be inside the file
    (or loaded from another site). Uploading a new file replaces the page.
  - **Link**: a portal page (`#/pet-breeding`), a mod's file (`/mods/<mod>/...`, shown inside the portal) or a web
    address (`https://...`, always opens in a new tab). Nothing else is accepted (no `javascript:` or `data:`).
- **Who can see it**: everyone including guests, signed-in players, or a staff level and higher. This only decides who
  sees the card and who can open an uploaded page; it does not protect a link's target.
- **Heading** groups tools for the filter on the page. **Featured** tools come first, with a star. **Hidden** tools are
  listed only on the manage page (the people who manage tools can still open them to check them).
- **Order**: move tools up and down, then **Save order**.
- **Reset** (built-in and mod tools) goes back to how the tool comes. **Delete** (added tools) removes the tool and its
  page.
- Two admins cannot overwrite each other: a save, delete or new order made from an older copy of the page is refused
  with "Reload the page".

## Trusted and sandboxed pages

An uploaded page runs in a **sandbox** unless it is marked **Trusted**:

| | Sandboxed (the default) | Trusted |
|---|---|---|
| Runs as | A page of its own origin | Part of the portal |
| Portal login and API | No: its requests are not signed in | Yes, as whoever opens it, admins included |
| Browser storage (`localStorage`, cookies) | No | Yes |
| Can be set by | Anyone who manages tools | Admin accounts only (anyone can take it away) |

The server sends a sandboxed page with `Content-Security-Policy: sandbox allow-scripts allow-forms allow-popups
allow-modals allow-downloads` and the portal frames it with the same `sandbox` flags, so this also holds when the page
is opened on its own. Mark a page Trusted only if you wrote it or read its code. A tool that saves plans in the
browser, like the Aug Planner, needs Trusted; built-in pages and mod files are always trusted, because they are
server code.

A page that should work in both modes can test for storage first:

```js
const storageOk = (() => { try { localStorage.setItem('t', '1'); localStorage.removeItem('t'); return true } catch { return false } })()
```

## Writing a tool page

- One file. Inline the scripts and styles, or load them from a CDN.
- The portal is dark and frames tools with a dark colour scheme. Add `<meta name="color-scheme" content="dark light">`
  and follow `prefers-color-scheme`, or offer a theme switch.
- Never put text that players typed into the page with `innerHTML`. Use `textContent`.
- Text a tool sends **to the game** must be plain 7-bit ASCII with `\n` line breaks (see `CLAUDE.md`). The page itself
  may use any characters.

## Adding a built-in tool (developers)

1. Put the page in `Source/ACE.Server/Web/PlayerTools/<id>.html`.
2. In `ACE.Server.csproj`, add `<None Remove="Web\PlayerTools\<id>.html" />` and
   `<EmbeddedResource Include="Web\PlayerTools\<id>.html" LogicalName="PlayerTools.<id>.html" />`.
3. Add it to `PlayerTools.BuiltIns` with the same `Resource` name, a title, description, heading, icon and order
   (the Aug Planner is 10).
4. Run the tests: `TheAugPlannerShipsInsideTheServer` checks every built-in loads.

Built-in pages are trusted and served at `/player-tools/<id>`.

## Storage

Saved tools and changes are rows of `ace_auth.portal_player_tool`, one per tool (an uploaded page in its `html`
column). Deleting or resetting a tool leaves its row with no changes and no page, so the tool's revision never goes
back to an old number. The server creates the table the first time it needs it; running
`Database/Updates/Authentication/2026-12-03-00-Portal-Player-Tools.sql` first is optional. If the rows cannot be read
(or read back after a save that failed), the Player Tools list and every tool's page, built-in ones too, answer "try
again in a minute", and saving is refused until the rows can be read again: until then, who may see each tool is not
known. A mod's own files under `/mods/` still open. One server process owns the rows (like the Menu Layout page's).

## Behind a reverse proxy

Saving a tool with an uploaded page sends the page in the request (up to about 3 MB for a 2 MB page; the server takes
up to 8 MB). nginx refuses bodies over 1 MB unless told otherwise, so allow more for the portal, for example
`client_max_body_size 8m;` in its `server` or `location` block. Caddy has no limit by default.

## Addresses

| Address | What it is |
|---|---|
| `GET /api/player-tools` | The caller's tools in page order, the headings, and whether the caller can manage them. Open to guests. |
| `GET /player-tools/<id>` | An uploaded or built-in page. Open to guests when the tool is. |
| `GET /api/player-tools/admin` | Every tool with its saved changes, for Manage Player Tools. |
| `POST /api/player-tools/admin` | Add a tool. |
| `PUT /api/player-tools/admin/<id>` | Change a tool (send the `revision` you loaded). |
| `DELETE /api/player-tools/admin/<id>?revision=<n>` | Delete an added tool, or reset a built-in or mod tool. |
| `PUT /api/player-tools/admin/order` | Put the tools in order: `{ "ids": [...], "revisions": { "<id>": <n> } }`, first = top of the page. All rows are saved in one transaction. |

## How to test

1. Check as a guest (a Release server listens on port 5001 unless `WebPortal.BindPort` says otherwise):
   ```
   curl -i http://localhost:5001/api/player-tools
   curl -i http://localhost:5001/player-tools/aug-planner
   ```
   Expect the Aug Planner in the list, then its page.
2. In the browser, open **Player Tools** as a guest, as a player and as an Admin. Add a page tool and a link, check
   who sees them, feature, hide and re-order them, then delete them.
3. Open an uploaded page that is not trusted and run `localStorage.length` in its frame's console: it should fail.
4. The tests:
   ```
   dotnet test Source/ACE.Server.Tests/ACE.Server.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~PlayerToolsTests
   ```
