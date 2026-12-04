# Mod web pages: how to add pages, menu entries and API calls to the portal

A server mod can put its own page in the web portal and answer its own web requests through
`ACE.Server.Web.ModWeb`. **No portal code is changed** for a mod: don't add React components, routes or controllers
to `ACE.WebPortal` or `ACE.Server` for a mod's page.

This is written for people and for AI coding assistants (Claude and others). The source of truth is
[ModWeb.cs](../Source/ACE.Server/Web/ModWeb.cs) and
[ModWebController.cs](../Source/ACE.Server/Controllers/ModWebController.cs).

## The calls

```csharp
string RegisterFiles(string mod, string folder, AccessLevel? minAccess = null)

void RegisterPage(string mod, string key, string title, string path = "", string section = null,
    string icon = null, AccessLevel? minAccess = null, int order = 0)

void RegisterApi(string mod, string route, Func<ModWebRequest, ModWebResponse> handler,
    AccessLevel? minAccess = null, params string[] methods)

void RegisterTool(string mod, string key, string title, string description = null, string path = "",
    string category = null, string icon = null, AccessLevel? minAccess = null, int order = 0)

void Unregister(string mod)
```

| Call | What it does | Address |
|---|---|---|
| `RegisterFiles` | Serves a folder of the mod's own files (html, js, css, json, images). Returns the address. | `/mods/<mod>/` |
| `RegisterPage` | Adds a portal menu entry that opens one of those files inside the portal. `path` is the file inside the folder (`""` = `index.html`). | `#/mod/<mod>/<key>` |
| `RegisterApi` | Calls your handler for one route, with the caller's portal login. | `/api/mods/<mod>/<route>` |
| `RegisterTool` | Adds a card to the portal's **Player Tools** page that opens one of those files inside the portal (see [Player Tools entries](#player-tools-entries)). | `#/tools/<mod>.<key>` |
| `Unregister` | Removes everything this mod registered. Call it when the mod stops. | |

- `mod` and `key`: letters, digits and dashes, starting with a letter or digit, at most 48 characters. They are
  stored in lower case. The name `pages` is reserved. A bad name, a missing title or folder, or a `path` containing
  `..` or `://` throws `ArgumentException`.
- Each mod has **one** folder, each `mod` + `key` is one menu entry (and, separately, one player tool), and each
  `mod` + `route` is one API call. Registering the same one again **replaces** it.
- A route is matched exactly, ignoring case and outer slashes. It may contain slashes (`signups/list`); `""` is the
  mod's root, `/api/mods/<mod>`. There are no wildcards or path parameters: use the query string.
- `methods` defaults to `GET`. A route that takes two methods needs **one** registration naming both
  (`..., null, "GET", "POST"`). `GET`, `HEAD`, `POST`, `PUT`, `PATCH`, `DELETE` and `OPTIONS` can be used. A `GET`
  registration does not answer `HEAD`.
- Registering only fills a list, so it works whether or not the portal has finished starting.

## File layout

Keep the web files in their own sub-folder of the mod and register **only that folder**:

```
Mods/MyMod/
    MyMod.dll
    Meta.json
    Settings.json        <- not served
    site/                <- registered with RegisterFiles
        index.html
        app.js
        live.json        <- data the mod rewrites while it runs
```

**Everything in the registered folder can be downloaded** by anyone who passes its `minAccess`, whether or not a page
links to it. Never register the mod's own folder: that would publish its settings, logs and DLL. Links (symlinks or
junctions) placed inside the folder are followed.

- A folder address serves its `index.html`. A folder asked for without the trailing slash is redirected to it.
- Use relative links inside the page (`app.js`, `live.json`), and absolute addresses for the API
  (`/api/mods/mymod/...`).
- Files are read from disk on every request and sent with `Cache-Control: no-cache`, so a rewritten file shows up
  without a restart. If the mod rewrites a file on a timer, write a temporary file and move it over the old one, so a
  request never reads half a file. Files in a folder with a `minAccess` are also marked `private`.
- The content type comes from the file extension, and `X-Content-Type-Options: nosniff` stops the browser guessing
  another. Give pages, scripts and styles their normal extensions; an unknown one is sent as a plain download type.
- On Linux, file names are case-sensitive.

## Who can see what

`minAccess = null` means anyone, including guests who are not signed in. Any `AccessLevel` means signed in at that
level or higher (`AccessLevel.Player` = any signed-in player).

