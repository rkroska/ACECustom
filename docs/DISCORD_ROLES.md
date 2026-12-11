# Discord Roles: the Event role and Retired Devs

The server's own Discord bot (the one in `Config.js` `Chat.DiscordToken`, already used for chat mirroring, the audit
channel and SQL imports) can now:

- let **players** give themselves the Event role: `/event join` and `/event leave` in Discord, or the
  **Join Event** / **Leave Event** buttons;
- let **admins** move people between the active Dev roles and the **Retired Dev** role from the web portal, one at a
  time or many at once, so players stop contacting devs who are no longer active;
- let **admins** give or take away any other role from the web portal too.

Everything is managed on the portal page **Staff Tools > Players > Discord Roles** (`/discord-roles`).

## Who can use the page

Only **Admin** accounts, and of those only the accounts that own a character named in the server setting
`discord_roles_admin_characters` (default: `+Bananator,+Genji Glove,+Get Off My Lawn,+Faultless`; the `+` is optional).
Nobody else sees the page in the menu or can call its API. Portal Security can't open it to a lower level. To change
the list: `/modifystring discord_roles_admin_characters "+Name One,+Name Two"`. `*` opens the page to every Admin
account; an empty list closes it to everyone. The page shows the current list.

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
  removes it again if the Event role is cleared). The Event role is refused if it carries moderator permissions
  (Manage Messages, Pin Messages, Kick Members and the like), either on the role itself or through a channel's
  permission settings; seeing and writing in a channel is fine. If the role picks up such permissions later, `/event
  join` and the Join Event button stop handing it out (an admin can still give it from this page, after a warning), and
  players can still drop it with `/event leave` or the Leave Event button.
- **Active devs**: everyone holding an active Dev role. Tick the ones who are no longer active and press **Retire
  selected**: they lose every active Dev role and get Retired Dev. A preview shows exactly who changes before anything
  happens.
- **Retire by name or ID**: paste a list (mentions, IDs, usernames or display names, separated by commas or new
  lines; up to 200,000 characters, so split very long lists) for retired devs who no longer hold a Dev role. Names that
  match nobody or more than one person are listed and left out.
- **Retired devs**: **Make active** puts someone back (Retired Dev off, a Dev role on).
- **Find a member: change their roles**: search by username, nickname or ID; each result shows the member's roles.
  Take one away with its x, give one from the list, or make them an active dev.
- **Give or take a role for many people**: pick give or take away, a role, and paste a list of people. Taking a role
  away can also go to **everyone who has it** (no list needed), for example an old Event role after Settings changed it.
- Roles that carry the **Administrator** permission can't be given from the portal (give them in Discord itself), and
  that includes the Retired Dev role when retiring; giving a role with other moderator permissions shows a warning in the
  preview first.
- Confirming checks the preview again: if someone saved different roles under Settings, a role being given picked up
  moderator permissions (on the role or in a channel), or the list of people is not the one the preview showed, the
  change is refused and has to be previewed again. While it runs, it checks the given roles again before each grant and
  stops (listing who wasn't changed) if their moderator permissions changed. Changes to the members themselves do not
  make a preview stale. When the change starts, it reads everyone's roles from Discord
  once and works through the list from that reading: if someone's roles changed after the preview (say they got another
  Dev role), it does what the change means for them then (retiring takes that role away too). Preview again right
  before confirming to see exactly that.
- **Event role**: post the Join/Leave Event buttons in a channel (they keep working after restarts), or remove the
  Event role from everyone after an event. The text can use `{role}` for the role and may be up to 4,096 characters once
  each `{role}` is filled in. A post belongs to the Event role it was made for: if Settings change the Event role, old
  posts answer that they are out of date and change nothing. Delete them in Discord, post new ones, and take the old
  role away with **Give or take a role for many people** > Take away > **Everyone who has it**.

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
| `discord_roles_admin_characters` | Characters whose (Admin) accounts may use the page. `*` = every Admin account; empty = nobody. |

`/event` follows a `/modifylong discord_event_role_id` change within about a minute (or press **Sync /event command**
on the page). If Discord fails that sync it is tried again after 1, 2, 4 ... up to 30 minutes; if Discord refuses it
(Missing Access) it waits for the fix and the button. An Event role that is also a Dev or Retired Dev role is never
handed out, however it was set.
