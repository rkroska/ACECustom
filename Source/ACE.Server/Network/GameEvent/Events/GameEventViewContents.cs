
using System.Collections.Generic;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.WorldObjects;
using System.Linq;

namespace ACE.Server.Network.GameEvent.Events
{
    public class GameEventViewContents : GameEventMessage
    {
        public GameEventViewContents(Session session, Container container)
            : base(GameEventType.ViewContents, GameMessageGroup.UIQueue, session)
        {
            Writer.Write(container.Guid.Full);

            Writer.Write((uint)container.Inventory.Count);
            foreach (var inv in container.Inventory.Values.OrderBy(x => x.PlacementPosition))
            {
                Writer.Write(inv.Guid.Full);

                if (inv.WeenieType == WeenieType.Container)
                    Writer.Write((uint)ContainerType.Container);
                else if (inv.RequiresPackSlot)
                    Writer.Write((uint)ContainerType.Foci);
                else
                    Writer.Write((uint)ContainerType.NonContainer);
            }
        }

        /// <summary>A list only the client knows, every entry shown as an item (the storage slot's strongboxes, VaultManager.Slot).</summary>
        public GameEventViewContents(Session session, ObjectGuid container, ICollection<ObjectGuid> items)
            : base(GameEventType.ViewContents, GameMessageGroup.UIQueue, session)
        {
            Writer.Write(container.Full);
            Writer.Write((uint)items.Count);
            foreach (var item in items)
            {
                Writer.Write(item.Full);
                Writer.Write((uint)ContainerType.NonContainer);
            }
        }
    }
}
