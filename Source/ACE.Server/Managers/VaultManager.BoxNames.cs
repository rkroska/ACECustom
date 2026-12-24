using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Strongboxes by name (owner 11-14: "Does every strongbox need to say 'Strongbox N' at the start? Can we freely rename?" ->
    /// "what ever you think is best"). A named strongbox shows its name first and keeps its number ("Bow Stash (#1)",
    /// PageName). Every /storage command that takes a strongbox takes its number
    /// ("3", Bound: "p1") or its name - the whole name or the start of it, any case; quotes allowed. Names need not be unique: a name
    /// that fits several strongboxes lists them and asks for the number (so /storage sort's names never clash with a player's).
    /// </summary>
    public static partial class VaultManager
    {
        private static readonly Regex FullBoxName = new(@"^(personal |bound )?strongbox (\d+)(?= |$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ShownBoxName = new(@"^strongbox \((personal )?#(\d+)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"3", "Strongbox (#3)" or the older "Strongbox 3" = Strongbox 3; "p3" (or the old "b3", "a3"), "Strongbox (personal #3)" or
        /// "Personal Strongbox 3" = Personal Strongbox 3. A named one's whole name ("Food (#1)") is found by WithBox, against its real name.</summary>
        public static bool TryBoxNumber(string text, out PageKind kind, out int number)
        {
            text = (text ?? "").Trim();
            if (FullBoxName.Match(text) is { Success: true } full && full.Length == text.Length)
                text = (full.Groups[1].Success ? "p" : "") + full.Groups[2].Value;
            else if (ShownBoxName.Match(text) is { Success: true } shown)
                text = (shown.Groups[1].Success ? "p" : "") + shown.Groups[2].Value;
            kind = PageKind.Account;
            if (text.Length > 1 && (char.ToLowerInvariant(text[0]) is 'p' or 'b' or 'a') && char.IsDigit(text[1]))
            {
                kind = PageKind.Attuned;
                text = text.Substring(1);
            }
            return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number) && number > 0;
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
                Say(player, "Which strongbox? Give its number (Personal: p1) or its name.");
                return;
            }
            if (player.Account == null)
                return;
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            if (!LookupBegins(player))
                return;
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e)
                {
                    LookupEnds(characterId);
                    log.Error($"[VAULT] box lookup for {player.Name} failed: {e}");
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        if (!Gone(player))
                            Say(player, "Your storage could not be read - try it again.");
                    }));
                    return;
                }
                LookupEnds(characterId);

                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    if (Gone(player))
                        return;
                    var fit = BoxesFitting(pages, text, LabelOf);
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
                        + string.Join(", ", fit.OrderBy(p => p.Attuned).ThenBy(p => p.Number).Take(10).Select(p => $"{LabelOf(p)} = {(p.Attuned ? "p" : "")}{p.Number}"))
                        + " - use the number.");
                }));
            });
        }

        /// <summary>The named strongboxes a text means: its name or whole name ("Food (#1)") first, else the ones whose name starts with it.
        /// <paramref name="labelOf"/>: the name it has now (LabelOf: the copy in memory first). One = that one; more = the player picks.</summary>
        internal static List<PageRow> BoxesFitting(IEnumerable<PageRow> pages, string text, Func<PageRow, string> labelOf)
        {
            var named = pages.Select(p => (Page: p, Label: labelOf(p))).Where(p => !string.IsNullOrEmpty(p.Label)).ToList();
            var fit = named.Where(p => p.Label.Equals(text, StringComparison.OrdinalIgnoreCase) || IsWholeName(p.Page, p.Label, text)).ToList();
            if (fit.Count == 0)
                fit = named.Where(p => p.Label.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList();
            return fit.Select(p => p.Page).ToList();
        }

        /// <summary>The text is the strongbox's whole name as it is shown, "Food (#1)", "Quest Items (personal #2)".</summary>
        private static bool IsWholeName(PageRow p, string label, string text) =>
            !string.IsNullOrEmpty(label) && PageName(p.Attuned, p.Number, label).Equals(text, StringComparison.OrdinalIgnoreCase);

        /// <summary>/storage rename Big Swords "Long Axes": which of the words are the strongbox and which its new name. The words are the
        /// command's parameters - a quoted phrase is one of them, its quotes gone. A number wins, then the longest name a strongbox has
        /// that leaves a new name over, then a whole name (clears it), then the first word as the start of a name.</summary>
        public static void Rename(Player player, List<string> words)
        {
            string Box(int count) => string.Join(" ", words.Take(count)).Trim();
            void Give(int count) => WithBox(player, Box(count), (kind, number) => NamePage(player, kind, number, string.Join(" ", words.Skip(count))));

            for (var n = Math.Min(3, words.Count); n >= 1; n--)
                if (TryBoxNumber(Box(n), out _, out _))
                {
                    Give(n);
                    return;
                }
            if (player.Account == null)
                return;
            Query(player, (pages, items) => Give(RenameBoxWords(words, pages, LabelOf)));
        }

        /// <summary>/storage rename: how many of the first words name the strongbox (the rest is its new name). A number wins, then a quoted
        /// name ("Bow Stash" Long Axes is that strongbox, also if there is a "Bow Stash Long"), then the longest name a strongbox has that leaves
        /// a new name over, then a whole name (clears it), then the first word as the start of a name. Pure: unit tested (VaultBoxNameTests).</summary>
        internal static int RenameBoxWords(IReadOnlyList<string> words, IReadOnlyCollection<PageRow> pages, Func<PageRow, string> labelOf)
        {
            string Box(int count) => string.Join(" ", words.Take(count)).Trim();
            for (var n = Math.Min(3, words.Count); n >= 1; n--)
                if (TryBoxNumber(Box(n), out _, out _))
                    return n;
            bool IsName(int count) => pages.Any(p => string.Equals(labelOf(p), Box(count), StringComparison.OrdinalIgnoreCase) || IsWholeName(p, labelOf(p), Box(count)));
            if (words.Count > 1 && words[0].Contains(' ') && IsName(1))
                return 1;
            for (var n = words.Count - 1; n >= 1; n--)
                if (IsName(n))
                    return n;
            return IsName(words.Count) ? words.Count : 1;
        }

        /// <summary>A command's first argument (quoted, "Strongbox 3", or one word) and the rest: /storage copy look "bow stash" item.</summary>
        public static (string Box, string After) SplitBoxArg(string arg)
        {
            arg = (arg ?? "").Trim();
            if (arg.StartsWith("\""))
            {
                var end = arg.IndexOf('"', 1);
                if (end > 0)
                    return (arg.Substring(1, end - 1).Trim(), arg.Substring(end + 1).Trim());
            }
            if (FullBoxName.Match(arg) is { Success: true } full)
                return (full.Value, arg.Substring(full.Length).Trim());
            var words = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            return (words.Length > 0 ? words[0] : "", words.Length > 1 ? words[1].Trim() : "");
        }
    }
}
