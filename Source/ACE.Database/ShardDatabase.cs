using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

using log4net;

using ACE.Common;
using ACE.Common.Extensions;
using ACE.Database.Entity;
using ACE.Database.Models.Shard;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Database.Models.Auth;

namespace ACE.Database
{
    public class ShardDatabase
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public bool Exists(bool retryUntilFound)
        {
            var config = Common.ConfigManager.Config.MySql.Shard;

            for (; ; )
            {
                using (var context = new ShardDbContext())
                {
                    if (((RelationalDatabaseCreator)context.Database.GetService<IDatabaseCreator>()).Exists())
                    {
                        log.Debug($"[DATABASE] Successfully connected to {config.Database} database on {config.Host}:{config.Port}.");
                        return true;
                    }
                }

                log.Error($"[DATABASE] Attempting to reconnect to {config.Database} database on {config.Host}:{config.Port} in 5 seconds...");

                if (retryUntilFound)
                    Thread.Sleep(5000);
                else
                    return false;
            }
        }


        /// <summary>
        /// Will return uint.MaxValue if no records were found within the range provided.
        /// </summary>
        public uint GetMaxGuidFoundInRange(uint min, uint max)
        {
            using (var context = new ShardDbContext())
            {
                var result = context.Biota
                    .AsNoTracking()
                    .Where(r => r.Id >= min && r.Id <= max)
                    .OrderByDescending(r => r.Id)
                    .FirstOrDefault();

                if (result == null)
                    return uint.MaxValue;

                return result.Id;
            }
        }

        /// <summary>
        /// This will return available id's, in the form of sequence gaps starting from min.<para />
        /// If a gap is just 1 value wide, then both start and end will be the same number.
        /// </summary>
        public List<(uint start, uint end)> GetSequenceGaps(uint min, uint limitAvailableIDsReturned)
        {
            // References:
            // https://stackoverflow.com/questions/4340793/how-to-find-gaps-in-sequential-numbering-in-mysql/29736658#29736658
            // https://stackoverflow.com/questions/50402015/how-to-execute-sqlquery-with-entity-framework-core-2-1

            // This query is ugly, but very fast.
            var sql = "SET @available_ids=0, @rownum=0;" + Environment.NewLine +
                      "SELECT" + Environment.NewLine +
                      " z.gap_starts_at, z.gap_ends_at_not_inclusive, @available_ids:=@available_ids+(z.gap_ends_at_not_inclusive - z.gap_starts_at) as running_total_available_ids" + Environment.NewLine +
                      "FROM (" + Environment.NewLine +
                      " SELECT" + Environment.NewLine +
                      "  @rownum:=@rownum+1 AS gap_starts_at," + Environment.NewLine +
                      "  @available_ids:=0," + Environment.NewLine +
                      "  IF(@rownum=id, 0, @rownum:=id) AS gap_ends_at_not_inclusive" + Environment.NewLine +
                      " FROM" + Environment.NewLine +
                      "  (SELECT @rownum:=(SELECT MIN(id)-1 FROM biota WHERE id > " + min + ")) AS a" + Environment.NewLine +
                      "  JOIN biota" + Environment.NewLine +
                      "  WHERE id > " + min + Environment.NewLine +
                      "  ORDER BY id" + Environment.NewLine +
                      " ) AS z" + Environment.NewLine +
                      "WHERE z.gap_ends_at_not_inclusive!=0 AND @available_ids<" + limitAvailableIDsReturned + "; ";

            using (var context = new ShardDbContext())
            {
                context.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

                var connection = context.Database.GetDbConnection();
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText = sql;
                var reader = command.ExecuteReader();

                var gaps = new List<(uint start, uint end)>();

                while (reader.Read())
                {
                    var gap_starts_at = reader.GetFieldValue<long>(0);
                    var gap_ends_at_not_inclusive = reader.GetFieldValue<decimal>(1);
                    //var running_total_available_ids = reader.GetFieldValue<double>(2);

                    gaps.Add(((uint)gap_starts_at, (uint)gap_ends_at_not_inclusive - 1));
                }

                return gaps;
            }
        }


        public int GetBiotaCount()
        {
            using (var context = new ShardDbContext())
                return context.Biota.Count();
        }

        public static int GetServerQuestCompletions(string questName)
        {
            int retVal = 0;
            if (!string.IsNullOrEmpty(questName))
            {
                using var context = new ShardDbContext();
                retVal = context.CharacterPropertiesQuestRegistry.Where(x => x.QuestName == questName).Sum(x => x.NumTimesCompleted);
            }
            return retVal;
        }

        public static int GetPlayerQuestCompletions(string questName, string playerName)
        {
            int retVal = 0;
            if (!string.IsNullOrEmpty(questName) && !string.IsNullOrEmpty(playerName))
            {
                using var context = new ShardDbContext();
                retVal = context.CharacterPropertiesQuestRegistry.Where(x => x.QuestName == questName && x.Character.Name == playerName).Sum(x => x.NumTimesCompleted);
            }
            return retVal;
        }

        public static List<Leaderboard> GetTopQuestCompletions(string questName)
        {
            List<Leaderboard> retVal = [];
            if (!string.IsNullOrEmpty(questName))
            {
                using var context = new ShardDbContext();
                retVal = [.. context.CharacterPropertiesQuestRegistry
                    .Where(x => x.QuestName == questName)
                    .GroupBy(x => x.Character.Name)
                    .Select(x => new Leaderboard {
                        Character = x.Key
                        , Score = (ulong)x.Sum(s => s.NumTimesCompleted)
                    })
                    .OrderByDescending(x => x.Score)
                    .Take(25)];
            }
            return retVal;
        }

        [Flags]
        enum PopulatedCollectionFlags
        {
            BiotaPropertiesAnimPart = 0x1,
            BiotaPropertiesAttribute = 0x2,
            BiotaPropertiesAttribute2nd = 0x4,
            BiotaPropertiesBodyPart = 0x8,
            BiotaPropertiesBook = 0x10,
            BiotaPropertiesBookPageData = 0x20,
            BiotaPropertiesBool = 0x40,
            BiotaPropertiesCreateList = 0x80,
            BiotaPropertiesDID = 0x100,
            BiotaPropertiesEmote = 0x200,
            BiotaPropertiesEnchantmentRegistry = 0x400,
            BiotaPropertiesEventFilter = 0x800,
            BiotaPropertiesFloat = 0x1000,
            BiotaPropertiesGenerator = 0x2000,
            BiotaPropertiesIID = 0x4000,
            BiotaPropertiesInt = 0x8000,
            BiotaPropertiesInt64 = 0x10000,
            BiotaPropertiesPalette = 0x20000,
            BiotaPropertiesPosition = 0x40000,
            BiotaPropertiesSkill = 0x80000,
            BiotaPropertiesSpellBook = 0x100000,
            BiotaPropertiesString = 0x200000,
            BiotaPropertiesTextureMap = 0x400000,
            HousePermission = 0x800000,
            BiotaPropertiesAllegiance = 0x1000000,
        }

