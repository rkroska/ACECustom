
using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;

namespace ACE.Server.Network.GameAction.Actions
{
    public static class GameActionAddToTrade
    {
        [GameAction(GameActionType.AddToTrade)]
        public static void Handle(ClientMessage message, Session session)
        {
            var itemGuid = message.Payload.ReadUInt32();
            var tradeSlot = message.Payload.ReadUInt32();

            if (VaultManager.IsHeld(session.Player, itemGuid))   // let go over the storage plugin's window, with the trade window under it
            {
                session.Network.EnqueueSend(new GameEventTradeFailure(session, itemGuid, WeenieError.None));
                return;
            }
            session.Player.HandleActionAddToTrade(itemGuid, tradeSlot);
        }
    }
}