**The three registrations are checked separately. Set `minAccess` on each one that needs it.**

| `minAccess` on | Protects |
|---|---|
| `RegisterPage` | Only whether the menu lists the entry. It does **not** protect the file or any API call. |
| `RegisterFiles` | Every file in the folder (one level for the whole folder). |
| `RegisterApi` | That one route. |
| `RegisterTool` | Only whether the Player Tools page lists the card, like `RegisterPage`. |

A staff-only page therefore needs the level on its files if they hold anything private, and **always** on the API
calls that return private data or change something. One mod name has one level for all its files, so put data that
only some viewers may see behind an API call instead of in a file.

The login is the portal's own (an HTTP-only `ilt_auth_token` cookie, or the same token as a `Bearer` header). The
access level is the one the account had when it signed in; a login lasts 8 hours. `AccessLevel` is the only built-in
check: for finer rules (one account, your own staff list) check `req.AccountId` or `req.AccessLevel` in the handler.
Never trust an account id or name sent by the page.

## Security: a mod page is part of the portal

A mod page is served from the same site as the portal, so its script can call **any** portal API as whoever is
looking at it, including an admin. Treat it as portal code:

- Never put player-controlled text (character names, chat, item names, form input, query strings) into the page with
  `innerHTML` or string-built HTML. Use `textContent` or DOM methods.
- Don't load scripts from other sites.
- Make every change with `POST`, `PUT`, `PATCH` or `DELETE`, never `GET`. There is no anti-forgery token: the
  protection against other sites is the login cookie's `SameSite=Strict`, and other sub-domains of the portal's
  domain count as the same site.
- Validate everything in the handler. Anyone can send any request to it without your page.

## Writing handlers

`ModWebRequest` gives the handler:

| Property | Meaning |
|---|---|
| `Method`, `Route` | The HTTP method, and the route in lower case. |
| `Query` | Query string values, names ignoring case. A repeated name arrives joined with commas. |
| `Body`, `BodyAs<T>()` | The body as UTF-8 text (empty for `GET`). `BodyAs<T>()` reads JSON with camelCase names (case ignored) and returns `null` when empty or invalid. |
| `SignedIn`, `AccountId`, `AccountName`, `AccessLevel` | The caller. When not signed in, `AccessLevel` is `Player`: check `SignedIn`. |

Request headers, cookies and the caller's IP address are not passed in.

Answer with `ModWebResponse.Json(value, status)` (camelCase), `ModWebResponse.Text(text, status, contentType)`,
`ModWebResponse.Error(status, message)` (`{ "message": ... }`) or `ModWebResponse.NotFound()`. A handler can set the
status, content type and body, but no other headers. Every handler answer is sent with `Cache-Control: no-store`.

- Handlers run on **web request threads**, several at once, and they are synchronous. Keep them quick and
  thread-safe. Protect your own data with a lock or concurrent collections.
- **Never change game objects from a handler.** Hand the work to the world thread with
  `WorldManager.ActionQueue.EnqueueAction`. The handler should not wait for it: answer "accepted" and let the page
  read the result later. For reads, prefer a snapshot that the mod builds on its own and the handler only returns.
- Don't run slow database queries on every request. Guests can call a public route as often as they like, and
  mod calls have no rate limit of their own.
- Text a handler sends **to the game** (chat, item names, appraisal text) must be plain 7-bit ASCII with `\n` line
  breaks; see the project rules in `CLAUDE.md`. Web pages themselves may use any characters.

## A complete example

`site/index.html`:

```html
<!doctype html>
<meta charset="utf-8">
<meta name="color-scheme" content="dark light">
<title>Sign-up</title>
<h1>Sign-up</h1>
<p>Signed up so far: <span id="count">?</span></p>
<input id="name" maxlength="40" placeholder="Name">
<button id="send">Sign up</button>
<p id="message"></p>
<script src="app.js"></script>
```

`site/app.js`:

```js
const show = (id, text) => { document.getElementById(id).textContent = text } // textContent, never innerHTML

async function refresh() {
  const r = await fetch('/api/mods/mymod/status')
  if (r.ok) show('count', (await r.json()).count)
}

document.getElementById('send').addEventListener('click', async () => {
  const r = await fetch('/api/mods/mymod/signup', {
    method: 'POST',
    body: JSON.stringify({ name: document.getElementById('name').value }),
  })
  const data = await r.json().catch(() => ({}))
  show('message', r.ok ? 'Signed up.' : data.message || 'Sign in to the portal first.')
  refresh()
})

refresh()
```

