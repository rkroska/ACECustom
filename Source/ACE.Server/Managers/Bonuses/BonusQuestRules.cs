using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;

using log4net;
using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.Bonuses
{
    /// <summary>
    /// Which quest rewards a quest bonus may multiply (plan section 8.1). A bonus applies only when the emote's target is a player,
    /// its owner is a non-attackable NPC (not a monster, pack item, chest or present), the amount is above 0, and the NPC is not
    /// a CONVERTER. Converter = NPC level, on purpose coarse: any convertible input anywhere in its emotes AND any reward emote
    /// anywhere. A wrong exclusion only loses a bonus; a wrong inclusion is an exploit (withdraw -> hand in -> x2).
    ///
    /// Computed in memory from the world DB at startup (and on recompute), never stored. AddNpcs / AllowNpcs in the store override.
    /// </summary>
    public static class BonusQuestRules
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(BonusQuestRules));

        public static readonly HashSet<uint> CurrencyWcids = new() { 300000, 300003, 300004 };
        public static readonly HashSet<long> RewardStats = new() { 9005, 9020, 9027, 50602 };

        public sealed class Verdict
        {
            public uint Wcid { get; set; }
            public bool Converter { get; set; }
            public List<string> Inputs { get; set; } = new();
            public List<string> Rewards { get; set; } = new();
        }

        private static volatile Dictionary<uint, Verdict> _auto = new();
        private static volatile bool _ready;
        public static DateTime? ComputedUtc { get; private set; }
        public static string LastError { get; private set; }

        /// <summary>One row of an NPC's emotes that matters for the check (test fixtures build these by hand).</summary>
        public sealed class EmoteRow
        {
            public uint Npc { get; init; }
            /// <summary>Set (Give / Refuse category) item, or 0.</summary>
            public uint SetItem { get; init; }
            /// <summary>Action type, or 0 for a set-only row.</summary>
            public uint ActionType { get; init; }
            public long? Stat { get; init; }
            public long Amount { get; init; }
            public uint ActionWcid { get; init; }
        }

        /// <summary>The pure classifier: NPC wcid -> verdict, for every NPC with at least one reward emote.</summary>
        public static Dictionary<uint, Verdict> Classify(IEnumerable<EmoteRow> rows, ISet<uint> attuned, ISet<uint> vendorSold)
        {
            bool Convertible(uint wcid, out string why)
            {
                why = null;
                if (wcid == 0) return false;
                if (CurrencyWcids.Contains(wcid)) { why = $"{wcid} is a bankable currency"; return true; }
                if (vendorSold.Contains(wcid)) { why = $"{wcid} is sold by a vendor"; return true; }
                if (!attuned.Contains(wcid)) { why = $"{wcid} is tradeable (not attuned)"; return true; }
                return false;
            }

            var result = new Dictionary<uint, Verdict>();
            Verdict V(uint npc) => result.TryGetValue(npc, out var v) ? v : result[npc] = new Verdict { Wcid = npc };

            foreach (var r in rows)
            {
                if (r.SetItem != 0 && Convertible(r.SetItem, out var whySet))
                    V(r.Npc).Inputs.Add($"takes {whySet}");

                switch ((EmoteType)r.ActionType)
                {
                    case EmoteType.Give:
                        if (CurrencyWcids.Contains(r.ActionWcid))
                            V(r.Npc).Rewards.Add($"gives {r.ActionWcid}");
                        break;
                    case EmoteType.AwardLuminance:
                        if (r.Amount > 0)
                            V(r.Npc).Rewards.Add("awards luminance");
                        break;
                    case EmoteType.IncrementInt64Stat:
                        if (r.Stat.HasValue && RewardStats.Contains(r.Stat.Value))
                        {
                            if (r.Amount > 0)
                                V(r.Npc).Rewards.Add($"adds to stat {r.Stat}");
                            else if (r.Amount < 0)
                                V(r.Npc).Inputs.Add($"takes from stat {r.Stat} (negative increment)");
                        }
                        else if (r.Amount < 0)
                            V(r.Npc).Inputs.Add($"takes from stat {r.Stat} (negative increment)");
                        break;
                    case EmoteType.DecrementInt64Stat:
                        V(r.Npc).Inputs.Add($"takes from stat {r.Stat}");
                        break;
                    case EmoteType.SetInt64Stat:
                        V(r.Npc).Inputs.Add($"sets stat {r.Stat}");
                        break;
                    case EmoteType.SpendLuminance:
                        V(r.Npc).Inputs.Add("spends luminance");
                        break;
                    case EmoteType.TakeItems:
                    case EmoteType.InqOwnsItems:
                        if (Convertible(r.ActionWcid, out var whyAct))
                            V(r.Npc).Inputs.Add($"{((EmoteType)r.ActionType == EmoteType.TakeItems ? "takes" : "checks for")} {whyAct}");
                        break;
                }
            }

            foreach (var v in result.Values)
            {
                v.Inputs = v.Inputs.Distinct().Take(12).ToList();
                v.Rewards = v.Rewards.Distinct().Take(12).ToList();
                v.Converter = v.Inputs.Count > 0 && v.Rewards.Count > 0;
            }
            return result;
        }

        public static void RecomputeAsync() => Task.Run(Recompute);

        public static string Recompute()
        {
            try
            {
                var rows = new List<EmoteRow>();
                var attuned = new HashSet<uint>();
                var vendor = new HashSet<uint>();
                using (var ctx = new WorldDbContext())
                {
                    var con = ctx.Database.GetDbConnection();
                    if (con.State != ConnectionState.Open)
                        con.Open();

                    Read(con, @"SELECT DISTINCT e.object_Id, e.weenie_Class_Id FROM weenie_properties_emote e
                                JOIN weenie w ON w.class_Id = e.object_Id AND w.type IN (10, 12)
                                WHERE e.category IN (1, 6) AND e.weenie_Class_Id IS NOT NULL", r =>
                        rows.Add(new EmoteRow { Npc = U(r, 0), SetItem = U(r, 1) }));

                    // AwardLuminance (113) pays amount_64, else hero_X_P_64 (EmoteManager); every other action amount_64, else amount, else 1
                    Read(con, @"SELECT e.object_Id, a.type, a.stat,
                                CASE WHEN a.type = 113 THEN COALESCE(a.amount_64, a.hero_X_P_64, 0) ELSE COALESCE(a.amount_64, a.amount, 1) END,
                                COALESCE(a.weenie_Class_Id, 0)
                                FROM weenie_properties_emote e
                                JOIN weenie w ON w.class_Id = e.object_Id AND w.type IN (10, 12)
                                JOIN weenie_properties_emote_action a ON a.emote_Id = e.id
                                WHERE a.type IN (3, 74, 76, 112, 113, 115, 129, 130)", r =>
                        rows.Add(new EmoteRow
                        {
                            Npc = U(r, 0),
                            ActionType = U(r, 1),
                            Stat = r.IsDBNull(2) ? null : Convert.ToInt64(r.GetValue(2)),
                            Amount = Convert.ToInt64(r.GetValue(3)),
                            ActionWcid = U(r, 4),
                        }));

                    Read(con, "SELECT object_Id FROM weenie_properties_int WHERE type = 114 AND value >= 1", r => attuned.Add(U(r, 0)));

                    Read(con, @"SELECT DISTINCT c.weenie_Class_Id FROM weenie_properties_create_list c
                                JOIN weenie w ON w.class_Id = c.object_Id AND w.type = 12
                                WHERE (c.destination_Type & 4) <> 0", r => vendor.Add(U(r, 0)));
                }

                _auto = Classify(rows, attuned, vendor);
                _ready = true;
                ComputedUtc = DateTime.UtcNow;
                LastError = null;
                log.Info($"[Bonus] quest converter check: {_auto.Values.Count(v => v.Converter)} converter NPC(s) of {_auto.Count} with reward emotes");
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.GetBaseException().Message;
                // a failed re-check must not leave the previous map in force: every automatic verdict is x1 until a scan works
                // (the hand-made AddNpcs / AllowNpcs lists still apply)
                _ready = false;
                log.Error($"[Bonus] quest converter check failed; quest bonuses stay x1 until it works: {LastError}");
                return LastError;
            }
        }

        private static uint U(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToUInt32(r.GetValue(i));

        private static void Read(DbConnection con, string sql, Action<DbDataReader> each)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 120;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                each(r);
        }

        /// <summary>Why a quest reward from this NPC is x1 (null = a bonus can apply).</summary>
        public static string WhyNot(uint npcWcid)
        {
            var s = BonusManager.Snapshot().Exclusions;
            return WhyNot(npcWcid, s);
        }

        public static string WhyNot(uint npcWcid, ExclusionSettings ex)
        {
            if (ex.AddNpcs.Contains(npcWcid))
                return "excluded by hand on the Bonuses page";
            if (ex.AllowNpcs.Contains(npcWcid))
                return null;
            if (!_ready)
                return "the converter check has not finished (or failed) - quest bonuses are x1 until it works";
            if (_auto.TryGetValue(npcWcid, out var v) && v.Converter)
                return "converter: " + string.Join("; ", v.Inputs) + " -> " + string.Join("; ", v.Rewards);
            return null;
        }

        public static Verdict Lookup(uint npcWcid) => _auto.TryGetValue(npcWcid, out var v) ? v : null;

        public static List<Verdict> Converters() => _auto.Values.Where(v => v.Converter).OrderBy(v => v.Wcid).ToList();

        /// <summary>
        /// Hot path from EmoteManager: may a quest bonus multiply a reward this emote owner gives this target? Owner must be a
        /// non-attackable NPC (Creature, not a player), the target a player.
        /// </summary>
        public static bool Applies(WorldObject owner, WorldObject target)
        {
            if (owner is not Creature npc || owner is Player || target is not Player)
                return false;
            if (npc.Attackable)
                return false;
            var snap = BonusEngine.Current;
            if (!snap.Enabled || snap.Sources.Length == 0)
                return false;
            return WhyNotFast(npc.WeenieClassId) == null;
        }

        // the exclusion lists, cached with the snapshot they came from (rebuilt only when the snapshot changes)
        private sealed class ExCache
        {
            public BonusEngine.Snapshot Snap;
            public ExclusionSettings Ex;
        }

        private static volatile ExCache _exCache;

        private static string WhyNotFast(uint wcid)
        {
            var snap = BonusEngine.Current;
            var c = _exCache;
            if (c == null || c.Snap != snap)
            {
                c = new ExCache { Snap = snap, Ex = BonusManager.Snapshot().Exclusions };
                _exCache = c;
            }
            return WhyNot(wcid, c.Ex);
        }
    }
}
