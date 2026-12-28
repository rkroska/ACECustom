using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Storage Packs (owner 11-14, C:\AI\Storage_Slots_Plan_2026-11-14.md): bought from a Storage Keeper vendor (one for Enlightened Coins, one for MMDs),
    /// attuned (never traded). Using one (double-click, anywhere) adds the next strongbox to the account - wearing the pack's look, which
    /// is also what /storage sort files into it - and uses the pack up. A Personal Storage Pack adds this character's next Personal Strongbox.
    /// At the account's limit (vault_max_pages, Personal Strongboxes counted) the pack is refused and kept. One pack at a time per account.
    /// Weenies: C:\AI\2026-11-14_AccountStorage_Packs.sql (PropertyInt.VaultPackStyle = the look, PropertyBool.VaultPackBound).
    /// </summary>
    public static partial class VaultManager
    {
        private static readonly HashSet<uint> PackInUseByAccount = new();

        public static bool IsStoragePack(WorldObject wo) =>
            wo != null && (wo.GetProperty(PropertyInt.VaultPackStyle) != null || wo.GetProperty(PropertyBool.VaultPackBound) == true);

        /// <summary>A pack used up for a strongbox that then could not be made: the same pack goes back into the player's packs.</summary>
        private static void GivePackBack(Player player, WorldObject pack, bool bound, int styleNo)
        {
            var again = WorldObjectFactory.CreateNewWorldObject(pack.WeenieClassId);
            if (again != null)
            {
                if (bound)
                    again.SetProperty(PropertyBool.VaultPackBound, true);
                if (styleNo > 0)
                    again.SetProperty(PropertyInt.VaultPackStyle, styleNo);
                if (player.TryCreateInInventoryWithNetworking(again))
                {
                    log.Warn($"[VAULT] {player.Name}: {pack.Name} used up, but no strongbox could be made - a new one was given back (0x{again.Guid.Full:X8})");
                    Say(player, $"Your {pack.Name} is back in your pack - nothing was used.");
                    return;
                }
                again.Destroy();
            }
            log.Error($"[VAULT] {player.Name}: {pack.Name} (wcid {pack.WeenieClassId}) used up, no strongbox made, and it could not be given back - give one by hand");
            Say(player, "Your pack could not be given back - tell a staff member, nothing else was changed.");
        }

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
                try { ReadBoxes(); }
                catch (Exception e)
                {
                    log.Error($"[VAULT] storage pack lookup for {player.Name} failed: {e}");
                    Done();
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        if (!Gone(player))
                            Say(player, "Your storage could not be read - the pack was not used. Try it again.");
                    }));
                    return;
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    try
                    {
                        // still carried? (sold, dropped or used up while the lookup ran)
                        if (Gone(player) || pack.IsDestroyed || player.FindObject(packGuid, Player.SearchLocations.MyInventory) == null)
                            return;

                        var kind = bound ? PageKind.Attuned : PageKind.Account;
                        var have = BoxesOf(kind, bound ? characterId : accountId).Select(b => b.Number).ToHashSet();
                        // a player with no storage yet keeps the free first strongbox: the pack they paid for adds the second
                        var freeFirst = have.Count == 0;
                        if (freeFirst)
                            have.Add(1);
                        var maxPages = MaxPages;
                        var number = Enumerable.Range(1, maxPages).FirstOrDefault(n => !have.Contains(n));
                        if (number == 0)
                        {
                            Say(player, $"Your account has all {maxPages} strongboxes it can hold (Personal Strongboxes count too).");
                            return;
                        }

                        if (freeFirst)
                        {
                            var first = ResolvePage(player, kind, accountId, 1, null, null);
                            if (first == null)
                                return;   // told why, pack kept
                            lock (Sync)
                                KeepLoadedLocked(first);
                        }

                        // the gate (Limits: the account's total) - granted, as this pack pays for it; refused = told why, pack kept
                        if (!NewPageAllowed(characterId, kind, accountId, number, true, out var why))
                        {
                            Say(player, why);
                            return;
                        }
                        // paid first, then made (CodeRabbit #699): the pack is used up before the strongbox exists
                        if (!player.TryConsumeFromInventoryWithNetworking(pack, 1))
                        {
                            Say(player, "The pack could not be used - nothing was added. Try it again.");
                            return;
                        }
                        var page = ResolvePage(player, kind, accountId, number, null, null, granted: true);
                        if (page == null)
                        {
                            GivePackBack(player, pack, bound, styleNo);
                            return;
                        }

                        if (styleNo > 0)
                            page.SetProperty(PropertyInt.VaultPageStyle, styleNo);
                        page.IconId = LookOf(page).Icon;
                        SaveChangedItems(page, 20);
                        lock (Sync)
                            KeepLoadedLocked(page);   // made, not opened: leaves memory like a closed one

                        ListChanged(player);   // the storage slot and the plugin show the new box
                        var style = StyleOf(styleNo);
                        log.Info($"[VAULT] {player.Name} used {pack.Name} 0x{packGuid:X8}: {(bound ? "attuned" : $"account {accountId}")} page {number} = 0x{page.Biota.Id:X8}, look {style.Key}");
                        Say(player, (bound
                            ? $"{PlainName(true, number)} is yours ({style.Name} look). Attuned items keep to Personal Strongboxes."
                            : $"{PlainName(false, number)} is yours ({style.Name} look). /storage sort fills it with {(CategoryOf(style) == General ? "anything that has no strongbox of its own kind" : CategoryOf(style))}.")
                            + " It is in the storage pack beside your inventory."
                            + (freeFirst ? $" Your free {PlainName(bound, 1)} is ready too." : ""));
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
