using System;

using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Who may have a NEW strongbox (owner 11-14, C:\AI\Storage_Slots_Plan_2026-11-14.md): every account starts with Strongbox 1 and every
    /// character with Personal Strongbox 1, free; every other strongbox comes from a Storage Pack (bought from a Storage Keeper, used to add
    /// it). An account holds at most vault_max_pages strongboxes counting its own AND every character's Personal Strongboxes. Strongboxes
    /// made before this rule are kept. Every new strongbox is made in ResolvePage, which asks here first.
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>vault_max_pages as the code uses it: 1 to 255 (the storage slot lists at most 255; a negative value threw in
        /// UsePack, review 12-11).</summary>
        public static int MaxPages => (int)Math.Clamp(ServerConfig.vault_max_pages.Value, 1L, MaxBoxNumber);

        /// <summary>The highest strongbox number there can be. A strongbox that EXISTS always opens, whatever vault_max_pages says now;
        /// a new one is made only by NewPageAllowed (the free first one) and by a Storage Pack (numbers 1 to MaxPages).</summary>
        public const int MaxBoxNumber = 255;

        /// <summary>May this strongbox be made now? <paramref name="granted"/> = a Storage Pack is being used. World queue; from
        /// the list in memory (VaultManager.Boxes).</summary>
        private static bool NewPageAllowed(uint characterId, PageKind kind, uint accountId, int number, bool granted, out string why)
        {
            why = null;
            if (!BoxesKnown)
            {
                why = "Your storage could not be read - try it again in a moment.";
                return false;
            }
            if (!granted)
            {
                // the free one: Strongbox 1 for an account with none, Personal Strongbox 1 for a character with none
                if (number == 1 && BoxesOf(kind, kind == PageKind.Account ? accountId : characterId).Count == 0)
                    return CheckTotal(accountId, out why);
                why = kind == PageKind.Attuned
                    ? $"{PlainName(true, number)} is not yours yet. A Storage Keeper sells Personal Storage Packs - each one adds a Personal Strongbox."
                    : $"{PlainName(false, number)} is not yours yet. A Storage Keeper sells Storage Packs - each one adds a strongbox.";
                return false;
            }
            return CheckTotal(accountId, out why);
        }

        private static bool CheckTotal(uint accountId, out string why)
        {
            why = null;
            var max = MaxPages;
            if (TotalBoxes(accountId) < max)
                return true;
            why = $"Your account has all {max} strongboxes it can hold (Personal Strongboxes count too).";
            return false;
        }
    }
}
