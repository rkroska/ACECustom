using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>/iteminfo (owner 12-12): what a player needs to know of an item's picture, in three lines - a plugin's property dump prints
    /// about a hundred. Only what every client is sent with the item anyway.</summary>
    public static class ItemInfoCommands
    {
        [CommandHandler("iteminfo", AccessLevel.Player, CommandHandlerFlag.RequiresWorld,
            "The icon, overlay and underlay numbers of the item you examined last.", "")]
        public static void HandleItemInfo(Session session, params string[] parameters)
        {
            var player = session?.Player;
            if (player == null)
                return;

            var item = VaultManager.LastExamined(player);
            if (item == null)
            {
                player.SendMessage("Examine an item first, then type /iteminfo.");
                return;
            }
            static string Number(uint? id) => id is uint i && i != 0 ? $"0x{i:X8}" : "none";
            player.SendMessage($"{item.Name}: {item.ItemType}, type id {item.WeenieClassId}, item id 0x{item.Guid.Full:X8}");
            player.SendMessage($"Icon {Number(item.IconId)}, overlay {Number(item.IconOverlayId)}, underlay {Number(item.IconUnderlayId)}");
            player.SendMessage("To put this picture on a strongbox: type /storage copy look, then double-click the strongbox.");
        }
    }
}
