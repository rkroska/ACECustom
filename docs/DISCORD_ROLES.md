# Discord Roles: the Event role and Retired Devs

The server's own Discord bot (the one in `Config.js` `Chat.DiscordToken`, already used for chat mirroring, the audit
channel and SQL imports) can now:

- let **players** give themselves the Event role: `/event join` and `/event leave` in Discord, or the
  **Join Event** / **Leave Event** buttons;
- let **admins** move people between the active Dev roles and the **Retired Dev** role from the web portal, one at a
  time or many at once, so players stop contacting devs who are no longer active.

Everything is managed on the portal page **Server Management > Discord Roles** (`/discord-roles`). Only **Admin**
accounts see it by default; Portal Security can change that like any other page.

## One-time setup in Discord

1. **Server Members Intent.** In the [Discord Developer Portal](https://discord.com/developers/applications), open the
   bot's application > **Bot** > **Privileged Gateway Intents** and switch on **SERVER MEMBERS INTENT**. The page needs
   it to list who has which role. Nothing else about the bot changes, and no restart is needed.
2. **Manage Roles.** In the ILT Discord: Server Settings > Roles > the bot's role > Permissions, switch on
   **Manage Roles**.
3. **Role order.** Still in Server Settings > Roles, drag the bot's role **above** the Event, Retired Dev and Dev roles.
   Discord only lets a bot hand out roles below its own highest role.
4. **Create the roles** if they don't exist yet: an **Event** role (no permissions; tick "Allow anyone to @mention this
   role" if staff should be able to ping it) and a **Retired Dev** role (no permissions; give it its own color, and
   don't display it separately if you only want active devs to stand out in the member list).

If Discord refuses the `/event` command (Missing Access), the bot was invited without the `applications.commands`
scope: the Discord Roles page then shows a link that adds just that scope without touching the bot's permissions.

## On the Discord Roles page

- **Settings**: pick the Event role, the Retired Dev role, the active Dev role(s), and where the record of changes is
  posted (default: the admin audit channel, `Chat.AdminAuditId`). Saving registers `/event` in the Discord server (and
  removes it again if the Event role is cleared). The Event role is refused if it carries moderator permissions.
- **Active devs**: everyone holding an active Dev role. Tick the ones who are no longer active and press **Retire
  selected**: they lose every active Dev role and get Retired Dev. A preview shows exactly who changes before anything
  happens.
- **Retire by name or ID**: paste a list (mentions, IDs, usernames or display names, separated by commas or new
  lines; up to 50,000 characters, so split very long lists) for retired devs who no longer hold a Dev role. Names that
  match nobody or more than one person are listed and left out.
- **Retired devs**: **Make active** puts someone back (Retired Dev off, a Dev role on). **Add an active dev** finds
  anyone by name.
- **Event role**: post the Join/Leave Event buttons in a channel (they keep working after restarts), or remove the
  Event role from everyone after an event.

Bulk changes run in the background with a progress bar; Discord's rate limits make large batches take a minute or
two. If Discord fails partway through someone, the result says which of their roles did change; running the same change
again finishes it. Every change is written to Discord's audit log ("Web portal Discord Roles: retire by <account>") and summed up in
the log channel.

## Settings (also changeable with `/modifylong` and `/modifystring`)

| Setting | Meaning |
|---|---|
| `discord_event_role_id` | The Event role. 0 = off (`/event` is removed). |
| `discord_retired_dev_role_id` | The Retired Dev role. |
| `discord_active_dev_role_ids` | Comma-separated active Dev role IDs. Retiring removes all of them; "make active" gives the first unless another is picked. |
| `discord_role_log_channel` | Channel for the record of changes. 0 = the admin audit channel. |

`/event` follows a `/modifylong discord_event_role_id` change within about a minute (or press **Sync /event command**
on the page). An Event role that is also a Dev or Retired Dev role is never handed out, however it was set.
