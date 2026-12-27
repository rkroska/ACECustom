using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.World;
using ACE.DatLoader;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// A strongbox's picture picked on the website (owner 12-15: "a button next to edit name for picture, then pop up a list of all available
    /// icons"): the same free picture as /storage copy look, for account and Personal strongboxes. Only the picture - what /storage sort
    /// puts in a strongbox still comes from its Storage Pack.
    /// </summary>
    public static partial class VaultManager
    {
        /// <param name="Name">the names of items that wear it, for the search ("Bow, Yumi, ...")</param>
        public sealed record SiteIcon(uint Icon, string Name)
        {
            /// <summary>Every name the search finds it by: all items with this picture, not only the few shown (CodeRabbit #699).</summary>
            [System.Text.Json.Serialization.JsonIgnore]
            public string Search { get; init; }
        }
        public sealed record SiteIcons(List<SiteIcon> Icons, int Total, int Page, int Pages);

        public const int SiteIconsPerPage = 120;
        private const int NamesPerIcon = 4;
        private const long SiteIconsForMs = 30 * 60 * 1000;   // content shipped with /clearcache shows up by then

        /// <param name="At">Environment.TickCount64 when it was asked for (never goes back with the clock)</param>
        /// <param name="Hidden">recipe_guide_hidden_wcids when it was made: items players cannot get yet give no picture and no name</param>
        /// <param name="Before">the last finished list with the same hidden items, given out while this one is made</param>
        private sealed record SiteIconCache(Task<(List<SiteIcon> List, HashSet<uint> Icons)> Made, long At, string Hidden,
            Task<(List<SiteIcon> List, HashSet<uint> Icons)> Before);
        private static readonly object siteIconsLock = new();
        private static SiteIconCache siteIcons;

        /// <summary>Every icon an item in the game wears: made on the first ask, again after a failure, after 30 minutes, or when the hidden items change.</summary>
        private static Task<(List<SiteIcon> List, HashSet<uint> Icons)> SiteIconsNow()
        {
            var hidden = ServerConfig.recipe_guide_hidden_wcids.Value ?? "";
            lock (siteIconsLock)
            {
                var now = Environment.TickCount64;
                var c = siteIcons;
                if (c == null || c.Hidden != hidden || c.Made.IsFaulted || c.Made.IsCanceled || now - c.At > SiteIconsForMs)
                {
                    var before = c?.Hidden != hidden ? null : c.Made.IsCompletedSuccessfully ? c.Made : c.Before;
                    siteIcons = c = new SiteIconCache(Task.Run(() => MakeSiteIcons(hidden)), now, hidden, before);
                }
                return c.Made.IsCompletedSuccessfully || c.Before == null ? c.Made : c.Before;
            }
        }

        private static (List<SiteIcon>, HashSet<uint>) MakeSiteIcons(string hiddenText)
        {
            try
            {
                var hidden = Controllers.RecipeGuideController.ParseHidden(hiddenText);
                using var ctx = new WorldDbContext();
                var worn = ctx.WeeniePropertiesDID.AsNoTracking().Where(d => d.Type == (ushort)PropertyDataId.Icon).Select(d => new { d.ObjectId, d.Value }).ToList()
                    .Where(w => !hidden.Contains(w.ObjectId)).ToList();
                var names = ctx.WeeniePropertiesString.AsNoTracking().Where(s => s.Type == (ushort)PropertyString.Name).Select(s => new { s.ObjectId, s.Value }).ToList()
                    .GroupBy(s => s.ObjectId).ToDictionary(g => g.Key, g => g.First().Value);
                var namesOf = worn.GroupBy(w => w.Value).ToDictionary(g => g.Key, g => g.Select(w => names.GetValueOrDefault(w.ObjectId)?.Trim()).Where(n => !string.IsNullOrEmpty(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n.Length).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList());
                string AllNames(uint icon, IEnumerable<string> more) => string.Join(" ", more.Concat(namesOf.GetValueOrDefault(icon) ?? new List<string>()));
                var packs = Styles.Where(s => IsPicture(s.Icon)).GroupBy(s => s.Icon)
                    .Select(g => new SiteIcon(g.Key, string.Join(", ", g.Select(s => s.Name))) { Search = AllNames(g.Key, g.Select(s => s.Name)) }).ToList();
                var packIcons = packs.Select(p => p.Icon).ToHashSet();
                var items = namesOf.Keys.Where(icon => !packIcons.Contains(icon) && IsPicture(icon))
                    .Select(icon => new SiteIcon(icon, string.Join(", ", namesOf[icon].Take(NamesPerIcon))) { Search = AllNames(icon, Array.Empty<string>()) })
                    .OrderBy(i => i.Name.Length == 0).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Icon).ToList();
                log.Info($"[VAULT] website pictures: {packs.Count} Storage Pack pictures and {items.Count} item icons");
                var list = packs.Concat(items).ToList();
                return (list, list.Select(i => i.Icon).ToHashSet());
            }
            catch (Exception e)
            {
                log.Error($"[VAULT] website pictures could not be made: {e}");
                throw;
            }
        }

        /// <summary>The same as IsIcon, read from the picture's header only: IsIcon keeps every picture it reads in memory, and these are 6,000.</summary>
        private static bool IsPicture(uint id)
        {
            if (id >> 24 != 0x06 || (id & 0xFFFFFF) < FirstIcon || !DatManager.PortalDat.AllFiles.TryGetValue(id, out var file) || file.FileSize > IconBytes)
                return false;
            var bytes = DatManager.PortalDat.GetReaderForFile(id)?.Buffer;
            if (bytes == null || bytes.Length < 16)
                return false;
            var width = BitConverter.ToInt32(bytes, 8);   // Texture: id, unknown, width, height
            var height = BitConverter.ToInt32(bytes, 12);
            return width is >= 24 and <= 32 && height is >= 24 and <= 32;
        }

        /// <summary>One page of the pictures whose item names hold <paramref name="words"/> (every word), first page = 1.</summary>
        public static async Task<SiteIcons> SiteIconList(string words, int page)
        {
            var wanted = (words ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (wanted.Length > 6 || words?.Length > 60)
                throw new SiteRefusedException("Search for a few words of an item's name.");
            var all = (await SiteIconsNow()).List;
            var found = wanted.Length == 0 ? all : all.Where(i => wanted.All(w => (i.Search ?? i.Name).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            var pages = Math.Max(1, (found.Count + SiteIconsPerPage - 1) / SiteIconsPerPage);
            page = Math.Clamp(page, 1, pages);
            return new SiteIcons(found.Skip((page - 1) * SiteIconsPerPage).Take(SiteIconsPerPage).ToList(), found.Count, page, pages);
        }

        /// <summary>A strongbox's picture: one of the list's, or null = its Storage Pack's own again. Its id comes back (the free first one is made by this).</summary>
        public static async Task<uint> SiteSetLook(uint accountId, uint boxId, uint? icon)
        {
            // before anything is loaded or made; only the list's pictures, so no other file of the client's is ever read for this
            if (icon is uint asked && !(await SiteIconsNow()).Icons.Contains(asked))
                throw new SiteRefusedException("That picture cannot go on a strongbox.");
            var page = await SitePage(accountId, boxId);
            return await OnWorldQueueOrNever(() =>
            {
                SiteCheck(WhySiteClosed(accountId));
                if (!IsLiveCopy(page))
                    throw new SiteRefusedException("That strongbox was put away meanwhile. Try it again.");
                SetLook(page, icon is uint own ? new BoxLook(own) : null);
                SaveChangedItems(page, 20);
                lock (Sync)
                    KeepLoadedLocked(page, KeepAskedPageSeconds);
                log.Info($"[VAULT] account {accountId} gave {PageName(page)} (0x{page.Biota.Id:X8}) " + (icon is uint i ? $"picture 0x{i:X8}" : "its own picture again") + " (website)");
                if (OnlineOf(accountId) is Player online)
                {
                    ListChanged(online);
                    Say(online, icon == null ? $"{PageName(page)} has its own picture again (changed on the website)." : $"{PageName(page)} has a new picture (changed on the website).");
                }
                return page.Biota.Id;
            });
        }
    }
}
