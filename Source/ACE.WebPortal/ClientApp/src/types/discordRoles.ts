/**
 * Shapes of the Discord Roles endpoints (/api/discord-roles). JSON is camelCase. Discord IDs are strings: they don't fit
 * in a JavaScript number.
 */

export interface DiscordRoleSettings {
  eventRoleId: string
  retiredDevRoleId: string
  /** The first one is what "Make active" gives unless another is picked. */
  activeDevRoleIds: string[]
  /** "0" = the admin audit channel (Config.js Chat.AdminAuditId). */
  logChannelId: string
}

export interface DiscordRoleInfo {
  id: string
  name: string
  /** "#rrggbb", or null for a role without a color. */
  color: string | null
  position: number
  managed: boolean
  /** The bot has Manage Roles, and the role is not managed and is below the bot's highest role. */
  botCanAssign: boolean
  riskyPermissions: string[]
  /** Carries the Administrator permission: the portal never gives it (taking it away is allowed). */
  administrator: boolean
}

export interface DiscordChannelInfo {
  id: string
  name: string
}

export interface DiscordRolesStatus {
  connected: boolean
  guildId: string | null
  guildName: string | null
  botName: string | null
  botCanManageRoles: boolean
  /** /event is registered in the Discord server. */
  eventCommandActive: boolean
  settings: DiscordRoleSettings
  /** Highest first, without @everyone. */
  roles: DiscordRoleInfo[]
  channels: DiscordChannelInfo[]
  /** Setup problems, each with its fix. */
  problems: string[]
  auditChannelName: string | null
  runningJobId: string | null
  /** Set when Discord refused /event: adds the applications.commands scope. */
  commandsScopeUrl: string | null
  /** Whose accounts may use the page ("+Name"); empty when everyAdminAccount. */
  adminCharacters: string[]
  /** discord_roles_admin_characters is "*": every Admin account may use the page. */
  everyAdminAccount: boolean
}

export interface DiscordMember {
  id: string
  username: string
  displayName: string
  /** "Nerd Parade (@nerdparade)" */
  label: string
  isBot: boolean
  roleIds: string[]
}

export interface DiscordRoster {
  /** Members with any active Dev role. */
  active: DiscordMember[]
  /** Members with the Retired Dev role. */
  retired: DiscordMember[]
  eventCount: number
  memberCount: number
  fetchedAt: string
}

export type DiscordRoleAction = 'retire' | 'activate' | 'remove-event' | 'add-role' | 'remove-role'

export interface DiscordRoleChangeRequest {
  action: DiscordRoleAction
  userIds?: string[]
  /** A pasted list of people: mentions, IDs, usernames or display names. */
  lookup?: string
  /** activate: the Dev role (default: the first active Dev role). add-role / remove-role: the role. */
  roleId?: string
  /** remove-event only: everyone who has the Event role. */
  allEventMembers?: boolean
  /** remove-role only: everyone who has the role. */
  allWithRole?: boolean
  /** Starting a change: the planKey of the confirmed preview. */
  planKey?: string
}

export interface DiscordPlannedChange {
  userId: string
  name: string
  add: string[]
  remove: string[]
}

export interface DiscordMemberNote {
  userId: string
  name: string
  reason: string
}

export interface DiscordAmbiguous {
  text: string
  matches: string[]
}

export interface DiscordPreview {
  action: DiscordRoleAction
  changes: DiscordPlannedChange[]
  unchanged: DiscordMemberNote[]
  notFound: string[]
  ambiguous: DiscordAmbiguous[]
  /** The people the change would really touch: send these to start it. */
  userIds: string[]
  /** Things to know before confirming, e.g. the role carries moderator permissions. */
  warnings: string[]
  /** Send back when starting the change: the server refuses it if the roles it gives or takes changed since. */
  planKey: string
}

export interface DiscordJobEntry {
  userId: string
  name: string
  detail: string
}

export interface DiscordRoleJob {
  id: string
  action: DiscordRoleAction
  /** 'unknown' is the page's own: the server no longer has the job's record (a restart), so how it ended isn't known. */
  status: 'running' | 'finished' | 'failed' | 'unknown'
  total: number
  done: number
  changed: DiscordJobEntry[]
  unchanged: DiscordJobEntry[]
  failed: DiscordJobEntry[]
  startedBy: string
  startedAt: string
  finishedAt: string | null
  error: string | null
}

export interface DiscordEventPanelResult {
  messageUrl: string
}
