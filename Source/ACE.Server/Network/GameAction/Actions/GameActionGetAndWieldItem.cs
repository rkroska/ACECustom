using ACE.Entity.Enum;
using ACE.Server.Managers;

namespace ACE.Server.Network.GameAction.Actions
{
    public static class GameActionGetAndWieldItem
    {
        [GameAction(GameActionType.GetAndWieldItem)]
        public static void Handle(ClientMessage message, Session session)
        {
            uint itemGuid = message.Payload.ReadUInt32();
            var location = (EquipMask)message.Payload.ReadInt32();

            if (!VaultManager.OverStorageWindow(session.Player, itemGuid))
                session.Player.HandleActionGetAndWieldItem(itemGuid, location);
        }
    }
}
