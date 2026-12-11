using ACE.Entity.Enum;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>/triune - kept as a quiet alias of /aug since the Triune retire (owner 2026-11-22).</summary>
    public static class TriuneCommands
    {
        [CommandHandler("triune", AccessLevel.Player, CommandHandlerFlag.RequiresWorld,
            "Shows your augmentations, and this week's hunting rewards while you are in the T11+ lands (same as /aug; all: anywhere).", "/triune [all]")]
        public static void HandleTriune(Session session, params string[] parameters) => PlayerCommands.HandleAugmentReport(session, parameters);
    }
}
