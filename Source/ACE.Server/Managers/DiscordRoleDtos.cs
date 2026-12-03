using System;
using System.Collections.Generic;

namespace ACE.Server.Managers
{
    // Shapes for the portal's Discord Roles page (api/discord-roles). Discord IDs travel as strings: they don't fit in a
    // JavaScript number.

    /// <summary>A problem the portal shows the admin as it is.</summary>
    public sealed class DiscordRolesException : Exception
    {
        /// <summary>Another role change is still running (the portal answers 409).</summary>
        public bool Busy { get; }

        public DiscordRolesException(string message, bool busy = false) : base(message)
        {
            Busy = busy;
        }
    }

    public sealed class DiscordRoleSettingsDto
    {
        public string EventRoleId { get; set; } = "0";
        public string RetiredDevRoleId { get; set; } = "0";
        public List<string> ActiveDevRoleIds { get; set; } = new();

        /// <summary>"0" = the admin audit channel (Config.js Chat.AdminAuditId).</summary>
        public string LogChannelId { get; set; } = "0";
    }

    public sealed class DiscordRoleInfoDto
    {
        public string Id { get; set; }
        public string Name { get; set; }

        /// <summary>"#rrggbb", or null for a role without a color.</summary>
        public string Color { get; set; }
        public int Position { get; set; }
        public bool Managed { get; set; }

        /// <summary>The bot can hand it out: it has Manage Roles, and the role is not managed and is below the bot's highest role.</summary>
        public bool BotCanAssign { get; set; }
        public List<string> RiskyPermissions { get; set; } = new();

        /// <summary>The role carries the Administrator permission, so the portal never gives it (taking it away is allowed).</summary>
        public bool Administrator { get; set; }
    }

    public sealed class DiscordChannelInfoDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    public sealed class DiscordRolesStatusDto
    {
        public bool Connected { get; set; }
        public string GuildId { get; set; }
        public string GuildName { get; set; }
        public string BotName { get; set; }
        public bool BotCanManageRoles { get; set; }

        /// <summary>The /event command is registered in the Discord server.</summary>
        public bool EventCommandActive { get; set; }
        public DiscordRoleSettingsDto Settings { get; set; } = new();

        /// <summary>The server's roles, highest first, without @everyone.</summary>
        public List<DiscordRoleInfoDto> Roles { get; set; } = new();
        public List<DiscordChannelInfoDto> Channels { get; set; } = new();

        /// <summary>Setup problems, worded for the admin, with the fix.</summary>
        public List<string> Problems { get; set; } = new();

        /// <summary>Name of the admin audit channel (Config.js Chat.AdminAuditId), the default log channel; null when unset.</summary>
        public string AuditChannelName { get; set; }
        public string RunningJobId { get; set; }

        /// <summary>Link that gives the bot the applications.commands scope; set when Discord refused the /event command.</summary>
        public string CommandsScopeUrl { get; set; }

        /// <summary>discord_roles_admin_characters: whose accounts may use the page ("+Name"; empty when EveryAdminAccount).</summary>
        public List<string> AdminCharacters { get; set; } = new();

        /// <summary>discord_roles_admin_characters is "*": every Admin account may use the page.</summary>
        public bool EveryAdminAccount { get; set; }
    }

    public sealed class DiscordMemberDto
    {
        public string Id { get; set; }
        public string Username { get; set; }
        public string DisplayName { get; set; }

        /// <summary>"Nerd Parade (@nerdparade)".</summary>
        public string Label { get; set; }
        public bool IsBot { get; set; }
        public List<string> RoleIds { get; set; } = new();
    }

    public sealed class DiscordRosterDto
    {
        /// <summary>Members with any active Dev role.</summary>
        public List<DiscordMemberDto> Active { get; set; } = new();

        /// <summary>Members with the Retired Dev role.</summary>
        public List<DiscordMemberDto> Retired { get; set; } = new();
        public int EventCount { get; set; }
        public int MemberCount { get; set; }
        public DateTime FetchedAt { get; set; }
    }

    public sealed class DiscordRoleChangeRequest
    {
        /// <summary>retire | activate | remove-event | add-role | remove-role</summary>
        public string Action { get; set; }
        public List<string> UserIds { get; set; } = new();

        /// <summary>A pasted list of people: mentions, IDs, usernames or display names.</summary>
        public string Lookup { get; set; }

        /// <summary>activate: which active Dev role to give (default: the first one under Settings).
        /// add-role / remove-role: the role (required).</summary>
        public string RoleId { get; set; }

        /// <summary>remove-event only: everyone who has the Event role.</summary>
        public bool AllEventMembers { get; set; }

        /// <summary>remove-role only: everyone who has the role (e.g. an old Event role after Settings changed it).</summary>
        public bool AllWithRole { get; set; }

        /// <summary>Starting a change: the PlanKey of the preview that was confirmed (refused when the roles, the moderator
        /// permissions of the roles being given, or the people changed since).</summary>
        public string PlanKey { get; set; }
    }

    public sealed class DiscordPlannedChangeDto
    {
        public string UserId { get; set; }
        public string Name { get; set; }
        public List<string> Add { get; set; } = new();
        public List<string> Remove { get; set; } = new();
    }

    public sealed class DiscordMemberNoteDto
    {
        public string UserId { get; set; }
        public string Name { get; set; }
        public string Reason { get; set; }
    }

    public sealed class DiscordAmbiguousDto
    {
        public string Text { get; set; }
        public List<string> Matches { get; set; } = new();
    }

    public sealed class DiscordPreviewDto
    {
        public string Action { get; set; }
        public List<DiscordPlannedChangeDto> Changes { get; set; } = new();
        public List<DiscordMemberNoteDto> Unchanged { get; set; } = new();
        public List<string> NotFound { get; set; } = new();
        public List<DiscordAmbiguousDto> Ambiguous { get; set; } = new();

        /// <summary>The people the change would really touch (the ones in Changes): send these to start it.</summary>
        public List<string> UserIds { get; set; } = new();

        /// <summary>Things to know before confirming, e.g. the role being given carries moderator permissions.</summary>
        public List<string> Warnings { get; set; } = new();

        /// <summary>Send back when starting the change, with UserIds: proves it still gives and takes the roles shown here, to
        /// these people.</summary>
        public string PlanKey { get; set; }
    }

    public sealed class DiscordJobEntryDto
    {
        public string UserId { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
    }

    public sealed class DiscordRoleJobDto
    {
        public string Id { get; set; }
        public string Action { get; set; }

        /// <summary>running | finished | failed</summary>
        public string Status { get; set; }
        public int Total { get; set; }
        public int Done { get; set; }
        public List<DiscordJobEntryDto> Changed { get; set; } = new();
        public List<DiscordJobEntryDto> Unchanged { get; set; } = new();
        public List<DiscordJobEntryDto> Failed { get; set; } = new();
        public string StartedBy { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public string Error { get; set; }
    }

    public sealed class DiscordEventPanelRequest
    {
        public string ChannelId { get; set; }

        /// <summary>Optional; default "ILT Events".</summary>
        public string Title { get; set; }

        /// <summary>Optional; {role} becomes the Event role.</summary>
        public string Description { get; set; }
    }

    public sealed class DiscordEventPanelResult
    {
        public string MessageUrl { get; set; }
    }
}
