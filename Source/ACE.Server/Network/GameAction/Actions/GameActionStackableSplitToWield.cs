using ACE.Entity.Enum;
using ACE.Server.Managers;

namespace ACE.Server.Network.GameAction.Actions
{
    public static class GameActionStackableSplitToWield
    {
        [GameAction(GameActionType.StackableSplitToWield)]
        public static void Handle(ClientMessage message, Session session)
        {
            // Read in the applicable data.
            uint stackId    = message.Payload.ReadUInt32();
            var location    = (EquipMask)message.Payload.ReadInt32();
            int amount      = message.Payload.ReadInt32();

            if (!VaultManager.OverStorageWindow(session.Player, stackId))
                session.Player.HandleActionStackableSplitToWield(stackId, location, amount);
        }
    }
}
