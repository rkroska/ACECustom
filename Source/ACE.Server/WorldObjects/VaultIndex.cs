using ACE.Entity;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Managers;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// Account Vault index (owner 2026-10-28, "if they have 50 pages ... a pain to keep clicking"): a chest that lists the player's
    /// storage pages as tokens ("Page 3 - 87 items - Bows"). Taking or double-clicking a token opens that page (VaultManager.OnTokenTaken);
    /// nothing can be put in. Built when it opens, never saved, destroyed when it closes - it holds nothing but its own tokens.
    /// </summary>
    public class VaultIndex : Chest
    {
        public VaultIndex(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        public VaultIndex(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            ItemCapacity = 100;
            ContainerCapacity = 0;
            TimeToRot = -1;
            SuppressShardPersistence = true;
        }

        public override ActivationResult CheckUseRequirements(WorldObject activator)
        {
            // only its viewer
            if (activator is Player player && IsOpen && Viewer == player.Guid.Full)
                return new ActivationResult(true);

            return new ActivationResult(false);
        }

        public override void ActOnUse(WorldObject wo)
        {
            // retail shows a chest the server opened only once the player double-clicks it (12-09, VaultManager.DressBox); its
            // window's close button sends a Use too (12-10): the first Use shows it, the next one closes it
            if (wo is Player player && IsOpen && Viewer == player.Guid.Full)
            {
                if (ClientShown)
                    Close(player);
                else
                {
                    ClientShown = true;
                    VaultManager.ShowAgain(this, player);
                }
            }
        }

        /// <summary>The client has shown this open window (a Use while open shows it once, then closes it).</summary>
        public bool ClientShown;

        public override void FinishClose(Player player)
        {
            ClientShown = false;
            base.FinishClose(player);

            VaultManager.OnIndexClosed(this);
        }
    }
}