        protected static void SetBiotaPopulatedCollections(Biota biota)
        {
            PopulatedCollectionFlags populatedCollectionFlags = 0;

            if (biota.BiotaPropertiesAnimPart != null && biota.BiotaPropertiesAnimPart.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesAnimPart;
            if (biota.BiotaPropertiesAttribute != null && biota.BiotaPropertiesAttribute.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesAttribute;
            if (biota.BiotaPropertiesAttribute2nd != null && biota.BiotaPropertiesAttribute2nd.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesAttribute2nd;
            if (biota.BiotaPropertiesBodyPart != null && biota.BiotaPropertiesBodyPart.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesBodyPart;
            if (biota.BiotaPropertiesBook != null) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesBook;
            if (biota.BiotaPropertiesBookPageData != null && biota.BiotaPropertiesBookPageData.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesBookPageData;
            if (biota.BiotaPropertiesBool != null && biota.BiotaPropertiesBool.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesBool;
            if (biota.BiotaPropertiesCreateList != null && biota.BiotaPropertiesCreateList.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesCreateList;
            if (biota.BiotaPropertiesDID != null && biota.BiotaPropertiesDID.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesDID;
            if (biota.BiotaPropertiesEmote != null && biota.BiotaPropertiesEmote.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesEmote;
            if (biota.BiotaPropertiesEnchantmentRegistry != null && biota.BiotaPropertiesEnchantmentRegistry.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesEnchantmentRegistry;
            if (biota.BiotaPropertiesEventFilter != null && biota.BiotaPropertiesEventFilter.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesEventFilter;
            if (biota.BiotaPropertiesFloat != null && biota.BiotaPropertiesFloat.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesFloat;
            if (biota.BiotaPropertiesGenerator != null && biota.BiotaPropertiesGenerator.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesGenerator;
            if (biota.BiotaPropertiesIID != null && biota.BiotaPropertiesIID.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesIID;
            if (biota.BiotaPropertiesInt != null && biota.BiotaPropertiesInt.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesInt;
            if (biota.BiotaPropertiesInt64 != null && biota.BiotaPropertiesInt64.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesInt64;
            if (biota.BiotaPropertiesPalette != null && biota.BiotaPropertiesPalette.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesPalette;
            if (biota.BiotaPropertiesPosition != null && biota.BiotaPropertiesPosition.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesPosition;
            if (biota.BiotaPropertiesSkill != null && biota.BiotaPropertiesSkill.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesSkill;
            if (biota.BiotaPropertiesSpellBook != null && biota.BiotaPropertiesSpellBook.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesSpellBook;
            if (biota.BiotaPropertiesString != null && biota.BiotaPropertiesString.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesString;
            if (biota.BiotaPropertiesTextureMap != null && biota.BiotaPropertiesTextureMap.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesTextureMap;
            if (biota.HousePermission != null && biota.HousePermission.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.HousePermission;
            if (biota.BiotaPropertiesAllegiance != null && biota.BiotaPropertiesAllegiance.Count > 0) populatedCollectionFlags |= PopulatedCollectionFlags.BiotaPropertiesAllegiance;

            biota.PopulatedCollectionFlags = (uint)populatedCollectionFlags;
        }

        public virtual Biota GetBiota(ShardDbContext context, uint id, bool skipCache = false) => ReadBiota(context, id);

        /// <summary>Reads the biota from the database, never from a cache, so that <paramref name="context"/> tracks it.</summary>
        private static Biota ReadBiota(ShardDbContext context, uint id)
        {
            var biota = context.Biota
                .FirstOrDefault(r => r.Id == id);

            if (biota == null)
                return null;

            PopulatedCollectionFlags populatedCollectionFlags = (PopulatedCollectionFlags)biota.PopulatedCollectionFlags;

            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesAnimPart)) biota.BiotaPropertiesAnimPart = context.BiotaPropertiesAnimPart.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesAttribute)) biota.BiotaPropertiesAttribute = context.BiotaPropertiesAttribute.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesAttribute2nd)) biota.BiotaPropertiesAttribute2nd = context.BiotaPropertiesAttribute2nd.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesBodyPart)) biota.BiotaPropertiesBodyPart = context.BiotaPropertiesBodyPart.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesBook)) biota.BiotaPropertiesBook = context.BiotaPropertiesBook.FirstOrDefault(r => r.ObjectId == biota.Id);
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesBookPageData)) biota.BiotaPropertiesBookPageData = context.BiotaPropertiesBookPageData.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesBool)) biota.BiotaPropertiesBool = context.BiotaPropertiesBool.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesCreateList)) biota.BiotaPropertiesCreateList = context.BiotaPropertiesCreateList.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesDID)) biota.BiotaPropertiesDID = context.BiotaPropertiesDID.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesEmote)) biota.BiotaPropertiesEmote = context.BiotaPropertiesEmote.Include(r => r.BiotaPropertiesEmoteAction).Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesEnchantmentRegistry)) biota.BiotaPropertiesEnchantmentRegistry = context.BiotaPropertiesEnchantmentRegistry.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesEventFilter)) biota.BiotaPropertiesEventFilter = context.BiotaPropertiesEventFilter.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesFloat)) biota.BiotaPropertiesFloat = context.BiotaPropertiesFloat.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesGenerator)) biota.BiotaPropertiesGenerator = context.BiotaPropertiesGenerator.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesIID)) biota.BiotaPropertiesIID = context.BiotaPropertiesIID.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesInt)) biota.BiotaPropertiesInt = context.BiotaPropertiesInt.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesInt64)) biota.BiotaPropertiesInt64 = context.BiotaPropertiesInt64.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesPalette)) biota.BiotaPropertiesPalette = context.BiotaPropertiesPalette.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesPosition)) biota.BiotaPropertiesPosition = context.BiotaPropertiesPosition.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesSkill)) biota.BiotaPropertiesSkill = context.BiotaPropertiesSkill.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesSpellBook)) biota.BiotaPropertiesSpellBook = context.BiotaPropertiesSpellBook.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesString)) biota.BiotaPropertiesString = context.BiotaPropertiesString.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesTextureMap)) biota.BiotaPropertiesTextureMap = context.BiotaPropertiesTextureMap.Where(r => r.ObjectId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.HousePermission)) biota.HousePermission = context.HousePermission.Where(r => r.HouseId == biota.Id).ToList();
            if (populatedCollectionFlags.HasFlag(PopulatedCollectionFlags.BiotaPropertiesAllegiance)) biota.BiotaPropertiesAllegiance = context.BiotaPropertiesAllegiance.Where(r => r.AllegianceId == biota.Id).ToList();

            return biota;
        }

        public virtual Biota GetBiota(uint id, bool skipCache = false)
        {
            using (var context = new ShardDbContext())
            {
                return GetBiota(context, id, skipCache);
            }
        }

        public List<Biota> GetBiotasByWcid(uint wcid)
        {
            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                var results = context.Biota.Where(r => r.WeenieClassId == wcid).Select(r => r.Id);

                var biotas = new List<Biota>();
                foreach (var result in results)
                {
                    var biota = GetBiota(result);
                    biotas.Add(biota);
                }

                return biotas;
            }
        }

        public List<Biota> GetBiotasByType(WeenieType type)
        {
            // warning: this query is currently unindexed!
            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                var iType = (int)type;

                var results = context.Biota.Where(r => r.WeenieType == iType).Select(r => r.Id);

                var biotas = new List<Biota>();
                foreach (var result in results)
                {
                    var biota = GetBiota(result);
                    biotas.Add(biota);
                }

                return biotas;
            }
        }

        public string GetLandblockName(uint landblockId, int? variationId)
        {
            var lb = landblockId >> 16;
            if (lb == 0) lb = landblockId;

            uint min = lb << 16;
            uint max = min | 0xFFFF;

            using (var context = new ShardDbContext())
            {
                // Try to find an exact match first (LB + Variation)
                var name = (from pos in context.BiotaPropertiesPosition
                            join str in context.BiotaPropertiesString on pos.ObjectId equals str.ObjectId
                            where pos.ObjCellId >= min && pos.ObjCellId <= max
                               && pos.PositionType == (ushort)ACE.Entity.Enum.Properties.PositionType.Destination
                               && pos.VariationId == variationId
                               && str.Type == (ushort)ACE.Entity.Enum.Properties.PropertyString.Name
                            orderby pos.ObjectId
                            select str.Value).FirstOrDefault();

                if (name != null)
                    return name;

                // If not found and we were looking for a specific variation, try the base landblock name (VariationId == null)
                if (variationId.HasValue)
                {
                    name = (from pos in context.BiotaPropertiesPosition
                            join str in context.BiotaPropertiesString on pos.ObjectId equals str.ObjectId
                            where pos.ObjCellId >= min && pos.ObjCellId <= max
                               && pos.PositionType == (ushort)ACE.Entity.Enum.Properties.PositionType.Destination
                               && pos.VariationId == null
                               && str.Type == (ushort)ACE.Entity.Enum.Properties.PropertyString.Name
                            orderby pos.ObjectId
                            select str.Value).FirstOrDefault();

                    if (name != null)
                        return $"{name} (v: {variationId.Value})";
                }

                return null;
            }
        }

        protected bool DoSaveBiota(ShardDbContext context, Biota biota) => DoSaveBiota(context, biota, out _);

        /// <param name="persisted">false when the call reports success without writing (a concurrency conflict that re-saves later)</param>
        protected bool DoSaveBiota(ShardDbContext context, Biota biota, out bool persisted)
        {
            persisted = false;
            SetBiotaPopulatedCollections(biota);

            Exception firstException = null;
        retry:

            try
            {
                context.SaveChanges();

                if (firstException != null)
                    log.Debug($"[DATABASE] DoSaveBiota 0x{biota.Id:X8}:{biota.GetProperty(PropertyString.Name)} retry succeeded after initial exception of: {firstException.GetFullMessage()}");

                persisted = true;
                return true;
            }
            catch (DbUpdateConcurrencyException dbex)
            {
                log.Error($"[DATABASE] DoSaveBiota 0x{biota.Id:X8}:{biota.GetProperty(PropertyString.Name)} failed with DbUpdateConcurrencyException: {dbex.GetFullMessage()}");
                return true; // data will re-save at a later point
            }
            catch (Exception ex)
            {
                if (firstException == null)
                {
                    firstException = ex;
                    goto retry;
                }

                // Character name might be in use or some other fault
                log.Error($"[DATABASE] DoSaveBiota 0x{biota.Id:X8}:{biota.GetProperty(PropertyString.Name)} failed first attempt with exception: {firstException.GetFullMessage()}");
                log.Error($"[DATABASE] DoSaveBiota 0x{biota.Id:X8}:{biota.GetProperty(PropertyString.Name)} failed second attempt with exception: {ex.GetFullMessage()}");
                return false;
            }
        }

        /// <summary>
        /// Pyreal ledger: called after a save of a biota that holds PropertyInt64.BankedPyreals succeeds, with the value
        /// that save wrote. Runs on the database thread.
        /// </summary>
        public static Action<uint, long> BankedPyrealsSaved;

        /// <summary>Reads BankedPyreals from the biota. The caller holds the biota's read lock.</summary>
        protected static bool TryReadBankedPyreals(ACE.Entity.Models.Biota biota, out long value)
        {
            value = 0;
            return BankedPyrealsSaved != null && biota.PropertiesInt64 != null && biota.PropertiesInt64.TryGetValue(PropertyInt64.BankedPyreals, out value);
        }

        protected static void NotifyBankedPyrealsSaved(uint biotaId, long value)
        {
            try
            {
                BankedPyrealsSaved?.Invoke(biotaId, value);
            }
            catch (Exception ex)
            {
                log.Error($"[DATABASE] BankedPyrealsSaved hook failed for 0x{biotaId:X8}: {ex.Message}");
            }
        }

        /// <summary>Account Vault: is this row part of a change whose rows are written together (SaveBiotasTogether), and which is still to come? A
        /// save of it alone leaves it to that one, which writes all of it.</summary>
        public static Func<uint, bool> WrittenElsewhere;

        public virtual bool SaveBiota(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)
        {
            using (var context = new ShardDbContext())
            {
                var existingBiota = GetBiota(context, biota.Id);

                bool hasBankedPyreals;
                long bankedPyreals;

                rwLock.EnterReadLock();
                try
                {
                    if (existingBiota == null)
                    {
                        existingBiota = ACE.Database.Adapter.BiotaConverter.ConvertFromEntityBiota(biota);

                        context.Biota.Add(existingBiota);
                    }
                    else
                    {
                        ACE.Database.Adapter.BiotaUpdater.UpdateDatabaseBiota(context, biota, existingBiota);
                    }

                    hasBankedPyreals = TryReadBankedPyreals(biota, out bankedPyreals);
                }
                finally
                {
                    rwLock.ExitReadLock();
                }

                if (WrittenElsewhere?.Invoke(biota.Id) == true)   // asked once it was read: a change made before that is known by now
                    return true;

                var saved = DoSaveBiota(context, existingBiota, out var persisted);

                if (persisted && hasBankedPyreals)
                    NotifyBankedPyrealsSaved(biota.Id, bankedPyreals);

                return saved;
            }
        }

        /// <summary>
        /// Saves the biotas in one transaction: all of them are written, or none (returns false). For a value that moves from
        /// one biota to another. They are read in the order given, so list the one that gains before the one that pays: a
        /// change made meanwhile is then never seen as gained but not paid.
        /// </summary>
        public virtual bool SaveBiotasTogether(IReadOnlyList<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas)
        {
            using (var context = new ShardDbContext())
            {
                var bankedPyreals = new List<(uint id, long value)>();

                foreach (var (biota, rwLock) in biotas)
                {
                    var existingBiota = ReadBiota(context, biota.Id);

                    rwLock.EnterReadLock();
                    try
                    {
                        if (existingBiota == null)
                        {
                            existingBiota = ACE.Database.Adapter.BiotaConverter.ConvertFromEntityBiota(biota);

                            context.Biota.Add(existingBiota);
                        }
                        else
                        {
                            ACE.Database.Adapter.BiotaUpdater.UpdateDatabaseBiota(context, biota, existingBiota);
                        }

                        if (TryReadBankedPyreals(biota, out var value))
                            bankedPyreals.Add((biota.Id, value));
                    }
                    finally
                    {
                        rwLock.ExitReadLock();
                    }

                    SetBiotaPopulatedCollections(existingBiota);
                }

                try
                {
                    context.SaveChanges();   // one call = one transaction
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] SaveBiotasTogether {string.Join(", ", biotas.Select(b => $"0x{b.biota.Id:X8}"))} failed, nothing written: {ex.GetFullMessage()}");
                    return false;
                }

                foreach (var (id, value) in bankedPyreals)
                    NotifyBankedPyrealsSaved(id, value);

                return true;
            }
        }

        private static readonly ParallelOptions UnboundedParallelOptions = new ParallelOptions();

        /// <param name="options">Thread cap; null keeps the old unbounded behaviour (trade, death, logout and player saves).</param>
        public bool SaveBiotasInParallel(IEnumerable<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas, ParallelOptions options = null)
        {
            return Parallel.ForEach(biotas, options ?? UnboundedParallelOptions, (biota, state) =>
            {
                if (!SaveBiota(biota.biota, biota.rwLock))
                {
                    state.Stop();
                }
            }).IsCompleted;
        }


        /// <summary>The row as the database has it now - never a cached copy (ShardDatabaseWithCaching).</summary>
        protected virtual Biota ReadBiotaRow(ShardDbContext context, uint id) => GetBiota(context, id);

        /// <summary>Account Vault: writes every one of these biotas and removes every one of these ids, or does none of it (one
        /// SaveChanges = one transaction). A stack split or merge is two rows: with a save each, a crash between them made or lost
        /// part of the stack. False or an exception = nothing was written. <paramref name="what"/> is asked again once the biotas are read: the
        /// game goes on meanwhile, and a split made in that moment (another version) means one row was read before it and one after.</summary>
        public virtual bool SaveBiotasTogether(Func<(IReadOnlyList<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas, IReadOnlyList<uint> removed, long version)> what)
        {
            for (var tries = 0; ; tries++)
            {
                var (biotas, removed, version) = what();

                using (var context = new ShardDbContext())
                {
                    foreach (var (biota, rwLock) in biotas)
                    {
                        var row = ReadBiotaRow(context, biota.Id);

                        rwLock.EnterReadLock();
                        try
                        {
                            if (row == null)
                            {
                                row = ACE.Database.Adapter.BiotaConverter.ConvertFromEntityBiota(biota);

                                context.Biota.Add(row);
                            }
                            else
                            {
                                ACE.Database.Adapter.BiotaUpdater.UpdateDatabaseBiota(context, biota, row);
                            }
                        }
                        finally
                        {
                            rwLock.ExitReadLock();
                        }

                        SetBiotaPopulatedCollections(row);
                    }

                    foreach (var id in removed)
                    {
                        var row = context.Biota.AsNoTracking().FirstOrDefault(r => r.Id == id);

                        if (row != null)
                            context.Biota.Remove(row);
                    }

                    if (what().version != version)
                    {
                        // nothing of this try was written
                        if (tries < 5)
                            continue;
                        return false;   // it goes on changing: the caller asks again later, never one row from before a change and one from after
                    }

                    context.SaveChanges();
                    return true;
                }
            }
        }

        /// <summary>Account Vault, /storage sort: gives every item its container and its place there, all of them or none (one
        /// transaction). Writes only those values, so a whole account (25,000 items) takes a second or two instead of most of a
        /// minute, and a crash leaves every item where it was. The items must have a row already: one without fails it all.
        /// Container 0 = only its place, the container stays as it is.</summary>
        public virtual void MoveItems(IReadOnlyList<(uint item, uint container, int place)> moves)
        {
            const int rowsPerStatement = 1000;
            const uint loadedCollections = (uint)(PopulatedCollectionFlags.BiotaPropertiesIID | PopulatedCollectionFlags.BiotaPropertiesInt);

            using (var strategyContext = new ShardDbContext())
            {
                strategyContext.Database.CreateExecutionStrategy().Execute(() =>
                {
                    using (var context = new ShardDbContext())
                    using (var transaction = context.Database.BeginTransaction())
                    {
                        foreach (var chunk in moves.Chunk(rowsPerStatement))
                        {
                            // numbers only: nothing in these statements comes from a player
                            var toContainer = chunk.Where(m => m.container != 0).ToList();
                            if (toContainer.Count > 0)
                                context.Database.ExecuteSqlRaw("INSERT INTO biota_properties_i_i_d (object_Id, type, value) VALUES "
                                    + string.Join(",", toContainer.Select(m => $"({m.item},{(ushort)PropertyInstanceId.Owner},{m.container}),({m.item},{(ushort)PropertyInstanceId.Container},{m.container})"))
                                    + " ON DUPLICATE KEY UPDATE value = VALUES(value)");
                            context.Database.ExecuteSqlRaw("INSERT INTO biota_properties_int (object_Id, type, value) VALUES "
                                + string.Join(",", chunk.Select(m => $"({m.item},{(ushort)PropertyInt.PlacementPosition},{m.place})"))
                                + " ON DUPLICATE KEY UPDATE value = VALUES(value)");
                            // a collection whose flag is off is not read when the item loads (GetBiota)
                            context.Database.ExecuteSqlRaw($"UPDATE biota SET populated_Collection_Flags = populated_Collection_Flags | {loadedCollections}"
                                + $" WHERE (populated_Collection_Flags & {loadedCollections}) <> {loadedCollections} AND id IN ("
                                + string.Join(",", chunk.Select(m => m.item)) + ")");
                        }

                        transaction.Commit();
                    }
                });
            }
        }

        public virtual bool RemoveBiota(uint id)
        {
            using (var context = new ShardDbContext())
            {
                var existingBiota = context.Biota
                    .AsNoTracking()
                    .FirstOrDefault(r => r.Id == id);

                if (existingBiota == null)
                    return true;

                context.Biota.Remove(existingBiota);

                Exception firstException = null;
            retry:

                try
                {
                    context.SaveChanges();

                    if (firstException != null)
                        log.Debug($"[DATABASE] RemoveBiota 0x{id:X8} retry succeeded after initial exception of: {firstException.GetFullMessage()}");

                    return true;
                }
                catch (Exception ex)
                {
                    if (firstException == null)
                    {
                        firstException = ex;
                        goto retry;
                    }

                    // Character name might be in use or some other fault
                    log.Error($"[DATABASE] RemoveBiota 0x{id:X8} failed first attempt with exception: {firstException.GetFullMessage()}");
                    log.Error($"[DATABASE] RemoveBiota 0x{id:X8} failed second attempt with exception: {ex.GetFullMessage()}");
                    return false;
                }
            }
        }

        public bool RemoveBiotasInParallel(IEnumerable<uint> ids)
        {
            var result = true;

            Parallel.ForEach(ids, ConfigManager.Config.Server.Threading.DatabaseParallelOptions, id =>
            {
                if (!RemoveBiota(id))
                    result = false;
            });

            return result;
        }

        /// <summary>
        /// Folds stacks of items into other stacks in ONE transaction (item bounties at login, 2026-12-05: ItemBounties.FoldAtLoad).
        /// Each fold's target gets its new StackSize, EncumbranceVal and Value, and the stacks folded into it are deleted - their
        /// property rows with them (ON DELETE CASCADE), as RemoveBiota deletes one. Every stack must still be as the fold read
        /// it - there, in the same container, at the same size - and every fold must add up (its new size the target's and its
        /// sources' sizes together, no stack named twice), else nothing changes. The check and the change share one SERIALIZABLE
        /// transaction, so no stack can change between them. Returns true only when it committed.
        /// </summary>
        public virtual bool FoldStacks(IReadOnlyList<StackFold> folds)
        {
            if (folds == null || folds.Count == 0)
                return false;

            // what every stack must still be; a plan that names a stack twice, folds nothing or doesn't add up changes nothing
            var expected = new Dictionary<uint, (uint Container, int Size)>();
            foreach (var fold in folds)
            {
                var addsUp = fold?.Sources != null && fold.Sources.Count > 0
                    && fold.NewSize == fold.TargetSize + fold.Sources.Sum(s => (long)s.Size)
                    && expected.TryAdd(fold.TargetId, (fold.TargetContainer, fold.TargetSize));
                if (addsUp)
                {
                    foreach (var source in fold.Sources)
                        addsUp &= expected.TryAdd(source.Id, (source.Container, source.Size));
                }
                if (!addsUp)
                {
                    log.Error($"[DATABASE] FoldStacks refused a fold into 0x{(fold?.TargetId ?? 0):X8} that does not add up; nothing changed");
                    return false;
                }
            }

            var ids = expected.Keys.ToList();
            var targetIds = folds.Select(f => f.TargetId).ToList();

            try
            {
                using (var context = new ShardDbContext())
                {
                    // this context retries transient errors (EnableRetryOnFailure), so a transaction of its own runs inside the
                    // execution strategy, which runs it again whole - the change tracker cleared first
                    return context.Database.CreateExecutionStrategy().Execute(() =>
                    {
                        context.ChangeTracker.Clear();

                        using (var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                        {
                            var found = context.Biota.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToHashSet();
                            var containers = context.BiotaPropertiesIID.AsNoTracking()
                                .Where(r => ids.Contains(r.ObjectId) && r.Type == (ushort)PropertyInstanceId.Container)
                                .ToDictionary(r => r.ObjectId, r => r.Value);
                            var sizes = context.BiotaPropertiesInt.AsNoTracking()
                                .Where(r => ids.Contains(r.ObjectId) && r.Type == (ushort)PropertyInt.StackSize)
                                .ToDictionary(r => r.ObjectId, r => r.Value);

                            foreach (var (id, was) in expected)
                            {
                                if (!found.Contains(id) || !containers.TryGetValue(id, out var container) || container != was.Container
                                    || (sizes.TryGetValue(id, out var size) ? size : 1) != was.Size)
                                {
                                    log.Warn($"[DATABASE] FoldStacks: 0x{id:X8} is not as it was read; nothing changed");
                                    return false;
                                }
                            }

                            var rows = context.BiotaPropertiesInt
                                .Where(r => targetIds.Contains(r.ObjectId) && (r.Type == (ushort)PropertyInt.StackSize
                                    || r.Type == (ushort)PropertyInt.EncumbranceVal || r.Type == (ushort)PropertyInt.Value))
                                .ToList();
                            foreach (var fold in folds)
                            {
                                SetFoldedInt(context, rows, fold.TargetId, PropertyInt.StackSize, fold.NewSize);
                                SetFoldedInt(context, rows, fold.TargetId, PropertyInt.EncumbranceVal, fold.NewBurden);
                                SetFoldedInt(context, rows, fold.TargetId, PropertyInt.Value, fold.NewValue);
                                foreach (var source in fold.Sources)
                                    context.Biota.Remove(new Biota { Id = source.Id });
                            }

                            context.SaveChanges();
                            transaction.Commit();
                            return true;
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                log.Error($"[DATABASE] FoldStacks failed; nothing changed: {ex.GetFullMessage()}");
                return false;
            }
        }

        /// <summary>FoldStacks: one of a target's int properties set - its row added when it had none.</summary>
        private static void SetFoldedInt(ShardDbContext context, List<BiotaPropertiesInt> rows, uint id, PropertyInt property, int value)
        {
            var row = rows.FirstOrDefault(r => r.ObjectId == id && r.Type == (ushort)property);
            if (row != null)
                row.Value = value;
            else
                context.BiotaPropertiesInt.Add(new BiotaPropertiesInt { ObjectId = id, Type = (ushort)property, Value = value });
        }


        public PossessedBiotas GetPossessedBiotasInParallel(uint id)
        {
            List<Biota> inventory = null;
            List<Biota> wieldedItems = null;
            Parallel.Invoke(
                () => inventory = GetInventoryInParallel(id, true),
                () => wieldedItems = GetWieldedItemsInParallel(id));

            //var inventory = GetInventoryInParallel(id, true);

            //var wieldedItems = GetWieldedItemsInParallel(id);

            return new PossessedBiotas(inventory, wieldedItems);
        }

        public List<Biota> GetInventoryInParallel(uint parentId, bool includedNestedItems)
        {
            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                var results = context.BiotaPropertiesIID
                    .Where(r => r.Type == (ushort)PropertyInstanceId.Container && r.Value == parentId)
                    .Select(r => r.ObjectId)
                    .ToList();

                // List<T> is not thread-safe; parallel Add/AddRange corrupts backing storage and can yield null slots when enumerated.
                var inventory = new ConcurrentBag<Biota>();

                Parallel.ForEach(results, ConfigManager.Config.Server.Threading.DatabaseParallelOptions, result =>
                {
                    var biota = GetBiota(result);

                    if (biota != null)
                    {
                        inventory.Add(biota);

                        if (includedNestedItems && biota.WeenieType == (int)WeenieType.Container)
                        {
                            var subItems = GetInventoryInParallel(biota.Id, false);
                            foreach (var sub in subItems)
                                inventory.Add(sub);
                        }
                    }
                });

                return inventory.ToList();
            }
        }


        public List<Biota> GetWieldedItemsInParallel(uint parentId)
        {
            var wieldedItems = new ConcurrentBag<Biota>();
            List<uint> results;

            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                results = context.BiotaPropertiesIID
                    .Where(r => r.Type == (ushort)PropertyInstanceId.Wielder && r.Value == parentId)
                    .Select(r => r.ObjectId)
                    .ToList();
            }

            Parallel.ForEach(results, ConfigManager.Config.Server.Threading.DatabaseParallelOptions, result =>
            {
                var biota = GetBiota(result);

                if (biota != null)
                    wieldedItems.Add(biota);
            });


            return wieldedItems.ToList();
        }

        public List<Biota> GetStaticObjectsByLandblock(ushort landblockId, int? variationId = null)
        {
            var staticObjects = new List<Biota>();

            var staticLandblockId = (uint)(0x70000 | landblockId);

            var min = staticLandblockId << 12;
            var max = min | 0xFFF;

            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                var results = context.Biota.Where(b => b.Id >= min && b.Id <= max).Select(r => r.Id).ToList();

                foreach (var result in results)
                {
                    var biota = GetBiota(result);

                    if (biota.BiotaPropertiesPosition.Any(x => x.VariationId == variationId))
                        staticObjects.Add(biota);
                }
            }

            return staticObjects;
        }

        public List<Biota> GetDynamicObjectsByLandblock(ushort landblockId, int? variationId)
        {
            var dynamics = new List<Biota>();

            var min = (uint)(landblockId << 16);
            var max = min | 0xFFFF;

            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                // Nullable equality: EF translates to null-safe comparison (match when both null or same value)
                var results = context.BiotaPropertiesPosition
                    .Where(p => p.PositionType == 1 &&
                                p.ObjCellId >= min &&
                                p.ObjCellId <= max &&
                                p.ObjectId >= 0x80000000 &&
                                p.VariationId == variationId)
                    .Select(r => r.ObjectId)
                    .ToList();

                foreach (var result in results)
                {
                    var biota = GetBiota(result);

                    // Filter out objects that are in a container
                    if (biota.BiotaPropertiesIID.FirstOrDefault(r => r.Type == 2 && r.Value != 0) != null)
                        continue;

                    // Filter out wielded objects
                    if (biota.BiotaPropertiesIID.FirstOrDefault(r => r.Type == 3 && r.Value != 0) != null)
                        continue;

                    dynamics.Add(biota);
                }
            }

            return dynamics;
        }

        public List<Biota> GetHousesOwned()
        {
            using (var context = new ShardDbContext())
            {
                context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

                var query = from biota in context.Biota
                            join iid in context.BiotaPropertiesIID on biota.Id equals iid.ObjectId
                            where biota.WeenieType == (int)WeenieType.SlumLord && iid.Type == (ushort)PropertyInstanceId.HouseOwner
                            select biota;

                var results = query.ToList();

                return results;
            }
        }


        public bool IsCharacterNameAvailable(string name)
        {
            using (var context = new ShardDbContext())
            {
                var result = context.Character
                    .AsNoTracking()
                    .Where(r => !r.IsDeleted)
                    .Where(r => !(r.DeleteTime > 0))
                    .Any(r => r.Name == name);

                return result == false;
            }
        }

        private static readonly ConditionalWeakTable<Character, ShardDbContext> CharacterContexts = new ConditionalWeakTable<Character, ShardDbContext>();

        public List<Character> GetCharacters(uint accountId, bool includeDeleted)
        {
            return GetCharacterList(accountId, includeDeleted);
        }

        public Character GetCharacter(uint characterId)
        {
            return GetCharacterList(0, true, characterId).FirstOrDefault();
        }

        public List<LoginCharacter> GetCharacterListForLogin(uint accountId, bool includeDeleted)
        {
            return GetCharacterListForLogin(accountId, includeDeleted, 0);
        }

        private static List<LoginCharacter> GetCharacterListForLogin(uint accountID, bool includeDeleted, uint characterID = 0)
        {
            var context = new ShardDbContext();
            IQueryable<LoginCharacter> query;

            if (accountID > 0)
                query = context.Character
                    .Where(r => r.AccountId == accountID && (includeDeleted || !r.IsDeleted))
                    .AsNoTracking()
                    .Select(x => new LoginCharacter { Id = x.Id, AccountId = x.AccountId, Name = x.Name, IsDeleted = x.IsDeleted, IsPlussed = x.IsPlussed, DeleteTime = x.DeleteTime, LastLoginTimestamp = x.LastLoginTimestamp });
            else
                query = context.Character
                    .Where(r => r.Id == characterID && (includeDeleted || !r.IsDeleted))
                    .AsNoTracking()
                    .Select(x => new LoginCharacter { Id = x.Id, AccountId = x.AccountId, Name = x.Name, IsDeleted = x.IsDeleted, IsPlussed = x.IsPlussed, DeleteTime = x.DeleteTime, LastLoginTimestamp = x.LastLoginTimestamp });

            return query.ToList();
        }

        private static List<Character> GetCharacterList(uint accountID, bool includeDeleted, uint characterID = 0)
        {
            var context = new ShardDbContext();

            IQueryable<Character> query;

            if (accountID > 0)
                query = context.Character.Where(r => r.AccountId == accountID && (includeDeleted || !r.IsDeleted));
            else
                query = context.Character.Where(r => r.Id == characterID && (includeDeleted || !r.IsDeleted));

            var results = query.ToList();

            for (int i = 0; i < results.Count; i++)
            {
                // Do we have a reference to this Character already?
                var existingChar = CharacterContexts.FirstOrDefault(r => r.Key.Id == results[i].Id);

                if (existingChar.Key != null)
                    results[i] = existingChar.Key;
                else
                {
                    // No reference, pull all the properties and add it to the cache
                    query.Include(r => r.CharacterPropertiesContractRegistry).Load();
                    query.Include(r => r.CharacterPropertiesFillCompBook).Load();
                    query.Include(r => r.CharacterPropertiesFriendList).Load();
                    query.Include(r => r.CharacterPropertiesQuestRegistry).Load();
                    query.Include(r => r.CharacterPropertiesShortcutBar).Load();
                    query.Include(r => r.CharacterPropertiesSpellBar).Load();
                    query.Include(r => r.CharacterPropertiesSquelch).Load();
                    query.Include(r => r.CharacterPropertiesTitleBook).Load();

                    CharacterContexts.Add(results[i], context);
                }
            }

            return results;
        }

        public Character GetCharacterStubByName(string name) // When searching by name, only non-deleted characters matter
        {
            using var context = new ShardDbContext();
            var result = context.Character
                .FirstOrDefault(r => r.Name == name && !r.IsDeleted);

            return result;
        }

        public List<LoginCharacter> GetCharacterStubsByPartialName(string name, int limit = 50)
        {
            using var context = new ShardDbContext();
            
            var query = context.Character.AsNoTracking().Where(r => !r.IsDeleted);

            if (name.StartsWith('+'))
            {
                query = query
                    .Where(r => r.IsPlussed)
                    .Where(r => r.Name.StartsWith(name.Substring(1)));
            }
            else
            {
                query = query.Where(r => r.Name.Contains(name));
            }

            return query
                .OrderBy(r => r.Name)
                .Take(limit)
                .Select(x => new LoginCharacter 
                { 
                    Id = x.Id, 
                    AccountId = x.AccountId, 
                    Name = x.Name, 
                    IsPlussed = x.IsPlussed,
                    LastLoginTimestamp = x.LastLoginTimestamp 
                })
                .ToList();
        }

        public Character GetCharacterStubByGuid(uint guid)
        {
            using var context = new ShardDbContext();
            var result = context.Character
                .FirstOrDefault(r => r.Id == guid);

            return result;
        }

        public bool SaveCharacter(Character character, ReaderWriterLockSlim rwLock)
        {
            if (CharacterContexts.TryGetValue(character, out var cachedContext))
            {
                rwLock.EnterReadLock();
                try
                {
                    cachedContext.SaveChanges();
                    return true;
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] SaveCharacter-1 0x{character.Id:X8}:{character.Name} failed with exception: {ex.GetFullMessage()}");
                    return false;
                }
                finally
                {
                    rwLock.ExitReadLock();
                }
            }

            var context = new ShardDbContext();

            CharacterContexts.Add(character, context);

            rwLock.EnterReadLock();
            try
            {
                context.Character.Add(character);
                context.SaveChanges();
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[DATABASE] SaveCharacter-2 0x{character.Id:X8}:{character.Name} failed with exception: {ex.GetFullMessage()}");
                return false;
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }


        public bool AddCharacterInParallel(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim biotaLock, IEnumerable<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> possessions, Character character, ReaderWriterLockSlim characterLock)
        {
            if (!SaveBiota(biota, biotaLock))
                return false; // Biota save failed which mean Character fails.

            if (!SaveBiotasInParallel(possessions))
                return false;

            if (!SaveCharacter(character, characterLock))
                return false;

            return true;
        }


        /// <summary>
        /// This will get all player biotas that are backed by characters that are not deleted.
        /// </summary>
        public List<ACE.Entity.Models.Biota> GetAllPlayerBiotasInParallel()
        {
            var biotas = new ConcurrentBag<ACE.Entity.Models.Biota>();

            using (var context = new ShardDbContext())
            {
                var results = context.Character
                    .AsNoTracking()
                    .Where(r => !r.IsDeleted)
                    .Select(r => r.Id)
                    .ToList();

                Parallel.ForEach(results, ConfigManager.Config.Server.Threading.DatabaseParallelOptions, result =>
                {
                    var biota = GetBiota(result, true);

                    if (biota != null)
                    {
                        var convertedBiota = ACE.Database.Adapter.BiotaConverter.ConvertToEntityBiota(biota);

                        biotas.Add(convertedBiota);
                    }
                    else
                        log.Error($"ShardDatabase.GetAllPlayerBiotasInParallel() - couldn't find biota for character 0x{result:X8}");
                });
            }

            return biotas.ToList();
        }

        public uint? GetAllegianceID(uint monarchID)
        {
            using (var context = new ShardDbContext())
            {
                var query = from biota in context.Biota
                            join iid in context.BiotaPropertiesIID on biota.Id equals iid.ObjectId
                            where biota.WeenieType == (int)WeenieType.Allegiance && iid.Type == (int)PropertyInstanceId.Monarch && iid.Value == monarchID
                            select biota.Id;

                return query.FirstOrDefault();
            }
        }

        public bool RenameCharacter(Character character, string newName, ReaderWriterLockSlim rwLock)
        {
            if (CharacterContexts.TryGetValue(character, out var cachedContext))
            {
                rwLock.EnterReadLock();
                try
                {
                    Exception firstException = null;
                retry:

                    try
                    {
                        character.Name = newName;
                        cachedContext.SaveChanges();

                        if (firstException != null)
                            log.Debug($"[DATABASE] RenameCharacter 0x{character.Id:X8}:{character.Name} retry succeeded after initial exception of: {firstException.GetFullMessage()}");

                        return true;
                    }
                    catch (Exception ex)
                    {
                        if (firstException == null)
                        {
                            firstException = ex;
                            goto retry;
                        }

                        // Character name might be in use or some other fault
                        log.Error($"[DATABASE] RenameCharacter 0x{character.Id:X8}:{character.Name} failed first attempt with exception: {firstException.GetFullMessage()}");
                        log.Error($"[DATABASE] RenameCharacter 0x{character.Id:X8}:{character.Name} failed second attempt with exception: {ex.GetFullMessage()}");
                        return false;
                    }
                }
                finally
                {
                    rwLock.ExitReadLock();
                }
            }

            character.Name = newName;

            var context = new ShardDbContext();

            CharacterContexts.Add(character, context);

            rwLock.EnterReadLock();
            try
            {
                context.Character.Add(character);

                Exception firstException = null;
            retry:

                try
                {
                    context.SaveChanges();

                    if (firstException != null)
                        log.Debug($"[DATABASE] RenameCharacter 0x{character.Id:X8}:{character.Name} retry succeeded after initial exception of: {firstException.GetFullMessage()}");

                    return true;
                }
                catch (Exception ex)
                {
                    if (firstException == null)
                    {
                        firstException = ex;
                        goto retry;
                    }

                    // Character name might be in use or some other fault
                    log.Error($"[DATABASE] RenameCharacter 0x{character.Id:X8}:{character.Name} failed first attempt with exception: {firstException.GetFullMessage()}");
                    log.Error($"[DATABASE] RenameCharacter 0x{character.Id:X8}:{character.Name} failed second attempt with exception: {ex.GetFullMessage()}");
                    return false;
                }
            }
            finally
            {
                rwLock.ExitReadLock();
            }
        }

        public void SaveTransferLog(TransferLog transferLog)
        {
            using (var context = new ShardDbContext())
            {
                context.TransferLogs.Add(transferLog);
                context.SaveChanges();
            }
        }

        public List<TransferLog> GetTransferHistory(string playerName, DateTime cutoffDate)
        {
            using (var context = new ShardDbContext())
            {
                return context.TransferLogs
                    .AsNoTracking()
                    .Where(t => (t.FromPlayerName == playerName || t.ToPlayerName == playerName) && t.Timestamp >= cutoffDate)
                    .OrderByDescending(t => t.Timestamp)
                    .ToList();
            }
        }

        public List<TransferLog> GetRecentTransfers(DateTime cutoffDate)
        {
            using (var context = new ShardDbContext())
            {
                return context.TransferLogs
                    .AsNoTracking()
                    .Where(t => t.Timestamp >= cutoffDate)
                    .OrderByDescending(t => t.Timestamp)
                    .ToList();
            }
        }

        public List<TransferParticipantStats> GetTopTransferParticipants(DateTime cutoffDate, int limit = 20)
        {
            using (var context = new ShardDbContext())
            {
                // Project both directions into unified (Player, Partner, Quantity) relation
                var fromSide = context.TransferLogs
                    .AsNoTracking()
                    .Where(t => t.Timestamp >= cutoffDate)
                    .Select(t => new { Player = t.FromPlayerName, Partner = t.ToPlayerName, Quantity = (long)t.Quantity });

                var toSide = context.TransferLogs
                    .AsNoTracking()
                    .Where(t => t.Timestamp >= cutoffDate)
                    .Select(t => new { Player = t.ToPlayerName, Partner = t.FromPlayerName, Quantity = (long)t.Quantity });

                var pairs = fromSide.Concat(toSide);

                var allParticipants = pairs
                    .GroupBy(p => p.Player)
                    .Select(g => new TransferParticipantStats
                    {
                        PlayerName = g.Key,
                        TotalTransfers = g.Count(),
                        UniquePartners = g.Select(x => x.Partner).Distinct().Count(),
                        TotalQuantity = g.Sum(x => x.Quantity)
                    })
                    .OrderByDescending(p => p.TotalTransfers)
                    .Take(limit)
                    .ToList();

                return allParticipants;
            }
        }

        // Transfer Summary methods
        public List<TransferSummary> GetTransferSummaries(string playerName, DateTime cutoffDate)
        {
            using (var context = new ShardDbContext())
            {
                return context.TransferSummaries
                    .AsNoTracking()
                    .Where(s => (s.FromPlayerName == playerName || s.ToPlayerName == playerName) && s.LastTransfer >= cutoffDate)
                    .OrderByDescending(s => s.LastTransfer)
                    .ToList();
            }
        }

        public List<TransferSummary> GetHighRiskSummaries(DateTime cutoffDate)
        {
            using (var context = new ShardDbContext())
            {
                return context.TransferSummaries
                    .AsNoTracking()
                    .Where(s => s.IsSuspicious && s.LastTransfer >= cutoffDate)
                    .OrderByDescending(s => s.SuspiciousTransfers)
                    .ThenByDescending(s => s.TotalValue)
                    .ToList();
            }
        }

        public PagedResult<TransferLog> SearchTransferLogs(AuditLogSearchCriteria criteria)
        {
            criteria.Normalize();
            var cutoff = DateTime.UtcNow.AddDays(-criteria.Days);

            using (var context = new ShardDbContext())
            {
                var query = context.TransferLogs.AsNoTracking().Where(t => t.Timestamp >= cutoff);
                query = ApplyTransferLogFilters(query, criteria);

                var totalCount = query.Count();
                var items = query
                    .OrderByDescending(t => t.Timestamp)
                    .Skip((criteria.Page - 1) * criteria.PageSize)
                    .Take(criteria.PageSize)
                    .ToList();

                return new PagedResult<TransferLog>
                {
                    Items = items,
                    TotalCount = totalCount,
                    Page = criteria.Page,
                    PageSize = criteria.PageSize
                };
            }
        }

        public PagedResult<CharTracker> SearchCharTrackerLogins(AuditLogSearchCriteria criteria)
        {
            criteria.Normalize();
            var cutoff = DateTime.UtcNow.AddDays(-criteria.Days);

            using (var context = new ShardDbContext())
            {
                var query = context.CharTracker.AsNoTracking().Where(c => c.LoginTimestamp >= cutoff);
                query = ApplyCharTrackerFilters(query, criteria);

                var totalCount = query.Count();
                var items = query
                    .OrderByDescending(c => c.LoginTimestamp)
                    .Skip((criteria.Page - 1) * criteria.PageSize)
                    .Take(criteria.PageSize)
                    .ToList();

                return new PagedResult<CharTracker>
                {
                    Items = items,
                    TotalCount = totalCount,
                    Page = criteria.Page,
                    PageSize = criteria.PageSize
                };
            }
        }

        public PagedResult<TransferSummary> SearchTransferSummaries(AuditLogSearchCriteria criteria)
        {
            criteria.Normalize();
            var cutoff = DateTime.UtcNow.AddDays(-criteria.Days);

            using (var context = new ShardDbContext())
            {
                var query = context.TransferSummaries.AsNoTracking().Where(s => s.LastTransfer >= cutoff);
                query = ApplyTransferSummaryFilters(query, criteria);

                var totalCount = query.Count();
                var items = query
                    .OrderByDescending(s => s.LastTransfer)
                    .ThenByDescending(s => s.TotalTransfers)
                    .Skip((criteria.Page - 1) * criteria.PageSize)
                    .Take(criteria.PageSize)
                    .ToList();

                return new PagedResult<TransferSummary>
                {
                    Items = items,
                    TotalCount = totalCount,
                    Page = criteria.Page,
                    PageSize = criteria.PageSize
                };
            }
        }

        private static IQueryable<TransferLog> ApplyTransferLogFilters(IQueryable<TransferLog> query, AuditLogSearchCriteria criteria)
        {
            if (!string.IsNullOrEmpty(criteria.Ip))
            {
                var ip = criteria.Ip;
                query = query.Where(t => t.FromPlayerIP == ip || t.ToPlayerIP == ip);
            }

            if (!string.IsNullOrEmpty(criteria.Account))
            {
                var account = criteria.Account.ToLower();
                query = query.Where(t =>
                    (t.FromPlayerAccount != null && t.FromPlayerAccount.ToLower().Contains(account)) ||
                    (t.ToPlayerAccount != null && t.ToPlayerAccount.ToLower().Contains(account)));
            }

            if (!string.IsNullOrEmpty(criteria.Character))
            {
                var character = criteria.Character.ToLower();
                query = query.Where(t =>
                    t.FromPlayerName.ToLower().Contains(character) ||
                    t.ToPlayerName.ToLower().Contains(character));
            }

            if (!string.IsNullOrEmpty(criteria.TransferType))
            {
                var transferType = criteria.TransferType.ToLower();
                query = query.Where(t => t.TransferType.ToLower().Contains(transferType));
            }

            if (!string.IsNullOrEmpty(criteria.ItemContains))
            {
                var item = criteria.ItemContains.ToLower();
                query = query.Where(t => t.ItemName.ToLower().Contains(item));
            }

            return query;
        }

        private static IQueryable<CharTracker> ApplyCharTrackerFilters(IQueryable<CharTracker> query, AuditLogSearchCriteria criteria)
        {
            if (!string.IsNullOrEmpty(criteria.Ip))
                query = query.Where(c => c.LoginIP == criteria.Ip);

            if (!string.IsNullOrEmpty(criteria.Account))
            {
                var account = criteria.Account.ToLower();
                query = query.Where(c => c.AccountName != null && c.AccountName.ToLower().Contains(account));
            }

            if (!string.IsNullOrEmpty(criteria.Character))
            {
                var character = criteria.Character.ToLower();
                query = query.Where(c => c.CharacterName != null && c.CharacterName.ToLower().Contains(character));
            }

            return query;
        }

        private static IQueryable<TransferSummary> ApplyTransferSummaryFilters(IQueryable<TransferSummary> query, AuditLogSearchCriteria criteria)
        {
            if (!string.IsNullOrEmpty(criteria.Account))
            {
                var account = criteria.Account.ToLower();
                query = query.Where(s =>
                    (s.FromPlayerAccount != null && s.FromPlayerAccount.ToLower().Contains(account)) ||
                    (s.ToPlayerAccount != null && s.ToPlayerAccount.ToLower().Contains(account)));
            }

            if (!string.IsNullOrEmpty(criteria.Character))
            {
                var character = criteria.Character.ToLower();
                query = query.Where(s =>
                    s.FromPlayerName.ToLower().Contains(character) ||
                    s.ToPlayerName.ToLower().Contains(character));
            }

            if (!string.IsNullOrEmpty(criteria.TransferType))
            {
                var transferType = criteria.TransferType.ToLower();
                query = query.Where(s => s.TransferType.ToLower().Contains(transferType));
            }

            return query;
        }

        // Cleanup methods
        public void CleanupOldTransferLogs(int daysToKeep)
        {
            var cutoffDate = DateTime.UtcNow.AddDays(-daysToKeep);
            using (var context = new ShardDbContext())
            {
                var count = context.TransferLogs.Count(t => t.Timestamp < cutoffDate);
                if (count > 0)
                {
                    context.Database.ExecuteSqlRaw($"DELETE FROM transfer_logs WHERE Timestamp < {{0}}", cutoffDate);
                    log.Info($"Cleaned up {count} old transfer logs older than {daysToKeep} days");
                }
            }
        }

        public void CleanupOldSummaries(int daysToKeep)
        {
            var cutoffDate = DateTime.UtcNow.AddDays(-daysToKeep);
            using (var context = new ShardDbContext())
            {
                var count = context.TransferSummaries.Count(s => s.LastTransfer < cutoffDate);
                if (count > 0)
                {
                    context.Database.ExecuteSqlRaw($"DELETE FROM transfer_summaries WHERE LastTransfer < {{0}}", cutoffDate);
                    log.Info($"Cleaned up {count} old transfer summaries older than {daysToKeep} days");
                }
            }
        }
    }
}
