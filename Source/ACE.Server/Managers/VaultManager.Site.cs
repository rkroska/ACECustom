using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The storage as the website shows it (the Storage page and the item search on the Characters page): reads only, nothing here moves or changes
    /// anything (VaultManager.SiteChanges does). Unlike a character in the game the site sees every strongbox of the account: the Personal ones of all
    /// its characters too. The callers (StorageController, CharacterController) have checked whose account it is. Web request threads; what is in memory is read on the world queue.
    /// </summary>
    public static partial class VaultManager
    {
        /// <param name="Id">0 = the free first strongbox, which is made by the first item put in it</param>
        /// <param name="Label">the name its player gave it</param>
        /// <param name="Category">what a sort puts in it by its look when it has no rule</param>
        /// <param name="OwnerGuid">the character of a Personal Strongbox, else 0</param>
        public sealed record SiteBox(uint Id, bool Bound, int Number, string Name, string Label, string Category, uint OwnerGuid, string OwnerName, int Count, int MaxItems, string Rule,
            uint IconId, uint IconOverlayId, uint IconUnderlayId);

        /// <param name="Imbues">all five imbue slots (ImbuedEffectType bits): the page draws a rend's own art beside the name</param>
        /// <param name="Slayer">"Olthoi Slayer" or null</param>
        public sealed record SiteItem(uint Guid, uint BoxId, string Name, uint Wcid, int StackSize, string Kind, bool Attuned, uint ItemType, uint UiEffects,
            uint IconId, uint IconOverlayId, uint IconUnderlayId, uint IconOverlaySecondaryId, uint Imbues, string Slayer);

        public sealed record SiteFound(List<SiteItem> Items, int Total, List<SiteBox> Boxes);

        private static readonly TimeSpan SiteWait = TimeSpan.FromSeconds(10);

        /// <summary>Runs <paramref name="read"/> on the world queue and hands back what it read. A TimeoutException when the world does not get to it
        /// in time - and then the read never runs: a world queue that is behind does not also do reads nobody waits for (CodeRabbit #699).</summary>
        private static async Task<T> OnWorldQueue<T>(Func<T> read)
        {
            var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = 0;   // 1 = begun, 2 = called off
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
            {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
                    return;
                try { answer.TrySetResult(read()); }
                catch (Exception e) { answer.TrySetException(e); }
            }));
            if (await Task.WhenAny(answer.Task, Task.Delay(SiteWait)) != answer.Task && Interlocked.CompareExchange(ref state, 2, 0) == 0)
                throw new TimeoutException();
            return await answer.Task;
        }

        /// <summary>The account a strongbox belongs to; null = there is no such strongbox, or its character is gone.</summary>
        public static uint? SiteAccountOf(uint boxId)
        {
            ReadBoxes();
            BoxEntry box;
            lock (Sync)
                if (!BoxesById.TryGetValue(boxId, out box))
                    return null;
            return box.Kind == PageKind.Account ? box.Owner : PlayerManager.FindByGuid(box.Owner)?.Account?.AccountId;
        }

        /// <summary>The Personal Strongboxes of each of <paramref name="characters"/> (guid -> name, in the order they are shown), then the account's
        /// strongboxes; each group in the order its player gave it. Personal ones come first in the game's lists too.</summary>
        private static List<(PageRow Page, uint Owner, string OwnerName)> SitePages(uint accountId, IReadOnlyCollection<(uint Guid, string Name)> characters)
        {
            ReadBoxes();
            var owners = new Dictionary<uint, (uint Guid, string Name)>();
            var boxes = BoxesOf(PageKind.Account, accountId);
            foreach (var c in characters)
                foreach (var box in BoxesOf(PageKind.Attuned, c.Guid))
                {
                    owners[box.Id] = c;
                    boxes.Add(box);
                }
            var place = characters.Select((c, i) => (c.Guid, i)).ToDictionary(c => c.Guid, c => c.i);
            return Pages(boxes).Select(p => (Page: p, Owner: owners.GetValueOrDefault(p.Id)))
                .OrderByDescending(p => p.Page.Attuned).ThenBy(p => place.GetValueOrDefault(p.Owner.Guid)).ThenBy(p => ListOrder(p.Page)).ThenBy(p => p.Page.Number)
                .Select(p => (p.Page, p.Owner.Guid, p.Owner.Name)).ToList();
        }

        private static SiteBox ToSite((PageRow Page, uint Owner, string OwnerName) p, int count)
        {
            var look = LookOf(p.Page);
            return new SiteBox(p.Page.Id, p.Page.Attuned, p.Page.Number, PageName(p.Page.Attuned, p.Page.Number, LabelOf(p.Page)), LabelOf(p.Page), CategoryOf(StyleOf(p.Page.Style)), p.Owner, p.OwnerName, count, VaultPage.PageItems,
                string.IsNullOrEmpty(p.Page.Rule) ? null : ParseRule(p.Page.Rule, out _)?.PlainText ?? p.Page.Rule, look.Icon, look.Overlay, look.Underlay);
        }

        private static SiteItem ToSite(WireItem i) =>
            new(i.Guid, i.PageId, i.Name, i.Wcid, i.Stack, i.Kind, i.Attuned, i.Type, i.Fx, i.Icon, i.Overlay, i.Underlay, i.Overlay2, i.Imbues, i.Slayer);

        /// <summary>"Olthoi Slayer", "Olthoi Larvae Slayer", "All Creatures Slayer" (the forge's flag) - spelled as appraisal spells them;
        /// null = none, Unknown, a stand-in type (Quest Player, Player, Attack All), or a number this build does not know.</summary>
        public static string SlayerName(uint creatureType, bool allCreatures) =>
            allCreatures ? "All Creatures Slayer" : SlayerNames.GetValueOrDefault(creatureType);

        /// <summary>Worked out once: the inventory walk asks for one per item.</summary>
        private static readonly Dictionary<uint, string> SlayerNames = Enum.GetValues<CreatureType>()
            .Where(c => c != CreatureType.Invalid && c != CreatureType.Unknown && (uint)c < (uint)CreatureType.QuestPlayer)
            .GroupBy(c => (uint)c).ToDictionary(g => g.Key, g => System.Text.RegularExpressions.Regex.Replace(g.First().ToString(), "(\\B[A-Z])", " $1") + " Slayer");

        /// <summary>Every strongbox with how much is in it.</summary>
        public static async Task<List<SiteBox>> SiteBoxes(uint accountId, IReadOnlyCollection<(uint Guid, string Name)> characters)
        {
            var pages = SitePages(accountId, characters);
            var notLoaded = new List<PageRow>();
            var counts = await OnWorldQueue(() => MemoryItems(pages.Select(p => p.Page), notLoaded).ToDictionary(m => m.Page.Id, m => m.Items.Length));
            DatabaseCounts(notLoaded, counts);
            var boxes = pages.Select(p => ToSite(p, counts.GetValueOrDefault(p.Page.Id))).ToList();
            if (boxes.All(b => b.Bound))
                boxes.Add(ToSite((new PageRow(0, 1, false, null), 0, null), 0));   // as in the game: the free first one is shown before it is made
            return boxes;
        }

        /// <summary>What is in one strongbox, in the order the game shows it. The caller has checked whose it is (SiteAccountOf).</summary>
        public static async Task<List<SiteItem>> SiteItems(uint boxId)
        {
            var notLoaded = new List<PageRow>();
            var inMemory = await OnWorldQueue(() => MemoryItems(new[] { new PageRow(boxId, 0, false, null) }, notLoaded)
                .SelectMany(m => m.Items).OrderBy(i => i.PlacementPosition ?? 0).ThenBy(i => i.Guid.Full).ToList());
            if (notLoaded.Count == 0)
                return inMemory.Select(i => ToSite(FromObject(i, boxId))).ToList();
            return DatabaseItemsInOrder(notLoaded).Select(ToSite).ToList();
        }

        /// <summary>The items of strongboxes that are not in memory, those of one in the game's order (worker thread).</summary>
        private static List<WireItem> DatabaseItemsInOrder(List<PageRow> pages)
        {
            var items = WireDatabaseItems(pages);
            if (items.Count == 0)
                return items;
            var ids = items.Select(i => i.Guid).ToList();
            using var ctx = new ShardDbContext();
            var places = ctx.BiotaPropertiesInt.Where(r => r.Type == (ushort)PropertyInt.PlacementPosition && ids.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
            return items.OrderBy(i => places.GetValueOrDefault(i.Guid)).ThenBy(i => i.Guid).ToList();
        }

        /// <summary>Stored items whose name contains the words, or whose wcid is the number - at most <paramref name="most"/> of them, and how many there are.
        /// Keywords in the words (rend, slayer, t16 ... - SearchWords) must fit too; the rest of the words must be in the name.</summary>
        public static async Task<SiteFound> SiteFind(uint accountId, IReadOnlyCollection<(uint Guid, string Name)> characters, string words, uint? wcid, int most)
        {
            var pages = SitePages(accountId, characters);
            var notLoaded = new List<PageRow>();
            var inMemory = await OnWorldQueue(() => MemoryItems(pages.Select(p => p.Page), notLoaded));
            var search = SearchWords.Read(words);
            var nameText = search.HasKeywords ? search.NameText : search.WholeText;   // quotes taken off: "set" looks for set
            var matched = inMemory.SelectMany(m => m.Items.Where(i => i.WeenieClassId == wcid || (search.HasKeywords
                    ? search.Fits(i.Name, p => i.GetProperty(p) ?? 0)
                    : i.Name?.Contains(nameText, StringComparison.OrdinalIgnoreCase) == true))
                .Select(i => (Item: i, Page: m.Page.Id))).ToList();
            var total = matched.Count;
            var rows = matched.Take(most).Select(m => FromObject(m.Item, m.Page)).ToList();   // only what is shown is read in full
            if (notLoaded.Count > 0)
            {
                using var ctx = new ShardDbContext();
                var ids = notLoaded.Select(p => p.Id).ToList();
                var stored = ctx.BiotaPropertiesIID.AsNoTracking().Where(r => r.Type == (ushort)PropertyInstanceId.Container && ids.Contains(r.Value));
                // only the matches come over: an account can have 25,000 items stored
                var named = nameText.Length == 0 ? stored   // keywords alone: every stored item is a candidate
                    : stored.Where(r => ctx.BiotaPropertiesString.Any(s => s.ObjectId == r.ObjectId && s.Type == (ushort)PropertyString.Name && s.Value.Contains(nameText)));
                var found = named.Select(r => new { r.ObjectId, r.Value }).ToList().Select(r => (r.ObjectId, r.Value)).ToList();
                if (search.HasKeywords && found.Count > 0)
                {
                    var types = search.NeededNow.Select(t => (ushort)t).ToList();   // only what the keywords read: most items have none of it
                    var values = named.Join(ctx.BiotaPropertiesInt.Where(i => types.Contains(i.Type)), r => r.ObjectId, i => i.ObjectId, (r, i) => new { i.ObjectId, i.Type, i.Value })
                        .ToList().GroupBy(i => i.ObjectId).ToDictionary(g => g.Key, g => g.ToDictionary(i => i.Type, i => i.Value));
                    found = found.Where(r => search.KeywordsFit(t => values.TryGetValue(r.ObjectId, out var v) && v.TryGetValue((ushort)t, out var x) ? x : 0)).ToList();
                }
                if (search.HasKeywords && search.AlsoAName)   // and the items with all of the search in their name (one word: as a whole word)
                {
                    var whole = search.WholeText;
                    found.AddRange(stored.Join(ctx.BiotaPropertiesString.Where(s => s.Type == (ushort)PropertyString.Name && s.Value.Contains(whole)), r => r.ObjectId, s => s.ObjectId,
                            (r, s) => new { r.ObjectId, r.Value, Name = s.Value })
                        .ToList().Where(r => search.WholeNameFits(r.Name)).Select(r => (r.ObjectId, r.Value)));
                }
                if (wcid is uint number)
                    found.AddRange(stored.Join(ctx.Biota.Where(b => b.WeenieClassId == number), r => r.ObjectId, b => b.Id, (r, b) => new { r.ObjectId, r.Value }).ToList()
                        .Select(r => (r.ObjectId, r.Value)));
                var seen = matched.Select(m => m.Item.Guid.Full).ToHashSet();   // one moved between the two reads is in both
                found = found.Where(r => seen.Add(r.ObjectId)).OrderBy(r => r.ObjectId).ToList();
                total += found.Count;
                rows.AddRange(WireRows(ctx, found.Take(Math.Max(0, most - rows.Count)).ToList()));
            }
            var shown = rows.Take(most).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Guid).Select(ToSite).ToList();
            var boxIds = shown.Select(i => i.BoxId).ToHashSet();
            return new SiteFound(shown, total, pages.Where(p => boxIds.Contains(p.Page.Id)).Select(p => ToSite(p, 0)).ToList());
        }

        // ---- one item, as the examine window shows it ------------------------------------------------------------------------

        /// <summary>The words of a stored item; null = it is not in that strongbox (any more).</summary>
        public static async Task<ItemDetails> SiteStoredItem(uint accountId, uint boxId, uint guid)
        {
            var (loaded, details) = await OnWorldQueue(() =>
            {
                VaultPage page;
                lock (Sync)
                    Instances.TryGetValue(boxId, out page);
                if (page == null || !page.InventoryLoaded)
                    return (false, null);
                return (true, page.Inventory.TryGetValue(new ObjectGuid(guid), out var item) ? ItemDetails.Of(item, SiteExaminer(accountId, boxId)) : null);
            });
            return loaded ? details : await SiteDatabaseItem(guid, (container, _) => container == boxId, () => SiteExaminer(accountId, boxId));
        }

        /// <summary>The words of an item a character carries or wears; null = it does not have it (any more).</summary>
        public static async Task<ItemDetails> SiteCarriedItem(uint characterId, uint guid)
        {
            var (online, details) = await OnWorldQueue(() =>
            {
                var player = PlayerManager.GetOnlinePlayer(characterId);
                if (player == null)
                    return (false, null);
                var item = player.FindObject(guid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems);
                return (true, item != null ? ItemDetails.Of(item, player) : null);
            });
            if (online)
                return details;
            return await SiteDatabaseItem(guid, (container, wielder) =>
            {
                if (container == characterId || wielder == characterId)
                    return true;
                if (container == 0)
                    return false;
                using var ctx = new ShardDbContext();   // in one of its packs
                return ctx.BiotaPropertiesIID.Any(r => r.ObjectId == container && r.Type == (ushort)PropertyInstanceId.Container && r.Value == characterId);
            }, () => null);   // not seen by another character of the account: a charm would show that one's level
        }

        /// <summary>The character that looks at a stored item: one of the account that is in the game (for a Personal Strongbox only its own). World queue.</summary>
        private static Player SiteExaminer(uint accountId, uint boxId)
        {
            lock (Sync)
                if (BoxesById.TryGetValue(boxId, out var box) && box.Kind == PageKind.Attuned)
                    return PlayerManager.GetOnlinePlayer(box.Owner);
            return PlayerManager.GetAllOnline().FirstOrDefault(p => p.Account?.AccountId == accountId);
        }

        /// <summary>An item that is not in memory: a copy made from its saved row only to read its words from - never in the world, never saved.</summary>
        private static async Task<ItemDetails> SiteDatabaseItem(uint guid, Func<uint, uint, bool> isThere, Func<Player> examiner)
        {
            var row = DatabaseManager.Shard.BaseDatabase.GetBiota(guid, true);
            if (row == null)
                return null;
            uint In(PropertyInstanceId p) => row.BiotaPropertiesIID.FirstOrDefault(r => r.Type == (ushort)p)?.Value ?? 0;
            if (!isThere(In(PropertyInstanceId.Container), In(PropertyInstanceId.Wielder)))
                return null;
            if ((WeenieType)row.WeenieType == WeenieType.Container)
                return ItemDetails.Named(row.BiotaPropertiesString.FirstOrDefault(s => s.Type == (ushort)PropertyString.Name)?.Value);   // a pack: a copy would load everything in it too
            var copy = WorldObjectFactory.CreateWorldObject(row);
            return copy == null ? null : await OnWorldQueue(() => ItemDetails.Of(copy, examiner()));
        }

        /// <summary>The kind the Storage lists show for an item ("Bows", "Jewelry"), from its properties alone.</summary>
        public static string KindOf(ACE.Entity.Models.Biota biota) => ClassifyParts((ItemType)(biota.GetProperty(PropertyInt.ItemType) ?? 0), (WeaponType)(biota.GetProperty(PropertyInt.WeaponType) ?? 0),
            (EquipMask?)biota.GetProperty(PropertyInt.ValidLocations), biota.WeenieClassId, biota.WeenieType).Name;
    }
}
