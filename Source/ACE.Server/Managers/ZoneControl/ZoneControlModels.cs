using System;
using System.Collections.Generic;
using System.Linq;
using ACE.Server.Managers.ZoneScaling;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// One controlled Zone: a named set of landblocks governed at a specific world Variation, with an on/off
    /// toggle and a stat profile. A monster is governed by a zone when it stands on one of the zone's landblocks
    /// AND its variation equals the zone's <see cref="Variation"/> (0 = the normal world; 11+ = variant instances).
    ///
    /// No prestige/tier/boss concepts: the stat payload is a single DEFAULT set applied to every monster in the
    /// zone (the profile's default variant), plus optional per-monster (WCID) overrides.
    /// </summary>
    public class ControlledArea
    {
        /// <summary>Unique key (case-insensitive) — e.g. "tusker_barracks".</summary>
        public string Name { get; set; }

        /// <summary>Member landblocks (a dungeon's landblock, or every block of an overworld region).</summary>
        public HashSet<ushort> Landblocks { get; set; } = new();

        /// <summary>The world variation this zone governs. 0 = the normal (base) world; 11+ = variant instances.</summary>
        public int Variation { get; set; }

        /// <summary>Master switch. Off ⇒ the zone resolves to null (monsters revert to baseline; live stats instantly, HP on respawn).</summary>
        public bool Enabled { get; set; }

        /// <summary>When true (and the zone is Enabled), players at this zone's Variation may only roam the
        /// landblocks of bounded zones at that variation (the union across such zones forms the variation's
        /// player allowlist). Enforced by the boundary punishment loop, guide wisp and perimeter markers.
        /// Only meaningful at variations 11+ (the command refuses retail variations); runtime zones never bound.</summary>
        public bool Bounded { get; set; }

        /// <summary>Zone Share (owner 2026-09-23): everyone standing in the zone shares kill XP, kill luminance and kill-task
        /// credit as if they were all in one fellowship (ZoneShareManager). Only while the zone is Enabled and the Zone
        /// Control master switch is on. Missing on deserialize of older stores = off.</summary>
        public bool ZoneShare { get; set; }

        /// <summary>Kill luminance for players who have the augs and Enlightenment for this zone (owner 2026-12-28): true = they
        /// bank it, false = they do not, null = the tier rule zc_lum_bank_max_tier decides (T11-T15 yes, T16 and up no). A zone
        /// above that setting stops everyone past it, so a T17 zone stops T16 augs too. See LumBankRule. Only while the zone is Enabled. Missing on deserialize of older stores = null.</summary>
        public bool? KillLuminance { get; set; }

        /// <summary>Bounty (owner 2026-09-23; called "KillReward" in code until 2026-09-26): an item every N kills per player, at most once
        /// per cooldown. Only while the zone is Enabled and the Zone Control master switch is on. Missing on deserialize of older
        /// stores = off. Stored under the key "Bounty"; an old "KillReward" block is renamed to it on load
        /// (ZoneControlManager.UpgradeLegacyStoreKeys), so settings made before 2026-09-26 carry over.</summary>
        public BountyConfig Bounty { get; set; } = new();

        public string Notes { get; set; }

        /// <summary>Manual terrain overrides for the Territory map, keyed by landblock → terrain tag
        /// (water|beach|obsidian|snow|ice|swamp|grass|dirt|rock). The survey reports this tag instead of the
        /// DAT-derived dominant terrain wherever present. Display-only: terrain drives nothing but map color, so
        /// an admin can re-tag mixed grass/rock/obsidian blocks to whatever reads best for planning generators.</summary>
        public Dictionary<ushort, string> TerrainOverrides { get; set; } = new();

        /// <summary>Stat payload: the default set (profile default variant) for all monsters + per-WCID overrides.</summary>
        public ZoneScalingProfile Profile { get; set; } = new();

        /// <summary>Zone-wide rules applied to PLAYERS standing in the zone (independent of monster stats).</summary>
        public ZoneEffects Effects { get; set; } = new();

        /// <summary>COSMETIC appearance overrides, kept SEPARATE from Profile so they never touch a monster's
        /// stats/abilities. <see cref="AppearanceDefault"/> applies to every governed monster; the
        /// <see cref="AppearanceByWcid"/> entries LAYER on top of it per monster type (non-null fields win).
        /// Missing on deserialize of older stores = empty (backward compatible). See ZoneAppearance.</summary>
        public ZoneAppearance AppearanceDefault { get; set; } = new();
        public Dictionary<uint, ZoneAppearance> AppearanceByWcid { get; set; } = new();

        /// <summary>The cosmetic bucket to edit: the per-WCID overlay (auto-created when <paramref name="create"/>)
        /// or the zone default when <paramref name="wcid"/> is null. Mirrors Profile.VariantForWcid.</summary>
        public ZoneAppearance AppearanceFor(uint? wcid, bool create = false)
        {
            if (!wcid.HasValue) return AppearanceDefault ??= new ZoneAppearance();
            AppearanceByWcid ??= new Dictionary<uint, ZoneAppearance>();
            if (AppearanceByWcid.TryGetValue(wcid.Value, out var ap) && ap != null) return ap;
            if (!create) return null;
            AppearanceByWcid[wcid.Value] = ap = new ZoneAppearance();
            return ap;
        }
    }

    /// <summary>
    /// Bounty settings (owner 2026-09-23), for a Zone Control zone (ControlledArea.Bounty) or a room dungeon (its
    /// source weenie's PropertyString.RoomAssignBounty, via <see cref="Format"/> / <see cref="Parse"/>). Each player's
    /// own kills in the area count; every <see cref="BountyEntry.Kills"/> of them earn <see cref="BountyEntry.Amount"/>
    /// x <see cref="BountyEntry.Wcid"/>, but never more often than once per <see cref="BountyEntry.CooldownMinutes"/> -
    /// kills during the cooldown do not count at all (no pre-hunting). See BountyManager.
    /// </summary>
    public class BountyConfig
    {
        public bool Enabled { get; set; }

        /// <summary>Several rewards per area (owner 2026-09-23: "may use multiple rewards in some zones"). Each counts on its own.</summary>
        public List<BountyEntry> Entries { get; set; } = new();

        /// <summary>On, with at least one complete reward - the only state that awards anything.</summary>
        public bool Active => Enabled && Entries != null && Entries.Exists(e => e != null && e.Valid);

        public bool HasItem => Entries != null && Entries.Exists(e => e != null && e.Wcid != 0);

        /// <summary>
        /// The next reward ID (owner 2026-09-23: two admins editing at once). Edits name a reward by its ID, never by its
        /// place in the list, so a row removed by one admin can never turn another admin's edit onto a different row. IDs are
        /// never reused - a stale edit for a removed reward is refused, it cannot land on a new one.
        /// </summary>
        public int NextId { get; set; } = 1;

        /// <summary>Gives every reward without an ID (older data) one, and keeps NextId past them all.</summary>
        public void EnsureIds()
        {
            Entries ??= new List<BountyEntry>();
            foreach (var e in Entries)
                if (e != null && e.Id >= NextId) NextId = e.Id + 1;
            foreach (var e in Entries)
                if (e != null && e.Id <= 0) e.Id = NextId++;
        }

        public BountyEntry Find(int id) => Entries?.Find(e => e != null && e.Id == id);

        /// <summary>
        /// REGION bounties only (owner 2026-11-10, item bounties): 1 in N kills in the region drops an ITEM bounty (one of the
        /// bounty weenies whose ItemBountyRegion names the region, picked by drop weight). 0 = none drop. Independent of
        /// Enabled and the luminance rewards above: a region can drop item bounties with its own bounty off. Set with
        /// /zonecontrol regionbounty &lt;region&gt; itemodds &lt;N&gt;. T11+ zones use the bounty_odds stat instead.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]   // zones never set it: no "0" in every zone's row
        public int ItemBountyOdds { get; set; }

        /// <summary>The largest ItemBountyOdds: one in a billion kills.</summary>
        public const int MaxItemBountyOdds = 1_000_000_000;

        /// <summary>
        /// A copy, made SAFE (review 2026-09-24): every reward within the edit command's bounds, IDs given to rows that have none,
        /// and a duplicated ID moved to a new one - so a zone store edited by hand cannot hand out 2 billion items, or count one
        /// kill twice through two rows sharing a progress key. The kill hook only ever reads copies made here (the zone snapshot,
        /// every edit), and Parse does the same for a dungeon's string.
        /// </summary>
        public BountyConfig Clone()
        {
            var copy = new BountyConfig
            {
                Enabled = Enabled,
                NextId = NextId,
                Entries = Entries?.ConvertAll(e => e?.Clone()) ?? new List<BountyEntry>(),
                ItemBountyOdds = ItemBountyOdds,
            };
            copy.Sanitize();
            return copy;
        }

        /// <summary>Clamps every reward to the command's bounds and makes every ID present and unique. See Clone.</summary>
        public void Sanitize()
        {
            Entries ??= new List<BountyEntry>();
            Entries.RemoveAll(e => e == null);
            ItemBountyOdds = Math.Clamp(ItemBountyOdds, 0, MaxItemBountyOdds);

            foreach (var e in Entries)
            {
                e.Amount = Math.Clamp(e.Amount, 1, BountyManager.MaxAmount);
                e.Kills = Math.Clamp(e.Kills, 1, BountyManager.MaxKills);
                e.CooldownMinutes = double.IsFinite(e.CooldownMinutes) ? Math.Clamp(e.CooldownMinutes, 0, BountyManager.MaxCooldownMinutes) : 5;
                e.MinQb = Math.Clamp(e.MinQb, 0, BountyManager.MaxQb);
            }

            var seen = new HashSet<int>();
            foreach (var e in Entries)
                if (e.Id > 0 && !seen.Add(e.Id))
                    e.Id = 0;   // a duplicate: EnsureIds gives it a new one

            EnsureIds();
        }

        /// <summary>For a dungeon source's weenie: "on;#nextId;wcid|amount|kills|minutes|id[|minqb];...".</summary>
        public string Format()
        {
            var sb = new System.Text.StringBuilder(Enabled ? "1" : "0");
            sb.Append(";#").Append(NextId);
            if (Entries != null)
                foreach (var e in Entries)
                    if (e != null) sb.Append(';').Append(e.Format());
            return sb.ToString();
        }

        /// <summary>The dungeon form. Also reads the first build's single "on|wcid|amount|kills|minutes" (2026-09-23, test only).</summary>
        public static BountyConfig Parse(string raw)
        {
            var c = new BountyConfig();
            if (string.IsNullOrWhiteSpace(raw)) return c;

            if (raw.IndexOf(';') < 0 && raw.Split('|').Length >= 5)
            {
                var f = raw.Split('|');
                c.Enabled = f[0].Trim() == "1";
                var one = BountyEntry.Parse(string.Join("|", f, 1, f.Length - 1));
                if (one != null) c.Entries.Add(one);
                c.Sanitize();
                return c;
            }

            var parts = raw.Split(';');
            c.Enabled = parts[0].Trim() == "1";
            for (int i = 1; i < parts.Length; i++)
            {
                var part = parts[i].Trim();
                if (part.StartsWith("#"))
                {
                    if (int.TryParse(part.Substring(1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var next) && next > 0)
                        c.NextId = next;
                    continue;
                }
                var e = BountyEntry.Parse(part);
                if (e != null) c.Entries.Add(e);
            }
            c.Sanitize();
            return c;
        }
    }

    /// <summary>One Bounty: <see cref="Amount"/> x <see cref="Wcid"/> every <see cref="Kills"/> of a player's kills, at most once per <see cref="CooldownMinutes"/>.</summary>
    public class BountyEntry
    {
        /// <summary>Permanent within its area (BountyConfig.NextId): what edits address. 0 = not given one yet.</summary>
        public int Id { get; set; }

        public uint Wcid { get; set; }
        public int Amount { get; set; } = 1;
        public int Kills { get; set; } = 100;
        public double CooldownMinutes { get; set; } = 5;
        /// <summary>QB bounty (owner 2026-10-07): the least QB (the account's quest-bonus count, as /qb shows it - BountyManager.QbOf)
        /// a player needs for their kills to count toward this reward. 0 = everyone, always the default; rows from before read 0, and
        /// 0 is not written to the zone store (DefaultValueHandling.Ignore), so a store without QB rows saves exactly as before.</summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public int MinQb { get; set; }

        public bool Valid => Wcid != 0 && Amount > 0 && Kills > 0;

        /// <summary>
        /// The cooldown as the kill hook uses it, in seconds: never negative, never past a year, and the 5-minute default
        /// when the stored value is not a number (a zone store is JSON anyone can edit). Review 2026-09-24.
        /// </summary>
        public double CooldownSeconds
            => (double.IsNaN(CooldownMinutes) ? 5 : Math.Clamp(CooldownMinutes, 0, BountyManager.MaxCooldownMinutes)) * 60.0;

        public BountyEntry Clone() => new BountyEntry { Id = Id, Wcid = Wcid, Amount = Amount, Kills = Kills, CooldownMinutes = CooldownMinutes, MinQb = MinQb };

        /// <summary>
        /// Its own progress on a character, by its permanent ID (review 2026-09-24): two rows for the same item and count keep
        /// separate counts, an edited row keeps its progress, and a removed-then-re-added row starts fresh. A row from old
        /// data with no ID yet falls back to item and count.
        /// </summary>
        public string ProgressKey => Id > 0 ? "r" + Id : Wcid + "x" + Kills;

        public string Format()
            => Wcid + "|" + Amount + "|" + Kills + "|" + CooldownMinutes.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "|" + Id
               + (MinQb > 0 ? "|" + MinQb.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

        public static BountyEntry Parse(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var f = raw.Split('|');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var e = new BountyEntry();
            if (f.Length < 1 || !uint.TryParse(f[0], System.Globalization.NumberStyles.Integer, inv, out var w)) return null;
            e.Wcid = w;
            // The same bounds as the edit command (review 2026-09-24): a hand-edited string cannot store what no admin could type.
            if (f.Length > 1 && int.TryParse(f[1], System.Globalization.NumberStyles.Integer, inv, out var a) && a > 0) e.Amount = Math.Min(a, BountyManager.MaxAmount);
            if (f.Length > 2 && int.TryParse(f[2], System.Globalization.NumberStyles.Integer, inv, out var k) && k > 0) e.Kills = Math.Min(k, BountyManager.MaxKills);
            if (f.Length > 3 && double.TryParse(f[3], System.Globalization.NumberStyles.Float, inv, out var m) && double.IsFinite(m) && m >= 0) e.CooldownMinutes = Math.Min(m, BountyManager.MaxCooldownMinutes);
            if (f.Length > 4 && int.TryParse(f[4], System.Globalization.NumberStyles.Integer, inv, out var id) && id > 0) e.Id = id;
            // QB bounty: a missing 6th field (a row from before) = 0, everyone. A PRESENT field that is not a QB (junk, negative) fails
            // CLOSED at the max (CodeRabbit 2026-10-07) - a corrupt row must not open a QB reward to everyone; it stays visible
            // ("needs 1,000,000 QB") for an admin to fix rather than being dropped.
            if (f.Length > 5 && f[5].Trim().Length > 0)
                e.MinQb = int.TryParse(f[5], System.Globalization.NumberStyles.Integer, inv, out var qb) && qb >= 0
                    ? Math.Min(qb, BountyManager.MaxQb) : BountyManager.MaxQb;
            return e;
        }
    }

    /// <summary>
    /// ITEM BOUNTIES (owner 2026-11-10): one possible reward of a <see cref="BountyRewardTable"/> - <see cref="Amount"/> x
    /// <see cref="Wcid"/>, chosen with chance <see cref="Weight"/> / (the table's total weight).
    /// </summary>
    public class BountyRewardEntry
    {
        /// <summary>Never reused within its table (two admins editing at once name a row by its ID, as BountyEntry does).</summary>
        public int Id { get; set; }
        public uint Wcid { get; set; }
        public int Amount { get; set; } = 1;
        public int Weight { get; set; } = 1;

        /// <summary>A copy (entries are only ever read through copies).</summary>
        public BountyRewardEntry Clone() => (BountyRewardEntry)MemberwiseClone();
    }

    /// <summary>
    /// ITEM BOUNTIES (owner 2026-11-10): a named, weighted reward table that MYSTERY bounties roll from when they are DONE.
    /// It lives in the Zone Control store - edited live with /zonecontrol bountytable, no weenie change, no reboot - so the
    /// admins can re-weight or pull a reward and every mystery bounty already out there rolls against the table as it is
    /// then ("if people are like, mystery bounties suck, then we could turn that knob"). A bounty weenie only names its
    /// table (PropertyString.ItemBountyRewardTable); "name.t15" / "name.vod" override "name" for that place.
    /// </summary>
    public class BountyRewardTable
    {
        /// <summary>The most entries a table keeps, and the largest weight one entry may have (also the largest drop weight
        /// /zonecontrol bountyweight takes).</summary>
        public const int MaxEntries = 50, MaxWeight = 1_000_000;

        public List<BountyRewardEntry> Entries { get; set; } = new();

        /// <summary>The next entry ID; never reused (see BountyEntry IDs).</summary>
        public int NextId { get; set; } = 1;

        /// <summary>The entries that can be chosen: a WCID and a weight above 0. Not stored.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public IEnumerable<BountyRewardEntry> Valid => (Entries ?? new List<BountyRewardEntry>()).Where(e => e != null && e.Wcid != 0 && e.Weight > 0);

        /// <summary>A copy, made safe the same way <see cref="Sanitize"/> does.</summary>
        public BountyRewardTable Clone()
        {
            var copy = new BountyRewardTable { NextId = NextId, Entries = Entries?.ConvertAll(e => e?.Clone()) ?? new List<BountyRewardEntry>() };
            copy.Sanitize();
            return copy;
        }

        /// <summary>
        /// Drops null rows, holds amounts to 1..MaxAmount and weights to 0..MaxWeight, keeps at most MaxEntries, gives every
        /// row a unique ID and keeps NextId past them all - so a store edited by hand can't hand out 2 billion items.
        /// </summary>
        public void Sanitize()
        {
            Entries ??= new List<BountyRewardEntry>();
            Entries.RemoveAll(e => e == null);
            if (Entries.Count > MaxEntries) Entries.RemoveRange(MaxEntries, Entries.Count - MaxEntries);
            var seen = new HashSet<int>();
            foreach (var e in Entries)
            {
                e.Amount = Math.Clamp(e.Amount, 1, BountyManager.MaxAmount);
                e.Weight = Math.Clamp(e.Weight, 0, MaxWeight);
                if (e.Id <= 0 || !seen.Add(e.Id)) e.Id = 0;
            }
            foreach (var e in Entries)
                if (e.Id >= NextId) NextId = e.Id + 1;
            foreach (var e in Entries)
                if (e.Id <= 0) e.Id = NextId++;
        }
    }

    /// <summary>
    /// ITEM BOUNTIES (2026-12-06, portal Bounties page): one bounty weenie's live kill count, set without a weenie change.
    /// It replaces the weenie's own ItemBountyKills / KillsMin / KillsMax for items made from now on (Min == Max = a fixed
    /// count). Items already made keep the count they rolled; a mystery count still rolls at start, from this band.
    /// </summary>
    public class BountyKillRange
    {
        public int Min { get; set; }
        public int Max { get; set; }

        public BountyKillRange Clone() => new() { Min = Min, Max = Max };

        /// <summary>1..maxKills on both ends and Min &lt;= Max.</summary>
        public bool IsValid(int maxKills) => Min >= 1 && Max >= Min && Max <= maxKills;
    }

    /// <summary>
    /// ITEM BOUNTIES (owner 2026-11-10): one bounty weenie's live drop weights PER PLACE - a tier "t11".."t25" or a bounty
    /// region key ("vod", "t10") - set with /zonecontrol bountyweight, no weenie change, no reboot. A place listed here
    /// overrides the weenie's own ItemBountyDropWeight there (0 = out of that pool); a place not listed keeps the weenie's
    /// own weight in its own places (its tier band, fixed tier or region) and nothing elsewhere. <see cref="Off"/> stops it
    /// dropping anywhere. So one bounty can be common in T16 and rare in T15 ("heavily weighted in tier 16 ... really rare"
    /// in tier 15).
    /// </summary>
    public class BountyPlaceWeights
    {
        /// <summary>The emergency switch: true = it drops nowhere, whatever its weights (they are kept for when it is back on).</summary>
        public bool Off { get; set; }

        /// <summary>Place key -> its weight there (0..<see cref="BountyRewardTable.MaxWeight"/>; 0 = out of that pool).</summary>
        public Dictionary<string, int> Places { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Nothing set: not off and no place weights (the store drops such an entry).</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool IsEmpty => !Off && (Places == null || Places.Count == 0);

        /// <summary>A deep copy (snapshots and edits only ever work on copies).</summary>
        public BountyPlaceWeights Clone()
            => new() { Off = Off, Places = new Dictionary<string, int>(Places ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase) };

        /// <summary>
        /// Keeps only the places <paramref name="isPlace"/> accepts (lower-cased; a hand-edited store can't create a pool no
        /// roll reads) and holds every weight to 0..MaxWeight.
        /// </summary>
        public void Sanitize(Func<string, bool> isPlace)
        {
            var clean = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Places ?? new Dictionary<string, int>())
            {
                var key = (kv.Key ?? "").Trim().ToLowerInvariant();
                if (isPlace == null || isPlace(key))
                    clean[key] = Math.Clamp(kv.Value, 0, BountyRewardTable.MaxWeight);
            }
            Places = clean;
        }
    }

    /// <summary>
    /// The DEFAULT layer for one world variation (2026-07-30): the baseline every zone at that variation
    /// inherits. Resolution is <c>VariationDefault -&gt; zone -&gt; wcid</c>, merged PER STAT — a zone that
    /// authors nothing IS its variation's Default, and a zone that authors one stat overrides one stat.
    ///
    /// Progression across v11-v25 is expressed as 15 of these, each explicitly authored. The server never
    /// derives a stat from the variation number (owner ruling: computed scaling is out).
    ///
    /// Runtime zones (rift runs) deliberately do NOT inherit — they live at negative variations and set
    /// their own stats at registration, so a rift can never pick up Tide combat numbers.
    /// </summary>
    public class VariationDefault
    {
        /// <summary>Stat/prop/body-part/list payload — the same shape a zone carries.</summary>
        public ZoneVariantProfile Profile { get; set; } = new();

        /// <summary>Player effects (DoT etc.) inherited by zones at this variation. Nullable per field.</summary>
        public ZoneEffects Effects { get; set; } = new();

        /// <summary>Cosmetic baseline, overlaid by the zone's own appearance then per-WCID.</summary>
        public ZoneAppearance Appearance { get; set; } = new();

        public string Notes { get; set; }

        public bool IsEmpty =>
            (Profile == null || Profile.IsEmpty)
            && (Effects == null || Effects.IsEmpty)
            && (Appearance == null || Appearance.IsEmpty);
    }

    /// <summary>
    /// Per-zone effects applied to PLAYERS inside the zone, evaluated each player heartbeat by
    /// <see cref="ZoneControl.ZoneEffectManager"/>. Only <see cref="DotEnabled"/> is wired today; the
    /// slow/charm fields are reserved placeholders so the wire format + store schema are forward-compatible.
    /// </summary>
    public class ZoneEffects
    {
        // Every field is NULLABLE (2026-07-30 Default layer): null means "not authored at THIS layer", so a
        // variation Default can supply the DoT and an individual zone can override just the damage number
        // without restating type/interval. The Effective* accessors below apply the defaults a caller needs.

        // ── Damage over time ("the floor is lava") ──
        /// <summary>When true, players in the zone take a periodic hit every <see cref="DotIntervalSeconds"/>.</summary>
        public bool? DotEnabled { get; set; }

        /// <summary>Amount applied PER TICK. Flat points normally, or a percent of the player's max health when
        /// <see cref="DotPercent"/> is true (e.g. 5 = 5% of max health per tick).</summary>
        public double? DotDamage { get; set; }

        /// <summary>When true, <see cref="DotDamage"/> is a percent of the player's max health (drains Health).</summary>
        public bool? DotPercent { get; set; }

        /// <summary>Seconds between ticks (min 1). Applied by a per-player timer, independent of the 5s heartbeat.</summary>
        public double? DotIntervalSeconds { get; set; }

        /// <summary>ACE.Entity.Enum.DamageType as int (default Fire = 0x10). Stored as int to keep the model enum-free.
        /// Stamina/Mana drain those pools; Health = "drained"; percent mode forces Health.</summary>
        public int? DotDamageType { get; set; }

        // ── Suppression (regen) ──
        /// <summary>Master switch for the Suppression card: regen suppression for players in the zone.</summary>
        public bool? SuppressEnabled { get; set; }

        /// <summary>When true (the default while suppression is on), the Prodigal regen enchantment line
        /// (Regeneration 3731 / Rejuvenation 3732 / Mana Renewal 3725) is excluded from the player's regen
        /// math — a retail regen buff underneath still applies. Computed per vital tick, never cached.</summary>
        public bool? SuppressProdigal { get; set; }

        /// <summary>Scales players' natural POSITIVE regen ticks (all three vitals). 1 = normal, 0 = no regen.
        /// Never scales a negative (degen) tick — suppression must not become a shield.</summary>
        public double? SuppressRegenMult { get; set; }

        // ── Reserved for later slices (NOT applied yet) ──
        public bool? SlowEnabled { get; set; }
        public double? SlowPercent { get; set; }
        public bool? CharmEnabled { get; set; }

        // ── Effective reads (the defaults that used to be field initializers) ──
        public bool EffectiveDotEnabled => DotEnabled == true;
        public double EffectiveDotDamage => DotDamage ?? 0.0;
        public bool EffectiveDotPercent => DotPercent == true;
        public double EffectiveDotIntervalSeconds => DotIntervalSeconds ?? 5.0;
        public int EffectiveDotDamageType => DotDamageType ?? 0x10;

        public bool EffectiveSuppressEnabled => SuppressEnabled == true;
        public bool EffectiveSuppressProdigal => SuppressProdigal ?? true;
        public double EffectiveSuppressRegenMult => System.Math.Clamp(SuppressRegenMult ?? 1.0, 0.0, 1.0);

        /// <summary>True if any effect is active — used to skip zones that author no effects during resolution.</summary>
        public bool AnyActive => DotEnabled == true || SuppressEnabled == true || SlowEnabled == true || CharmEnabled == true;

        /// <summary>True when nothing at all is authored at this layer.</summary>
        public bool IsEmpty =>
            DotEnabled == null && DotDamage == null && DotPercent == null && DotIntervalSeconds == null
            && DotDamageType == null && SuppressEnabled == null && SuppressProdigal == null
            && SuppressRegenMult == null && SlowEnabled == null && SlowPercent == null && CharmEnabled == null;

        public ZoneEffects Clone() => new ZoneEffects
        {
            DotEnabled = DotEnabled, DotDamage = DotDamage, DotPercent = DotPercent,
            DotIntervalSeconds = DotIntervalSeconds, DotDamageType = DotDamageType,
            SuppressEnabled = SuppressEnabled, SuppressProdigal = SuppressProdigal,
            SuppressRegenMult = SuppressRegenMult,
            SlowEnabled = SlowEnabled, SlowPercent = SlowPercent, CharmEnabled = CharmEnabled,
        };

        /// <summary>Per-FIELD layered merge: any authored (non-null) field on <paramref name="upper"/> wins,
        /// everything else falls through to <paramref name="lower"/>. Returns a new instance.</summary>
        public static ZoneEffects Merge(ZoneEffects lower, ZoneEffects upper)
        {
            if (lower == null) return upper?.Clone() ?? new ZoneEffects();
            if (upper == null) return lower.Clone();
            return new ZoneEffects
            {
                DotEnabled = upper.DotEnabled ?? lower.DotEnabled,
                DotDamage = upper.DotDamage ?? lower.DotDamage,
                DotPercent = upper.DotPercent ?? lower.DotPercent,
                DotIntervalSeconds = upper.DotIntervalSeconds ?? lower.DotIntervalSeconds,
                DotDamageType = upper.DotDamageType ?? lower.DotDamageType,
                SuppressEnabled = upper.SuppressEnabled ?? lower.SuppressEnabled,
                SuppressProdigal = upper.SuppressProdigal ?? lower.SuppressProdigal,
                SuppressRegenMult = upper.SuppressRegenMult ?? lower.SuppressRegenMult,
                SlowEnabled = upper.SlowEnabled ?? lower.SlowEnabled,
                SlowPercent = upper.SlowPercent ?? lower.SlowPercent,
                CharmEnabled = upper.CharmEnabled ?? lower.CharmEnabled,
            };
        }
    }
}
