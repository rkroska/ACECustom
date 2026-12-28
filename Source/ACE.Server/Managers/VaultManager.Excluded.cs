using System.Collections.Generic;

using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Items that never go into a strongbox (owner 12-13): everything /bank deposit takes - money belongs in the bank, which does not look
    /// into strongboxes - and the wcids of vault_excluded_items. Asked on every way in: a drag, a stack split or merge, /storage put and the
    /// storage plugin's put. Taking an item out, moving it within storage and /storage sort are never refused.
    /// </summary>
    public static partial class VaultManager
    {
        // What the Deposit methods of Player_Bank take by wcid. A new kind there belongs here too. The luminance tokens
        // (Player.IsLumToken) and the trade notes (their item type, as GetTradeNotes) follow the bank by themselves.
        private static readonly HashSet<uint> BankItems = new()
        {
            273,                                                  // Pyreal
            8326, 8331, 8327, 8330,                               // Copper, Silver, Gold, Pyreal Pea
            48746, 48748, 52010, 51954, 500010,                   // legendary keys: 1, 2, 5, 10 and 25 uses
            90000104, 90000107, 90000108, 90000109, 90000110,     // mythical keys: 1, 2, 5, 10 and 25 uses
            300004, 300003,                                       // Enlightened Coin, Weakly Enlightened Coin
            Player.PRESTIGE_COIN_WCID, Player.ENLIGHTENMENT_TOKEN_WCID,
        };

        private static bool IsBankItem(WorldObject item) =>
            BankItems.Contains(item.WeenieClassId) || Player.IsLumToken(item.WeenieClassId)
            || (item.ItemType == ItemType.PromissoryNote && item.WeenieClassId != 43901);   // 43901 = Promissory Note: the bank does not take it

        // the parsed setting, replaced as one object when its text changes (read by many threads at once)
        private sealed record ExcludedList(string Raw, HashSet<uint> Wcids);
        private static volatile ExcludedList _excluded = new("", new HashSet<uint>());

        private static bool IsExcludedBySetting(uint wcid)
        {
            var raw = ServerConfig.vault_excluded_items.Value ?? "";
            var list = _excluded;
            if (list.Raw != raw)
                _excluded = list = new ExcludedList(raw, CloneZones.ParseWcids(raw));
            return list.Wcids.Contains(wcid);
        }

        /// <summary>Why this item may not go into any strongbox, as told to the player; null = it may.</summary>
        public static string WhyNotStored(WorldObject item)
        {
            if (IsBankItem(item))
                return $"{item.Name} cannot go into storage - bank it with /b d";
            return IsExcludedBySetting(item.WeenieClassId) ? $"{item.Name} cannot go into storage" : null;
        }
    }
}
