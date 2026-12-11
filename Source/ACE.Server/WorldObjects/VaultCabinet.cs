using ACE.Entity;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Managers;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// The summoned Vault as a chest of its own (owner 2026-12-09: "Why do we have to summon one chest (the vault), then pick something in that
    /// to open yet another chest?"). vault_summon_style picks what it holds: 1 = the Ledger's strongbox list itself (take one to open that
    /// strongbox), 2 = every strongbox as a side pack (click a pack to see its items). A real chest the player double-clicks, so the retail client
    /// shows it (retail only shows a chest the player opened himself). Its own player only; never saved; it stays until its player walks away
    /// (VaultManager.WatchSummon). A VaultIndex, so nothing can be dropped into its own item row (Player_Inventory).
    /// </summary>
    public class VaultCabinet : VaultIndex
    {
        /// <summary>The player who summoned it - the only one who can use it.</summary>
        public uint OwnerGuid;

        /// <summary>vault_summon_style 2: strongboxes are its side packs (else its items are the Ledger's tokens).</summary>
        public bool PacksMode;

        public VaultCabinet(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
        }

        public VaultCabinet(Biota biota) : base(biota)
        {
        }

        /// <summary>Never resets: a Chest clears its contents 120 s after opening otherwise (and the strongboxes in it are the player's).</summary>
        public override double Default_ChestResetInterval => double.PositiveInfinity;

        public override ActivationResult CheckUseRequirements(WorldObject activator)
        {
            if (activator is Player player && player.Guid.Full == OwnerGuid)
                return new ActivationResult(true);

            return new ActivationResult(false);
        }

        public override void ActOnUse(WorldObject wo)
        {
            if (wo is not Player player || player.Guid.Full != OwnerGuid)
                return;

            // retail's chest-bar close button sends a Use (seen 12-10): a Use while open closes it once the client shows it. Opened
            // by this double-click, retail shows it at once; opened by the server (plain /storage beside it), retail shows it only
            // at the next double-click (VaultIndex.ClientShown)
            if (IsOpen && Viewer == player.Guid.Full)
            {
                if (ClientShown)
                    Close(player);
                else
                {
                    ClientShown = true;
                    VaultManager.ShowCabinetAgain(this, player);
                }
            }
            else
                VaultManager.OpenCabinet(player, this, byUse: true);
        }

        /// <summary>Gone without being closed (landblock unload, shutdown): its strongboxes go back to the stores first, saved.</summary>
        public override void Destroy(bool raiseNotifyOfDestructionEvent = true, bool fromLandblockUnload = false, bool enqueueDatabaseRemove = true)
        {
            try
            {
                VaultManager.ReleaseCabinet(this);
            }
            finally
            {
                base.Destroy(raiseNotifyOfDestructionEvent, fromLandblockUnload, enqueueDatabaseRemove);
            }
        }
    }
}
