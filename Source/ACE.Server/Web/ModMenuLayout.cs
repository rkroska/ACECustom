using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using ACE.Entity.Enum;

namespace ACE.Server.Web
{
    /// <summary>
    /// Where an admin has put mod menu entries (the portal's Menu Layout page). It only says where an entry is listed:
    /// there is nothing in it that decides who sees or may use a page.
    /// </summary>
    public sealed class ModMenuLayout
    {
        /// <summary>The player menu: the portal's player groups, then the headings mods added.</summary>
        public const string PlayerArea = "player";
        /// <summary>Under Staff Tools.</summary>
        public const string AdminArea = "admin";
        /// <summary>The heading of an entry whose mod named none.</summary>
        public const string DefaultHeading = "Community";

        public const int MaxHeadingLength = 40;
        public const int MaxPlacements = 500;
        public const int MaxHeadings = 100;
        public const int MaxOrder = 10000;

        private static readonly Regex PageIdPattern =
            new Regex(@"^[a-z0-9][a-z0-9-]{0,47}/[a-z0-9][a-z0-9-]{0,47}\z", RegexOptions.Compiled);

        /// <summary>The entries an admin placed, by "mod/key". An entry that is not here stays where its mod put it.</summary>
        public Dictionary<string, ModMenuPlacement> Pages { get; set; } =
            new Dictionary<string, ModMenuPlacement>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Heading order in the player menu. Headings not named here follow, in the order the mods give.</summary>
        public List<string> PlayerHeadings { get; set; } = new List<string>();

        /// <summary>
        /// Order of the Staff Tools headings that mods or admins added (the portal keeps its own headings in their places).
        /// </summary>
        public List<string> AdminHeadings { get; set; } = new List<string>();

        public static string PageId(ModWebPage page) => $"{page.Mod}/{page.Key}";

