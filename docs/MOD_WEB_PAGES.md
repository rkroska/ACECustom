# Mod web pages

Server mods can add their own pages and API calls to the web portal through `ACE.Server.Web.ModWeb`, with no portal
code per mod. A mod can:

| Call | What it does | Address |
|---|---|---|
| `ModWeb.RegisterFiles(mod, folder, minAccess)` | Serves a folder of the mod's own files (html, js, css, json, images). Files are read on every request, so the mod can rewrite data files while the server runs. | `/mods/<mod>/` |
| `ModWeb.RegisterPage(mod, key, title, path, section, icon, minAccess, order)` | Adds a portal menu entry that opens one of those files inside the portal, under the portal's menu. | `#/mod/<mod>/<key>` |
| `ModWeb.RegisterApi(mod, route, handler, minAccess, methods...)` | Answers requests with the caller's portal login handed in. | `/api/mods/<mod>/<route>` |
| `ModWeb.Unregister(mod)` | Removes everything the mod registered. Call it when the mod stops (hot reload). | |

Names (`mod`, `key`) are lower case letters, digits and dashes. `pages` is reserved.

## Who can see what

`minAccess` is `null` for anyone, including guests who are not signed in. Any `AccessLevel` means signed in at that
level or higher (`AccessLevel.Player` = any signed-in player). The menu only lists pages the current login may open, and
the server checks again on every file and API request.

A page shown inside the portal is on the same site, so its own `fetch('/api/mods/<mod>/...')` calls carry the portal
login cookie: the handler sees `SignedIn`, `AccountId`, `AccountName` and `AccessLevel`.

## Example

```csharp
using ACE.Entity.Enum;
using ACE.Server.Web;

public override Task OnWorldOpen()
{
    var site = Path.Combine(ModManager.ModPath, "MyMod", "site");    // index.html, app.js, data.json ...
    ModWeb.RegisterFiles("mymod", site);
    ModWeb.RegisterPage("mymod", "board", "Boss Timers", icon: "clock");

    // GET /api/mods/mymod/status - public
    ModWeb.RegisterApi("mymod", "status", req => ModWebResponse.Json(new { up = true }));

    // POST /api/mods/mymod/signup - signed-in players only
    ModWeb.RegisterApi("mymod", "signup", req =>
    {
        var form = req.BodyAs<SignupForm>();
        if (form == null)
            return ModWebResponse.Error(400, "Send a name.");
        // Game changes go to the world thread, never straight from the request thread.
        WorldManager.ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.GameMessage_Unknown,
            () => Signups.Add(req.AccountId!.Value, form.Name)));
        return ModWebResponse.Json(new { ok = true });
    }, AccessLevel.Player, "POST");

    return base.OnWorldOpen();
}

public override void Stop()
{
    ModWeb.Unregister("mymod");
    base.Stop();
}
```

In the page: `fetch('/api/mods/mymod/signup', { method: 'POST', body: JSON.stringify({ name }) })`.

## Rules for handlers

- They run on web request threads. Keep them quick and thread-safe; hand game changes to `WorldManager.ActionQueue`.
- A thrown exception is logged and answered with 500. Request bodies are capped at 1 MB.
- Answers are never cached (`Cache-Control: no-store`); files are sent with `Cache-Control: no-cache`.
- Pages inside the portal are framed with a dark colour scheme, so pages that follow `prefers-color-scheme` render dark.

## Menu icons

`icon` is one of: `puzzle` (default), `calendar`, `schedule`, `trophy`, `game`, `party`, `event`, `map`, `star`,
`swords`, `fish`, `gift`, `users`, `chart`, `scroll`, `clock`, `shield`. Pages without a `section` go under
**Community**, between the player pages and the admin tools.

## Mods that must also run on older servers

A mod that calls `ModWeb` directly fails to load on a server built before it. To support both, look the type up by
name and call it by reflection (EventKit does this, and falls back to writing its page into the portal's web folder):

```csharp
var modWeb = typeof(ACE.Server.Web.WebPortalHost).Assembly.GetType("ACE.Server.Web.ModWeb");
modWeb?.GetMethod("RegisterFiles")!.Invoke(null, new object?[] { "mymod", site, null });
```
