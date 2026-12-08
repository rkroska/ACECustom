using ACE.Entity.Enum;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>Earned augmentation gems (owner 2026-12-04): /usegems uses every one in the pack at once.</summary>
    public static class AugGemCommands
    {
        /// <summary>
        /// /usegems: every augmentation gem the player carries, after one Yes / No that says how many gems are used and what
        /// they save (the luminance NPC's luminance and the Ancient Statue's Enlightened Coins for the same augs) - see
        /// AugGems.UseAll.
        /// </summary>
        [CommandHandler("usegems", AccessLevel.Player, CommandHandlerFlag.RequiresWorld, "Uses all of your augmentation gems at once, after a Yes / No that says what they save.", "")]
        public static void HandleUseGems(Session session, params string[] parameters)
        {
            ACE.Server.Managers.ZoneControl.AugGems.UseAll(session?.Player);
        }
    }
}
