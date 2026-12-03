using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ACE.Server.Managers
{
    /// <summary>What a Discord role change does (owner 2026-12-02: the portal's Discord Roles page).</summary>
    public enum DiscordRoleAction
    {
        /// <summary>Take away every active Dev role and give the Retired Dev role.</summary>
        Retire,

        /// <summary>Give one active Dev role and take away the Retired Dev role.</summary>
        Activate,

        /// <summary>Take away the Event role.</summary>
        RemoveEvent,

        /// <summary>Give any one role (owner 2026-12-02: admins assign and change roles from the portal).</summary>
        AddRole,

        /// <summary>Take away any one role.</summary>
        RemoveRole,
    }

    /// <summary>The Discord role settings (ServerConfig discord_event_role_id and friends). 0 = not picked.</summary>
    public sealed class DiscordRoleSettings
    {
        public ulong EventRoleId { get; }
        public ulong RetiredRoleId { get; }

        /// <summary>The roles that mark an active dev, in the order they were picked (the first is the default for Activate).</summary>
        public IReadOnlyList<ulong> ActiveRoleIds { get; }

        /// <summary>Channel for the record of changes; 0 = the admin audit channel (Config.js Chat.AdminAuditId).</summary>
        public ulong LogChannelId { get; }

        public DiscordRoleSettings(ulong eventRoleId, ulong retiredRoleId, IEnumerable<ulong> activeRoleIds, ulong logChannelId)
        {
            EventRoleId = eventRoleId;
            RetiredRoleId = retiredRoleId;
            ActiveRoleIds = (activeRoleIds ?? Enumerable.Empty<ulong>()).Where(id => id != 0).Distinct().ToList();
            LogChannelId = logChannelId;
        }
    }

    /// <summary>A Discord server member as the planner sees it (no Discord.Net types, so it can be unit tested).</summary>
    public sealed class DiscordMemberInfo
    {
        private readonly HashSet<ulong> _roleIds;

        public ulong Id { get; }
        public string Username { get; }
        public string GlobalName { get; }
        public string Nickname { get; }
        public bool IsBot { get; }
        public IReadOnlyCollection<ulong> RoleIds => _roleIds;

        public DiscordMemberInfo(ulong id, string username, string globalName, string nickname, bool isBot, IEnumerable<ulong> roleIds)
        {
            Id = id;
            Username = username ?? "";
            GlobalName = string.IsNullOrWhiteSpace(globalName) ? null : globalName;
            Nickname = string.IsNullOrWhiteSpace(nickname) ? null : nickname;
            IsBot = isBot;
            _roleIds = new HashSet<ulong>(roleIds ?? Enumerable.Empty<ulong>());
        }

        /// <summary>The name Discord shows in the server: the server nickname, else the display name, else the username.</summary>
        public string DisplayName => Nickname ?? GlobalName ?? Username;

        /// <summary>"Nerd Parade (@nerdparade)", or just "@nerdparade" when the shown name is the username.</summary>
        public string Label => string.Equals(DisplayName, Username, StringComparison.Ordinal)
            ? "@" + Username
            : $"{DisplayName} (@{Username})";

        public bool HasRole(ulong roleId) => roleId != 0 && _roleIds.Contains(roleId);
    }

    /// <summary>One member's change: only the roles that actually change.</summary>
    public sealed class DiscordRoleChange
    {
        public ulong UserId { get; }
        public IReadOnlyList<ulong> Add { get; }
        public IReadOnlyList<ulong> Remove { get; }

        public DiscordRoleChange(ulong userId, IEnumerable<ulong> add, IEnumerable<ulong> remove)
        {
            UserId = userId;
            Add = (add ?? Enumerable.Empty<ulong>()).ToList();
            Remove = (remove ?? Enumerable.Empty<ulong>()).ToList();
        }

        public bool IsEmpty => Add.Count == 0 && Remove.Count == 0;
    }

    /// <summary>A role as the settings check sees it.</summary>
    public sealed class DiscordRoleFacts
    {
        public ulong Id { get; }
        public string Name { get; }
        public bool IsEveryone { get; }
        public bool IsManaged { get; }

        /// <summary>The role's raw Discord permission bits.</summary>
        public ulong Permissions { get; }

        /// <summary>What channel overwrites allow this role (a channel can give a role more than its own permissions do).</summary>
        public IReadOnlyList<DiscordChannelAllow> ChannelAllows { get; }

        public DiscordRoleFacts(ulong id, string name, bool isEveryone, bool isManaged, ulong permissions,
            IEnumerable<DiscordChannelAllow> channelAllows = null)
        {
            Id = id;
            Name = name ?? "";
            IsEveryone = isEveryone;
            IsManaged = isManaged;
            Permissions = permissions;
            ChannelAllows = channelAllows?.ToList() ?? new List<DiscordChannelAllow>();
        }
    }

    /// <summary>One channel overwrite for a role: the channel (name, ID, category) and the permission bits it allows the role.</summary>
    public sealed class DiscordChannelAllow
    {
        public string Channel { get; }
        public ulong Allow { get; }

        /// <summary>0 when not known (tests). Two channels can share a name; the ID tells them apart.</summary>
        public ulong ChannelId { get; }

        /// <summary>The category the channel sits in, or null.</summary>
        public string Category { get; }

        public DiscordChannelAllow(string channel, ulong allow, ulong channelId = 0, string category = null)
        {
            Channel = channel ?? "";
            Allow = allow;
            ChannelId = channelId;
            Category = string.IsNullOrWhiteSpace(category) ? null : category;
        }
    }

    /// <summary>Text that matched more than one member.</summary>
    public sealed class DiscordAmbiguousLookup
    {
        public string Text { get; }
        public IReadOnlyList<ulong> Matches { get; }

        public DiscordAmbiguousLookup(string text, IEnumerable<ulong> matches)
        {
            Text = text;
            Matches = matches.ToList();
        }
    }

    /// <summary>The members a pasted list of people names, and what couldn't be matched.</summary>
    public sealed class DiscordLookupResult
    {
        public List<ulong> UserIds { get; } = new();
        public List<string> NotFound { get; } = new();
        public List<DiscordAmbiguousLookup> Ambiguous { get; } = new();

        /// <summary>The list was longer than MaxLookupLength, so none of it was read (cutting it could split a name).</summary>
        public bool TooLong { get; set; }
    }

    /// <summary>
    /// The decisions behind the Discord Roles tools, kept free of Discord.Net so they can be tested:
    /// who changes and how, reading a pasted list of people, and checking the role settings.
    /// </summary>
    public static class DiscordRolePlanner
    {
        /// <summary>The most people one change may name.</summary>
        public const int MaxUsersPerRequest = 5000;

        /// <summary>The longest pasted list read (characters): room for MaxUsersPerRequest names of up to 32 characters, or
        /// mentions (&lt;@!id&gt; is up to 25), each with a separator.</summary>
        public const int MaxLookupLength = 200_000;

        // <@123> and <@!123> are user mentions; <@&123> (a role) is left as text and reported as not found
        private static readonly Regex UserMentionPattern = new(@"<@!?([0-9]{15,21})>", RegexOptions.Compiled);
        private static readonly Regex SnowflakePattern = new(@"^[0-9]{15,21}$", RegexOptions.Compiled);
        private static readonly char[] ListSeparators = { ',', ';', '\n', '\r', '\t' };
        private static readonly char[] IdListSeparators = { ',', ';', ' ', '\n', '\r', '\t' };

        /// <summary>Permissions a role players give themselves must not carry (bit, name as Discord shows it).</summary>
        private static readonly (ulong Bit, string Name)[] RiskyPermissions =
        {
            (AdministratorPermission, "Administrator"),
            (1UL << 5, "Manage Server"),
            (1UL << 28, "Manage Roles"),
            (1UL << 4, "Manage Channels"),
            (1UL << 29, "Manage Webhooks"),
            (1UL << 30, "Manage Expressions"),
            (1UL << 33, "Manage Events"),
            (1UL << 34, "Manage Threads"),
            (1UL << 13, "Manage Messages"),
            (1UL << 27, "Manage Nicknames"),
            (1UL << 1, "Kick Members"),
            (1UL << 2, "Ban Members"),
            (1UL << 40, "Timeout Members"),
            (1UL << 22, "Mute Members"),
            (1UL << 23, "Deafen Members"),
            (1UL << 24, "Move Members"),
            (1UL << 17, "Mention @everyone"),
            (1UL << 7, "View Audit Log"),
            (1UL << 51, "Pin Messages"),       // split from Manage Messages in 2025
            (1UL << 52, "Bypass Slowmode"),    // split from Manage Messages / Channels / Threads in 2025
        };

        /// <summary>Reads a comma- or space-separated list of IDs; anything that isn't an ID is skipped, repeats dropped.</summary>
        public static IReadOnlyList<ulong> ParseIdList(string text)
        {
            var result = new List<ulong>();
            if (string.IsNullOrWhiteSpace(text))
                return result;

            foreach (var part in text.Split(IdListSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParseId(part, out var id) && !result.Contains(id))
                    result.Add(id);
            }

            return result;
        }

        public static string FormatIdList(IEnumerable<ulong> ids) =>
            string.Join(",", (ids ?? Enumerable.Empty<ulong>()).Where(id => id != 0).Distinct()
                .Select(id => id.ToString(CultureInfo.InvariantCulture)));

        /// <summary>A Discord ID (a positive whole number); also takes a mention like &lt;@123&gt;.</summary>
        public static bool TryParseId(string text, out ulong id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var trimmed = text.Trim();
            var mention = UserMentionPattern.Match(trimmed);
            if (mention.Success && mention.Length == trimmed.Length)
                trimmed = mention.Groups[1].Value;

            return ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;
        }

        /// <summary>
        /// A mention (&lt;@123&gt;) or a Discord ID (15-21 digits), as opposed to a name that happens to be all digits
        /// ("2024"). Member search uses this; TryParseId stays lenient for setting lists.
        /// </summary>
        public static bool TryParseSnowflake(string text, out ulong id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var trimmed = text.Trim();
            var mention = UserMentionPattern.Match(trimmed);
            if (mention.Success && mention.Length == trimmed.Length)
                trimmed = mention.Groups[1].Value;

            return SnowflakePattern.IsMatch(trimmed)
                && ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out id)
                && id != 0;
        }

        public static bool TryParseAction(string text, out DiscordRoleAction action)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "retire":
                    action = DiscordRoleAction.Retire;
                    return true;
                case "activate":
                    action = DiscordRoleAction.Activate;
                    return true;
                case "remove-event":
                    action = DiscordRoleAction.RemoveEvent;
                    return true;
                case "add-role":
                    action = DiscordRoleAction.AddRole;
                    return true;
                case "remove-role":
                    action = DiscordRoleAction.RemoveRole;
                    return true;
                default:
                    action = DiscordRoleAction.Retire;
                    return false;
            }
        }

        public static string ActionKey(DiscordRoleAction action) => action switch
        {
            DiscordRoleAction.Retire => "retire",
            DiscordRoleAction.Activate => "activate",
            DiscordRoleAction.RemoveEvent => "remove-event",
            DiscordRoleAction.AddRole => "add-role",
            DiscordRoleAction.RemoveRole => "remove-role",
            _ => "unknown",
        };

        /// <summary>Past tense for the record of changes: "retired", "made active devs", "removed the Event role from".</summary>
        public static string ActionVerb(DiscordRoleAction action) => action switch
        {
            DiscordRoleAction.Retire => "retired",
            DiscordRoleAction.Activate => "made active devs of",
            DiscordRoleAction.RemoveEvent => "removed the Event role from",
            DiscordRoleAction.AddRole => "gave a role to",
            DiscordRoleAction.RemoveRole => "took a role from",
            _ => "changed",
        };

        /// <summary>Why a member needs no change for an action.</summary>
        public static string UnchangedReason(DiscordRoleAction action) => action switch
        {
            DiscordRoleAction.Retire => "already a Retired Dev with no active Dev role",
            DiscordRoleAction.Activate => "already has that Dev role and no Retired Dev role",
            DiscordRoleAction.RemoveEvent => "doesn't have the Event role",
            DiscordRoleAction.AddRole => "already has that role",
            DiscordRoleAction.RemoveRole => "doesn't have that role",
            _ => "nothing to change",
        };

        public const string BotReason = "bot accounts are left alone";

        public static DiscordRoleChange PlanRetire(DiscordMemberInfo member, DiscordRoleSettings settings)
        {
            var remove = settings.ActiveRoleIds.Where(member.HasRole).ToList();
            var add = new List<ulong>();
            if (settings.RetiredRoleId != 0 && !member.HasRole(settings.RetiredRoleId))
                add.Add(settings.RetiredRoleId);

            var change = new DiscordRoleChange(member.Id, add, remove);
            return change.IsEmpty ? null : change;
        }

        public static DiscordRoleChange PlanActivate(DiscordMemberInfo member, DiscordRoleSettings settings, ulong devRoleId)
        {
            var add = new List<ulong>();
            if (devRoleId != 0 && !member.HasRole(devRoleId))
                add.Add(devRoleId);

            var remove = new List<ulong>();
            if (member.HasRole(settings.RetiredRoleId))
                remove.Add(settings.RetiredRoleId);

            var change = new DiscordRoleChange(member.Id, add, remove);
            return change.IsEmpty ? null : change;
        }

        public static DiscordRoleChange PlanRemoveEvent(DiscordMemberInfo member, DiscordRoleSettings settings)
        {
            if (!member.HasRole(settings.EventRoleId))
                return null;

            return new DiscordRoleChange(member.Id, Array.Empty<ulong>(), new[] { settings.EventRoleId });
        }

        public static DiscordRoleChange PlanAddRole(DiscordMemberInfo member, ulong roleId) =>
            roleId == 0 || member.HasRole(roleId) ? null : new DiscordRoleChange(member.Id, new[] { roleId }, Array.Empty<ulong>());

        public static DiscordRoleChange PlanRemoveRole(DiscordMemberInfo member, ulong roleId) =>
            member.HasRole(roleId) ? new DiscordRoleChange(member.Id, Array.Empty<ulong>(), new[] { roleId }) : null;

        /// <summary>
        /// The change an action makes to one member, or null when the member needs none (bots are never changed).
        /// roleId: the Dev role for Activate, the role for AddRole / RemoveRole; unused otherwise.
        /// </summary>
        public static DiscordRoleChange Plan(DiscordRoleAction action, DiscordMemberInfo member, DiscordRoleSettings settings, ulong roleId = 0)
        {
            if (member == null || member.IsBot)
                return null;

            return action switch
            {
                DiscordRoleAction.Retire => PlanRetire(member, settings),
                DiscordRoleAction.Activate => PlanActivate(member, settings, roleId),
                DiscordRoleAction.RemoveEvent => PlanRemoveEvent(member, settings),
                DiscordRoleAction.AddRole => PlanAddRole(member, roleId),
                DiscordRoleAction.RemoveRole => PlanRemoveRole(member, roleId),
                _ => null,
            };
        }

        /// <summary>Why an action can't run with these settings, or null when it can.</summary>
        public static string CheckSettingsForAction(DiscordRoleAction action, DiscordRoleSettings settings, ulong roleId)
        {
            switch (action)
            {
                case DiscordRoleAction.Retire:
                    if (settings.RetiredRoleId == 0)
                        return "Pick the Retired Dev role in Settings first.";
                    if (settings.ActiveRoleIds.Count == 0)
                        return "Pick at least one active Dev role in Settings first.";
                    return null;

                case DiscordRoleAction.Activate:
                    if (settings.ActiveRoleIds.Count == 0)
                        return "Pick at least one active Dev role in Settings first.";
                    if (roleId == 0 || !settings.ActiveRoleIds.Contains(roleId))
                        return "That role isn't one of the active Dev roles in Settings.";
                    return null;

                case DiscordRoleAction.RemoveEvent:
                    if (settings.EventRoleId == 0)
                        return "Pick the Event role in Settings first.";
                    return null;

                case DiscordRoleAction.AddRole:
                case DiscordRoleAction.RemoveRole:
                    return roleId == 0 ? "Pick a role first." : null;

                default:
                    return "Unknown action.";
            }
        }

        /// <summary>Every role an action may give (the Administrator check and the moderator warnings look at each).</summary>
        public static IReadOnlyList<ulong> RolesGiven(DiscordRoleAction action, DiscordRoleSettings settings, ulong roleId)
        {
            IEnumerable<ulong> ids = action switch
            {
                DiscordRoleAction.Retire => new[] { settings.RetiredRoleId },
                DiscordRoleAction.Activate or DiscordRoleAction.AddRole => new[] { roleId },
                _ => Enumerable.Empty<ulong>(),
            };

            return ids.Where(id => id != 0).Distinct().ToList();
        }

        /// <summary>Every role an action may take away.</summary>
        public static IReadOnlyList<ulong> RolesTaken(DiscordRoleAction action, DiscordRoleSettings settings, ulong roleId)
        {
            IEnumerable<ulong> ids = action switch
            {
                DiscordRoleAction.Retire => settings.ActiveRoleIds,
                DiscordRoleAction.Activate => new[] { settings.RetiredRoleId },
                DiscordRoleAction.RemoveEvent => new[] { settings.EventRoleId },
                DiscordRoleAction.RemoveRole => new[] { roleId },
                _ => Enumerable.Empty<ulong>(),
            };

            return ids.Where(id => id != 0).Distinct().ToList();
        }

        /// <summary>Every role an action may add or take away (for the bot's permission check).</summary>
        public static IReadOnlyList<ulong> RolesTouched(DiscordRoleAction action, DiscordRoleSettings settings, ulong roleId) =>
            RolesTaken(action, settings, roleId).Concat(RolesGiven(action, settings, roleId)).Distinct().ToList();

        /// <summary>
        /// What an action does to roles, as text ("retire +R -D1,D2"). The preview hands it to the page and starting the change
        /// compares it, so a confirmed preview never runs with roles someone saved under Settings in between.
        /// </summary>
        public static string PlanKey(DiscordRoleAction action, DiscordRoleSettings settings, ulong roleId) =>
            $"{ActionKey(action)} +{string.Join(",", RolesGiven(action, settings, roleId).OrderBy(id => id))} " +
            $"-{string.Join(",", RolesTaken(action, settings, roleId).OrderBy(id => id))}";

        /// <summary>The Administrator permission bit: roles carrying it are never given from the portal.</summary>
        public const ulong AdministratorPermission = 1UL << 3;

        /// <summary>
        /// Reads a list of character names (discord_roles_admin_characters): commas, semicolons or new lines between names; a
        /// leading + (how admin characters are shown) is dropped, because the database stores the name without it.
        /// </summary>
        public static IReadOnlyList<string> ParseNameList(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
                return result;

            foreach (var part in text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = CleanPiece(part.TrimStart().TrimStart('+'));
                if (name.Length > 0 && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                    result.Add(name);
            }

            return result;
        }

        /// <summary>The channel overwrites that allow a role a risky permission, as "#name in Category (Manage Messages, ...)" for
        /// people to read, sorted so the same overwrites always give the same list.</summary>
        public static IReadOnlyList<string> RiskyChannelAllows(IEnumerable<DiscordChannelAllow> allows) =>
            (allows ?? Enumerable.Empty<DiscordChannelAllow>())
                .Select(a => (Item: a, Names: RiskyPermissionNames(a.Allow)))
                .Where(a => a.Names.Count > 0)
                .Select(a => $"#{a.Item.Channel}{(a.Item.Category == null ? "" : " in " + a.Item.Category)} ({string.Join(", ", a.Names)})")
                .OrderBy(text => text, StringComparer.Ordinal)
                .ToList();

        /// <summary>The same overwrites by channel ID ("123:Manage Messages,Pin Messages"), sorted: what a confirmation key compares,
        /// since two channels can share a name.</summary>
        public static IReadOnlyList<string> RiskyChannelAllowKeys(IEnumerable<DiscordChannelAllow> allows) =>
            (allows ?? Enumerable.Empty<DiscordChannelAllow>())
                .Select(a => (a.ChannelId, Names: RiskyPermissionNames(a.Allow)))
                .Where(a => a.Names.Count > 0)
                .Select(a => $"{a.ChannelId}:{string.Join(",", a.Names)}")
                .OrderBy(text => text, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Whether a role at (position, id) ranks above another the way Discord orders roles: the higher position, and on equal
        /// positions the older role (the lower ID).
        /// </summary>
        public static bool RanksAbove(int position, ulong id, int otherPosition, ulong otherId) =>
            position > otherPosition || (position == otherPosition && id < otherId);

        /// <summary>Start of the Join/Leave Event button IDs: "ilt-event-role:join:&lt;role id&gt;".</summary>
        public const string EventButtonPrefix = "ilt-event-role:";

        /// <summary>A Join or Leave Event button's ID. The role is part of it, so a post made for an earlier Event role never hands
        /// out (or takes away) a later one.</summary>
        public static string EventButtonId(bool join, ulong roleId) => $"{EventButtonPrefix}{(join ? "join" : "leave")}:{roleId}";

        /// <summary>Reads a Join/Leave Event button ID; roleId is 0 for an ID without one. False for any other button.</summary>
        public static bool TryParseEventButton(string customId, out bool join, out ulong roleId)
        {
            join = false;
            roleId = 0;
            if (string.IsNullOrEmpty(customId) || !customId.StartsWith(EventButtonPrefix, StringComparison.Ordinal))
                return false;

            var parts = customId.Substring(EventButtonPrefix.Length).Split(':');
            if (parts[0] != "join" && parts[0] != "leave")
                return false;

            join = parts[0] == "join";
            if (parts.Length > 1 && !TryParseId(parts[1], out roleId))
                roleId = 0;
            return true;
        }

        /// <summary>The names of the risky permissions in a role's permission bits (empty = fine for a role anyone can take).</summary>
        public static IReadOnlyList<string> RiskyPermissionNames(ulong permissions) =>
            RiskyPermissions.Where(p => (permissions & p.Bit) != 0).Select(p => p.Name).ToList();

        /// <summary>Everything wrong with a set of role settings, given the server's roles (empty = fine).</summary>
        public static List<string> ValidateSettings(DiscordRoleSettings settings, IReadOnlyDictionary<ulong, DiscordRoleFacts> roles)
        {
            var errors = new List<string>();

            void CheckRole(ulong id, string what)
            {
                if (id == 0)
                    return;

                if (!roles.TryGetValue(id, out var role))
                {
                    errors.Add($"{what}: there's no role with ID {id} in the Discord server.");
                    return;
                }

                if (role.IsEveryone)
                    errors.Add($"{what} can't be @everyone.");
                else if (role.IsManaged)
                    errors.Add($"{what}: {role.Name} belongs to a bot or an integration, so nobody can hand it out.");
            }

            CheckRole(settings.EventRoleId, "Event role");
            CheckRole(settings.RetiredRoleId, "Retired Dev role");
            foreach (var id in settings.ActiveRoleIds)
                CheckRole(id, "Active Dev role");

            if (settings.EventRoleId != 0 &&
                (settings.EventRoleId == settings.RetiredRoleId || settings.ActiveRoleIds.Contains(settings.EventRoleId)))
                errors.Add("The Event role has to be a role of its own, not a Dev or Retired Dev role.");

            if (settings.RetiredRoleId != 0 && settings.ActiveRoleIds.Contains(settings.RetiredRoleId))
                errors.Add("The Retired Dev role can't also be an active Dev role.");

            if (settings.EventRoleId != 0 && roles.TryGetValue(settings.EventRoleId, out var eventRole) && !eventRole.IsEveryone)
            {
                var risky = RiskyPermissionNames(eventRole.Permissions);
                if (risky.Count > 0)
                    errors.Add($"Players give themselves the Event role, so it can't carry moderator permissions ({string.Join(", ", risky)}). Take them off {eventRole.Name} in Discord first.");

                // a channel overwrite gives the role its permissions in that channel just the same
                var riskyChannels = RiskyChannelAllows(eventRole.ChannelAllows);
                if (riskyChannels.Count > 0)
                    errors.Add($"Players give themselves the Event role, so no channel may give it moderator permissions either: {JoinWithLimit(riskyChannels, 300)}. " +
                               $"Take them off in Discord first (the channel's settings > Permissions > {eventRole.Name}).");
            }

            return errors;
        }

        /// <summary>
        /// Reads a pasted list of people: mentions (&lt;@123&gt;), user IDs, usernames (with or without @), display names and
        /// server nicknames, separated by commas, semicolons or new lines. A piece that matches no one is tried again word by word,
        /// so "alice bob" finds two people when no one is called "alice bob". Names are matched whole, ignoring case.
        /// </summary>
        public static DiscordLookupResult ResolveLookup(string text, IReadOnlyCollection<DiscordMemberInfo> members)
        {
            var result = new DiscordLookupResult();
            if (string.IsNullOrWhiteSpace(text) || members == null)
                return result;

            if (text.Length > MaxLookupLength)
            {
                result.TooLong = true;
                return result;
            }

            var byId = new Dictionary<ulong, DiscordMemberInfo>();
            foreach (var member in members)
                byId[member.Id] = member;

            var seen = new HashSet<ulong>();
            var notFound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Found(ulong id)
            {
                if (seen.Add(id))
                    result.UserIds.Add(id);
            }

            void Missing(string piece)
            {
                if (notFound.Add(piece))
                    result.NotFound.Add(piece);
            }

            // mentions first, then the rest split into pieces
            foreach (Match mention in UserMentionPattern.Matches(text))
            {
                if (ulong.TryParse(mention.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && byId.ContainsKey(id))
                    Found(id);
                else
                    Missing(mention.Value);
            }

            var rest = UserMentionPattern.Replace(text, ",");

            // true = handled (found, ambiguous, or an ID that isn't in the server); false = no match at all
            bool TryPiece(string piece)
            {
                if (SnowflakePattern.IsMatch(piece))
                {
                    if (ulong.TryParse(piece, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && byId.ContainsKey(id))
                        Found(id);
                    else
                        Missing(piece);
                    return true;
                }

                var matches = MatchName(piece, members);
                if (matches.Count == 1)
                {
                    Found(matches[0].Id);
                    return true;
                }

                if (matches.Count > 1)
                {
                    result.Ambiguous.Add(new DiscordAmbiguousLookup(piece, matches.Select(m => m.Id)));
                    return true;
                }

                return false;
            }

            foreach (var raw in rest.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                var piece = CleanPiece(raw);
                if (piece.Length == 0 || TryPiece(piece))
                    continue;

                var words = piece.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length < 2)
                {
                    Missing(piece);
                    continue;
                }

                foreach (var rawWord in words)
                {
                    var word = CleanPiece(rawWord);
                    if (word.Length > 0 && !TryPiece(word))
                        Missing(word);
                }
            }

            return result;
        }

        private static string CleanPiece(string piece)
        {
            var trimmed = (piece ?? "").Trim();
            while (trimmed.StartsWith("@", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1).TrimStart();
            return trimmed;
        }

        /// <summary>Members a name means: an exact username first (usernames are unique), else exact display names and nicknames.</summary>
        public static List<DiscordMemberInfo> MatchName(string name, IReadOnlyCollection<DiscordMemberInfo> members)
        {
            var key = CleanPiece(name);
            if (key.Length == 0)
                return new List<DiscordMemberInfo>();

            var byUsername = members.Where(m => string.Equals(m.Username, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byUsername.Count > 0)
                return byUsername;

            return members.Where(m =>
                    string.Equals(m.Nickname, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.GlobalName, key, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>Joins names with ", " but stops before maxLength, ending with "... and N more" when some don't fit.</summary>
        public static string JoinWithLimit(IReadOnlyList<string> items, int maxLength)
        {
            if (items == null || items.Count == 0)
                return "";

            var sb = new StringBuilder();
            for (var i = 0; i < items.Count; i++)
            {
                var piece = (i == 0 ? "" : ", ") + items[i];
                var after = items.Count - i - 1;
                var reserve = after > 0 ? $" ... and {after} more".Length : 0;
                if (sb.Length + piece.Length + reserve > maxLength)
                {
                    sb.Append(i == 0 ? "" : " ").Append($"... and {items.Count - i} more");
                    return sb.ToString();
                }

                sb.Append(piece);
            }

            return sb.ToString();
        }

        /// <summary>The record of a finished change for the Discord log channel (kept under Discord's 2,000 characters).</summary>
        public static string BuildJobSummary(string who, DiscordRoleAction action, string roleText,
            IReadOnlyList<string> changed, int unchanged, IReadOnlyList<string> failed, int maxLength = 1900)
        {
            var head = $"Discord Roles: {who} (web portal) {ActionVerb(action)} {changed.Count} member{(changed.Count == 1 ? "" : "s")}";
            if (!string.IsNullOrEmpty(roleText))
                head += $" ({roleText})";
            head += $". Already right: {unchanged}. Failed: {failed.Count}.";

            var sb = new StringBuilder(head);
            var room = maxLength - sb.Length;

            if (changed.Count > 0 && room > 40)
            {
                var budget = failed.Count > 0 ? room * 2 / 3 : room;
                var line = "\nChanged: " + JoinWithLimit(changed, Math.Max(20, budget - 10));
                sb.Append(line);
                room = maxLength - sb.Length;
            }

            if (failed.Count > 0 && room > 40)
                sb.Append("\nFailed: ").Append(JoinWithLimit(failed, room - 10));

            var text = sb.ToString();
            return text.Length <= maxLength ? text : text.Substring(0, maxLength);
        }
    }
}