The mod (`PatchClass.cs`, in the usual `BasicMod` / `BasicPatch` mod template, with its usual global usings):

```csharp
using System.Collections.Concurrent;
using ACE.Entity.Enum;
using ACE.Server.Web;

namespace MyMod;

public class SignupForm
{
    public string Name { get; set; }
}

public class PatchClass(BasicMod mod, string settingsName = "Settings.json") : BasicPatch<Settings>(mod, settingsName)
{
    private static readonly ConcurrentDictionary<uint, string> Signups = new();

    public override Task OnWorldOpen()
    {
        var site = Path.Combine(ModManager.ModPath, "MyMod", "site");
        ModWeb.RegisterFiles("mymod", site);
        ModWeb.RegisterPage("mymod", "signup", "Sign-up", icon: "users");

        // GET /api/mods/mymod/status - public
        ModWeb.RegisterApi("mymod", "status", req => ModWebResponse.Json(new { count = Signups.Count }));

        // POST /api/mods/mymod/signup - signed-in players only
        ModWeb.RegisterApi("mymod", "signup", req =>
        {
            var name = req.BodyAs<SignupForm>()?.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 40)
                return ModWebResponse.Error(400, "Send a name of 1 to 40 characters.");
            Signups[req.AccountId!.Value] = name; // the mod's own data, so no world thread needed
            return ModWebResponse.Json(new { ok = true });
        }, AccessLevel.Player, "POST");

        return base.OnWorldOpen();
    }

    public override void Stop()
    {
        ModWeb.Unregister("mymod");
        base.Stop();
    }
}
```

A handler that has to change the game queues the change instead
(`using ACE.Server.Managers;` and `using ACE.Server.Entity.Actions;`):

```csharp
WorldManager.ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.GameMessage_Unknown, () =>
{
    // runs on the world thread
}));
return ModWebResponse.Json(new { accepted = true }, 202);
```

**Always `Unregister` in `Stop`.** Without it, a stopped mod's pages and handlers stay registered, and old handlers
keep running the old copy of the mod until something replaces them.

## Menu entries

- `section` groups entries under a heading in the player menu. With none, they go under **Community**, between the
  player pages and the admin tools. Lower `order` comes first, then title.
- A heading holds at most 40 characters: a longer `section` is cut, and control characters become spaces.
- What a mod registers is only the default. An Admin can move any mod page on **Admin Tools > Server Management >
  Menu Layout**: to the player menu or Admin Tools, under an existing or new heading, in any order. The choice is
  saved on the server (`ace_auth.portal_mod_menu_layout`) and survives restarts and mod reloads; **Reset to mod
  default** removes it. A page nobody moved stays where its mod put it.
- Only the Menu Layout page puts a mod page in Admin Tools. A `section` named like a built-in admin heading (such as
  `Content Tools`) is still a player-menu heading.
- **Where a page is listed never changes who sees it.** That is `minAccess`, so set it for the people who should see
  the page wherever an Admin puts it. A page open to guests or players stays open to them under Admin Tools.
- `/api/mods/pages` returns the caller's pages in menu order, each with its `area` (`player` or `admin`) and the
  heading it is listed under in `section`.
- `icon` is one of: `puzzle` (default), `calendar`, `schedule`, `trophy`, `game`, `party`, `event`, `map`, `star`,
  `swords`, `fish`, `gift`, `users`, `chart`, `scroll`, `clock`, `shield`. Unknown names get the puzzle piece.
- The portal reads the list when the menu first appears, when a mod page is opened and when the login changes. After
  loading or reloading a mod, **refresh the browser** to see the menu change.
- Pages inside the portal are framed with a dark colour scheme, so pages that follow `prefers-color-scheme` render
  dark. "Open on its own" opens the same file without the portal around it.

## Player Tools entries

The portal has a **Player Tools** page (`#/tools`, under Pet Guide in the menu) for calculators, planners and
guides. Some ship with the server, admins add their own on **Admin Tools > Server Management > Manage Player
Tools**, and a mod adds one with `RegisterTool`:

```csharp
ModWeb.RegisterFiles("mymod", site);
ModWeb.RegisterTool("mymod", "loot", "Loot Calculator",
    "Work out what a run of kills drops on average.", path: "loot.html",
    category: "Hunting", icon: "calculator");
```

