using ACE.Server.Managers;

namespace ACE.Server.Network.GameAction.Actions
{
    public static class GameActionDropItem
    {
        [GameAction(GameActionType.DropItem)]

        public static void Handle(ClientMessage message, Session session)
        {
            var itemGuid = message.Payload.ReadUInt32();

            if (!VaultManager.OverStorageWindow(session.Player, itemGuid))
                session.Player.HandleActionDropItem(itemGuid);
        }
    }
}
