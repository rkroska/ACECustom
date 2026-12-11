using System.Linq;

using ACE.Database.Models.Shard;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Who may have a NEW strongbox (owner 11-14, C:\AI\Storage_Slots_Plan_2026-11-14.md): every account starts with Strongbox 1 and every
    /// character with Bound Strongbox 1, free; every other strongbox comes from a Storage Pack (bought from a Quartermaster, used to add
    /// it). An account holds at most vault_max_pages strongboxes counting its own AND every character's Bound Strongboxes. Strongboxes
    /// made before this rule are kept. Every new strongbox is made in ResolvePage, which asks here first.
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>The account's strongboxes plus every one of its characters' Bound Strongboxes (database).</summary>
        public static int TotalBoxes(uint accountId)
        {
            using var ctx = new ShardDbContext();
            var account = ctx.BiotaPropertiesInt64.Count(r => r.Type == (ushort)PropertyInt64.VaultAccount && r.Value == accountId);
            var characters = ctx.Character.Where(c => c.AccountId == accountId && !c.IsDeleted).Select(c => (ulong)c.Id).ToList();
            var bound = ctx.BiotaPropertiesIID.Count(r => r.Type == (ushort)PropertyInstanceId.VaultCharacter && characters.Contains(r.Value));
            return account + bound;
        }

        /// <summary>May this strongbox be made now? <paramref name="granted"/> = a Storage Pack is being used. Runs on the world queue
        /// (a few small queries, only when a strongbox would be made).</summary>
        private static bool NewPageAllowed(Player player, PageKind kind, uint accountId, int number, bool granted, out string why)
        {
            why = null;
            var mine = Pages(accountId, player.Guid.Full);
            var ofKind = mine.Count(p => p.Attuned == (kind == PageKind.Attuned));
            if (!granted)
            {
                // the free one: Strongbox 1 for an account with none, Bound Strongbox 1 for a character with none
                if (ofKind == 0 && number == 1)
                    return CheckTotal(accountId, out why);
                why = kind == PageKind.Attuned
                    ? $"Bound Strongbox {number} is not yours yet. A Quartermaster sells Bound Storage Packs - each one adds a Bound Strongbox."
                    : $"Strongbox {number} is not yours yet. A Quartermaster sells Storage Packs - each one adds a strongbox.";
                return false;
            }
            return CheckTotal(accountId, out why);
        }

        private static bool CheckTotal(uint accountId, out string why)
        {
            why = null;
            var max = (int)ServerConfig.vault_max_pages.Value;
            if (TotalBoxes(accountId) < max)
                return true;
            why = $"Your account has all {max} strongboxes it can hold (Bound Strongboxes count too).";
            return false;
        }
    }
}