        /// <summary>
        /// The menu entries in the order the portal lists them. It returns exactly the entries given (pass only those the
        /// caller may see), each with its <see cref="ModWebPage.MinAccess"/> unchanged.
        /// Order: player menu then Staff Tools; headings as listed in the layout, then the rest by their pages' mod order;
        /// inside a heading, placed entries first, then the others by mod order and title.
        /// </summary>
        public List<ModMenuEntry> Apply(IEnumerable<ModWebPage> visible)
        {
            var entries = new List<(ModMenuEntry Entry, int? Placed)>();
            foreach (var page in visible)
            {
                Pages.TryGetValue(PageId(page), out var placed);
                entries.Add((new ModMenuEntry
                {
                    Mod = page.Mod,
                    Key = page.Key,
                    Title = page.Title,
                    Url = page.Url,
                    Icon = page.Icon,
                    MinAccess = page.MinAccess,
                    Order = page.Order,
                    Area = placed?.Area ?? PlayerArea,
                    Section = placed?.Heading ?? page.Section ?? DefaultHeading,
                }, placed?.Order));
            }

            var result = new List<ModMenuEntry>();
            foreach (var area in new[] { PlayerArea, AdminArea })
            {
                var saved = area == AdminArea ? AdminHeadings : PlayerHeadings;
                var headings = entries.Where(e => e.Entry.Area == area)
                    .GroupBy(e => e.Entry.Section, StringComparer.OrdinalIgnoreCase)
                    .Select(g =>
                    {
                        var byMod = g.OrderBy(e => e.Entry.Order).ThenBy(e => e.Entry.Title, StringComparer.OrdinalIgnoreCase).ToList();
                        var rank = saved.FindIndex(h => string.Equals(h, g.Key, StringComparison.OrdinalIgnoreCase));
                        return new
                        {
                            Rank = rank < 0 ? int.MaxValue : rank,
                            First = byMod[0].Entry,
                            // One spelling per heading: the saved list's, else its first entry's.
                            Name = rank < 0 ? byMod[0].Entry.Section : saved[rank],
                            Entries = byMod.OrderBy(e => e.Placed ?? int.MaxValue).ToList(), // stable: mod order breaks ties
                        };
                    })
                    .OrderBy(h => h.Rank).ThenBy(h => h.First.Order).ThenBy(h => h.First.Title, StringComparer.OrdinalIgnoreCase);

                foreach (var heading in headings)
                {
                    foreach (var (entry, _) in heading.Entries)
                    {
                        entry.Section = heading.Name;
                        result.Add(entry);
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// This layout with an admin's change applied, or null with <paramref name="error"/> saying why it was refused.
        /// Entries the change does not name keep what they have, so a mod that is not loaded keeps its place.
        /// </summary>
        public ModMenuLayout With(ModMenuLayoutChange change, out string error)
        {
            error = null;
            var next = new ModMenuLayout();
            if (!change.ResetAll)
            {
                foreach (var (id, placement) in Pages)
                    next.Pages[id] = placement;
                next.PlayerHeadings = PlayerHeadings.ToList();
                next.AdminHeadings = AdminHeadings.ToList();
            }

            foreach (var (rawId, placement) in change.Pages ?? new Dictionary<string, ModMenuPlacement>())
            {
                var id = (rawId ?? "").ToLowerInvariant();
                if (!PageIdPattern.IsMatch(id))
                {
                    error = "A page id is not \"mod/key\".";
                    return null;
                }
                if (placement == null)
                {
                    next.Pages.Remove(id);
                    continue;
                }
                if (placement.Area != PlayerArea && placement.Area != AdminArea)
                {
                    error = $"{id}: the area must be \"{PlayerArea}\" or \"{AdminArea}\".";
                    return null;
                }
                var heading = CleanHeading(placement.Heading);
                if (heading == null)
                {
                    error = $"{id}: a heading needs 1 to {MaxHeadingLength} characters, with no line breaks or control characters.";
                    return null;
                }
                if (placement.Order < 0 || placement.Order > MaxOrder)
                {
                    error = $"{id}: the order must be from 0 to {MaxOrder}.";
                    return null;
                }
                next.Pages[id] = new ModMenuPlacement { Area = placement.Area, Heading = heading, Order = placement.Order };
            }

            if (next.Pages.Count > MaxPlacements)
            {
                error = $"At most {MaxPlacements} pages can be placed. Use Reset all to clear old ones.";
                return null;
            }

            if (change.PlayerHeadings != null && (next.PlayerHeadings = CleanHeadings(change.PlayerHeadings)) == null
                || change.AdminHeadings != null && (next.AdminHeadings = CleanHeadings(change.AdminHeadings)) == null)
            {
                error = $"A heading list takes up to {MaxHeadings} headings of 1 to {MaxHeadingLength} characters.";
                return null;
            }
            return next;
        }

        /// <summary>
        /// A layout read back from storage, with anything unusable dropped (so a hand-edited row cannot break the menu).
        /// </summary>
        public ModMenuLayout Cleaned()
        {
            var clean = new ModMenuLayout();
            foreach (var (id, placement) in Pages ?? new Dictionary<string, ModMenuPlacement>())
            {
                var one = new ModMenuLayoutChange { Pages = new Dictionary<string, ModMenuPlacement> { [id] = placement } };
                var checkedOne = new ModMenuLayout().With(one, out _);
                if (checkedOne == null)
                    continue;
                foreach (var (cleanId, cleanPlacement) in checkedOne.Pages)
                    clean.Pages[cleanId] = cleanPlacement;
            }
            clean.PlayerHeadings = CleanHeadings((PlayerHeadings ?? new List<string>()).Where(h => CleanHeading(h) != null)) ?? new List<string>();
            clean.AdminHeadings = CleanHeadings((AdminHeadings ?? new List<string>()).Where(h => CleanHeading(h) != null)) ?? new List<string>();
            return clean;
        }

        /// <summary>
        /// A mod's section made into a heading the layout accepts (a page under any other could not be reordered or
        /// saved): control characters become spaces and a long name is cut. Null when nothing is left.
        /// </summary>
        public static string FitHeading(string section)
        {
            var heading = new string((section ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (heading.Length > MaxHeadingLength)
            {
                // Don't leave half of a two-part character at the cut.
                var length = char.IsHighSurrogate(heading[MaxHeadingLength - 1]) ? MaxHeadingLength - 1 : MaxHeadingLength;
                heading = heading.Substring(0, length).TrimEnd();
            }
            return heading.Length == 0 ? null : heading;
        }

        private static string CleanHeading(string heading)
        {
            heading = heading?.Trim();
            return string.IsNullOrEmpty(heading) || heading.Length > MaxHeadingLength || heading.Any(char.IsControl) ? null : heading;
        }

        /// <summary>Trimmed and without repeats (ignoring case); null if any is unusable or there are too many.</summary>
        private static List<string> CleanHeadings(IEnumerable<string> headings)
        {
            var result = new List<string>();
            foreach (var raw in headings)
            {
                var heading = CleanHeading(raw);
                if (heading == null)
                    return null;
                if (!result.Contains(heading, StringComparer.OrdinalIgnoreCase))
                    result.Add(heading);
            }
            return result.Count > MaxHeadings ? null : result;
        }
    }

    /// <summary>Where an admin put one mod menu entry.</summary>
    public sealed class ModMenuPlacement
    {
        public string Area { get; set; } = ModMenuLayout.PlayerArea;
        public string Heading { get; set; } = "";
        /// <summary>Position among the placed entries of its heading, lower first.</summary>
        public int Order { get; set; }
    }

    /// <summary>What an admin saves. It has no field for access: a mod's minAccess cannot be changed from here.</summary>
    public sealed class ModMenuLayoutChange
    {
        /// <summary>The revision the admin's page was loaded at; an older one is refused.</summary>
        public int Revision { get; set; }
        /// <summary>Start from no layout at all (also forgets the places of mods that are not loaded).</summary>
        public bool ResetAll { get; set; }
        /// <summary>Entries to place, by "mod/key"; null puts one back where its mod has it.</summary>
        public Dictionary<string, ModMenuPlacement> Pages { get; set; }
        /// <summary>New heading order, or null to keep the saved one.</summary>
        public List<string> PlayerHeadings { get; set; }
        /// <summary>New heading order, or null to keep the saved one.</summary>
        public List<string> AdminHeadings { get; set; }
    }

    /// <summary>A mod menu entry as the portal lists it: its registration, in the place the layout gives it.</summary>
    public sealed class ModMenuEntry
    {
        public string Mod { get; set; } = "";
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        /// <summary><see cref="ModMenuLayout.PlayerArea"/> or <see cref="ModMenuLayout.AdminArea"/>.</summary>
        public string Area { get; set; } = ModMenuLayout.PlayerArea;
        /// <summary>The heading it is listed under.</summary>
        public string Section { get; set; } = ModMenuLayout.DefaultHeading;
        public string Icon { get; set; }
        public AccessLevel? MinAccess { get; set; }
        /// <summary>The order the mod registered (the list is already sorted: don't sort by this).</summary>
        public int Order { get; set; }
    }
}
