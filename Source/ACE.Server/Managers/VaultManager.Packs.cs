using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Storage Packs (owner 11-14, C:\AI\Storage_Slots_Plan_2026-11-14.md): bought from a Quartermaster vendor (Enlightened Coins or MMDs),
    /// attuned (never traded). Using one (double-click, anywhere) adds the next strongbox to the account - wearing the pack's look, which
    /// is also what /storage sort files into it - and uses the pack up. A Bound Storage Pack adds this character's next Bound Strongbox.
    /// At the account's limit (vault_max_pages, Bound Strongboxes counted) the pack is refused and kept. One pack at a time per account.
    /// Weenies: C:\AI\2026-11-14_AccountStorage_Packs.sql (PropertyInt.VaultPackStyle = the look, PropertyBool.VaultPackBound).
    /// </summary>
    public static partial class VaultManager
    {
        private static readonly HashSet<uint> PackInUseByAccount = new();

        public static bool IsStoragePack(WorldObject wo) =>
            wo != null && (wo.GetProperty(PropertyInt.VaultPackStyle) != null || wo.GetProperty(PropertyBool.VaultPackBound) == true);

        /// <summary>Gem.ActOnUse on a Storage Pack.</summary>
        public static void UsePack(Player player, WorldObject pack)
        {
            if (!ServerConfig.vault_enabled.Value)
            {
                Say(player, "Storage is closed right now.");
                return;
            }
            if (player.Account == null)
                return;
            var accountId = player.Account.AccountId;
            if (IsSorting(accountId))
            {
                Say(player, "Your strongboxes are being sorted - use the pack in a moment.");
                return;
            }
            lock (Sync)
            {
                if (!PackInUseByAccount.Add(accountId))
                {
                    Say(player, "One Storage Pack at a time.");
                    return;
                }
            }

            var bound = pack.GetProperty(PropertyBool.VaultPackBound) == true;
            var styleNo = pack.GetProperty(PropertyInt.VaultPackStyle) ?? 0;   // Styles index + 1; 0 = the plain chest
            var characterId = player.Guid.Full;
            var packGuid = pack.Guid.Full;

            void Done()
            {
                lock (Sync)
                    PackInUseByAccount.Remove(accountId);
            }

            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e)
                {
                    log.Error($"[VAULT] storage pack lookup for {player.Name} failed: {e}");
                    Done();
                    return;
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    try
                    {
                        // still carried? (sold, dropped or used up while the lookup ran)
                        if (player.Session == null || pack.IsDestroyed || player.FindObject(packGuid, Player.SearchLocations.MyInventory) == null)
                            return;

                        var kind = bound ? PageKind.Attuned : PageKind.Account;
                        var have = pages.Where(p => p.Attuned == bound).Select(p => p.Number).ToHashSet();
                        // review 11-16 #3: a box the last pack made may not be in the database yet - its copy in memory counts too
                        lock (Sync)
                            foreach (var inMemory in Instances.Values)
                                if (inMemory.IsAttunedPage == bound && (bound ? inMemory.VaultCharacter == characterId : inMemory.VaultAccount == accountId))
                                    have.Add(inMemory.VaultPageNumber);
                        var number = Enumerable.Range(1, (int)ServerConfig.vault_max_pages.Value).FirstOrDefault(n => !have.Contains(n));
                        if (number == 0)
                        {
                            Say(player, $"Your account has all {ServerConfig.vault_max_pages.Value} strongboxes it can hold (Bound Strongboxes count too).");
                            return;
                        }

                        // the gate (Limits: the account's total) - granted, as this pack pays for it; refused = told why, pack kept
                        var page = ResolvePage(player, kind, accountId, number, null, null, granted: true);
                        if (page == null)
                            return;

                        if (styleNo > 0)
                            page.SetProperty(PropertyInt.VaultPageStyle, styleNo);
                        page.IconId = StyleIcon(page);
                        page.SaveBiotaToDatabase();
                        lock (Sync)
                            KeepLoadedLocked(page);   // made, not opened: leaves memory like a closed one

                        if (!player.TryConsumeFromInventoryWithNetworking(pack, 1))
                            log.Warn($"[VAULT] {player.Name}: {pack.Name} 0x{packGuid:X8} added {kind} strongbox {number} but could not be used up");

                        WireChangedAll(player);   // the storage plugin shows the new box
                        var style = StyleOf(styleNo);
                        log.Info($"[VAULT] {player.Name} used {pack.Name} 0x{packGuid:X8}: {(bound ? "attuned" : $"account {accountId}")} page {number} = 0x{page.Biota.Id:X8}, look {style.Key}");
                        Say(player, bound
                            ? $"Bound Strongbox {number} is yours - it wears the {style.Name} look. Attuned items keep to Bound Strongboxes."
                            : $"Strongbox {number} is yours - it wears the {style.Name} look, and /storage sort fills it with {(CategoryOf(style) == General ? "anything that has no strongbox of its own kind" : CategoryOf(style))}.");
                    }
                    finally
                    {
                        Done();
                    }
                }));
            });
        }
    }
}
