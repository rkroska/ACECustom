using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Strongboxes by name (owner 11-14: "Does every strongbox need to say 'Strongbox N' at the start? Can we freely rename?" ->
    /// "what ever you think is best"). A named strongbox shows its name first ("Bow Stash - 1 item"); its number stays in the open
    /// strongbox's title ("Bow Stash (#1)") and in /storage boxes. Every /storage command that takes a strongbox takes its number
    /// ("3", Bound: "b1") or its name - the whole name or the start of it, any case; quotes allowed. Names need not be unique: a name
    /// that fits several strongboxes lists them and asks for the number (so /storage sort's names never clash with a player's).
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>"3" = Strongbox 3, "b3" (or the old "a3") = Bound Strongbox 3.</summary>
        public static bool TryBoxNumber(string text, out PageKind kind, out int number)
        {
            text = (text ?? "").Trim();
            kind = PageKind.Account;
            if (text.Length > 1 && (char.ToLowerInvariant(text[0]) == 'b' || char.ToLowerInvariant(text[0]) == 'a') && char.IsDigit(text[1]))
            {
                kind = PageKind.Attuned;
                text = text.Substring(1);
            }
            return int.TryParse(text, out number) && number > 0;
        }

        /// <summary>The strongbox a player means: a number, or (part of) a name. Calls <paramref name="then"/> on the world queue, or
        /// tells the player that none / several fit.</summary>
        public static void WithBox(Player player, string text, Action<PageKind, int> then)
        {
            text = (text ?? "").Trim().Trim('"').Trim();
            if (TryBoxNumber(text, out var kind, out var number))
            {
                then(kind, number);
                return;
            }
            if (text.Length == 0)
            {
                Say(player, "Which strongbox? Give its number (Bound: b1) or its name.");
                return;
            }
            if (player.Account == null)
                return;
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e) { log.Error($"[VAULT] box lookup for {player.Name} failed: {e}"); return; }

                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (player.Session == null)
                        return;
                    var named = pages.Where(p => !string.IsNullOrEmpty(p.Label)).ToList();
                    var fit = named.Where(p => p.Label.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (fit.Count == 0)
                        fit = named.Where(p => p.Label.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (fit.Count == 1)
                    {
                        then(fit[0].Attuned ? PageKind.Attuned : PageKind.Account, fit[0].Number);
                        return;
                    }
                    if (fit.Count == 0)
                    {
                        Say(player, $"You have no strongbox named '{text}'. /storage boxes lists them.");
                        return;
                    }
                    Say(player, $"'{text}' fits {fit.Count} strongboxes: "
                        + string.Join(", ", fit.OrderBy(p => p.Attuned).ThenBy(p => p.Number).Take(10).Select(p => $"{p.Label} = {(p.Attuned ? "b" : "")}{p.Number}"))
                        + " - use the number.");
                }));
            });
        }

        /// <summary>A command's first argument (quoted or one word) and the rest: /storage name "bow stash" Bows.</summary>
        public static (string Box, string After) SplitBoxArg(string arg)
        {
            arg = (arg ?? "").Trim();
            if (arg.StartsWith("\""))
            {
                var end = arg.IndexOf('"', 1);
                if (end > 0)
                    return (arg.Substring(1, end - 1).Trim(), arg.Substring(end + 1).Trim());
            }
            var words = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            return (words.Length > 0 ? words[0] : "", words.Length > 1 ? words[1].Trim() : "");
        }

        /// <summary>The Ledger's line for a strongbox there is: its name first when it has one.</summary>
        public static string TokenName(bool attuned, int number, string label, int count)
        {
            var items = $"{count} item{(count == 1 ? "" : "s")}";
            if (string.IsNullOrEmpty(label))
                return $"{(attuned ? "Bound Strongbox" : "Strongbox")} {number} - {items}";
            return attuned ? $"{label} - {items} - bound" : $"{label} - {items}";
        }
    }
}