- The card opens `/mods/<mod>/<path>` inside the portal at `#/tools/<mod>.<key>`, so register the folder with
  `RegisterFiles` too. `path` is a file name (its parts are URL-encoded in the link). Like a mod page, the file runs
  as part of the portal (the same security rules apply).
- `description` is the line under the title (at most 400 characters). `category` is the heading players can filter
  by (`null` = `General`, at most 40 characters). Lower `order` comes first; the built-in tools start at 10.
- `icon` is a mod page icon name (above) or one of `wrench`, `calculator`, `sparkles`, `book`, `flask`, `paw`,
  `coins`, `hammer`, `compass`.
- `minAccess` only decides who sees the card. The file keeps the level its folder was registered with.
- A tool is not a menu entry: register a page too if the mod also wants one in the menu.
- An admin can rename, re-group, re-level, feature, hide or re-order a mod's tool on Manage Player Tools. The change is
  kept in `ace_auth.portal_player_tool` while the mod is away and applies again when it is back. **Reset** removes it.
- `Unregister` removes the tool along with everything else. Players see the change the next time the page loads.

See [PLAYER_TOOLS.md](PLAYER_TOOLS.md) for the page itself.

## What the caller gets back

| Status | When |
|---|---|
| 404 | Unknown mod, file or route, or the handler returned `null`. |
| 405 | The route exists but not for this method. |
| 401 | A sign-in is needed. |
| 403 | Signed in, but the level is too low. |
| 413 | The request body is over 1 MB. |
| 500 | The handler threw. The error is in the server log, tagged `[MOD WEB]`. |
| 503 | The portal is switched off (`enable_web_portal`). This covers mod files and API calls too. |

## How to test

1. Build the mod, copy it into the server's mods folder (with `site/`), and load or restart it
   (`/mod restart MyMod`). The log shows a `[MOD WEB]` line for each registration.
2. Find the portal's address in the `[WEB PORTAL] ... Listening at` log line. Unless `WebPortal.BindPort` is set in
   `Config.js`, a Release server uses port 5001 and a Debug build port 5000. The examples below use 5001.
3. Check as a guest:
   ```
   curl -i http://localhost:5001/api/mods/pages
   curl -i http://localhost:5001/mods/mymod/
   curl -i http://localhost:5001/api/mods/mymod/status
   curl -i -X POST http://localhost:5001/api/mods/mymod/signup
   ```
   Expect your public menu entries only, then the page, then the data, then `401` for the sign-up. In Windows
   PowerShell type `curl.exe`.
4. In the browser, check the menu entry and the page as a guest, as a player, and at each staff level that matters.
   For **everything private**, request the file and API addresses directly as a guest and as a player: a hidden menu
   entry proves nothing.
5. Disable the mod (`/mod disable MyMod`): the addresses should answer 404, and the menu entry should be gone after
   a refresh. If they still answer, `Unregister` isn't being called.

While working on the portal itself, `npm run dev` in `Source/ACE.WebPortal/ClientApp` forwards `/api`, `/mods`,
`/player-tools` and `/hubs` to `localhost:5001`. The portal's own tests for this feature:

```
dotnet test Source/ACE.Server.Tests/ACE.Server.Tests.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~ModWebTests
```

## Mods that must also run on older servers

A mod that calls `ModWeb` directly fails to load on a server built before it. To support both, look the type up by
name and call it by reflection. `Invoke` needs **every** parameter, including the optional ones:

```csharp
var modWeb = typeof(ACE.Server.Web.WebPortalHost).Assembly.GetType("ACE.Server.Web.ModWeb");
if (modWeb != null)
{
    modWeb.GetMethod("RegisterFiles")!.Invoke(null, new object[] { "mymod", site, null });
    modWeb.GetMethod("RegisterPage")!.Invoke(null,
        new object[] { "mymod", "signup", "Sign-up", "", null, "users", null, 0 });
    // Player Tools, on servers that have it:
    modWeb.GetMethod("RegisterTool")?.Invoke(null,
        new object[] { "mymod", "loot", "Loot Calculator", null, "loot.html", "Hunting", "calculator", null, 0 });
}

// and in Stop():
modWeb?.GetMethod("Unregister")!.Invoke(null, new object[] { "mymod" });
```

This covers files, menu entries and player tools. `RegisterApi` takes a handler typed with `ModWebRequest` and `ModWebResponse`,
which don't exist on an older server, so a mod that needs API calls is simplest when it requires a server with
`ModWeb`.
