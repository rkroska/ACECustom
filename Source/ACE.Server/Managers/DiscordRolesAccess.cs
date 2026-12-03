using System;
using System.Collections.Generic;

using ACE.Database;
using ACE.Entity.Enum;

using log4net;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Who may use the portal's Discord Roles page (owner 2026-12-02): Admin accounts only, and of those only the accounts that own
    /// a character named in discord_roles_admin_characters. "*" opens it to every Admin account; an empty list closes it (a setting
    /// cleared by mistake must not open it to everyone). Portal Security can't open the page to a lower level either
    /// (PortalAccessManager's level floor).
    /// </summary>
    public static class DiscordRolesAccess
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(DiscordRolesAccess));
        private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);

        private static readonly object _lock = new();
        private static string _cachedText;
        private static HashSet<uint> _cachedAccounts = new();
        private static DateTime _cachedAt = DateTime.MinValue;
        private static string _warnedText;

        /// <summary>Test seam: the account owning a (not deleted) character by name, or null.</summary>
        internal static Func<string, uint?> AccountOfCharacterForTests;

        /// <summary>The discord_roles_admin_characters value that opens the page to every Admin account.</summary>
        public const string EveryAdmin = "*";

        /// <summary>discord_roles_admin_characters is "*": every Admin account may use the page.</summary>
        public static bool EveryAdminAccount => IsEveryAdmin(ServerConfig.discord_roles_admin_characters.Value);

        /// <summary>The names in discord_roles_admin_characters, without the + admins are shown with (none for "*").</summary>
        public static IReadOnlyList<string> AllowedCharacters
        {
            get
            {
                var text = ServerConfig.discord_roles_admin_characters.Value;
                return IsEveryAdmin(text) ? Array.Empty<string>() : DiscordRolePlanner.ParseNameList(text);
            }
        }

        public static bool IsAllowed(uint? accountId, AccessLevel accessLevel)
        {
            if (accountId == null || accessLevel < AccessLevel.Admin)
                return false;

            var text = ServerConfig.discord_roles_admin_characters.Value ?? "";
            if (IsEveryAdmin(text))
                return true;

            var names = DiscordRolePlanner.ParseNameList(text);
            if (names.Count == 0)
                return false;

            return AllowedAccounts(text, names).Contains(accountId.Value);
        }

        private static bool IsEveryAdmin(string text) => string.Equals(text?.Trim(), EveryAdmin, StringComparison.Ordinal);

        /// <summary>The accounts owning the listed characters, read from the database at most once a minute (the page polls every
        /// second while a change runs). A failed read allows nobody it couldn't confirm.</summary>
        private static HashSet<uint> AllowedAccounts(string text, IReadOnlyList<string> names)
        {
            lock (_lock)
            {
                if (text == _cachedText && DateTime.UtcNow - _cachedAt < CacheFor)
                    return _cachedAccounts;

                var warn = text != _warnedText;
                var accounts = new HashSet<uint>();
                foreach (var name in names)
                {
                    try
                    {
                        var accountId = AccountOfCharacter(name);
                        if (accountId.HasValue)
                            accounts.Add(accountId.Value);
                        else if (warn)
                            log.Warn($"[DiscordRoles] discord_roles_admin_characters lists {name}, but no character has that name.");
                    }
                    catch (Exception ex)
                    {
                        log.Error($"[DiscordRoles] Couldn't look up the account of {name} for the Discord Roles page", ex);
                    }
                }

                _warnedText = text;
                _cachedText = text;
                _cachedAccounts = accounts;
                _cachedAt = DateTime.UtcNow;
                return accounts;
            }
        }

        /// <summary>Admin characters are stored without the + (Character.IsPlussed adds it when shown), but a rename can store
        /// one, so both spellings are tried.</summary>
        private static uint? AccountOfCharacter(string name)
        {
            var forTests = AccountOfCharacterForTests;
            if (forTests != null)
                return forTests(name);

            var shard = DatabaseManager.Shard.BaseDatabase;
            return (shard.GetCharacterStubByName(name) ?? shard.GetCharacterStubByName("+" + name))?.AccountId;
        }

        /// <summary>Tests: forget the cached accounts.</summary>
        internal static void ResetCache()
        {
            lock (_lock)
            {
                _cachedText = null;
                _cachedAccounts = new HashSet<uint>();
                _cachedAt = DateTime.MinValue;
                _warnedText = null;
            }
        }
    }
}
