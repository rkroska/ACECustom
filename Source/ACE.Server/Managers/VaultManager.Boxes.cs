using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Database.Models.Shard;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Which strongboxes there are, and whose: read from the database once, kept up to date from then on (a strongbox is only ever made in
    /// ResolvePage and never removed). The database has no index for "the strongboxes of this account": every login, window and command read the
    /// whole table for it, some of them on the world thread (review 12-13). And a strongbox just made is in this list at once, whether its row is
    /// written yet or not.
    /// </summary>
    public static partial class VaultManager
    {
        /// <param name="Owner">the account, or the character of a Personal Strongbox</param>
        /// <param name="AccountId">the account it counts for (0 = its character is not known any more)</param>
        private sealed record BoxEntry(uint Id, PageKind Kind, uint Owner, int Number, uint AccountId);

        private static readonly object BoxesReading = new();
        // both null until read; under Sync
        private static Dictionary<(PageKind Kind, uint Owner), List<BoxEntry>> BoxesByOwner;
        private static Dictionary<uint, List<BoxEntry>> BoxesByAccount;
        private static readonly Dictionary<uint, BoxEntry> BoxesById = new();

        private static bool BoxesKnown
        {
            get
            {
                lock (Sync)
                    return BoxesByOwner != null;
            }
        }

        /// <summary>Worker thread. Throws when the database cannot be read (the next call tries again).</summary>
        private static void ReadBoxes()
        {
            if (BoxesKnown)
                return;
            lock (BoxesReading)
            {
                if (BoxesKnown)
                    return;
                using var ctx = new ShardDbContext();
                var owners = ctx.BiotaPropertiesInt64.Where(r => r.Type == (ushort)PropertyInt64.VaultAccount).Select(r => new { r.ObjectId, r.Value }).ToList()
                    .Select(r => (Id: r.ObjectId, Kind: PageKind.Account, Owner: (uint)r.Value))
                    .Concat(ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.VaultCharacter).Select(r => new { r.ObjectId, r.Value }).ToList()
                        .Select(r => (Id: r.ObjectId, Kind: PageKind.Attuned, Owner: (uint)r.Value)))
                    .OrderBy(r => r.Id).ToList();
                var numbers = new Dictionary<uint, int>();
                foreach (var ids in owners.Select(o => o.Id).Chunk(2000))
                    foreach (var r in ctx.BiotaPropertiesInt.Where(r => r.Type == (ushort)PropertyInt.VaultPageNumber && ids.Contains(r.ObjectId)).Select(r => new { r.ObjectId, r.Value }))
                        numbers[r.ObjectId] = r.Value;
                var accounts = new Dictionary<uint, uint>();
                foreach (var ids in owners.Where(o => o.Kind == PageKind.Attuned).Select(o => o.Owner).Distinct().Chunk(2000))
                    foreach (var c in ctx.Character.Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.AccountId }))
                        accounts[c.Id] = c.AccountId;
                lock (Sync)
                {
                    BoxesByAccount = new();
                    BoxesByOwner = new();
                    foreach (var o in owners)
                        if (numbers.TryGetValue(o.Id, out var number))
                            AddBoxLocked(new BoxEntry(o.Id, o.Kind, o.Owner, number, o.Kind == PageKind.Account ? o.Owner : accounts.GetValueOrDefault(o.Owner)));
                }
                log.Info($"[VAULT] {owners.Count} strongbox(es) of {owners.Where(o => o.Kind == PageKind.Account).Select(o => o.Owner).Distinct().Count()} account(s)");
            }
        }

        private static void AddBoxLocked(BoxEntry box)
        {
            void Add<T>(Dictionary<T, List<BoxEntry>> lists, T key)
            {
                if (!lists.TryGetValue(key, out var list))
                    lists[key] = list = new List<BoxEntry>();
                list.Add(box);
            }
            Add(BoxesByOwner, (box.Kind, box.Owner));
            Add(BoxesByAccount, box.AccountId);
            BoxesById[box.Id] = box;
        }

        /// <summary>The strongboxes of an account, or the Personal ones of a character. Empty before ReadBoxes.</summary>
        private static List<BoxEntry> BoxesOf(PageKind kind, uint owner)
        {
            lock (Sync)
                return BoxesByOwner != null && BoxesByOwner.TryGetValue((kind, owner), out var list) ? list.ToList() : new List<BoxEntry>();
        }

        private static uint? BoxId(PageKind kind, uint accountId, uint characterId, int number) =>
            BoxesOf(kind, kind == PageKind.Account ? accountId : characterId).FirstOrDefault(b => b.Number == number)?.Id;

        /// <summary>The account's strongboxes plus every one of its characters' Personal Strongboxes (not those of a deleted character).</summary>
        private static int TotalBoxes(uint accountId)
        {
            List<BoxEntry> boxes;
            lock (Sync)
                boxes = BoxesByAccount != null && BoxesByAccount.TryGetValue(accountId, out var list) ? list.ToList() : new List<BoxEntry>();
            return boxes.Count(b => b.Kind == PageKind.Account || PlayerManager.FindByGuid(b.Owner) != null);
        }

        /// <summary>The account's strongboxes and this character's Personal ones, by kind and number, with their names, looks, places and rules: from the
        /// copy in memory where there is one (a name just given may not be written yet), else from the database. Worker thread.</summary>
        public static List<PageRow> Pages(uint accountId, uint characterId)
        {
            ReadBoxes();
            return Pages(BoxesOf(PageKind.Account, accountId).Concat(BoxesOf(PageKind.Attuned, characterId)).ToList());
        }

        private static List<PageRow> Pages(List<BoxEntry> boxes)
        {
            var loaded = new Dictionary<uint, VaultPage>();
            lock (Sync)
                foreach (var box in boxes)
                    if (Instances.TryGetValue(box.Id, out var page))
                        loaded[box.Id] = page;
            var ids = boxes.Where(b => !loaded.ContainsKey(b.Id)).Select(b => b.Id).ToList();
            var texts = new Dictionary<(uint, ushort), string>();
            var ints = new Dictionary<(uint, ushort), int>();
            var looks = new Dictionary<(uint, ushort), uint>();
            if (ids.Count > 0)
            {
                using var ctx = new ShardDbContext();
                texts = ctx.BiotaPropertiesString.Where(r => (r.Type == (ushort)PropertyString.VaultPageLabel || r.Type == (ushort)PropertyString.VaultPageRule) && ids.Contains(r.ObjectId))
                    .ToDictionary(r => (r.ObjectId, r.Type), r => r.Value);
                ints = ctx.BiotaPropertiesInt.Where(r => (r.Type == (ushort)PropertyInt.VaultPageStyle || r.Type == (ushort)PropertyInt.VaultPageOrder || r.Type == (ushort)PropertyInt.VaultSortOrder) && ids.Contains(r.ObjectId))
                    .ToDictionary(r => (r.ObjectId, r.Type), r => r.Value);
                looks = ctx.BiotaPropertiesDID.Where(r => (r.Type == (ushort)PropertyDataId.VisualOverrideIcon || r.Type == (ushort)PropertyDataId.IconOverlay
                        || r.Type == (ushort)PropertyDataId.IconUnderlay) && ids.Contains(r.ObjectId))
                    .ToDictionary(r => (r.ObjectId, r.Type), r => r.Value);
            }
            PageRow Row(BoxEntry box)
            {
                loaded.TryGetValue(box.Id, out var page);
                string Text(PropertyString p) => page != null ? page.GetProperty(p) : texts.GetValueOrDefault((box.Id, (ushort)p));
                int? Int(PropertyInt p) => page != null ? page.GetProperty(p) : ints.TryGetValue((box.Id, (ushort)p), out var v) ? v : null;
                uint? Look(PropertyDataId p) => page != null ? page.GetProperty(p) : looks.TryGetValue((box.Id, (ushort)p), out var v) ? v : null;
                return new PageRow(box.Id, box.Number, box.Kind == PageKind.Attuned, Text(PropertyString.VaultPageLabel), Int(PropertyInt.VaultPageStyle), Int(PropertyInt.VaultPageOrder),
                    Look(PropertyDataId.VisualOverrideIcon), Look(PropertyDataId.IconOverlay), Look(PropertyDataId.IconUnderlay), Text(PropertyString.VaultPageRule), Int(PropertyInt.VaultSortOrder));
            }
            return boxes.Select(Row).OrderBy(r => r.Attuned).ThenBy(r => r.Number).ToList();
        }
    }
}
