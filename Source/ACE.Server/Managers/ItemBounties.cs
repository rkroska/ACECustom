using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

using DbBiota = ACE.Database.Models.Shard.Biota;
using OfflinePlayer = ACE.Server.Entity.OfflinePlayer;
using PossessedBiotas = ACE.Database.Entity.PossessedBiotas;
using StackFold = ACE.Database.Entity.StackFold;
using StackFoldSource = ACE.Database.Entity.StackFoldSource;

namespace ACE.Server.Managers
{
    /// <summary>
    /// ITEM BOUNTIES (owner 2026-11-10; design: ilt-dev docs\design\item-bounties.md). A bounty is an ITEM: it names a tier,
    /// a target, a kill count and a reward (PropertyInt.ItemBounty*). Used ON the player's Bounty Ledger (rework 2026-11-12,
    /// see below), it starts in the character's lowest free bounty slot, #1 to #4 (item_bounty_max_active) - and up to #10 as
    /// their ledger grows with the bounties they complete (item_bounty_ledger_growth, owner 2026-12-04). The slots live on
    /// the CHARACTER (PropertyString.ItemBountySlots); the cap and the choice are the point: a player holds as many bounty
    /// items as they like and picks which ones are going.
    ///
    /// STACKS (owner 2026-12-04): bounty items stack to 1,000 in a pack, one set of terms per stack - bounties with another
    /// kill count or tier keep a stack of their own ("Stacks of 1,000" below). Every bounty weenie on live is a CraftTool
    /// (found 2026-12-05, when only Generic ones stacked), so a bounty keeps the class of a weenie type that already is a
    /// Stackable; and the bounties a character carries are folded into stacks in the database at its first login with this
    /// build, before it is made from them (FoldAtLoad, "The login fold" below).
    ///
    /// REWORK 2026-11-12 (players found the jewelry confusing, and wanted no commands to remember): a bounty used to be used
    /// ON a ring or bracelet to fill an R1, R2, B1 or B2 slot, but the jewelry was only a stand-in - which ring, whether it
    /// was worn, ring vs bracelet never mattered, yet players took the bounty to live on that ring. Now:
    ///   - the BOUNTY LEDGER (item_bounty_ledger_wcid, its own section below) is the one thing players use: a bounty used on
    ///     it starts (at once in its own tier or region, or a town; below its tier or in another region (or where the tier dip leaves its kills nothing) the first use says where its
    ///     kills count and a second use confirms); double-clicked, it opens as a book with a page per bounty and its progress;
    ///     appraised, it lists them. Nothing is stored on it, and one is handed over whenever a player with bounties has none;
    ///   - a bounty used on anything else (the player, a ring) shows its terms and how to start it. With ledgers off, or for
    ///     a bounty the client still treats as a plain double-click, two uses start it: the first shows its terms, the slot it
    ///     takes and any warning, a second within item_bounty_confirm_seconds starts it;
    ///   - new bounties get the ItemUseable / TargetType for this (OnNewItem), the ones in a player's pack at login
    ///     (NormalizeHeldBounties), and appraisal shows the current description (AppraisalText) without writing the item;
    ///   - four plain slots #1-#4 instead of two kinds: a stored R1, R2, B1, B2 reads as #1, #2, #3, #4 with its progress
    ///     (ParseSlotKey) and is written back under the new key on the next save.
    ///
    /// Owner rules:
    ///   - starting never overwrites a bounty: every slot full = refused, the item is kept. The only way to replace a bounty
    ///     is /bounty abandon (remove), which forfeits it;
    ///   - slot numbers never shift: #2 stays #2 when #1 completes; a new bounty takes the lowest free slot;
    ///   - only the character's OWN kills count (the kill's top damager, a pet's kill for its owner - the bounty rule), and
    ///     only kills in the bounty's tier OR HIGHER (owner 2026-12-07: a T15 bounty still finishes after its player moves up
    ///     to T16; it used to be exactly its tier); a Species bounty only its creature type. The tier dip applies;
    ///   - completion pays automatically, into the pack; a full pack holds the reward (BountyManager's held rewards);
    ///   - every confirmation is the same thing done again within item_bounty_confirm_seconds - never a popup (custom
    ///     clients may not show popups) and never a code to type. Abandoning: /bounty abandon &lt;#&gt; says what it would forfeit,
    ///     and the same command again does it, only while the same bounty is in the slot, so a typo or an old command alone
    ///     never forfeits one. Starting one on the ledger is deliberate (two clicks); below its tier or in another region, and for any
    ///     other start, it takes a second use.
    ///
    /// REGION bounties (owner 2026-11-10): a bounty whose weenie names a region (PropertyString.ItemBountyRegion: "vod"
    /// Valley of Death, "t10" Thaelaryn Island - ZoneControlManager.BountyRegions, below T11) instead of a tier. Only kills
    /// there count; there is no hit gate and no tier dip ("T11+ is fundamentally different": every kill counts in full,
    /// for everyone); it drops only there, at the region's own odds (/zonecontrol regionbounty &lt;key&gt; itemodds N).
    ///
    /// REWARDS are content data: any item WCID and amount (ItemBountyRewardWcid / Amount). MYSTERY bounties (owner
    /// 2026-11-10, PropertyInt.ItemBountyMystery): flag 1 hides the kill count (rolled from the weenie's CURRENT range only
    /// when applied, so a buyer can't see it); flag 2 hides the reward, rolled when the bounty is DONE from the Zone Control
    /// reward table the weenie names (PropertyString.ItemBountyRewardTable, /zonecontrol bountytable) as it is then - the
    /// admins can re-weight or pull a reward live for every mystery bounty already out there ("if people are like, mystery
    /// bounties suck, then we could turn that knob"). The place - the tier or region - is never hidden, so nobody trades
    /// for a bounty they can't use.
    ///
    /// Threading: like BountyManager, every read and write of a player's slots happens on that player's own thread
    /// (LandblockManager.RunOnThreadFor); the use-with-target handler already runs there.
    ///
    /// Every string here reaches the game client, so all of it is plain ASCII (CLAUDE.md): "->", never an arrow glyph.
    ///
    /// The ledger's growth steps are quests from the Projection of Silas: ItemBounties.Silas.cs.
    /// </summary>
    public static partial class ItemBounties
    {
        /// <summary>A bounty's kind: any kill in the tier counts.</summary>
        public const int KindSweep = 1;
        /// <summary>A bounty's kind: only kills of one CreatureType count.</summary>
        public const int KindSpecies = 2;

        /// <summary>The most bounty slots a character can ever have: item_bounty_max_active is held to 1..MaxSlots.</summary>
        public const int MaxSlots = 10;   // 8 until 2026-12-04: the ledger grows to 10 (item_bounty_ledger_growth)

        /// <summary>Every slot key there can be, in the order /bounty lists them: "1".."10", shown to players as #1..#10. Read-only.</summary>
        public static readonly IReadOnlyList<string> SlotKeys
            = Array.AsReadOnly(Enumerable.Range(1, MaxSlots).Select(n => n.ToString(CultureInfo.InvariantCulture)).ToArray());

        /// <summary>
        /// The slot keys from before the 2026-11-12 rework, in the order they now read as #1-#4: R1, R2 (rings), B1, B2
        /// (bracelets). A stored or typed one still works (ParseSlotKey).
        /// </summary>
        internal static readonly string[] LegacySlotKeys = { "R1", "R2", "B1", "B2" };

        /// <summary>The lowest and highest tier a bounty can name.</summary>
        public const int MinTier = 11, MaxTier = 25;

        /// <summary>ItemBountyMystery flag: the kill count is rolled (and shown) only when the bounty is started.</summary>
        public const int MysteryKills = 1;
        /// <summary>ItemBountyMystery flag: the reward is rolled from the reward table only when the bounty is done.</summary>
        public const int MysteryReward = 2;

        /// <summary>One possible reward of a Zone Control reward table (BountyRewardEntry), as the roll sees it.</summary>
        internal readonly record struct RewardOption(uint Wcid, int Amount, int Weight);

        /// <summary>The option a roll <paramref name="u"/> in [0, 1) lands on, by weight; null for an empty table.</summary>
        internal static RewardOption? PickReward(IReadOnlyList<RewardOption> table, double u)
        {
            var at = WeightedPick(table.Select(o => o.Weight).ToList(), u);
            return at < 0 ? null : table[at];
        }

        // ── Terms and slots (pure; unit-tested) ──────────────────────────────

        /// <summary>One active bounty in one slot. Progress is a decimal because of the tier dip.</summary>
        public sealed class Slot
        {
            public string Key;            // "1".."10", shown as #1..#10 (R1, R2, B1, B2 before the 2026-11-12 rework)
            public int Tier;
            public int Kind;              // KindSweep / KindSpecies
            public uint Target;           // CreatureType, Species only
            public int Kills;
            public double Progress;
            public uint RewardWcid;
            public int RewardAmount = 1;
            public long AppliedUnix;      // when it started; with Name, tells two bounties apart (an abandon confirms against it)
            public string Name = "";      // the item's name when it was started
            public string TargetName = "";// "Banderlings"; empty for Sweep
            public string Region = "";    // a REGION bounty's BountyRegions key ("vod", "t10"; Tier is 0); empty for a tier bounty
            public int Mystery;           // ItemBountyMystery flags the bounty item carried
            public string RewardTableName = "";// a MYSTERY reward's Zone Control table: rolled from it as it is WHEN DONE

            // Only while the terms are read off an ITEM, never stored in a slot: the item's WCID (its weenie's CURRENT kill
            // band is the one a hidden count rolls from) and a hidden kill count's range as the item carried it.
            public uint BountyWcid;
            public int KillsMin, KillsMax;

            /// <summary>True for a region bounty (kills in a region below T11 count, not a tier).</summary>
            public bool IsRegion => !string.IsNullOrEmpty(Region);

            /// <summary>True when the reward is a mystery: rolled from a Zone Control reward table when the bounty is done.</summary>
            public bool IsMysteryReward => (Mystery & MysteryReward) != 0;

            /// <summary>What a remove request was asked about: the same bounty is still in the slot.</summary>
            public string Identity => AppliedUnix.ToString(CultureInfo.InvariantCulture) + "/" + Name;
        }

        /// <summary>A region's name ("Valley of Death"), or its key when it is no longer one of BountyRegions.</summary>
        internal static string RegionName(string key) => ZoneControlManager.FindBountyRegion(key)?.Name ?? key ?? "";

        /// <summary>A region's short label for /bounty and the tracker: "VoD", "T10" (players call Thaelaryn Island T10).</summary>
        internal static string RegionShort(string key) => (key ?? "").ToLowerInvariant() switch
        {
            "vod" => "VoD",
            "t10" => "T10",
            var other => other.ToUpperInvariant(),
        };

        /// <summary>The bounty's place: "Tier 15" / "Valley of Death".</summary>
        internal static string PlaceName(Slot s) => s.IsRegion ? RegionName(s.Region) : $"Tier {s.Tier}";

        /// <summary>Where a bounty's kills count, for players: "Tier 15 or higher" (just "Tier 25" at the top) / "Valley of Death".</summary>
        internal static string CountsIn(Slot s) => s.IsRegion ? RegionName(s.Region)
            : s.Tier >= MinTier ? TierOrHigher($"Tier {s.Tier}", s.Tier) : $"Tier {s.Tier}";   // a broken tier-0 slot counts nowhere

        /// <summary>"Tier 15" -> "Tier 15 or higher": a tier bounty's kills count in its tier and every tier above it; the top
        /// tier has none above, and a tier that isn't known yet (0, "the tier it dropped in") always gets the words.</summary>
        internal static string TierOrHigher(string place, int tier) => tier >= MaxTier ? place : place + " or higher";

        /// <summary>The same, short: "T15" / "VoD".</summary>
        internal static string PlaceShort(Slot s) => s.IsRegion ? RegionShort(s.Region) : $"T{s.Tier}";

        /// <summary>
        /// A slot key "1".."10" from what a player typed or a character stored: 2, #2, slot 2, slot #2, bounty 2 - and the names
        /// from before the rework, which read as #1-#4: r1 / ring 1 -> "1", r2 / ring2 -> "2", b1 / bracelet 1 -> "3", b2 ->
        /// "4" (case and spaces ignored). Null if it isn't a slot.
        /// </summary>
        internal static string ParseSlotKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var t = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();

            // before the rework: R1, R2 (rings), B1, B2 (bracelets) - the same bounties, now #1-#4
            var legacy = t.StartsWith("ring") ? "r" + t.Substring(4) : t.StartsWith("bracelet") ? "b" + t.Substring(8) : t;
            var at = Array.IndexOf(LegacySlotKeys, legacy.ToUpperInvariant());
            if (at >= 0) return SlotKeys[at];

            foreach (var word in SlotWords)
                if (t.StartsWith(word)) t = t.Substring(word.Length);
            return SlotKeys.Contains(t) ? t : null;
        }

        /// <summary>The words ParseSlotKey skips before a slot number ("slot 2", "bounty #2"), in the order it skips them.</summary>
        private static readonly string[] SlotWords = { "slot", "bounty", "#" };

        /// <summary>How many bounties a character can have going at once before their ledger grows: item_bounty_max_active,
        /// held to 1..MaxSlots.</summary>
        internal static int MaxActive(long setting) => (int)Math.Clamp(setting, 1, MaxSlots);

        /// <summary>
        /// How many bounties a character can have going at once: item_bounty_max_active plus the <paramref name="extra"/>
        /// slots their Bounty Ledger has grown (item_bounty_ledger_growth, below), held to 1..MaxSlots.
        /// </summary>
        internal static int MaxActive(long setting, int extra) => Math.Clamp(MaxActive(setting) + Math.Clamp(extra, 0, MaxSlots), 1, MaxSlots);

        /// <summary>The live cap before any ledger grows (item_bounty_max_active): a new bounty's stored description, and the
        /// Zone Control portal. A character's own cap is MaxActiveFor.</summary>
        internal static int MaxActiveNow => MaxActive(ServerConfig.item_bounty_max_active.Value);

        /// <summary>This character's live cap: item_bounty_max_active plus the slots their ledger has grown.</summary>
        internal static int MaxActiveFor(Player player) => MaxActive(ServerConfig.item_bounty_max_active.Value, ExtraSlots(player));

        // ── The ledger grows (owner 2026-12-04) ──────────────────────────────
        //
        // A character starts with item_bounty_max_active slots (4). Their Bounty Ledger grows one more at each step of
        // item_bounty_ledger_growth - by default 100 completed bounties, then 500 MORE, 1,500, 4,000, 10,000 and 25,000 more -
        // up to MaxSlots (10). Each step is a QUEST from the Projection of Silas (owner 2026-12-04, ItemBounties.Silas.cs): he
        // gives it, the count starts at 0 then ("not cumulative"), and when it is done he comes back with the slot and the next
        // quest. Later steps weigh more (owner 2026-12-04), as each slot grown lets a player complete bounties faster - a kill
        // counts in every bounty going: each step is at least 2x the hunting of the one before (completions / slots held while
        // earning it). Kept on the CHARACTER, like the slots (ItemBountyExtraSlots, ItemBountyGrowthProgress,
        // ItemBountyLedgerQuest) - nothing lives on the ledger, so a replaced ledger loses nothing. A slot grown is never taken
        // away. A bounty counts once, when it is paid and leaves its slot; an abandoned one never counts.

        /// <summary>The most steps item_bounty_ledger_growth can have: a cap of 1 plus that many slots is MaxSlots.</summary>
        internal const int MaxGrowthSteps = MaxSlots - 1;

        /// <summary>
        /// The steps of item_bounty_ledger_growth: "100,500,1500" -> 100, 500, 1500 (spaces ignored; past
        /// MaxGrowthSteps, ignored). Empty = none. ANY entry that isn't a whole number above 0 makes it unreadable
        /// (<paramref name="valid"/> false) and gives none, so the ledger stops growing rather than grow at a step nobody
        /// meant. Pure; unit-tested.
        /// </summary>
        internal static IReadOnlyList<int> ParseGrowth(string setting, out bool valid)
        {
            valid = true;
            if (string.IsNullOrWhiteSpace(setting))
                return Array.Empty<int>();

            var steps = new List<int>();
            foreach (var part in setting.Split(','))
            {
                // NumberStyles.None: digits only - no sign, no thousands separator, no decimal point
                if (!int.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0)
                {
                    valid = false;
                    return Array.Empty<int>();
                }
                if (steps.Count < MaxGrowthSteps)
                    steps.Add(n);
            }
            return steps.AsReadOnly();
        }

        /// <summary>item_bounty_ledger_growth as last read: the setting's text and its steps.</summary>
        private sealed record GrowthRead(string Setting, IReadOnlyList<int> Steps);

        /// <summary>The last read of item_bounty_ledger_growth; read again only when the setting changes.</summary>
        private static volatile GrowthRead _growthRead = new(null, Array.Empty<int>());

        /// <summary>The live steps (item_bounty_ledger_growth). An unreadable setting is logged when it is first read.</summary>
        internal static IReadOnlyList<int> GrowthSteps
        {
            get
            {
                var setting = ServerConfig.item_bounty_ledger_growth.Value ?? "";
                var read = _growthRead;
                if (read.Setting == setting)
                    return read.Steps;

                var steps = ParseGrowth(setting, out var valid);
                if (!valid)
                    log.Warn($"[ItemBounty] item_bounty_ledger_growth \"{setting}\" can't be read (comma-separated whole numbers above 0, e.g. 100,500,1500,4000,10000,25000): no ledger grows until it is fixed. Slots already grown and every count toward the next one are kept.");
                _growthRead = new GrowthRead(setting, steps);
                return steps;
            }
        }

        /// <summary>
        /// Whether a ledger that has grown <paramref name="extra"/> slots can grow another: a step is left for it, and the cap
        /// (<paramref name="setting"/>, item_bounty_max_active, plus <paramref name="extra"/>) is still under MaxSlots.
        /// </summary>
        internal static bool CanGrow(int extra, IReadOnlyList<int> steps, long setting)
            => extra >= 0 && extra < steps.Count && MaxActive(setting, extra) < MaxSlots;

        /// <summary>
        /// "Next slot (#5): 120 of 750 bounties completed" - how far a ledger is toward its next slot while its quest is on -
        /// or null when it can't grow (CanGrow). A count past a lowered step shows as the step. Pure; unit-tested.
        /// </summary>
        internal static string GrowthLine(int extra, int progress, IReadOnlyList<int> steps, long setting)
        {
            extra = Math.Max(0, extra);
            if (!CanGrow(extra, steps, setting))
                return null;
            var step = steps[extra];
            return $"Next slot (#{MaxActive(setting, extra) + 1}): {Math.Clamp(progress, 0, step):N0} of {step:N0} bounties completed";
        }

        /// <summary>
        /// What a ledger that has just grown to <paramref name="extra"/> extra slots says when there is no Projection of Silas to
        /// say it (item_bounty_silas_wcid 0, ChatLines): the slot it grew, the new cap, and what the next slot takes - or that it
        /// can't grow any further. Pure; unit-tested.
        /// </summary>
        internal static string GrewText(int extra, IReadOnlyList<int> steps, long setting)
        {
            extra = Math.Max(0, extra);
            var max = MaxActive(setting, extra);
            var grew = $"Your Bounty Ledger grew slot #{max}! You can now have {max} bounties going at once";
            return CanGrow(extra, steps, setting)
                ? $"{grew}. Complete {steps[extra]:N0} more bounties to grow slot #{max + 1}."
                : $"{grew} - it can't grow any further.";
        }

        /// <summary>The slots this character's ledger has grown (ItemBountyExtraSlots); 0 for none, or no player.</summary>
        private static int ExtraSlots(Player player) => Math.Clamp(player?.GetProperty(PropertyInt.ItemBountyExtraSlots) ?? 0, 0, MaxSlots);

        /// <summary>This character's ledger line: where they stand in their ledger's growth quest (QuestLine), or null.</summary>
        private static string GrowthLineFor(Player player)
            => player == null ? null : QuestLine(QuestOf(player), ExtraSlots(player), player.GetProperty(PropertyInt.ItemBountyGrowthProgress) ?? 0,
                GrowthSteps, ServerConfig.item_bounty_max_active.Value, SilasOn);

        /// <summary>
        /// The slot a new bounty takes: the lowest free one of #1..#<paramref name="max"/>; null while <paramref name="max"/>
        /// or more bounties are going. A bounty in a slot above the cap (the cap was lowered after it started) still counts
        /// toward it, keeps counting kills and pays out.
        /// </summary>
        internal static string LowestFree(IReadOnlyDictionary<string, Slot> slots, int max)
        {
            max = Math.Clamp(max, 1, MaxSlots);
            if (slots.Count >= max) return null;
            return SlotKeys.Take(max).FirstOrDefault(k => !slots.ContainsKey(k));
        }

        /// <summary>
        /// The slots /bounty, the tracker and BOUNTYDATA show, in order: #1..#<paramref name="max"/>, then any slot above it
        /// that still holds a bounty. <paramref name="max"/> 0 = only the slots holding one.
        /// </summary>
        internal static List<string> ShownKeys(IReadOnlyDictionary<string, Slot> slots, int max)
            => SlotKeys.Where((k, i) => i < max || slots.ContainsKey(k)).ToList();

        /// <summary>
        /// The character's slots from PropertyString.ItemBountySlots. Bad entries are skipped, never thrown. An entry stored
        /// before the 2026-11-12 rework (R1, R2, B1, B2) reads as #1-#4 with everything it held (ParseSlotKey); the next save
        /// writes it back under its new key.
        /// </summary>
        internal static Dictionary<string, Slot> ParseSlots(string raw)
        {
            var map = new Dictionary<string, Slot>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return map;

            // An entry that can't be read is skipped - and logged, because the next save rewrites the slots without it.
            void Reject(string part, string why) => log.Warn($"[ItemBounty] slot entry dropped ({why}): \"{part}\"");
            foreach (var part in raw.Split(';'))
            {
                if (part.Length == 0) continue;
                var f = part.Split('|');
                if (f.Length < 11) { Reject(part, "too few fields"); continue; }
                var key = ParseSlotKey(f[0]);
                if (key == null || map.ContainsKey(key)) { Reject(part, key == null ? "unknown slot" : "duplicate slot"); continue; }

                var s = new Slot { Key = key, Name = f[9], TargetName = f[10] };
                if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Tier)
                    || !int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Kind)
                    || !uint.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Target)
                    || !int.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Kills) || s.Kills <= 0
                    || !uint.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.RewardWcid))
                {
                    Reject(part, "unreadable number");
                    continue;
                }
                if (!double.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out s.Progress) || !double.IsFinite(s.Progress)) s.Progress = 0;
                if (!int.TryParse(f[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.RewardAmount)) s.RewardAmount = 1;
                long.TryParse(f[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.AppliedUnix);
                s.Region = f.Length > 11 ? f[11].Trim().ToLowerInvariant() : "";   // field 12 (2026-11-10): older entries have none
                // fields 13-14 (mystery bounties, 2026-11-10): the Zone Control reward table's name and the flags. A fixed reward
                // needs its WCID, a mystery reward its table's name; without either nothing could ever pay.
                s.RewardTableName = f.Length > 12 ? f[12].Trim().ToLowerInvariant() : "";
                if (f.Length > 13) int.TryParse(f[13], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Mystery);
                if (s.IsMysteryReward ? !ZoneControlManager.IsValidRewardTableName(s.RewardTableName) : s.RewardWcid == 0)
                {
                    Reject(part, s.IsMysteryReward ? "no valid reward table name" : "no reward");
                    continue;
                }
                // the same caps as everywhere else: a hand-edited slot can't pay more, or ask more, than any bounty can
                s.Kills = Math.Min(s.Kills, BountyManager.MaxKills);
                s.RewardAmount = Math.Clamp(s.RewardAmount, 1, BountyManager.MaxAmount);
                s.Progress = Math.Clamp(s.Progress, 0, s.Kills);
                map[key] = s;
            }
            return map;
        }

        /// <summary>The slots as PropertyString.ItemBountySlots stores them, in slot order.</summary>
        internal static string FormatSlots(IReadOnlyDictionary<string, Slot> slots)
        {
            var sb = new StringBuilder();
            foreach (var key in SlotKeys)
            {
                if (!slots.TryGetValue(key, out var s)) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(key).Append('|')
                  .Append(s.Tier.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.Kind.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.Target.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.Kills.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.Progress.ToString("R", CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.RewardWcid.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.RewardAmount.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(s.AppliedUnix.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(Clean(s.Name)).Append('|')
                  .Append(Clean(s.TargetName)).Append('|')
                  .Append(Clean(s.Region)).Append('|')
                  .Append(Clean(s.RewardTableName)).Append('|')
                  .Append(s.Mystery.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Whether a kill counts toward a slot: a tier bounty, a kill in its tier or any higher one (<paramref name="killTier"/>, 0 for
        /// no T11+ zone); a region bounty, a kill in its region (<paramref name="killRegion"/>, a BountyRegions key or null);
        /// and for a Species bounty, its creature type. The tier dip and who made the kill are checked by the caller.
        /// </summary>
        internal static bool Matches(Slot s, int killTier, string killRegion, uint? creatureType)
        {
            if (s == null) return false;
            var here = s.IsRegion
                ? killRegion != null && string.Equals(killRegion, s.Region, StringComparison.OrdinalIgnoreCase)
                : killTier >= MinTier && s.Tier >= MinTier && killTier >= s.Tier;
            if (!here) return false;
            if (s.Kind == KindSpecies) return creatureType.HasValue && creatureType.Value == s.Target;
            return s.Kind == KindSweep;
        }

        /// <summary>A creature type a one-species bounty can name: a real type, not AttackAll (998) or AttackNonSelf (999), which are
        /// friend-or-foe targeting values no creature carries, so a bounty on them could never be finished (review 2026-11-19).</summary>
        internal static bool IsHuntableSpecies(int target) =>
            target > 0 && target != (int)CreatureType.AttackAll && target != (int)CreatureType.AttackNonSelf;

        /// <summary>A bounty's terms read off its item, or null if the item isn't a complete, valid bounty.</summary>
        internal static Slot TermsOf(WorldObject item)
        {
            if (item == null) return null;
            var tier = item.GetProperty(PropertyInt.ItemBountyTier) ?? 0;
            var kind = item.GetProperty(PropertyInt.ItemBountyKind) ?? KindSweep;
            var target = item.GetProperty(PropertyInt.ItemBountyTarget) ?? 0;
            var kills = item.GetProperty(PropertyInt.ItemBountyKills) ?? 0;
            var reward = item.GetProperty(PropertyInt.ItemBountyRewardWcid) ?? 0;
            var amount = item.GetProperty(PropertyInt.ItemBountyRewardAmount) ?? 1;

            // A REGION bounty names a region instead of a tier (its tier is ignored); an unknown region key is broken terms.
            var region = (item.GetProperty(PropertyString.ItemBountyRegion) ?? "").Trim().ToLowerInvariant();
            if (region.Length > 0)
            {
                if (ZoneControlManager.FindBountyRegion(region) == null) return null;
                tier = 0;
            }
            else if (tier < MinTier || tier > MaxTier) return null;

            // MYSTERY bounties (owner 2026-11-10): a hidden kill count is rolled at apply from its range; a hidden reward is
            // rolled when the bounty is done from the Zone Control table the item NAMES (never a list on the item). The place
            // above is never hidden.
            var mystery = item.GetProperty(PropertyInt.ItemBountyMystery) ?? 0;
            var killsMin = item.GetProperty(PropertyInt.ItemBountyKillsMin) ?? 0;
            var killsMax = item.GetProperty(PropertyInt.ItemBountyKillsMax) ?? 0;
            if (kills <= 0 && !((mystery & MysteryKills) != 0 && (killsMin > 0 || killsMax > 0))) return null;
            if (kills > BountyManager.MaxKills) return null;

            var tableName = "";
            if ((mystery & MysteryReward) != 0)
            {
                tableName = (item.GetProperty(PropertyString.ItemBountyRewardTable) ?? "").Trim().ToLowerInvariant();
                if (!ZoneControlManager.IsValidRewardTableName(tableName)) return null;   // a mystery reward must name its table
                reward = 0;
            }
            else if (reward <= 0) return null;

            if (kind != KindSweep && kind != KindSpecies) return null;
            if (kind == KindSpecies && !IsHuntableSpecies(target)) return null;

            // the weenie's own words ("Banderlings"), else the species as the salvage bags print it ("Gear Knight")
            var targetName = kind == KindSpecies
                ? (item.GetProperty(PropertyString.ItemBountyTargetName) ?? ACE.Server.Entity.GearEssences.SpeciesName((CreatureType)target))
                : "";

            return new Slot
            {
                Tier = tier, Kind = kind, Target = (uint)Math.Max(0, target), Kills = Math.Max(0, kills),
                RewardWcid = (uint)Math.Max(0, reward), RewardAmount = Math.Clamp(amount, 1, BountyManager.MaxAmount),
                Name = item.Name ?? "Bounty", TargetName = targetName, Region = region,
                Mystery = mystery, RewardTableName = tableName, BountyWcid = item.WeenieClassId, KillsMin = killsMin, KillsMax = killsMax,
            };
        }

        /// <summary>Where a bounty counts, as a reward table's place suffix: "t15" for a tier, the region key ("vod") for a region.</summary>
        internal static string PlaceKey(Slot s) => s.IsRegion ? s.Region : "t" + s.Tier.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// The rewards a mystery bounty can pay right now: its Zone Control table as it is NOW - the place's own table first
        /// ("mystery.t15"), else the base one ("mystery") - only entries that can be made into a carryable item. Empty when
        /// there is none: the admins control mystery rewards completely, so nothing older is ever paid instead.
        /// <paramref name="tableUsed"/> names the table read (for the log).
        /// </summary>
        private static List<RewardOption> MysteryOptions(Slot s, out string tableUsed) => MysteryOptionsAt(s.RewardTableName, PlaceKey(s), out tableUsed);

        /// <summary><see cref="MysteryOptions"/> for a reward table's name and a place key ("t15", "vod").</summary>
        internal static List<RewardOption> MysteryOptionsAt(string tableName, string place, out string tableUsed)
        {
            var live = ZoneControlManager.ResolveBountyRewardTable(tableName, place, e => BountyManager.IsGivableItem(e.Wcid));
            tableUsed = live?.Name ?? tableName;
            return live.HasValue
                ? live.Value.Table.Valid.Select(e => new RewardOption(e.Wcid, e.Amount, e.Weight)).Where(o => BountyManager.IsGivableItem(o.Wcid)).ToList()
                : new List<RewardOption>();
        }

        /// <summary>
        /// True when an ITEM's kill count is still hidden - the mystery flag 1, or no count yet - so it is rolled from
        /// KillsMin..KillsMax (or the count the weenie carries, when it has no range) when the bounty is applied. Asked of
        /// an item's terms only: an applied slot keeps the flag but has its rolled count.
        /// </summary>
        internal static bool KillsHidden(Slot t) => t.Kills <= 0 || (t.Mystery & MysteryKills) != 0;

        /// <summary>A uniform roll in [0, 1) for RollKills, PickReward and WeightedPick (one place, one precision).</summary>
        private static double NextUnit() => ThreadSafeRandom.Next(0, 999_999_999) / 1_000_000_000.0;

        /// <summary>
        /// A kill count rolled between <paramref name="min"/> and <paramref name="max"/> (swapped if backwards, held to
        /// 1..MaxKills) by <paramref name="u"/> in [0, 1): a round number - to 50 from 1,000 up, to 10 from 100 up - and
        /// never outside the range.
        /// </summary>
        internal static int RollKills(int min, int max, double u)
        {
            if (min > max) (min, max) = (max, min);
            min = Math.Clamp(min, 1, BountyManager.MaxKills);
            max = Math.Clamp(max, min, BountyManager.MaxKills);

            var raw = min + Math.Clamp(u, 0, 0.999999) * (max - min + 1);
            var step = max >= 1000 ? 50 : max >= 100 ? 10 : 1;
            var rounded = (int)Math.Round(Math.Floor(raw) / step) * step;
            return Math.Clamp(rounded, min, max);
        }

        /// <summary>
        /// A new item (WorldObjectFactory.CreateNewWorldObject - /ci, loot, an NPC's Give, a vendor). For a bounty, the kill
        /// count is rolled now, once, from its RANGE (ItemBountyKillsMin / Max) so the item keeps it when traded (owner
        /// 2026-11-10: bounties are named for their reward, and the task varies) - unless the count is a mystery, rolled when
        /// it starts instead. The item gets the use of the current mode (MakeUsable, rework 2026-11-12: used on the Bounty
        /// Ledger, or a plain double-click with ledgers off) whatever its weenie says, and the description then states the
        /// terms. Anything that isn't a bounty returns after three lookups in
        /// <paramref name="weenie"/>'s own dictionary (the cached weenie it was made from: no biota lock); a KillsMin / Max of
        /// 0 or less counts as unset, as everywhere else.
        /// </summary>
        public static void OnNewItem(WorldObject wo, ACE.Entity.Models.Weenie weenie = null)
            => OnNewItem(wo, weenie, ZoneControlManager.BountyKillsFor);

        /// <summary><see cref="OnNewItem(WorldObject, ACE.Entity.Models.Weenie)"/> with the kill count override lookup given (tests).</summary>
        internal static void OnNewItem(WorldObject wo, ACE.Entity.Models.Weenie weenie, Func<uint, BountyKillRange> killsFor)
        {
            try
            {
                if (wo == null) return;
                var props = weenie?.PropertiesInt;
                if (weenie != null && (props == null || !(props.ContainsKey(PropertyInt.ItemBountyKills)
                        || props.ContainsKey(PropertyInt.ItemBountyKillsMin) || props.ContainsKey(PropertyInt.ItemBountyKillsMax))))
                    return;

                // a kill count set on the portal Bounties page (2026-12-06) replaces the weenie's own for items made from now on
                var set = killsFor?.Invoke(wo.WeenieClassId);
                if (set != null)
                {
                    wo.SetProperty(PropertyInt.ItemBountyKillsMin, set.Min);
                    wo.SetProperty(PropertyInt.ItemBountyKillsMax, set.Max);
                }

                var min = wo.GetProperty(PropertyInt.ItemBountyKillsMin) ?? 0;
                var max = wo.GetProperty(PropertyInt.ItemBountyKillsMax) ?? 0;
                var hasRange = min > 0 || max > 0;
                if (!hasRange && (wo.GetProperty(PropertyInt.ItemBountyKills) ?? 0) <= 0)
                    return;

                var mystery = wo.GetProperty(PropertyInt.ItemBountyMystery) ?? 0;
                if ((mystery & MysteryKills) == 0 && hasRange)
                    wo.SetProperty(PropertyInt.ItemBountyKills, RollKills(min > 0 ? min : max, max > 0 ? max : min, NextUnit()));

                // how the client uses it (rework 2026-11-12): on the Bounty Ledger, or a plain double-click with ledgers off -
                // whatever the weenie says (a weenie made for the old use-on-a-ring targets jewelry)
                MakeUsable(wo);

                var terms = TermsOf(wo);
                if (terms != null)
                    wo.SetProperty(PropertyString.LongDesc, Describe(terms));
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] OnNewItem: {ex}");
            }
        }

        /// <summary>
        /// A bounty item's description, from its terms: what to kill, where, the reward, and how to start it - on the Bounty
        /// Ledger, or with two double-clicks when ledgers are off. A mystery kill count or reward says so (and when it is
        /// revealed); the place is always stated. <paramref name="max"/>: the cap it states - the examiner's own (MaxActiveFor)
        /// when there is one, else item_bounty_max_active.
        /// </summary>
        internal static string Describe(Slot t, int? max = null)
        {
            var what = t.Kind == KindSpecies ? t.TargetName : "creatures";
            var place = CountsIn(t);
            var task = KillsHidden(t)
                ? $"Kill a mystery number of {what} in {place}: the number is revealed when you start the bounty."
                : $"Kill {t.Kills:N0} {what} in {place}.";
            var reward = t.IsMysteryReward
                ? "Reward: a mystery, revealed when the bounty is done and paid to your pack automatically."
                : $"Reward: {RewardText(t)}, paid to your pack automatically when done.";
            var start = LedgersOn
                ? "To start it, double-click it and then click your Bounty Ledger (no ledger yet? click yourself instead and one is added to your pack)."
                : "Double-click it twice to start it: the first shows its terms, the second starts it.";
            return $"{task} Only your own kills count, and only in {place}. {reward} {start} "
                + $"You can have up to {max ?? MaxActiveNow} bounties going at once{(LedgersOn ? "; your Bounty Ledger shows them." : "; /bounty shows them.")}";
        }

        /// <summary>
        /// Appraisal (AppraiseInfo): a bounty item's description from its terms as they are now, or null for anything else (and
        /// for a bounty whose terms aren't complete yet, which keeps its own). Display only - the item is never written - so a
        /// bounty made before the 2026-11-12 rework, whose stored description still says to use it on a ring or bracelet,
        /// reads the current words. The cap it states is <paramref name="examiner"/>'s own, ledger growth included.
        /// </summary>
        public static string DescribeItem(WorldObject wo, Player examiner = null)
        {
            try
            {
                if (!IsBountyItem(wo))
                    return null;
                var terms = TermsOf(wo);
                return terms != null ? Describe(terms, examiner != null ? MaxActiveFor(examiner) : (int?)null) : null;
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] DescribeItem: {ex}");
                return null;
            }
        }

        /// <summary>
        /// A vendor sale (Vendor.ItemProfileToWorldObjects): the bought copy of a bounty asks the kill count the copy on
        /// display shows - each copy rolls its own when it is made, so without this a buyer could appraise one count and
        /// get another. Anything that isn't a bounty is left as it is.
        /// </summary>
        public static void CopyRolledTerms(WorldObject shown, WorldObject bought)
        {
            if (shown == null || bought == null || shown.WeenieClassId != bought.WeenieClassId)
                return;
            var kills = shown.GetProperty(PropertyInt.ItemBountyKills);
            if (!kills.HasValue || kills.Value <= 0)
                return;
            bought.SetProperty(PropertyInt.ItemBountyKills, kills.Value);
            var desc = shown.GetProperty(PropertyString.LongDesc);
            if (desc != null)
                bought.SetProperty(PropertyString.LongDesc, desc);
        }

        /// <summary>
        /// True for an item that carries bounty terms - a kill count, or a kill range still to roll (a mystery count) - so the
        /// use hooks (Player_Use: a double-click, or a use on any target) route it here.
        /// </summary>
        public static bool IsBountyItem(WorldObject wo)
            => wo != null && ((wo.GetProperty(PropertyInt.ItemBountyKills) ?? 0) > 0
                || (wo.GetProperty(PropertyInt.ItemBountyKillsMin) ?? 0) > 0 || (wo.GetProperty(PropertyInt.ItemBountyKillsMax) ?? 0) > 0);

        // -- Stacks of 1,000 (owner 2026-12-04) --------------------------------
        //
        // Every bounty item stacks to MaxStack in a pack. A bounty's terms live on the item - a kill count rolled when it was
        // made, the tier of the kill it dropped from - so a stack holds bounties with ONE set of terms:
        //   - made as a stack (WorldObjectFactory, StacksAsBounty, NewStack) with MaxStackSize at least MaxStack (MakeStackable)
        //     - new ones and the ones loaded from the database (packs, corpses, chests). A bounty authored as a plain Generic
        //     item, which ACE can't split or merge, is made as a Stackable; one whose weenie type already is a Stackable keeps
        //     its class: CraftTool - every bounty weenie on live, found 2026-12-05 after the first version covered only
        //     Generic and they all stayed stacks of 1 - Gem or Stackable. No world SQL to import. A bounty with a Unique carry
        //     limit keeps its weenie's stack size (StacksToMax), since a merge skips the carry-limit check;
        //   - at a character's first login with this build, the bounties it carries with the same terms are folded into
        //     stacks in the database (FoldAtLoad, item_bounty_restack_at_login): the ones carried from before they stacked
        //     were each a stack of 1;
        //   - a merge only joins the same terms (StacksMatch), since it keeps the target's: a hard bounty merged into an easy
        //     stack would become easy. A loot or ground pickup the client aims at a stack by wcid alone goes to a carried
        //     stack that matches (FindStackFor), else into a pack with a free slot as a stack of its own; two stacks with
        //     different terms are never merged, and neither MergeAllStackables nor a vendor's display stacks fold them;
        //   - a split copies the terms (CopyTerms): it makes the new stack from the weenie, which rolls its own kill count and
        //     knows no tier, so without it a split would re-roll the bounty. Every split: the six in Player_Inventory, the
        //     death drop off a stack, the house rent split;
        //   - a reward never tops up a carried bounty stack (Player.GetCarriedStacksWithRoom): a new bounty has terms of its
        //     own. A give or sale of several makes one stack with one set of terms, as a vendor sale already did
        //     (CopyRolledTerms); the pack-room checks count a bounty as stacking to MaxStack (ItemsToReceive);
        //   - starting a bounty takes one off the stack (Commit consumes 1), and the rest of the stack stays in the pack.

        /// <summary>The stack limit a bounty gets (owner 2026-12-04); a weenie that already allows more keeps its own (MakeStackable).</summary>
        public const int MaxStack = 1000;

        /// <summary>
        /// The terms a bounty ITEM carries: two bounties share a stack only when every one of these is the same (StacksMatch),
        /// and a split copies them all (CopyTerms). Not the description (LongDesc), which appraisal writes from the terms
        /// (DescribeItem), nor the drop tuning (ItemBountyDropWeight, DropTierMin / Max), which only the weenie's drop table reads.
        /// </summary>
        private static readonly PropertyInt[] TermInts =
        {
            PropertyInt.ItemBountyTier, PropertyInt.ItemBountyKind, PropertyInt.ItemBountyTarget, PropertyInt.ItemBountyKills,
            PropertyInt.ItemBountyRewardWcid, PropertyInt.ItemBountyRewardAmount, PropertyInt.ItemBountyKillsMin,
            PropertyInt.ItemBountyKillsMax, PropertyInt.ItemBountyMystery,
        };

        /// <summary>The text half of <see cref="TermInts"/>, the name included: a stack shows one.</summary>
        private static readonly PropertyString[] TermStrings =
        {
            PropertyString.Name, PropertyString.ItemBountyTargetName, PropertyString.ItemBountyRegion, PropertyString.ItemBountyRewardTable,
        };

        /// <summary>
        /// True for a weenie - or a biota loaded from the database - that makes a bounty item: a kill count, or a kill range to
        /// roll, read as <see cref="IsBountyItem"/> reads an item. Lock-free, on the weenie's own dictionary (or the biota's,
        /// before the object it becomes is shared).
        /// </summary>
        public static bool IsBountyWeenie(ACE.Entity.Models.IWeenie weenie)
        {
            var ints = weenie?.PropertiesInt;
            return ints != null && ((ints.TryGetValue(PropertyInt.ItemBountyKills, out var kills) && kills > 0)
                || (ints.TryGetValue(PropertyInt.ItemBountyKillsMin, out var min) && min > 0)
                || (ints.TryGetValue(PropertyInt.ItemBountyKillsMax, out var max) && max > 0));
        }

        /// <summary>
        /// True when WorldObjectFactory makes this weenie or biota as a bounty stack (NewStack): a bounty that is a plain item -
        /// Generic, which is made as a Stackable, or a weenie type whose class already is one: CraftTool (every bounty weenie on
        /// live, found 2026-12-05), Gem or Stackable. A bounty of any other weenie type keeps its own class and doesn't stack.
        /// </summary>
        public static bool StacksAsBounty(ACE.Entity.Models.IWeenie weenie)
            => weenie != null && (weenie.WeenieType is WeenieType.Generic or WeenieType.Stackable or WeenieType.CraftTool or WeenieType.Gem)
                && IsBountyWeenie(weenie);

        /// <summary>
        /// True when bounties made from this weenie stack to at least MaxStack (MakeStackable): one made as a Stackable
        /// (StacksAsBounty) with no Unique carry limit. A bounty with a carry limit keeps its weenie's stack size, so every one
        /// picked up still meets the carry-limit check (Player.CheckUniques), which a merge into a carried stack would skip.
        /// ItemsToReceive counts pack room by the same rule.
        /// </summary>
        public static bool StacksToMax(ACE.Entity.Models.IWeenie weenie)
            => StacksAsBounty(weenie) && !weenie.PropertiesInt.ContainsKey(PropertyInt.Unique);

        /// <summary>
        /// Raises a Stackable bounty's stack limit to MaxStack. A weenie that already allows more keeps its own limit, so every
        /// stack of that weenie shares one limit and a split never makes a stack above its own limit (a stack over its limit
        /// can't be used one at a time). A bounty with a Unique carry limit keeps its weenie's (StacksToMax); anything else is
        /// left as it is. Returns <paramref name="wo"/>.
        /// </summary>
        public static WorldObject MakeStackable(WorldObject wo)
        {
            if (wo is Stackable && (wo.MaxStackSize ?? 1) < MaxStack && wo.Unique == null && IsBountyItem(wo))
                wo.MaxStackSize = (ushort)MaxStack;
            return wo;
        }

        /// <summary>
        /// The bounty stack WorldObjectFactory makes for a weenie that StacksAsBounty: an object of its own class when that
        /// class already is a Stackable (CraftTool, Gem, Stackable), else a Stackable (Generic, which ACE can't split or
        /// merge), with the bounty stack limit (MakeStackable). Keeping the class changes nothing else for a bounty: every use
        /// of one goes to HandleUse before any type's own use (Player_Use).
        /// </summary>
        public static WorldObject NewStack(ACE.Entity.Models.Weenie weenie, ACE.Entity.ObjectGuid guid)
        {
            Stackable stack = weenie.WeenieType switch
            {
                WeenieType.CraftTool => new CraftTool(weenie, guid),
                WeenieType.Gem => new Gem(weenie, guid),
                _ => new Stackable(weenie, guid),
            };
            return MakeStackable(stack);
        }

        /// <summary>NewStack for a bounty loaded from the database: its biota keeps the weenie type it was made with.</summary>
        public static WorldObject NewStack(ACE.Entity.Models.Biota biota)
        {
            Stackable stack = biota.WeenieType switch
            {
                WeenieType.CraftTool => new CraftTool(biota),
                WeenieType.Gem => new Gem(biota),
                _ => new Stackable(biota),
            };
            return MakeStackable(stack);
        }

        /// <summary>
        /// May <paramref name="source"/> join <paramref name="target"/>'s stack? Anything that isn't a bounty is not this rule's
        /// business (true); nothing joins a missing stack (false). A bounty only joins a bounty of the same weenie with the very
        /// same terms (TermInts, TermStrings): a merge keeps the target's terms, so anything else would change a bounty. Pure,
        /// tested.
        /// </summary>
        public static bool StacksMatch(WorldObject source, WorldObject target)
        {
            if (source == null || target == null)
                return false;
            var sourceIsBounty = IsBountyItem(source);
            var targetIsBounty = IsBountyItem(target);
            if (!sourceIsBounty && !targetIsBounty)
                return true;
            if (!sourceIsBounty || !targetIsBounty || source.WeenieClassId != target.WeenieClassId)
                return false;
            foreach (var p in TermInts)
                if (source.GetProperty(p) != target.GetProperty(p))
                    return false;
            foreach (var p in TermStrings)
                if (!string.Equals(source.GetProperty(p), target.GetProperty(p), StringComparison.Ordinal))
                    return false;
            return true;
        }

        /// <summary>
        /// Gives a stack split off a bounty that bounty's terms, its description and the stack limit. A split makes the new
        /// stack from the weenie, which rolls its own kill count and knows no tier: without this, splitting would re-roll a
        /// bounty. A term (or description) the source doesn't carry is taken off the new stack, so a mystery count stays
        /// unrolled and no description of the new stack's own roll is left behind. Nothing happens for anything that isn't a
        /// bounty, or between two weenies.
        /// </summary>
        public static void CopyTerms(WorldObject from, WorldObject to)
        {
            if (from == null || to == null || ReferenceEquals(from, to) || from.WeenieClassId != to.WeenieClassId || !IsBountyItem(from))
                return;

            foreach (var p in TermInts)
            {
                var value = from.GetProperty(p);
                if (value.HasValue)
                    to.SetProperty(p, value.Value);
                else
                    to.RemoveProperty(p);
            }
            foreach (var p in TermStrings)
            {
                var value = from.GetProperty(p);
                if (value != null)
                    to.SetProperty(p, value);
                else
                    to.RemoveProperty(p);
            }

            var desc = from.GetProperty(PropertyString.LongDesc);
            if (desc != null)
                to.SetProperty(PropertyString.LongDesc, desc);
            else
                to.RemoveProperty(PropertyString.LongDesc);

            MakeStackable(to);
        }

        /// <summary>
        /// A stack of bounties <paramref name="player"/> carries that can take <paramref name="amount"/> more of
        /// <paramref name="bounty"/> (<see cref="PickStackFor"/>), leaving out a stack offered in a trade, on its own or in a
        /// side pack that is. Null when there is none.
        /// </summary>
        public static WorldObject FindStackFor(Player player, WorldObject bounty, int amount)
        {
            if (player == null || !IsBountyItem(bounty))
                return null;

            return PickStackFor(player.GetInventoryItemsOfWCID(bounty.WeenieClassId), bounty, amount,
                stack => player.IsTrading && (player.ItemsInTradeWindow.Contains(stack.Guid)
                    || (stack.Container != null && player.ItemsInTradeWindow.Contains(stack.Container.Guid))));
        }

        /// <summary>
        /// The first of <paramref name="carried"/> that can take <paramref name="amount"/> more of <paramref name="bounty"/>: a
        /// Stackable with the same terms (StacksMatch) and room for all of them, not the bounty itself, not destroyed, and not
        /// <paramref name="offered"/> in a trade. Null when none can, for an amount below 1, and for a bounty with a Unique carry
        /// limit, which goes into the pack by the pickup that checks that limit. Pure, tested.
        /// </summary>
        internal static WorldObject PickStackFor(IEnumerable<WorldObject> carried, WorldObject bounty, int amount, Func<WorldObject, bool> offered)
        {
            if (carried == null || amount < 1 || !IsBountyItem(bounty) || bounty.Unique != null)
                return null;

            foreach (var stack in carried)
            {
                if (stack == null || ReferenceEquals(stack, bounty) || stack.IsDestroyed || !(stack is Stackable) || !StacksMatch(bounty, stack))
                    continue;
                if ((stack.StackSize ?? 1) + amount > (stack.MaxStackSize ?? 1))
                    continue;
                if (offered != null && offered(stack))
                    continue;
                return stack;
            }
            return null;
        }

        /// <summary>"640 of 1,000 kills" / "100 of 300 Banderlings".</summary>
        internal static string ProgressText(Slot s)
            => $"{TierRewardScale.FormatProgress(s.Progress)} of {s.Kills:N0} {(s.Kind == KindSpecies ? s.TargetName : "kills")}";

        /// <summary>The words players see for a mystery reward, in /bounty, the tracker and the messages.</summary>
        public const string MysteryRewardText = "Mystery reward";

        /// <summary>"Bag of Rebirth" / "3 Bag of Rebirth" / "Mystery reward".</summary>
        internal static string RewardText(Slot s)
        {
            if (s.IsMysteryReward) return MysteryRewardText;
            var name = RoomAssignManager.ItemName(s.RewardWcid);
            return s.RewardAmount > 1 ? $"{s.RewardAmount:N0} {name}" : name;
        }

        /// <summary>
        /// True when the bounty's reward can be paid; otherwise tells the player the bounty is kept and why, and logs it.
        /// Asked on every use of a bounty (the first, and the second that starts it), so a slot is never filled by a bounty
        /// that can't pay.
        /// </summary>
        private static bool RewardReadyOrTell(Player player, WorldObject item, Slot terms)
        {
            var problem = RewardProblem(terms, out var detail);
            if (problem == null)
                return true;
            Tell(player, $"The {item.Name}'s {problem}. Keep it, and please tell an admin.");
            log.Warn($"[ItemBounty] {player.Name}: {item.Name} (wcid {item.WeenieClassId}) can't be started: {detail}.");
            return false;
        }

        /// <summary>
        /// Why the terms' reward can't be paid as things stand (null = it can): a fixed reward that isn't a carryable item,
        /// or a mystery whose Zone Control table has nothing that can be paid at the bounty's place. Checked before a bounty
        /// starts, so nobody fills a slot that could never pay. <paramref name="detail"/> is for the log.
        /// </summary>
        private static string RewardProblem(Slot t, out string detail)
        {
            if (!t.IsMysteryReward)
            {
                detail = $"reward {t.RewardWcid} isn't a carryable item";
                return BountyManager.IsGivableItem(t.RewardWcid) ? null : "reward can't be made";
            }
            detail = $"mystery reward table '{t.RewardTableName}' has nothing that can be paid at {PlaceKey(t)}";
            return MysteryOptions(t, out _).Count > 0 ? null : "mystery reward isn't set up yet";
        }

        /// <summary>The /bounty line for one slot: "#1: 640 of 1,000 kills in T15 -> Bag of Rebirth" or "#4: empty".</summary>
        internal static string SlotLine(string key, Slot s)
            => s == null ? $"#{key}: empty" : $"#{key}: {ProgressText(s)} in {PlaceShort(s)} -> {RewardText(s)}";

        /// <summary>
        /// "kill 1,000 creatures in Tier 15 or higher" / "kill a mystery number of Banderlings in Valley of Death (revealed when it
        /// starts)": the task of a bounty not started yet, for the line a first double-click shows.
        /// </summary>
        internal static string TaskText(Slot t)
        {
            var what = t.Kind == KindSpecies ? t.TargetName : "creatures";
            return KillsHidden(t)
                ? $"kill a mystery number of {what} in {CountsIn(t)} (revealed when it starts)"
                : $"kill {t.Kills:N0} {what} in {CountsIn(t)}";
        }

        // ── Starting (Player_Use: a bounty item double-clicked, or used on anything) ──

        /// <summary>A start waiting for its second use: the bounty item's guid and when the offer runs out (unix seconds).</summary>
        private readonly record struct ArmedStart(uint ItemGuid, double ExpiresAt);

        /// <summary>
        /// Player guid -> the bounty a first use armed (its terms shown, or the warning that its kills don't count where the
        /// player stands): their next use of it in time starts it. Set and taken on that player's thread (HandleUse); dropped
        /// at logout (OnLogout). Holds no Player object, so nothing outlives a session through it.
        /// </summary>
        private static readonly ConcurrentDictionary<uint, ArmedStart> _armed = new();

        /// <summary>
        /// A bounty item used: double-clicked (Player.HandleActionUseItem, <paramref name="target"/> null), or used on
        /// something (HandleActionUseWithTarget). On the player's thread.
        ///
        /// With ledgers on (item_bounty_ledger_wcid, 2026-11-12) a bounty is used ON the Bounty Ledger:
        ///   - on the player's own ledger it starts at once where its kills count, or in a town - double-clicking the bounty
        ///     and then clicking the ledger is deliberate enough. Standing in ANOTHER tier or region (probably a mistake, as
        ///     the ring start judged it) the first use says where its kills count, and a second use on the ledger within
        ///     item_bounty_confirm_seconds starts it: a click where the ring start asked for a typed /bounty confirm code;
        ///   - on anything else (the player, a ring as before the rework, a book) it shows the bounty and how to start it, and
        ///     hands the player a ledger if they have none. Below its tier or in another region (or where the tier dip leaves nothing) that preview carries the warning, so
        ///     the next use on the ledger starts it without asking again.
        /// TWO USES start it everywhere else: with ledgers off, for a plain double-click (a bounty whose ItemUseable the
        /// client still has from before the ledger), and when no ledger could be handed over (a full pack, its weenie
        /// missing), so nobody is ever stuck. The first use shows the bounty; a second use of the same item within
        /// item_bounty_confirm_seconds starts it - starting uses up a tradeable item for good, so one stray click never does.
        /// Every check runs again on every use; anything that stops a start says why and keeps the bounty in the pack.
        /// </summary>
        public static void HandleUse(Player player, WorldObject item, WorldObject target = null)
        {
            try
            {
                if (player == null || item == null) return;

                if (!ServerConfig.item_bounty_enabled.Value)
                {
                    _armed.TryRemove(player.Guid.Full, out _);
                    Tell(player, "Bounties can't be started right now.");
                    return;
                }

                // No ledger yet: one FIRST, whatever then happens to this bounty - all slots full, a tier they can't fight yet -
                // since using a bounty (on themselves, as its description says) is how a player gets one.
                var ledger = FindLedger(player);
                var granted = false;
                if (ledger == null && LedgersOn)
                {
                    ledger = GrantLedger(player, atLogin: false);
                    granted = ledger != null;
                }
                if (granted)
                    Tell(player, "A Bounty Ledger was added to your pack: it keeps track of your bounties - double-click it to read them. To start a bounty, double-click the bounty and then click the ledger.");

                if (!CanStartOrTell(player, item, out var terms, out var slots, out var free))
                {
                    _armed.TryRemove(player.Guid.Full, out _);
                    return;
                }

                // a bounty whose use the client has from before (picked up since login from a house chest or a corpse: login
                // fixes only what the player carries, NormalizeHeldBounties) is fixed now and sent to the client again, so its
                // cursor takes the ledger from the next double-click on - the preview below says to click the ledger
                if (MakeUsable(item))
                    player.Session?.Network.EnqueueSend(new GameMessageUpdateObject(item));

                if (LedgersOn && target != null)
                {
                    var note = StandingNote(player, terms);

                    // on the player's own ledger: started - at once where its kills count, or in a town. Standing in another
                    // tier or region the first use says so and arms it; a second use on the ledger in time starts it.
                    if (IsLedger(target) && player.FindObject(target.Guid.Full, Player.SearchLocations.MyInventory) != null)
                    {
                        if (note != null && !TakeArmed(player, item))
                        {
                            var seconds = Arm(player, item);
                            Tell(player, $"{note} To start it anyway, use it on your Bounty Ledger again within {seconds} seconds.");
                            return;
                        }
                        _armed.TryRemove(player.Guid.Full, out _);
                        Commit(player, item, terms, free);
                        return;
                    }

                    // on anything else (themselves, a ring): what it is, and how to start it. Below its tier or in another region the
                    // preview's note is the warning, so it arms the bounty: the next use on the ledger starts it.
                    if (ledger != null)
                    {
                        if (note != null)
                            Arm(player, item);
                        else
                            _armed.TryRemove(player.Guid.Full, out _);
                        Preview(player, item, terms, note);
                        if (!granted)
                            Tell(player, $"To start it, double-click it and then click your Bounty Ledger. It goes in as bounty #{free} ({slots.Count} of {MaxActiveFor(player)} going).");
                        return;
                    }
                    // no ledger could be handed over (a full pack, its weenie missing): the two uses below still start it
                }

                StartOnSecondUse(player, item, terms, slots, free, target == null ? "Double-click it again" : "Use it again");
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] HandleUse: {ex}");
            }
        }

        /// <summary>
        /// The two-use start: the second use of the SAME bounty within item_bounty_confirm_seconds starts it; any other use
        /// shows it and waits for that second use. <paramref name="again"/> names the gesture ("Double-click it again").
        /// </summary>
        private static void StartOnSecondUse(Player player, WorldObject item, Slot terms, Dictionary<string, Slot> slots, string free, string again)
        {
            if (TakeArmed(player, item))
            {
                Commit(player, item, terms, free);
                return;
            }

            var seconds = Arm(player, item);
            Preview(player, item, terms, StandingNote(player, terms));
            Tell(player, $"{again} within {seconds} seconds to start it as bounty #{free} ({slots.Count} of {MaxActiveFor(player)} going). "
                + "Once started it is used up - it can't be traded or put back - and abandoning it forfeits it.");
        }

        /// <summary>Arms <paramref name="item"/> for this player (<see cref="Arm(uint, uint)"/>).</summary>
        private static int Arm(Player player, WorldObject item) => Arm(player.Guid.Full, item.Guid.Full);

        /// <summary>
        /// Arms a bounty for a player: their next use of the SAME bounty within item_bounty_confirm_seconds starts it
        /// (<see cref="TakeArmed(uint, uint)"/>). Replaces whatever was armed for them before. Returns the seconds it stays
        /// armed. By guid, so the tests can drive it without a Player.
        /// </summary>
        internal static int Arm(uint playerGuid, uint itemGuid) => Arm(playerGuid, itemGuid, Time.GetUnixTime());

        /// <summary><see cref="Arm(uint, uint)"/> at a given time (unix seconds), so the tests can check expiry.</summary>
        internal static int Arm(uint playerGuid, uint itemGuid, double now)
        {
            var seconds = ConfirmSeconds;
            _armed[playerGuid] = new ArmedStart(itemGuid, now + seconds);
            return seconds;
        }

        /// <summary>Takes this player's arm when it is for <paramref name="item"/> (<see cref="TakeArmed(uint, uint)"/>).</summary>
        private static bool TakeArmed(Player player, WorldObject item) => TakeArmed(player.Guid.Full, item.Guid.Full);

        /// <summary>
        /// True, once, when <paramref name="itemGuid"/> is the bounty armed for this player and its time hasn't run out. The
        /// arm is taken, so one arm starts at most one bounty; an arm for another bounty is left alone.
        /// </summary>
        internal static bool TakeArmed(uint playerGuid, uint itemGuid) => TakeArmed(playerGuid, itemGuid, Time.GetUnixTime());

        /// <summary><see cref="TakeArmed(uint, uint)"/> at a given time (unix seconds), so the tests can check expiry.</summary>
        internal static bool TakeArmed(uint playerGuid, uint itemGuid, double now)
        {
            return _armed.TryGetValue(playerGuid, out var armed) && armed.ItemGuid == itemGuid && armed.ExpiresAt >= now
                && _armed.TryRemove(new KeyValuePair<uint, ArmedStart>(playerGuid, armed));
        }

        /// <summary>
        /// What a bounty is before it starts: the task and reward, then <paramref name="note"/> (StandingNote: where its kills
        /// count, when the player stands somewhere they don't), if any.
        /// </summary>
        private static void Preview(Player player, WorldObject item, Slot terms, string note)
        {
            Tell(player, $"{item.Name} - {TaskText(terms)} -> {RewardText(terms)}. Only your own kills there count.");
            var discount = DiscountNote(player, terms);
            if (discount != null)
                Tell(player, discount);
            if (note != null)
                Tell(player, note);
        }

        /// <summary>
        /// What the Bounty Discount Charm would do to this bounty if it were started now (Commit takes it off then), or that
        /// the charm is switched off while it has levels; null when it has nothing to say.
        /// </summary>
        private static string DiscountNote(Player player, Slot terms)
        {
            var bp = player.BountyDiscountBasisPoints(out var level);
            if (bp > 0)
            {
                var pct = CharmSettingsManager.BountyDiscountBlock.PercentText(bp);
                if (KillsHidden(terms))
                    return $"Your Bounty Discount Charm (level {level}) takes {pct} off the mystery count when it is rolled.";
                var after = CharmSettingsManager.BountyDiscountBlock.DiscountedKills(terms.Kills, bp);
                return after < terms.Kills
                    ? $"Your Bounty Discount Charm (level {level}) takes {pct} off: started now, it asks for {after:N0} {(terms.Kind == KindSpecies ? terms.TargetName : "kills")} instead of {terms.Kills:N0}."
                    : null;
            }

            // levels put in but the charm switched off: say so before the bounty starts at its full count
            var block = CharmSettingsManager.BountyDiscount;
            if (!block.Enabled || player.HasBountyDiscountCharm)
                return null;
            var own = player.GetCharmLevel(CharmAbilityRegistry.BountyDiscountAbilityId);
            return own > 0
                ? $"Your Bounty Discount Charm is switched off. Switch it on before you start this bounty to take {CharmSettingsManager.BountyDiscountBlock.PercentText(block.DiscountBasisPointsAt(own))} off its kills."
                : null;
        }

        /// <summary>
        /// Whether <paramref name="player"/> can start <paramref name="item"/> now: it is in their pack and not in a trade
        /// window, the character can take bounties, its terms are complete and its reward can be paid, they can fight its
        /// tier and still get credit there, and a slot is free (<paramref name="free"/>). When not, tells them why - the bounty
        /// is kept - and returns false. On the player's thread.
        /// </summary>
        private static bool CanStartOrTell(Player player, WorldObject item, out Slot terms, out Dictionary<string, Slot> slots, out string free)
        {
            terms = null;
            slots = null;
            free = null;

            // the bounty from the pack - not one lying on the ground or in a corpse - and not one offered in a trade (both use
            // hooks refuse a traded item before they get here; checked again so HandleUse is safe on its own)
            if (player.FindObject(item.Guid.Full, Player.SearchLocations.MyInventory) == null)
            {
                Tell(player, $"The {item.Name} must be in your pack to start it.");
                return false;
            }
            if (player.IsTrading && item.IsBeingTradedOrContainsItemBeingTraded(player.ItemsInTradeWindow))
            {
                Tell(player, $"The {item.Name} is in your trade window. Take it out of the trade to start it.");
                return false;
            }
            if (player.IsMule || player.IsOlthoiPlayer)
            {
                Tell(player, "This character can't take bounties.");
                return false;
            }

            terms = TermsOf(item);
            if (terms == null)
            {
                Tell(player, $"The {item.Name} is missing its bounty terms. Please tell an admin.");
                log.Warn($"[ItemBounty] {player.Name}: {item.Name} (wcid {item.WeenieClassId}) has incomplete bounty terms.");
                return false;
            }
            if (!RewardReadyOrTell(player, item, terms))
                return false;
            if (!CanTake(player, terms, out var why))
            {
                Tell(player, why);
                return false;
            }

            slots = LoadSlots(player);
            return FreeSlotOrTell(player, slots, out free);
        }

        /// <summary>
        /// "Note: you are in Tier 14 - only kills in Tier 15 or higher count for this bounty." when the player stands in a place
        /// that counts for bounties (a T11+ tier, or a bounty region) where the bounty's kills don't count; null where they do,
        /// or anywhere else (a town). In a tier where they would count but the tier dip leaves nothing (a bounty well below the
        /// player's own tier, which CanTake allows since 2026-12-07 because a higher tier still counts), it says so.
        /// It only informs: a bounty started in town or a lower tier counts as soon as the player hunts in its place.
        /// </summary>
        private static string StandingNote(Player player, Slot terms)
        {
            var (standTier, standRegion) = StandingPlace(player);
            var here = standRegion != null ? RegionName(standRegion) : standTier != 0 ? $"Tier {standTier}" : null;
            if (here == null)
                return null;
            var counts = terms.IsRegion
                ? standRegion != null && string.Equals(standRegion, terms.Region, StringComparison.OrdinalIgnoreCase)
                : standRegion == null && standTier >= terms.Tier;
            if (!counts)
                return $"Note: you are in {here} - only kills in {CountsIn(terms)} count for this bounty.";
            if (!terms.IsRegion && !(TierRewardScale.CreditFor(player, standTier) > 0))
                return $"Note: you are in {here}, too far below your tier for kills here to count (/tierdip). Kills in a higher tier count for this bounty.";
            return null;
        }

        /// <summary>
        /// Whether this player could ever progress the bounty: they can hit its tier, and the tier dip leaves credit where they
        /// would hunt it. Kills in its tier or any higher one count (owner 2026-12-07), so that is the highest enabled tier
        /// they can fight, never below the bounty's. The dip never cuts a kill at or above the player's own tier, so a bounty
        /// below their tier is not refused any more - and with the hit gate off they can always hunt in their own tier, so
        /// the dip refuses nothing then. A region bounty always can (owner 2026-11-10: no gate and no dip below T11 - every
        /// kill there counts in full).
        /// </summary>
        private static bool CanTake(Player player, Slot terms, out string why)
        {
            why = null;
            if (terms.IsRegion || !ServerConfig.zc_tier_hit_gate_enabled.Value)
                return true;

            var canFight = TierHitGate.PlayerTier(player);
            if (canFight < terms.Tier)
            {
                why = $"You can't fight Tier {terms.Tier} monsters yet" + (canFight >= MinTier ? $" (you can fight up to Tier {canFight})" : "")
                    + ". Keep the bounty or trade it.";
                return false;
            }
            var huntTier = Math.Max(terms.Tier, Math.Min(ZoneRare.OwnTier(canFight, ZoneControlManager.EnabledZoneTiers), MaxTier));

            // credit only grows with the kill's tier, so no credit at huntTier means none anywhere this bounty counts
            if (!(TierRewardScale.CreditFor(player, huntTier) > 0))
            {
                why = (huntTier > terms.Tier ? $"Kills in Tier {terms.Tier} to Tier {huntTier}" : $"Tier {terms.Tier} kills")
                    + " are too far below your tier to count (/tierdip). Keep the bounty or trade it.";
                return false;
            }
            return true;
        }

        /// <summary>
        /// The slot a new bounty takes (<see cref="LowestFree"/> under the character's cap, MaxActiveFor); when the character
        /// already has that many going, lists them, says how to make room and returns false.
        /// </summary>
        private static bool FreeSlotOrTell(Player player, Dictionary<string, Slot> slots, out string free)
        {
            var max = MaxActiveFor(player);
            free = LowestFree(slots, max);
            if (free != null)
                return true;

            var going = SlotKeys.Where(slots.ContainsKey).Select(k => $"#{k} {slots[k].Name} ({ProgressText(slots[k])})");
            Tell(player, $"You have {slots.Count} bounties going and can have at most {max}: {string.Join("; ", going)}. "
                + "Finish one, or abandon one with /bounty abandon <#> (it forfeits that bounty), to start this one. It stays in your pack.");
            return false;
        }

        /// <summary>
        /// Starts the bounty in the slot: re-checked, everything that can fail worked out first (a mystery kill count), then
        /// the item consumed, then the slot written and the character saved at once (as UseLumToken does), so neither a
        /// failure nor a crash can leave both the item and the slot - or neither.
        /// </summary>
        private static void Commit(Player player, WorldObject item, Slot terms, string key)
        {
            var slots = LoadSlots(player);
            var max = MaxActiveFor(player);
            if (slots.ContainsKey(key) || slots.Count >= max)
            {
                Tell(player, $"Bounty slot #{key} is no longer free. Nothing was started.");
                return;
            }

            // a MYSTERY kill count is rolled now and revealed in the line below - from the bounty weenie's CURRENT band, so a
            // band the admins change also reaches the mystery bounties already out there (else the band the item carried).
            // Rolled BEFORE the item is consumed: a failure here keeps the bounty in the pack.
            var revealed = KillsHidden(terms);
            if (revealed)
            {
                var (lo, hi) = CurrentKillBand(terms);
                terms.Kills = RollKills(lo, hi, NextUnit());
            }

            // the Bounty Discount Charm (2026-12-13): fewer kills, worked out once, here - the one place a bounty starts - after
            // any mystery roll, from the charm's level now (anywhere: no tier rule, no zone cap). The slot keeps only the count
            // asked for, so the ledger, /bounty and the kill credit all go by it; the reward is unchanged.
            var fullKills = terms.Kills;
            var discountBp = player.BountyDiscountBasisPoints(out var discountLevel);
            terms.Kills = CharmSettingsManager.BountyDiscountBlock.DiscountedKills(fullKills, discountBp);
            var discounted = terms.Kills < fullKills;

            if (!player.TryConsumeFromInventoryWithNetworking(item, 1))
            {
                Tell(player, $"The {item.Name} could not be used. Nothing was started.");
                return;
            }

            terms.Key = key;
            terms.Progress = 0;
            terms.AppliedUnix = (long)Time.GetUnixTime();
            slots[key] = terms;
            SaveSlots(player, slots);
            player.SavePlayerToDatabase();

            Tell(player, $"Bounty #{key} started: {(revealed ? "the mystery count is " : "")}{terms.Kills:N0} {(terms.Kind == KindSpecies ? terms.TargetName : "kills")} in {CountsIn(terms)} -> {RewardText(terms)}. "
                + (discounted ? $"Your Bounty Discount Charm took {CharmSettingsManager.BountyDiscountBlock.PercentText(discountBp)} off ({fullKills:N0} -> {terms.Kills:N0}). " : "")
                + $"{slots.Count} of {max} bounties going; {(LedgersOn ? "double-click your Bounty Ledger to see your progress." : "/bounty shows your progress.")}");
            var note = StandingNote(player, terms);
            if (note != null)
                Tell(player, note);
            log.Info($"[ItemBounty] start {player.Name} #{key} {PlaceShort(terms)} kind={terms.Kind} target={terms.Target} kills={terms.Kills}{(revealed ? " (mystery count)" : "")}{(discounted ? $" (bounty discount level {discountLevel}, {discountBp} bp, full {fullKills})" : "")} "
                + (terms.IsMysteryReward ? $"reward=mystery(table {terms.RewardTableName})" : $"reward={terms.RewardWcid}x{terms.RewardAmount}") + $" \"{terms.Name}\"");
        }

        /// <summary>
        /// A hidden kill count's band: the portal override, else the bounty weenie's current ItemBountyKillsMin / Max (world
        /// cache) taken as one pair, else the weenie's live fixed count, else the band the item carried. A missing end takes the other one's value; with no range at all, the fixed count the item carries.
        /// </summary>
        private static (int Lo, int Hi) CurrentKillBand(Slot terms)
        {
            var set = ZoneControlManager.BountyKillsFor(terms.BountyWcid);
            if (set != null)
                return (set.Min, set.Max);   // the portal's kill count comes first (2026-12-06)
            var w = terms.BountyWcid != 0 ? ACE.Database.DatabaseManager.World.GetCachedWeenie(terms.BountyWcid) : null;
            int Live(PropertyInt p) => w?.PropertiesInt != null && w.PropertiesInt.TryGetValue(p, out var v) && v > 0 ? v : 0;
            // the weenie's live range as one pair; the item's carried band only when the weenie has none (a cleared
            // portal override's bounds must not mix with a one-ended weenie range)
            var min = Live(PropertyInt.ItemBountyKillsMin);
            var max = Live(PropertyInt.ItemBountyKillsMax);
            if (min <= 0 && max <= 0)
            {
                // a weenie with only a fixed count: that count, not bounds an override (since cleared) stamped on the item
                var fixedLive = Live(PropertyInt.ItemBountyKills);
                if (fixedLive > 0)
                    return (fixedLive, fixedLive);
                min = terms.KillsMin;
                max = terms.KillsMax;
            }
            if (min <= 0 && max <= 0)
                return (terms.Kills, terms.Kills);   // no range anywhere: the count the weenie carries, kept hidden until now
            return (min > 0 ? min : max, max > 0 ? max : min);
        }

        /// <summary>The Zone Control tier the player stands in (11-25), or 0 outside every T11+ zone (a town, say).</summary>
        private static int StandingTier(Player player)
        {
            var tier = ZoneControlManager.GetEffectiveVariation(player);
            if (tier < MinTier || tier > MaxTier || player.Location == null) return 0;
            var area = ZoneControlManager.ResolveWinnerForLocation((ushort)player.Location.Landblock, player.Location.Variation ?? 0);
            return area != null ? tier : 0;
        }

        /// <summary>Where the player stands, as bounties see it: a T11+ tier, else a bounty region's key, else (0, null).</summary>
        private static (int Tier, string Region) StandingPlace(Player player)
        {
            var tier = StandingTier(player);
            return tier != 0 ? (tier, null) : (0, ZoneControlManager.BountyRegionAt(player));
        }

        // ── The kill ─────────────────────────────────────────────────────────

        /// <summary>
        /// Creature death (Creature_Death.OnDeath), on the victim's thread. Only kills that pay XP or luminance, in a T11+
        /// Zone Control zone or a bounty region below T11 (Valley of Death, Thaelaryn Island); the credit goes to the top
        /// damager's own thread.
        /// </summary>
        public static void OnCreatureKilled(Creature victim)
        {
            try
            {
                if (victim == null || victim is Player || victim is Pet || !ServerConfig.item_bounty_enabled.Value)
                    return;

                var killTier = TierRewardScale.KillTier(victim);
                var killRegion = killTier == 0 ? ZoneControlManager.BountyRegionAt(victim) : null;
                if ((killTier == 0 && killRegion == null) || !BountyManager.PaysBounty(victim))
                    return;

                // The ONLINE player, never the weak reference the damage history holds (the BountyManager rule).
                var attacker = victim.DamageHistory.TopDamager?.TryGetPetOwnerOrAttacker() as Player;
                var player = attacker != null ? PlayerManager.GetOnlinePlayer(attacker.Guid) : null;
                if (player == null || !ReferenceEquals(player, attacker) || player.IsLoggingOut || player.IsMule || player.IsOlthoiPlayer)
                    return;
                // most killers carry no bounty: nothing to queue on their thread
                if (string.IsNullOrEmpty(player.GetProperty(PropertyString.ItemBountySlots)))
                    return;

                var creatureType = (uint?)victim.CreatureType;
                LandblockManager.RunOnThreadFor(player, ActionType.ItemBounty_Credit, () => Credit(player, killTier, killRegion, creatureType));
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] OnCreatureKilled: {ex}");
            }
        }

        /// <summary>
        /// The player-thread half of a kill: count it in every matching slot, save, then pay what it completed. A T11+ kill
        /// counts at the tier dip's rate; a region kill (<paramref name="killRegion"/>) counts in full. Where the KILL happened
        /// decides, not where the player stands (like Prestige Coins and kill XP: a pet's or DoT's kill that lands after its
        /// owner moved still counts). Every kill also retries a done mystery bounty that is still waiting for its reward
        /// table (TakeDue).
        /// </summary>
        private static void Credit(Player player, int killTier, string killRegion, uint? creatureType)
        {
            try
            {
                if (player.IsLoggingOut || !ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid), player))
                    return;

                var raw = player.GetProperty(PropertyString.ItemBountySlots);
                if (string.IsNullOrEmpty(raw))
                    return;

                var slots = ParseSlots(raw);
                // a done mystery waiting for its reward table takes no more kills (it is already at its count)
                var matching = slots.Values.Where(s => !IsWaitingMystery(s) && Matches(s, killTier, killRegion, creatureType)).ToList();
                var credit = matching.Count == 0 ? 0 : killRegion != null ? 1.0 : TierRewardScale.CreditFor(player, killTier);
                // bonus engine (Bounty Week): Bounty Ledger kills count for more, the reward stays the same; T11+ kills only
                if (credit > 0 && killRegion == null)
                    credit *= Bonuses.BonusEngine.Mult(Bonuses.BonusReward.BountyKills, killTier);
                if (!(credit > 0))
                    matching.Clear();
                if (matching.Count == 0 && !slots.Values.Any(IsWaitingMystery))
                    return;

                var due = new List<Slot>();
                var reachedNow = new HashSet<string>();
                foreach (var s in matching)
                {
                    var before = s.Progress;
                    var (after, done) = TierRewardScale.AddBountyProgress(s.Progress, credit, s.Kills);
                    if (done)
                    {
                        if (before < s.Kills) reachedNow.Add(s.Key);
                        s.Progress = s.Kills;
                        due.Add(s);
                        continue;
                    }

                    s.Progress = after;
                    var half = s.Kills / 2.0;
                    if (s.Kills >= 4 && before < half && after >= half)
                        Tell(player, $"Bounty #{s.Key} is halfway: {ProgressText(s)} in {PlaceShort(s)}.");
                }
                // a done mystery still waiting for its reward table retries on every counted kill, wherever it is
                foreach (var s in slots.Values)
                    if (IsWaitingMystery(s) && !due.Contains(s))
                        due.Add(s);

                var pay = TakeDue(player, slots, due, reachedNow);
                // each one paid counts toward the ledger's growth quest (ItemBounties.Silas.cs), stored with the slots
                var silas = CountCompleted(player, pay.Count);

                // Saved BEFORE anything is handed over: a failure while giving can never pay the same bounty twice.
                SaveSlots(player, slots);
                PayOut(player, pay, slots.Count);
                // the Projection of Silas comes after the payout lines: with the quest for the next slot, or with the slot
                if (silas)
                    SilasCome(player);
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] Credit: {ex}");
            }
        }

        /// <summary>A mystery bounty that reached its count but couldn't be paid yet (its reward table had nothing to give).</summary>
        private static bool IsWaitingMystery(Slot s) => s.IsMysteryReward && s.Progress >= s.Kills;

        /// <summary>One completed bounty's payout: the slot it came from and the reward chosen for it.</summary>
        private readonly record struct Payout(Slot Slot, uint Wcid, int Amount, string Note);

        /// <summary>
        /// The done bounties that can be paid, each removed from <paramref name="slots"/> (the caller saves, then pays). A
        /// fixed reward always can. A MYSTERY reward is rolled NOW from its Zone Control table as it is now; when the table
        /// has nothing to give, the bounty stays done in its slot and is paid on a later try - the admins keep full control,
        /// nothing older is paid instead. The player hears about the wait once: when the bounty first reached its count
        /// (<paramref name="reachedNow"/>).
        /// </summary>
        private static List<Payout> TakeDue(Player player, Dictionary<string, Slot> slots, List<Slot> due, HashSet<string> reachedNow)
        {
            var pay = new List<Payout>();
            foreach (var s in due)
            {
                if (!s.IsMysteryReward)
                {
                    pay.Add(new Payout(s, s.RewardWcid, s.RewardAmount, ""));
                    slots.Remove(s.Key);
                    continue;
                }

                var options = MysteryOptions(s, out var tableUsed);
                var pick = PickReward(options, NextUnit());
                if (pick.HasValue)
                {
                    pay.Add(new Payout(s, pick.Value.Wcid, pick.Value.Amount, $" (mystery roll from table {tableUsed}: weight {pick.Value.Weight} of {options.Sum(o => (long)o.Weight)})"));
                    slots.Remove(s.Key);
                }
                else if (reachedNow.Contains(s.Key))
                {
                    Tell(player, $"Bounty #{s.Key} is done, but its mystery reward isn't set up yet. It stays done in slot #{s.Key} and pays as soon as it is; please tell an admin.");
                    log.Warn($"[ItemBounty] {player.Name} {s.Key} \"{s.Name}\" is done but mystery reward table '{s.RewardTableName}' has nothing to pay at {PlaceKey(s)} - waiting");
                }
            }
            return pay;
        }

        /// <summary>
        /// Pays each payout through BountyManager (into the pack, or held when it's full) and says the slot is free, with how
        /// many bounties are still going (<paramref name="goingAfter"/>, counted after the paid ones left their slots).
        /// </summary>
        private static void PayOut(Player player, List<Payout> pay, int goingAfter)
        {
            foreach (var p in pay)
            {
                var s = p.Slot;
                try
                {
                    var line = $"Bounty #{s.Key} complete! ({s.Name})" + (s.IsMysteryReward ? " The mystery reward is revealed:" : "");
                    log.Info($"[ItemBounty] complete {player.Name} #{s.Key} {PlaceShort(s)} kills={s.Kills} reward={p.Wcid}x{p.Amount}{p.Note} \"{s.Name}\"");
                    BountyManager.PayItemBounty(player, p.Wcid, p.Amount, line);
                    Tell(player, $"Slot #{s.Key} is free for a new bounty ({goingAfter} of {MaxActiveFor(player)} going).");
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] pay {s.Key} \"{s.Name}\" to {player.Name}: {ex}");
                }
            }
        }

        /// <summary>
        /// Pays the owner's done mysteries that were waiting for their reward table, if it has something now. On the
        /// owner's thread. Called when they look at /bounty, so a fixed table pays without another kill.
        /// </summary>
        private static void PayWaitingMysteries(Player owner)
        {
            var slots = LoadSlots(owner);
            var waiting = slots.Values.Where(IsWaitingMystery).ToList();
            if (waiting.Count == 0)
                return;
            var pay = TakeDue(owner, slots, waiting, new HashSet<string>());
            if (pay.Count == 0)
                return;
            var silas = CountCompleted(owner, pay.Count);
            SaveSlots(owner, slots);
            PayOut(owner, pay, slots.Count);
            if (silas)
                SilasCome(owner);
        }

        /// <summary>
        /// Counts <paramref name="completed"/> bounties just paid (each out of its slot) toward the character's ledger growth
        /// quest (QuestCompleted, ItemBounties.Silas.cs) and stores where they stand on the character. TRUE when the
        /// Projection of Silas should come now (SilasCome, after the payout lines): at the first completed bounty, with the
        /// quest for the next slot, and when the quest is done, with the slot. On the player's thread, BEFORE SaveSlots, so the
        /// periodic save keeps the slots and the quest together.
        /// </summary>
        private static bool CountCompleted(Player player, int completed)
        {
            if (player == null || completed <= 0)
                return false;

            var quest = QuestOf(player);
            var progress = player.GetProperty(PropertyInt.ItemBountyGrowthProgress) ?? 0;
            var (newQuest, newProgress, call) = QuestCompleted(quest, ExtraSlots(player), progress, completed, GrowthSteps,
                ServerConfig.item_bounty_max_active.Value);

            StoreQuest(player, newQuest, newProgress);
            if (newQuest != quest)
                log.Info($"[ItemBounty] ledger quest {player.Name}: {quest} -> {newQuest} ({newProgress} counted, {ExtraSlots(player)} extra slot(s))");
            return call;
        }

        // ── /bounty (BountyCommands) ─────────────────────────────────────────

        /// <summary>
        /// The /bounty lines for a character's bounties, sent to <paramref name="viewer"/>: a header with how many are going
        /// out of how many they can have, one line per slot (#1..#cap, and any slot above the cap still holding one), then how
        /// to start and abandon one; one short line when none is going. Runs on the character's thread. When the owner looks,
        /// a done mystery bounty that was waiting for its reward table is paid first, if the table has something now. With
        /// item_bounty_enabled off, only the slots holding a bounty show (nothing counts or pays meanwhile).
        /// </summary>
        public static void ShowSlots(Player viewer, Player owner)
        {
            if (viewer == null || owner == null) return;
            LandblockManager.RunOnThreadFor(owner, ActionType.ItemBounty_Command, () =>
            {
                try
                {
                    var on = ServerConfig.item_bounty_enabled.Value;
                    var own = ReferenceEquals(viewer, owner);
                    // a done mystery waiting for its reward table pays now if the table has something again
                    if (on && own)
                        PayWaitingMysteries(owner);

                    var slots = LoadSlots(owner);
                    if (!on && slots.Count == 0) return;

                    var max = MaxActiveFor(owner);
                    var growth = GrowthLineFor(owner);
                    var whose = own ? "Your" : owner.Name + "'s";
                    if (slots.Count == 0)
                    {
                        Tell(viewer, own
                            ? $"Your bounties: none going (you can have up to {max}). "
                                + (LedgersOn ? "To start one, double-click the bounty and then click your Bounty Ledger." : "Double-click a bounty in your pack to start one.")
                            : $"{whose} bounties: none going.");
                        if (growth != null)
                            Tell(viewer, growth + ".");
                        return;
                    }

                    Tell(viewer, $"{whose} bounties: {slots.Count} of {max} going.");
                    if (growth != null)
                        Tell(viewer, growth + ".");
                    if (!on)
                        Tell(viewer, "Bounties are paused by the admins: nothing counts or pays until they are back on.");
                    foreach (var key in ShownKeys(slots, on ? max : 0))
                    {
                        slots.TryGetValue(key, out var s);
                        Tell(viewer, SlotLine(key, s));
                    }
                    if (own)
                        Tell(viewer, (LedgersOn
                                ? "Your Bounty Ledger shows all of this: double-click it. To start a bounty, double-click it and then click the ledger."
                                : "To start a bounty, double-click it in your pack.")
                            + " To abandon one (forfeits it): /bounty abandon <#>, e.g. /bounty abandon 2.");
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] ShowSlots: {ex}");
                }
            });
        }

        /// <summary>The /bounty data and ItemBountyDisplay format version; bump it when a field is added or moved, or a field's
        /// values change meaning.
        /// v2 (2026-11-10): placeShort and placeName added at the end (region bounties: tier 0, place "VoD").
        /// v3 (2026-11-12, the Bounty Ledger rework): the same 16 fields in the same order; the slot keys are "1".."8" (shown as
        /// #1..#8) instead of R1, R2, B1, B2, and the header lists the slots that exist - #1 up to the character's cap, then
        /// any slot above it still holding a bounty. Still v3 since the ledger grows (2026-12-04): the cap is
        /// item_bounty_max_active (default 4) plus the slots the character's ledger has grown, and the keys go up to "10" -
        /// a reader already takes the slots from the header.</summary>
        public const string DataVersion = "v3";

        /// <summary>
        /// One slot as the tracker reads it: "1|tier|kind|progress|kills|targetName|rewardWcid|amount|icon|overlay|underlay|
        /// bountyName|rewardName|rewardUse|placeShort|placeName", or "4|empty". kind: 1 Sweep, 2 Species; icon / overlay /
        /// underlay: the reward weenie's icon layers (0 = none); tier is 0 for a region bounty, whose place is e.g. "VoD" /
        /// "Valley of Death" ("T15" / "Tier 15" for a tier bounty). '|' and ';' never appear inside a field.
        /// </summary>
        internal static string DisplayEntry(string key, Slot s)
        {
            if (s == null)
                return key + "|empty";

            // a MYSTERY reward has no item yet: no icon ids (the tracker draws its own mark), the words "Mystery reward"
            var weenie = s.IsMysteryReward ? null : ACE.Database.DatabaseManager.World.GetCachedWeenie(s.RewardWcid);
            uint Did(PropertyDataId id) => weenie?.PropertiesDID != null && weenie.PropertiesDID.TryGetValue(id, out var v) ? v : 0;
            string Str(PropertyString id) => weenie?.PropertiesString != null && weenie.PropertiesString.TryGetValue(id, out var v) ? v : "";

            var fields = new[]
            {
                key,
                s.Tier.ToString(CultureInfo.InvariantCulture),
                s.Kind.ToString(CultureInfo.InvariantCulture),
                s.Progress.ToString("0.##", CultureInfo.InvariantCulture),
                s.Kills.ToString(CultureInfo.InvariantCulture),
                s.TargetName,
                s.RewardWcid.ToString(CultureInfo.InvariantCulture),
                s.RewardAmount.ToString(CultureInfo.InvariantCulture),
                Did(PropertyDataId.Icon).ToString(CultureInfo.InvariantCulture),
                Did(PropertyDataId.IconOverlay).ToString(CultureInfo.InvariantCulture),
                Did(PropertyDataId.IconUnderlay).ToString(CultureInfo.InvariantCulture),
                s.Name,
                s.IsMysteryReward ? MysteryRewardText : RoomAssignManager.ItemName(s.RewardWcid),
                s.IsMysteryReward ? "A mystery: revealed when the bounty is done." : Str(PropertyString.Use),
                PlaceShort(s),
                PlaceName(s),
            };
            return string.Join("|", fields.Select(f => (f ?? "").Replace('|', '/').Replace(';', ',').Replace("\r", "").Replace("\n", " ")));
        }

        /// <summary>
        /// The whole ItemBountyDisplay value: "v3|1,2,3,4" (the format version, then the slots that exist under the character's
        /// cap <paramref name="max"/>: ShownKeys), then one DisplayEntry per existing slot, all joined with ';'.
        /// </summary>
        internal static string BuildDisplay(IReadOnlyDictionary<string, Slot> slots, int max)
        {
            var keys = ShownKeys(slots, max);
            var parts = new List<string> { DataVersion + "|" + string.Join(",", keys) };
            foreach (var key in keys)
            {
                slots.TryGetValue(key, out var s);
                parts.Add(DisplayEntry(key, s));
            }
            return string.Join(";", parts);
        }

        /// <summary>
        /// Sends the character's ItemBountyDisplay to their own client when it changed (or always, with
        /// <paramref name="force"/>): a property update, so the client stores it silently - no chat line - and the Bounty
        /// Tracker reads it. Also stored on the character, so the login packet ([SendOnLogin]) carries the latest value.
        /// On the player's thread.
        /// </summary>
        private static void PushDisplay(Player player, IReadOnlyDictionary<string, Slot> slots, bool force)
        {
            var text = BuildDisplay(slots, MaxActiveFor(player));
            if (!force && text == player.GetProperty(PropertyString.ItemBountyDisplay))
                return;

            player.SetProperty(PropertyString.ItemBountyDisplay, text);
            player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyString(player, PropertyString.ItemBountyDisplay, text));
        }

        /// <summary>
        /// /bounty sync: sends the character's ItemBountyDisplay to their client again, with NO chat output - the Bounty
        /// Tracker asks for it when it loads. /bounty itself stays the text view for players without the window.
        /// </summary>
        public static void Sync(Player player)
        {
            if (player == null) return;
            LandblockManager.RunOnThreadFor(player, ActionType.ItemBounty_Command, () =>
            {
                try
                {
                    PushDisplay(player, LoadSlots(player), force: true);
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] Sync: {ex}");
                }
            });
        }

        /// <summary>
        /// /bounty data: the slots as machine-readable lines for the Bounty Tracker UB script, which reads and hides them, so
        /// it never has to scrape the human /bounty text (that mmo_meta_handler also reads). One line per slot that exists
        /// (ShownKeys), then an END line:
        ///   BOUNTYDATA 1|tier|kind|progress|kills|targetName|rewardWcid|amount|icon|overlay|underlay|bountyName|rewardName|rewardUse|placeShort|placeName
        ///   BOUNTYDATA 4|empty
        ///   BOUNTYDATA END|v3|1,2,3,4   (the format version, then the slots that exist)
        /// kind: 1 Sweep, 2 Species. icon / overlay / underlay: the reward weenie's icon layers (0 = none). '|' never appears
        /// inside a field.
        /// </summary>
        public static void SendData(Player player)
        {
            if (player == null) return;
            LandblockManager.RunOnThreadFor(player, ActionType.ItemBounty_Command, () =>
            {
                try
                {
                    var slots = LoadSlots(player);
                    var exist = ShownKeys(slots, MaxActiveFor(player));
                    foreach (var key in exist)
                    {
                        slots.TryGetValue(key, out var s);
                        Tell(player, "BOUNTYDATA " + DisplayEntry(key, s));
                    }
                    Tell(player, $"BOUNTYDATA END|{DataVersion}|{string.Join(",", exist)}");
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] SendData: {ex}");
                }
            });
        }

        /// <summary>
        /// /bounty abandon (or remove, drop) <paramref name="key"/>. The first time it says what would be forfeited and to type
        /// the same command again; the same command again within item_bounty_confirm_seconds abandons it - only while the SAME
        /// bounty is in the slot, so a typo, an old command or a bounty that completed meanwhile never forfeits one. No code,
        /// no second command to learn, and doing nothing cancels. <paramref name="owner"/> is the requester (a player) or
        /// another player (an admin's request). On the owner's thread.
        /// </summary>
        public static void RequestRemove(Player requester, Player owner, string key)
        {
            if (requester == null || owner == null) return;
            LandblockManager.RunOnThreadFor(owner, ActionType.ItemBounty_Command, () =>
            {
                try
                {
                    var own = ReferenceEquals(requester, owner);
                    // logging out: the logout save is running and OnLogout has already cleared pending abandons, so a
                    // new one could reach DoRemove and start a second save on top of it (as the start path refuses)
                    if (owner.IsLoggingOut || !ReferenceEquals(PlayerManager.GetOnlinePlayer(owner.Guid), owner))
                    {
                        Tell(requester, own ? "You are logging out. Nothing was abandoned." : $"{owner.Name} is logging out. Nothing was abandoned.");
                        return;
                    }

                    var slots = LoadSlots(owner);
                    var whose = own ? "" : owner.Name + "'s ";
                    if (!slots.TryGetValue(key, out var s))
                    {
                        Tell(requester, $"{(own ? "Bounty" : whose + "bounty")} #{key} is empty. Nothing to abandon.");
                        return;
                    }

                    // the same abandon typed again in time, for the same bounty: done
                    var now = Time.GetUnixTime();
                    if (_pending.TryGetValue(requester.Guid.Full, out var p) && ReferenceEquals(p.Requester, requester)
                        && ReferenceEquals(p.Target, owner) && p.SlotKey == key && p.Identity == s.Identity && p.ExpiresAt >= now
                        && _pending.TryRemove(new KeyValuePair<uint, Pending>(requester.Guid.Full, p)))
                    {
                        DoRemove(p);
                        return;
                    }

                    // the first time: what it would forfeit, and how to confirm - the same command again
                    foreach (var kv in _pending)
                        if (kv.Value.ExpiresAt < now)
                            _pending.TryRemove(kv);
                    var seconds = ConfirmSeconds;
                    _pending[requester.Guid.Full] = new Pending
                    {
                        Requester = requester, Target = owner, SlotKey = key, Identity = s.Identity, ExpiresAt = now + seconds,
                    };
                    var again = own ? $"/bounty abandon {key}" : $"/bounty abandon {key} {owner.Name}";
                    Tell(requester, $"Abandoning {whose}bounty #{key} forfeits it and its reward: {s.Name} -> {RewardText(s)} ({ProgressText(s)} in {PlaceShort(s)}). "
                        + $"To abandon it, type {again} again within {seconds} seconds. To keep it, do nothing.");
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] RequestRemove: {ex}");
                }
            });
        }

        // ── Confirming an abandon: the same command again ──────────────────

        /// <summary>
        /// One abandon waiting to be typed again (RequestRemove): who typed it, whose bounty it forfeits, which one, and until
        /// when. (#599 asked for /bounty confirm with a 4-digit code here, and before a start outside the bounty's place; an
        /// abandon now asks for the same command again, and a start for a second use on the Bounty Ledger - HandleUse.)
        /// </summary>
        private sealed class Pending
        {
            public Player Requester;      // who typed it (a relog makes a new Player object: an old request no longer matches)
            public Player Target;         // whose bounty it forfeits
            public double ExpiresAt;
            public string SlotKey;
            public string Identity;       // the bounty asked about: a different one in the slot by then is never abandoned
        }

        /// <summary>Requester guid -> their one waiting abandon.</summary>
        private static readonly ConcurrentDictionary<uint, Pending> _pending = new();

        /// <summary>
        /// The confirmation window in seconds (item_bounty_confirm_seconds, held to 10..600): for typing /bounty abandon again,
        /// and for the second use that starts a bounty (on the ledger below its tier or in another region, or without one).
        /// </summary>
        private static int ConfirmSeconds => (int)Math.Clamp(ServerConfig.item_bounty_confirm_seconds.Value, 10, 600);

        /// <summary>
        /// A player leaving (Player.FinalizeLogout): drops their waiting confirmation, any admin request aimed at them, and a
        /// bounty armed for its second use, so no Player object outlives its session in <see cref="_pending"/>
        /// and a start never carries over a relog.
        /// </summary>
        public static void OnLogout(Player player)
        {
            if (player == null) return;
            _armed.TryRemove(player.Guid.Full, out _);
            _ledgerTried.TryRemove(player.Guid.Full, out _);
            _ledgerOpened.TryRemove(player.Guid.Full, out _);
            _pending.TryRemove(player.Guid.Full, out _);
            foreach (var kv in _pending)
                if (ReferenceEquals(kv.Value.Target, player))
                    _pending.TryRemove(kv);
        }

        /// <summary>A confirmed abandon, on the owner's thread: only if the SAME bounty is still in the slot.</summary>
        private static void DoRemove(Pending p)
        {
            var owner = p.Target;
            var slots = LoadSlots(owner);
            if (!slots.TryGetValue(p.SlotKey, out var s) || s.Identity != p.Identity)
            {
                Tell(p.Requester, $"Slot #{p.SlotKey} no longer holds that bounty (it may have completed). Nothing was abandoned.");
                return;
            }

            slots.Remove(p.SlotKey);
            SaveSlots(owner, slots);
            owner.SavePlayerToDatabase();

            var what = $"{s.Name} -> {RewardText(s)} forfeited ({ProgressText(s)}). Slot #{p.SlotKey} is free ({slots.Count} of {MaxActiveFor(owner)} going).";
            if (ReferenceEquals(p.Requester, owner))
            {
                Tell(owner, $"Bounty #{p.SlotKey} abandoned: {what}");
            }
            else
            {
                Tell(p.Requester, $"{owner.Name}'s bounty #{p.SlotKey} abandoned: {what}");
                Tell(owner, $"An admin ({p.Requester.Name}) removed your bounty #{p.SlotKey}: {what}");
                PlayerManager.BroadcastToAuditChannel(p.Requester, $"{p.Requester.Name} removed {owner.Name}'s bounty #{p.SlotKey}: {s.Name} ({ProgressText(s)}).");
            }
            log.Info($"[ItemBounty] abandon {owner.Name} #{p.SlotKey} by {p.Requester.Name} \"{s.Name}\" at {s.Progress.ToString("0.##", CultureInfo.InvariantCulture)}/{s.Kills}");
        }

        // ── Monster drops (owner 2026-11-10) ─────────────────────────────────
        //
        // Like the salvage bags (GearEssences.TryRollDrop): ONE roll per T11+ zone kill against the zone's bounty_odds
        // (1 in N, per rank: regular / leader / boss through the Ranks rows) decides WHETHER a bounty drops. On a hit, the
        // pool of the kill's place (its tier; PoolAt / WeightAt under "Places and pools" below) picks WHICH one by weight:
        // each weenie's own ItemBountyDropWeight in its own tier band by default, which a Zone Control place weight
        // (/zonecontrol bountyweight) replaces there, adds in another tier, or switches off. So Zone Control owns the total
        // flow (one live dial), and each bounty only its share; adding a bounty shares the drops instead of adding more. A
        // bounty weenie with no ItemBountyTier takes the kill's tier when it drops.
        //
        // REGION bounties (ItemBountyRegion) drop the same way in their region below T11, against the region's own odds
        // (BountyConfig.ItemBountyOdds, /zonecontrol regionbounty <key> itemodds N): one roll per kill there, then the
        // region's pool by weight. They never drop in a tier, and tier bounties never drop in a region.

        /// <summary>One droppable bounty weenie. Region: its BountyRegions key (a region bounty), else "" (a tier bounty).</summary>
        internal readonly record struct DropEntry(uint Wcid, int Weight, int MinTier, int MaxTier, bool FixedTier, string Name, string Region = "");

        // ── Places and pools (owner 2026-11-10: a weight PER PLACE - "heavily weighted in tier 16 ... really rare" in 15) ──
        //
        // A place is a tier "t11".."t25" or a bounty region key ("vod", "t10"). Each place has its own POOL: the bounties that
        // can drop there, each with its weight there. A bounty's weenie gives its own weight in its own places (its tier
        // band, its fixed tier or its region); Zone Control (/zonecontrol bountyweight) sets a weight per place, live, and an
        // off switch. A bounty can only ever be put where it can work: a fixed-tier bounty in its tier, a region bounty in
        // its region, a tier bounty in any tier - never a tier bounty in a region or the other way round.

        /// <summary>A tier's place key: 15 -> "t15".</summary>
        internal static string TierPlace(int tier) => "t" + tier.ToString(CultureInfo.InvariantCulture);

        /// <summary>The tier a place names ("t15" -> 15, only 11..25), else false (a region, or not a place).</summary>
        internal static bool TryPlaceTier(string place, out int tier)
        {
            tier = 0;
            return place != null && place.Length == 3 && (place[0] == 't' || place[0] == 'T')
                && int.TryParse(place.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out tier) && tier >= MinTier && tier <= MaxTier;
        }

        /// <summary>Every place, in order: t11..t25, then the bounty regions ("vod", "t10").</summary>
        internal static IReadOnlyList<string> AllPlaces { get; } =
            Enumerable.Range(MinTier, MaxTier - MinTier + 1).Select(TierPlace).Concat(ZoneControlManager.BountyRegions.Select(r => r.Key)).ToList();

        /// <summary>A place as players read it: "T15", "VoD", "T10".</summary>
        internal static string PlaceLabel(string place)
            => TryPlaceTier(place, out var t) ? "T" + t.ToString(CultureInfo.InvariantCulture) : RegionShort(place);

        /// <summary>
        /// Whether a bounty can be in <paramref name="place"/>'s pool at all: a region bounty only in its region; a tier bounty
        /// in any tier, a fixed-tier one only in its own tier.
        /// </summary>
        internal static bool CanDropAt(DropEntry e, string place)
        {
            if (!string.IsNullOrEmpty(e.Region))
                return string.Equals(e.Region, place, StringComparison.OrdinalIgnoreCase);
            return TryPlaceTier(place, out var tier) && (!e.FixedTier || tier == e.MinTier);
        }

        /// <summary>Whether <paramref name="place"/> is one of the bounty's OWN places (where its weenie's weight applies).</summary>
        internal static bool NaturalAt(DropEntry e, string place)
        {
            if (!CanDropAt(e, place)) return false;
            if (!string.IsNullOrEmpty(e.Region)) return true;
            TryPlaceTier(place, out var tier);
            return tier >= e.MinTier && tier <= e.MaxTier;
        }

        /// <summary>
        /// A bounty's weight in <paramref name="place"/>'s pool: 0 when it is off or can't drop there; else the place's
        /// Zone Control weight when one is set (0 = out of that pool); else its own weight in its own places, 0 elsewhere.
        /// <paramref name="set"/> is its Zone Control entry, or null.
        /// </summary>
        internal static int WeightAt(DropEntry e, string place, BountyPlaceWeights set)
        {
            if (set?.Off == true || !CanDropAt(e, place)) return 0;
            if (set?.Places != null && set.Places.TryGetValue(place, out var w)) return Math.Max(0, w);
            return NaturalAt(e, place) ? Math.Max(0, e.Weight) : 0;
        }

        /// <summary>
        /// One place's pool: every bounty with a weight above 0 there, with that weight. <paramref name="sets"/> is Zone
        /// Control's per-place weights (null = the weenies' own weights alone).
        /// </summary>
        internal static List<(DropEntry Entry, int Weight)> PoolAt(IEnumerable<DropEntry> table, string place, IReadOnlyDictionary<uint, BountyPlaceWeights> sets)
        {
            var pool = new List<(DropEntry Entry, int Weight)>();
            if (table == null || string.IsNullOrEmpty(place)) return pool;
            foreach (var e in table)
            {
                BountyPlaceWeights set = null;
                sets?.TryGetValue(e.Wcid, out set);
                var w = WeightAt(e, place, set);
                if (w > 0) pool.Add((e, w));
            }
            return pool;
        }

        /// <summary>The TIER bounties that drop at <paramref name="tier"/> by their weenies' own weights (no Zone Control).</summary>
        internal static List<DropEntry> Eligible(IEnumerable<DropEntry> table, int tier)
            => PoolAt(table, TierPlace(tier), null).Select(p => p.Entry).ToList();

        /// <summary>The REGION bounties that drop in <paramref name="region"/> by their weenies' own weights (no Zone Control).</summary>
        internal static List<DropEntry> EligibleInRegion(IEnumerable<DropEntry> table, string region)
            => PoolAt(table, region, null).Select(p => p.Entry).ToList();

        /// <summary>
        /// Places named by an admin, in <see cref="AllPlaces"/> order: "t15", a run "t11-t15", a comma list "t11,t13,vod", or
        /// a group "tiers" / "regions" / "all" (several tokens may be given). Null with <paramref name="error"/> on anything
        /// else - nothing is ever guessed.
        /// </summary>
        internal static List<string> ParsePlaces(IEnumerable<string> tokens, out string error)
        {
            error = null;
            var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = (tokens ?? Enumerable.Empty<string>()).SelectMany(t => (t ?? "").Split(',')).Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0);
            foreach (var part in parts)
            {
                if (part == "all") { picked.UnionWith(AllPlaces); continue; }
                if (part == "tiers") { picked.UnionWith(AllPlaces.Where(x => TryPlaceTier(x, out _))); continue; }
                if (part == "regions") { picked.UnionWith(AllPlaces.Where(x => !TryPlaceTier(x, out _))); continue; }
                var dash = part.IndexOf('-');
                if (dash > 0)
                {
                    if (!TryPlaceTier(part[..dash], out var lo) || !TryPlaceTier(part[(dash + 1)..], out var hi) || lo > hi)
                    {
                        error = $"'{part}' isn't a tier run: write it low to high, e.g. t11-t15.";
                        return null;
                    }
                    for (var t = lo; t <= hi; t++) picked.Add(TierPlace(t));
                    continue;
                }
                if (TryPlaceTier(part, out _) || ZoneControlManager.FindBountyRegion(part) != null) { picked.Add(part); continue; }
                error = $"'{part}' isn't a place: t11-t25, {string.Join(", ", ZoneControlManager.BountyRegions.Select(r => r.Key))}, a run like t11-t15, or tiers / regions / all.";
                return null;
            }
            if (picked.Count == 0)
            {
                error = "Name the places: e.g. t15, t11-t15, t11,t13,vod, tiers, regions or all.";
                return null;
            }
            return AllPlaces.Where(picked.Contains).ToList();
        }

        /// <summary>Places as one short token, runs joined: [t11, t12, t13, t15, vod] -> "t11-t13,t15,vod" (the editor's form).</summary>
        internal static string PlacesToken(IEnumerable<string> places)
        {
            var order = AllPlaces;
            var idx = (places ?? Enumerable.Empty<string>()).Select(x => IndexOfPlace(order, x)).Where(i => i >= 0).Distinct().OrderBy(i => i).ToList();
            var parts = new List<string>();
            for (var i = 0; i < idx.Count; i++)
            {
                var j = i;
                while (j + 1 < idx.Count && idx[j + 1] == idx[j] + 1 && TryPlaceTier(order[idx[j + 1]], out _) && TryPlaceTier(order[idx[i]], out _)) j++;
                parts.Add(j > i ? order[idx[i]] + "-" + order[idx[j]] : order[idx[i]]);
                i = j;
            }
            return string.Join(",", parts);
        }

        /// <summary>The index of a place in <paramref name="order"/> (case-insensitive), or -1.</summary>
        private static int IndexOfPlace(IReadOnlyList<string> order, string place)
        {
            for (var i = 0; i < order.Count; i++)
                if (string.Equals(order[i], place, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>The index <paramref name="u"/> in [0, 1) lands on when each entry has a slice its weight wide.</summary>
        internal static int WeightedPick(IReadOnlyList<int> weights, double u)
        {
            long total = weights.Sum(w => (long)Math.Max(0, w));
            if (total <= 0) return -1;
            var roll = Math.Clamp(u, 0, 0.999999999) * total;
            for (var i = 0; i < weights.Count; i++)
            {
                roll -= Math.Max(0, weights[i]);
                if (roll < 0) return i;
            }
            for (var i = weights.Count - 1; i >= 0; i--)   // floating-point tail: never a zero-weight entry
                if (weights[i] > 0) return i;
            return -1;
        }

        /// <summary>
        /// A droppable bounty weenie's entry - with the WEENIE's own drop weight (Zone Control's per-place weights are applied
        /// at each roll, PoolAt) - or null when it can't drop: broken terms, or no weight of its own unless
        /// <paramref name="overridden"/> (Zone Control gives it a weight somewhere).
        /// </summary>
        internal static DropEntry? EntryFor(ACE.Entity.Models.Weenie w, bool overridden = false) => EntryFor(w, overridden, out _);

        /// <summary>
        /// <see cref="EntryFor(ACE.Entity.Models.Weenie, bool)"/>, and when it can't drop, why (<paramref name="problem"/>, plain
        /// ASCII: the portal's bounty health check and the log show it). The one place the drop rules live.
        /// </summary>
        internal static DropEntry? EntryFor(ACE.Entity.Models.Weenie w, bool overridden, out string problem)
        {
            problem = null;
            if (w?.PropertiesInt == null) { problem = "not in the world database"; return null; }
            int Int(PropertyInt p, int dflt) => w.PropertiesInt.TryGetValue(p, out var v) ? v : dflt;

            var weight = Math.Max(0, Int(PropertyInt.ItemBountyDropWeight, 0));
            if (weight <= 0 && !overridden) { problem = "no drop weight"; return null; }
            // a reward: one fixed item, or a mystery naming its Zone Control reward table
            string table = null;
            w.PropertiesString?.TryGetValue(PropertyString.ItemBountyRewardTable, out table);
            var mysteryReward = (Int(PropertyInt.ItemBountyMystery, 0) & MysteryReward) != 0;
            if (mysteryReward && !ZoneControlManager.IsValidRewardTableName((table ?? "").Trim().ToLowerInvariant()))
            {
                problem = string.IsNullOrWhiteSpace(table) ? "a mystery reward that names no reward list (ItemBountyRewardTable)" : $"a mystery reward whose list name '{table}' isn't a valid name";
                return null;
            }
            if (!mysteryReward && Int(PropertyInt.ItemBountyRewardWcid, 0) <= 0) { problem = "no reward item (ItemBountyRewardWcid)"; return null; }
            // the same terms TermsOf asks of a made item, so a bounty nobody could apply never drops
            var kills = Int(PropertyInt.ItemBountyKills, 0);
            if (kills <= 0 && Int(PropertyInt.ItemBountyKillsMin, 0) <= 0 && Int(PropertyInt.ItemBountyKillsMax, 0) <= 0)
            {
                problem = "no kill count (ItemBountyKills, or a KillsMin / KillsMax range)";
                return null;
            }
            if (kills > BountyManager.MaxKills) { problem = $"asks {kills:N0} kills, over the most a bounty can ask ({BountyManager.MaxKills:N0})"; return null; }
            var kind = Int(PropertyInt.ItemBountyKind, KindSweep);
            if (kind != KindSweep && kind != KindSpecies) { problem = $"unknown kind {kind} (ItemBountyKind: 1 = any kill, 2 = one species)"; return null; }
            if (kind == KindSpecies && Int(PropertyInt.ItemBountyTarget, 0) <= 0) { problem = "a one-species bounty with no creature type (ItemBountyTarget)"; return null; }
            if (kind == KindSpecies && !IsHuntableSpecies(Int(PropertyInt.ItemBountyTarget, 0)))
            { problem = $"a one-species bounty on creature type {Int(PropertyInt.ItemBountyTarget, 0)}, a targeting value no creature has (ItemBountyTarget)"; return null; }

            string name = null;
            w.PropertiesString?.TryGetValue(PropertyString.Name, out name);
            name ??= "WCID " + w.WeenieClassId;

            // a region bounty: drops in its region only (an unknown region key can't drop anywhere)
            string region = null;
            w.PropertiesString?.TryGetValue(PropertyString.ItemBountyRegion, out region);
            region = (region ?? "").Trim().ToLowerInvariant();
            if (region.Length > 0)
            {
                if (ZoneControlManager.FindBountyRegion(region) != null)
                    return new DropEntry(w.WeenieClassId, weight, 0, 0, true, name, region);
                problem = $"region '{region}' isn't a bounty region ({string.Join(", ", ZoneControlManager.BountyRegions.Select(r => r.Key))})";
                return null;
            }

            var tier = Int(PropertyInt.ItemBountyTier, 0);
            var fixedTier = tier >= MinTier && tier <= MaxTier;
            var min = fixedTier ? tier : Math.Clamp(Int(PropertyInt.ItemBountyDropTierMin, MinTier), MinTier, MaxTier);
            var max = fixedTier ? tier : Math.Clamp(Int(PropertyInt.ItemBountyDropTierMax, MaxTier), min, MaxTier);
            return new DropEntry(w.WeenieClassId, weight, min, max, fixedTier, name);
        }

        /// <summary>The drop table as last read and when that read FINISHED, published together so a reader never pairs one read's
        /// rows with another's time (review 2026-11-19).</summary>
        private sealed class DropTableSnapshot
        {
            public List<DropEntry> Table { get; init; } = new();
            /// <summary>Unix seconds; NegativeInfinity = never read yet.</summary>
            public double ReadAt { get; init; } = double.NegativeInfinity;
        }
        private static volatile DropTableSnapshot _dropSnapshot = new();
        private static double _dropTableBuiltAt = double.NegativeInfinity;
        private static int _dropTableBuilding;
        private const double DropTableRefreshSeconds = 300;

        /// <summary>
        /// Rebuilds the drop table on the next roll (in the background) - after a Zone Control weight change, so a bounty
        /// that only Zone Control gives a weight joins it.
        /// </summary>
        public static void InvalidateDropTable() => _dropTableBuiltAt = double.NegativeInfinity;

        /// <summary>One background read: its number and its task (true = read and published; false = it failed, the last good table
        /// stays). Published as one object, so "Re-read now" never sees a new number with the old task (review 2026-11-19).</summary>
        private sealed class DropTableRead
        {
            public long Id { get; init; }
            public System.Threading.Tasks.Task<bool> Task { get; init; } = System.Threading.Tasks.Task.FromResult(true);
        }
        /// <summary>The background read in flight or last finished (/bounty droptable waits for it).</summary>
        private static volatile DropTableRead _dropTableBuild = new();
        private static long _dropTableBuildsStarted;

        /// <summary>
        /// The droppable bounties: every world weenie with an ItemBountyDropWeight, and every one Zone Control gives a weight,
        /// read off the DB in the BACKGROUND - never on a landblock or the world thread - at server start (WarmDropTable),
        /// then every 5 minutes, and after a Zone Control weight change. A roll always uses the table as last read.
        /// </summary>
        internal static List<DropEntry> DropTable()
        {
            var now = Time.GetUnixTime();
            if (now - _dropTableBuiltAt > DropTableRefreshSeconds && Interlocked.Exchange(ref _dropTableBuilding, 1) == 0)
            {
                _dropTableBuiltAt = now;
                _dropTableBuild = new DropTableRead { Id = Interlocked.Increment(ref _dropTableBuildsStarted), Task = System.Threading.Tasks.Task.Run(BuildDropTable) };
            }
            return _dropSnapshot.Table;
        }

        /// <summary>
        /// Starts the first read of the drop table (server start, once the world database is up), so the first kill whose
        /// bounty roll hits after a restart already has the table.
        /// </summary>
        public static void WarmDropTable()
        {
            InvalidateDropTable();
            DropTable();
        }

        /// <summary>One read of the droppable bounties (a background task): the DB's weighted weenies plus Zone Control's.</summary>
        private static bool BuildDropTable()
        {
            try
            {
                List<uint> ids;
                using (var ctx = new ACE.Database.Models.World.WorldDbContext())
                    ids = ctx.WeeniePropertiesInt.Where(p => p.Type == (ushort)PropertyInt.ItemBountyDropWeight && p.Value > 0).Select(p => p.ObjectId).Distinct().ToList();
                // plus every bounty Zone Control gives a weight (/zonecontrol bountyweight), even one with none of its own
                var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
                static bool Gives(BountyPlaceWeights set) => set?.Places != null && set.Places.Values.Any(w => w > 0);
                var list = new List<DropEntry>();
                foreach (var id in ids.Union(sets.Where(kv => Gives(kv.Value)).Select(kv => kv.Key)))
                {
                    var entry = EntryFor(ACE.Database.DatabaseManager.World.GetCachedWeenie(id), sets.TryGetValue(id, out var set) && Gives(set), out var problem);
                    if (entry.HasValue) list.Add(entry.Value);
                    else log.Warn($"[ItemBounty] drop table: weenie {id} has a drop weight but can't drop ({problem}) - skipped");
                }
                _dropSnapshot = new DropTableSnapshot { Table = list, ReadAt = Time.GetUnixTime() };
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] drop table: {ex}");
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref _dropTableBuilding, 0);
            }
        }

        /// <summary>
        /// A bounty whose weenie has no tier takes <paramref name="tier"/> (the kill's, or an admin's /bounty make), and its
        /// description is rewritten with the full terms.
        /// </summary>
        internal static void StampTier(WorldObject item, int tier)
        {
            item.SetProperty(PropertyInt.ItemBountyTier, tier);
            var terms = TermsOf(item);
            if (terms != null)
                item.SetProperty(PropertyString.LongDesc, Describe(terms));
        }

        /// <summary>
        /// The kill's bounty roll (Creature_Death, next to the salvage bag roll): null, or a new bounty item for the corpse.
        /// <paramref name="zoneLoot"/> is the kill's rank-resolved zone profile (bounty_odds per rank).
        /// </summary>
        public static WorldObject TryRollDrop(ZoneScaling.EvaluatedProfile zoneLoot, Creature killed, string killerName)
        {
            if (!ServerConfig.item_bounty_enabled.Value || zoneLoot == null)
                return null;

            var denom = ZoneStatResolver.OddsToInt(zoneLoot.Get(ZoneScaling.ZoneStat.BountyOdds, 0.0));   // 0 = unset: never
            // the region roll's and the kill credit's gate too: a kill that pays no XP or luminance drops no bounty
            if (denom < 1 || !RollBountyDrop(denom, TierRewardScale.KillTier(killed)) || !BountyManager.PaysBounty(killed))
                return null;

            var tier = TierRewardScale.KillTier(killed);
            if (tier == 0)
                return null;

            var pool = PoolAt(DropTable(), TierPlace(tier), ZoneControlManager.BountyPlaceWeightSnapshot());
            var at = WeightedPick(pool.Select(c => c.Weight).ToList(), NextUnit());
            if (at < 0)
                return null;

            var (pick, pickWeight) = pool[at];
            var item = Factories.WorldObjectFactory.CreateNewWorldObject(pick.Wcid);   // the kill count rolls here (OnNewItem)
            if (item == null)
            {
                log.Warn($"[ItemBounty] drop: rolled wcid {pick.Wcid} but it has no weenie");
                return null;
            }
            if (!pick.FixedTier)
                StampTier(item, tier);

            log.Info($"[ItemBounty] drop {killerName ?? "(unknown)"} killed {killed?.Name} ({killed?.WeenieClassId}) T{tier} -> {item.Name} ({pick.Wcid}) "
                + $"kills={item.GetProperty(PropertyInt.ItemBountyKills)?.ToString(CultureInfo.InvariantCulture) ?? "mystery"} odds 1 in {denom}, weight {pickWeight} of {pool.Sum(c => (long)c.Weight)}");
            return item;
        }

        /// <summary>
        /// A REGION kill's bounty roll (Creature_Death, after the treasure, for every corpse): null unless the kill is in a
        /// bounty region below T11 (Valley of Death, Thaelaryn Island), pays a bounty (XP, not a critter), and hits the
        /// region's ItemBountyOdds; then one of the region's bounty weenies, by drop weight.
        /// </summary>
        /// <summary>The 1 in <paramref name="denom"/> drop roll; a live Bounty Hunt Week (bonus engine) multiplies the chance.</summary>
        private static bool RollBountyDrop(int denom, int tier)
        {
            var mult = Bonuses.BonusEngine.Mult(Bonuses.BonusReward.BountyDrops, tier);
            if (!(mult > 1.0))
                return ThreadSafeRandom.Next(1, denom) == 1;
            return ThreadSafeRandom.Next(0.0f, 1.0f) < Math.Min(1.0, mult / denom);
        }

        public static WorldObject TryRollRegionDrop(Creature killed, string killerName)
        {
            if (!ServerConfig.item_bounty_enabled.Value || killed == null || killed is Player)
                return null;

            var region = ZoneControlManager.BountyRegionAt(killed);
            if (region == null)
                return null;
            var denom = ZoneControlManager.RegionItemBountyOdds(region);   // 0 = none drop there
            if (denom < 1 || !BountyManager.PaysBounty(killed) || ThreadSafeRandom.Next(1, denom) != 1)
                return null;

            var pool = PoolAt(DropTable(), region, ZoneControlManager.BountyPlaceWeightSnapshot());
            var at = WeightedPick(pool.Select(c => c.Weight).ToList(), NextUnit());
            if (at < 0)
                return null;

            var (pick, pickWeight) = pool[at];
            var item = Factories.WorldObjectFactory.CreateNewWorldObject(pick.Wcid);   // the kill count rolls here (OnNewItem)
            if (item == null)
            {
                log.Warn($"[ItemBounty] drop: rolled wcid {pick.Wcid} but it has no weenie");
                return null;
            }

            log.Info($"[ItemBounty] drop {killerName ?? "(unknown)"} killed {killed.Name} ({killed.WeenieClassId}) in {RegionShort(region)} -> {item.Name} ({pick.Wcid}) "
                + $"kills={item.GetProperty(PropertyInt.ItemBountyKills)?.ToString(CultureInfo.InvariantCulture) ?? "mystery"} odds 1 in {denom}, weight {pickWeight} of {pool.Sum(c => (long)c.Weight)}");
            return item;
        }

        /// <summary>
        /// /bounty droptable (Developer): re-reads the droppable bounties in the background (the DB read never runs on the
        /// world thread), then - on the viewer's thread - lists each tier's and region's shares with the weights as they are
        /// now, and the Zone Control weight overrides in force.
        /// </summary>
        public static void ShowDropTable(Player viewer)
        {
            if (viewer == null) return;
            InvalidateDropTable();
            DropTable();
            var build = _dropTableBuild.Task;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try { await build.WaitAsync(TimeSpan.FromSeconds(30)); }
                catch (Exception ex) { log.Warn($"[ItemBounty] /bounty droptable: the read didn't finish ({ex.Message}); showing the table as last read"); }
                LandblockManager.RunOnThreadFor(viewer, ActionType.ItemBounty_Command, () => ShowDropTableNow(viewer));
            });
        }

        /// <summary>The /bounty droptable lines from the table as last read (see <see cref="ShowDropTable"/>).</summary>
        private static void ShowDropTableNow(Player viewer)
        {
            var table = DropTable();
            var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
            var pools = AllPlaces.Select(place => (Place: place, Pool: PoolAt(table, place, sets))).Where(x => x.Pool.Count > 0).ToList();
            if (pools.Count == 0)
            {
                Tell(viewer, "No bounty drops anywhere: none has a drop weight (its weenie's ItemBountyDropWeight, or /zonecontrol bountyweight <wcid> <weight> <places>).");
                return;
            }
            if (sets.Count > 0)
                Tell(viewer, $"Zone Control sets drop weights for {sets.Count} bount{(sets.Count == 1 ? "y" : "ies")}: /zonecontrol bountyweight list shows them.");

            Tell(viewer, "When a kill's bounty roll hits, each bounty's share of that place's pool (/zonecontrol bountypool <place> for one pool):");
            foreach (var (place, pool) in pools)
            {
                var total = (double)pool.Sum(x => (long)x.Weight);
                var shares = string.Join(", ", pool.OrderByDescending(x => x.Weight).Select(x => $"{x.Entry.Name} {100 * x.Weight / total:0.#}%"));
                if (TryPlaceTier(place, out _))
                {
                    Tell(viewer, $"{PlaceLabel(place)}: {shares}");
                    continue;
                }
                // the regions below T11: their own odds (regionbounty <key> itemodds N)
                var odds = ZoneControlManager.RegionItemBountyOdds(place);
                Tell(viewer, $"{RegionName(place)} ({(odds > 0 ? $"1 in {odds:N0} kills" : $"none drop: /zonecontrol regionbounty {place} itemodds N")}): {shares}");
            }
        }

        // -- Health (the portal's Bounty Items > Setup check) --

        /// <summary>One bounty weenie in the world database, as the portal's health check reads it.</summary>
        public sealed class WeenieHealth
        {
            public uint Wcid { get; init; }
            public string Name { get; init; }
            /// <summary>In the drop table as last read, with a share above 0 somewhere.</summary>
            public bool Drops { get; init; }
            public int OwnWeight { get; init; }
            public bool ZoneControlWeight { get; init; }
            public bool Off { get; init; }
            /// <summary>Why it can't be applied or drop (broken terms on the weenie); null = its terms are complete.</summary>
            public string Problem { get; init; }
            /// <summary>Place keys it drops at now, else the ones it would count in ("t15", "vod"); empty when broken.</summary>
            public List<string> Places { get; init; } = new();
            /// <summary>Every place Zone Control may give it a share at (a fixed tier, its region, else any tier); empty when broken.</summary>
            public List<string> CanDropAt { get; init; } = new();
            public bool MysteryReward { get; init; }
            public string RewardList { get; init; }
            public uint RewardWcid { get; init; }
            public string RewardName { get; init; }
            public int RewardAmount { get; init; }
            /// <summary>Of Places, the ones where its reward can't be paid as things stand (all of them for a bad fixed reward).</summary>
            public List<string> UnpaidPlaces { get; init; } = new();
            // the catalog (Bounty items tab): the weenie's terms as stored, and the task as one sentence (CatalogTask)
            public int Kind { get; init; }
            public string TargetName { get; init; }
            public int Kills { get; init; }
            public int KillsMin { get; init; }
            public int KillsMax { get; init; }
            public bool HiddenKills { get; init; }
            /// <summary>The kill count set on the portal Bounties page for new items (0 = none: the weenie's own).</summary>
            public int KillsSetMin { get; init; }
            public int KillsSetMax { get; init; }
            public string Region { get; init; }
            /// <summary>ItemBountyTier when it is a fixed tier (11-25), else 0: the bounty takes the tier it drops in.</summary>
            public int FixedTier { get; init; }
            public string Task { get; init; }
        }

        /// <summary>What the health check found: every bounty weenie, and the drop table's state.</summary>
        public sealed class HealthReport
        {
            public List<WeenieHealth> Weenies { get; init; } = new();
            public int DropTableCount { get; init; }
            /// <summary>Seconds since the drop table was last read; null = not read yet since the server started.</summary>
            public double? DropTableAgeSeconds { get; init; }
            public bool Reading { get; init; }
            public int RefreshSeconds { get; init; } = (int)DropTableRefreshSeconds;
        }

        /// <summary>
        /// Every world weenie carrying any bounty property (ints 57700-57711, the region or reward-table string), read off the
        /// DB. Never on a landblock or the world thread: the portal calls it from a web request.
        /// </summary>
        private static List<uint> BountyWeenieIdsFromDb()
        {
            const ushort lo = (ushort)PropertyInt.ItemBountyTier, hi = (ushort)PropertyInt.ItemBountyMystery;
            const ushort region = (ushort)PropertyString.ItemBountyRegion, table = (ushort)PropertyString.ItemBountyRewardTable;
            using var ctx = new ACE.Database.Models.World.WorldDbContext();
            var ints = ctx.WeeniePropertiesInt.Where(p => p.Type >= lo && p.Type <= hi).Select(p => p.ObjectId).Distinct().ToList();
            var strings = ctx.WeeniePropertiesString.Where(p => p.Type == region || p.Type == table).Select(p => p.ObjectId).Distinct().ToList();
            return ints.Union(strings).OrderBy(x => x).ToList();
        }

        /// <summary>
        /// The catalog's "what the player must do" for a bounty WEENIE, one plain-ASCII sentence: what to kill, how many (a
        /// fixed count, the range each new item rolls from, or a hidden count and its band) and where. The same words as
        /// <see cref="Describe"/> where they overlap; kept beside the weenie's own rules so the portal can't drift from them.
        /// </summary>
        internal static string CatalogTask(int kind, string targetName, int kills, int killsMin, int killsMax, bool hiddenKills, string region, int fixedTier)
        {
            static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
            var what = kind == KindSpecies ? (string.IsNullOrWhiteSpace(targetName) ? "creatures of one type" : targetName.Trim()) : "creatures";
            region = (region ?? "").Trim().ToLowerInvariant();
            var place = region.Length > 0 ? RegionName(region)
                : fixedTier >= MinTier && fixedTier <= MaxTier ? TierOrHigher($"Tier {fixedTier}", fixedTier)
                : TierOrHigher("the tier it dropped in", 0);

            int lo = killsMin > 0 ? killsMin : killsMax, hi = killsMax > 0 ? killsMax : killsMin;
            if (lo > hi) (lo, hi) = (hi, lo);
            // held to the cap exactly as RollKills holds a new item's roll, so the catalog never shows a count no player gets
            if (lo > 0)
            {
                lo = Math.Clamp(lo, 1, BountyManager.MaxKills);
                hi = Math.Clamp(hi, lo, BountyManager.MaxKills);
            }
            var range = lo > 0 ? (lo == hi ? N(lo) : $"{N(lo)}-{N(hi)}") : null;

            if (hiddenKills)
                return $"Kill a hidden number of {what} in {place} ({range ?? (kills > 0 ? N(kills) : "no count set")}, revealed when the bounty is started).";
            if (range != null)
                return lo == hi ? $"Kill {range} {what} in {place}." : $"Kill {range} {what} in {place} (each new item rolls its own count).";
            return kills > 0 ? $"Kill {N(kills)} {what} in {place}." : $"Kill {what} in {place} (no kill count set).";
        }

        /// <summary>
        /// The health check: each bounty weenie's terms (the drop rules' own reasons, EntryFor), where it drops or counts,
        /// and where its reward can't be paid now. Reads the weenies as the server has them cached - the same copy the drop
        /// table and new items use.
        /// </summary>
        public static HealthReport Health()
        {
            DropTable();   // starts a read when the table is due one
            var snapshot = _dropSnapshot;   // rows, count and age all from this one read
            var table = snapshot.Table;
            var byWcid = table.GroupBy(e => e.Wcid).ToDictionary(g => g.Key, g => g.First());
            var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
            var ids = BountyWeenieIdsFromDb().Union(sets.Keys).Distinct().OrderBy(x => x);
            var list = new List<WeenieHealth>();
            foreach (var id in ids)
            {
                var w = ACE.Database.DatabaseManager.World.GetCachedWeenie(id);
                sets.TryGetValue(id, out var set);
                var entry = EntryFor(w, true, out var problem);
                int Int(PropertyInt p) => w?.PropertiesInt != null && w.PropertiesInt.TryGetValue(p, out var v) ? v : 0;
                string Str(PropertyString p) => w?.PropertiesString != null && w.PropertiesString.TryGetValue(p, out var v) ? v : null;

                var dropPlaces = byWcid.TryGetValue(id, out var inTable) ? AllPlaces.Where(pl => WeightAt(inTable, pl, set) > 0).ToList() : new List<string>();
                var places = dropPlaces.Count > 0 ? dropPlaces
                    : entry.HasValue ? AllPlaces.Where(pl => NaturalAt(entry.Value, pl)).ToList() : new List<string>();

                var mystery = (Int(PropertyInt.ItemBountyMystery) & MysteryReward) != 0;
                var listName = (Str(PropertyString.ItemBountyRewardTable) ?? "").Trim().ToLowerInvariant();
                var rewardWcid = (uint)Math.Max(0, Int(PropertyInt.ItemBountyRewardWcid));
                var unpaid = problem != null ? new List<string>()
                    : mystery ? places.Where(pl => MysteryOptionsAt(listName, pl, out _).Count == 0).ToList()
                    : BountyManager.IsGivableItem(rewardWcid) ? new List<string>() : places.ToList();
                var amount = Int(PropertyInt.ItemBountyRewardAmount);
                var kind = Int(PropertyInt.ItemBountyKind) is var k && k != 0 ? k : KindSweep;
                var target = Int(PropertyInt.ItemBountyTarget);
                var targetName = kind == KindSpecies && target > 0
                    ? (Str(PropertyString.ItemBountyTargetName) ?? ACE.Server.Entity.GearEssences.SpeciesName((CreatureType)target))
                    : null;
                var hiddenKills = (Int(PropertyInt.ItemBountyMystery) & MysteryKills) != 0;
                var region = (Str(PropertyString.ItemBountyRegion) ?? "").Trim().ToLowerInvariant();
                var tierProp = Int(PropertyInt.ItemBountyTier);
                var fixedTier = region.Length == 0 && tierProp >= MinTier && tierProp <= MaxTier ? tierProp : 0;
                var killSet = ZoneControlManager.BountyKillsFor(id);

                list.Add(new WeenieHealth
                {
                    Wcid = id,
                    Name = w == null ? "WCID " + id : RoomAssignManager.ItemName(id),
                    Drops = dropPlaces.Count > 0,
                    OwnWeight = Math.Max(0, Int(PropertyInt.ItemBountyDropWeight)),
                    ZoneControlWeight = set?.Places?.Count > 0,
                    Off = set?.Off ?? false,
                    Problem = problem,
                    Places = places,
                    CanDropAt = entry.HasValue ? AllPlaces.Where(pl => CanDropAt(entry.Value, pl)).ToList() : new List<string>(),
                    MysteryReward = mystery,
                    RewardList = mystery ? listName : null,
                    RewardWcid = mystery ? 0 : rewardWcid,
                    RewardName = mystery || rewardWcid == 0 ? null : RoomAssignManager.ItemName(rewardWcid),
                    RewardAmount = Math.Clamp(amount > 0 ? amount : 1, 1, BountyManager.MaxAmount),
                    UnpaidPlaces = unpaid,
                    Kind = kind,
                    TargetName = targetName,
                    Kills = Math.Max(0, Int(PropertyInt.ItemBountyKills)),
                    KillsMin = Math.Max(0, Int(PropertyInt.ItemBountyKillsMin)),
                    KillsMax = Math.Max(0, Int(PropertyInt.ItemBountyKillsMax)),
                    HiddenKills = hiddenKills,
                    KillsSetMin = killSet?.Min ?? 0,
                    KillsSetMax = killSet?.Max ?? 0,
                    Region = region.Length > 0 ? region : null,
                    FixedTier = fixedTier,
                    // the task new items get: the portal's kill count when one is set, else the weenie's own
                    Task = w == null ? null : killSet != null
                        ? CatalogTask(kind, targetName, killSet.Min, killSet.Min, killSet.Max, hiddenKills, region, fixedTier)
                        : CatalogTask(kind, targetName, Int(PropertyInt.ItemBountyKills), Int(PropertyInt.ItemBountyKillsMin),
                            Int(PropertyInt.ItemBountyKillsMax), hiddenKills, region, fixedTier),
                });
            }
            var readAt = snapshot.ReadAt;
            return new HealthReport
            {
                Weenies = list,
                DropTableCount = table.Count,
                DropTableAgeSeconds = double.IsNegativeInfinity(readAt) ? null : Math.Max(0, Time.GetUnixTime() - readAt),
                Reading = Volatile.Read(ref _dropTableBuilding) == 1,
            };
        }

        /// <summary>How "Re-read now" went.</summary>
        public enum RefreshOutcome
        {
            /// <summary>A fresh read finished and the table is the new one.</summary>
            Done,
            /// <summary>The read failed (see the server log); the last good table stays in use.</summary>
            Failed,
            /// <summary>Still running after 30 s; the last finished read is in use until it ends.</summary>
            Running,
        }

        /// <summary>
        /// "Re-read now": drops the cached copy of every bounty weenie (so a weenie edited in the DB is read fresh) and reads the
        /// drop table again, waiting up to 30 seconds for each read.
        /// </summary>
        public static RefreshOutcome RefreshNow()
        {
            var wait = TimeSpan.FromSeconds(30);
            foreach (var id in BountyWeenieIdsFromDb().Union(ZoneControlManager.BountyPlaceWeightSnapshot().Keys))
                ACE.Database.DatabaseManager.World.ClearCachedWeenie(id);
            // and the Bounty Ledger's weenie, so a ledger SQL imported after a lookup missed is seen without @clearcache
            if (LedgerWcid != 0)
                ACE.Database.DatabaseManager.World.ClearCachedWeenie(LedgerWcid);

            // A read already running may have taken its weenies before the clear above: let it finish, then start a NEW read, which
            // can only see fresh copies. Success means that new read finished (review 2026-11-19: waiting on the running read alone
            // reported "re-read" while the table still held the old terms).
            var earlier = _dropTableBuild;
            try { earlier.Task.Wait(wait); } catch (Exception) { /* a failed read was logged; read again below */ }
            InvalidateDropTable();
            DropTable();
            // the read and its task are published together, so a newer id here is a read that started after the clear
            var fresh = _dropTableBuild;
            if (fresh.Id == earlier.Id)
                return RefreshOutcome.Running;   // the earlier read is still running (not done in 30 s), so no fresh read could start
            try
            {
                if (!fresh.Task.Wait(wait))
                    return RefreshOutcome.Running;
                return fresh.Task.Result ? RefreshOutcome.Done : RefreshOutcome.Failed;
            }
            catch (Exception ex)
            {
                log.Warn($"[ItemBounty] refresh: the read failed ({ex.Message})");
                return RefreshOutcome.Failed;
            }
        }

        // ── /zonecontrol bountyweight and bountypool (ZoneControlCommands) ─────

        /// <summary>One /zonecontrol bountyweight change: the reply lines, the audit line (null = nothing changed), or the refusal.</summary>
        public sealed class WeightEditResult
        {
            /// <summary>What to tell the admin, in order (the new state, its bw line, then the undo lines).</summary>
            public List<string> Lines { get; } = new();

            /// <summary>The audit-channel line, old -> new; null when nothing changed or the change was refused.</summary>
            public string Audit { get; set; }

            /// <summary>Why nothing was changed (bad input, a place it can't drop at); null when the change was made.</summary>
            public string Error { get; set; }
        }

        /// <summary>A bounty weenie's own ItemBountyDropWeight (world cache), 0 when it has none or doesn't exist.</summary>
        private static int OwnWeight(uint wcid)
        {
            var w = ACE.Database.DatabaseManager.World.GetCachedWeenie(wcid);
            return w?.PropertiesInt != null && w.PropertiesInt.TryGetValue(PropertyInt.ItemBountyDropWeight, out var v) ? Math.Max(0, v) : 0;
        }

        /// <summary>
        /// "bw 99985001 own=10 off=no t15=1 t16=1000 # Bounty of Rebirth": one bounty's live state as the Bounty Editor loads
        /// it (Drop pools tab, "Load live state"). Places in <see cref="AllPlaces"/> order; only the ones Zone Control sets.
        /// </summary>
        internal static string BwLine(uint wcid, int own, BountyPlaceWeights set, string name)
        {
            var sb = new StringBuilder();
            sb.Append("bw ").Append(wcid.ToString(CultureInfo.InvariantCulture))
              .Append(" own=").Append(Math.Max(0, own).ToString(CultureInfo.InvariantCulture))
              .Append(" off=").Append(set?.Off == true ? "yes" : "no");
            if (set?.Places != null)
                foreach (var place in AllPlaces)
                    if (set.Places.TryGetValue(place, out var w))
                        sb.Append(' ').Append(place).Append('=').Append(w.ToString(CultureInfo.InvariantCulture));
            return sb.Append(" # ").Append(Clean(name)).ToString();
        }

        /// <summary>A bounty's Zone Control state in words, for the audit line: "off, t15=1, t16=1000" / "its own weights".</summary>
        internal static string WeightsText(BountyPlaceWeights set)
        {
            var parts = new List<string>();
            if (set?.Off == true) parts.Add("OFF");
            if (set?.Places != null)
                parts.AddRange(AllPlaces.Where(set.Places.ContainsKey).Select(x => x + "=" + set.Places[x].ToString(CultureInfo.InvariantCulture)));
            return parts.Count == 0 ? "its own weights" : string.Join(", ", parts);
        }

        /// <summary>
        /// The commands that put a bounty's weights back from <paramref name="after"/> to <paramref name="before"/>: the off
        /// switch, then one absolute line per value ("clear" where no weight was set), places joined the editor's way.
        /// </summary>
        internal static List<string> UndoLines(uint wcid, BountyPlaceWeights before, BountyPlaceWeights after)
        {
            var lines = new List<string>();
            var id = wcid.ToString(CultureInfo.InvariantCulture);
            if ((before?.Off == true) != (after?.Off == true))
                lines.Add($"/zonecontrol bountyweight {id} {(before?.Off == true ? "off" : "on")}");
            var byValue = new Dictionary<string, List<string>>();
            var order = new List<string>();
            foreach (var place in AllPlaces)
            {
                int? b = before?.Places != null && before.Places.TryGetValue(place, out var bv) ? bv : null;
                int? a = after?.Places != null && after.Places.TryGetValue(place, out var av) ? av : null;
                if (b == a) continue;
                var key = b.HasValue ? b.Value.ToString(CultureInfo.InvariantCulture) : "clear";
                if (!byValue.TryGetValue(key, out var list)) { byValue[key] = list = new List<string>(); order.Add(key); }
                list.Add(place);
            }
            foreach (var key in order)
                lines.Add($"/zonecontrol bountyweight {id} {key} {PlacesToken(byValue[key])}");
            return lines;
        }

        /// <summary>Where a bounty can drop at all, in words (the reason a place is refused).</summary>
        private static string WhereItCanDrop(DropEntry e)
        {
            if (!string.IsNullOrEmpty(e.Region))
                return $"a {RegionName(e.Region)} bounty only drops in {e.Region}";
            if (e.FixedTier)
                return $"it always has Tier {e.MinTier.ToString(CultureInfo.InvariantCulture)}, so it only drops in {TierPlace(e.MinTier)}";
            return "a tier bounty drops in tiers (t11-t25), never in a region";
        }

        /// <summary>
        /// /zonecontrol bountyweight list: one <see cref="BwLine"/> per droppable bounty and per bounty Zone Control sets,
        /// by WCID - the live state the Bounty Editor loads.
        /// </summary>
        public static List<string> WeightListLines()
        {
            var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
            var lines = new List<string>();
            foreach (var wcid in DropTable().Select(e => e.Wcid).Union(sets.Keys).Distinct().OrderBy(w => w))
            {
                sets.TryGetValue(wcid, out var set);
                lines.Add(BwLine(wcid, OwnWeight(wcid), set, RoomAssignManager.ItemName(wcid)));
            }
            return lines;
        }

        /// <summary>
        /// /zonecontrol bountyweight wcid: one bounty in every place it can drop - its weight there, where that comes from,
        /// and its share of that pool - then its bw line. Null when the weenie isn't a bounty that could drop.
        /// </summary>
        public static List<string> WeightViewLines(uint wcid)
        {
            var entry = EntryFor(ACE.Database.DatabaseManager.World.GetCachedWeenie(wcid), overridden: true);
            if (!entry.HasValue) return null;
            var e = entry.Value;
            var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
            sets.TryGetValue(wcid, out var set);
            var table = DropTable().Where(x => x.Wcid != wcid).Append(e).ToList();

            var home = !string.IsNullOrEmpty(e.Region) ? RegionName(e.Region)
                : e.FixedTier ? $"Tier {e.MinTier}" : $"the tier it drops in (its own band T{e.MinTier}-T{e.MaxTier})";
            var lines = new List<string> { $"{e.Name} ({wcid}): {home}, its own weight {e.Weight:N0}{(set?.Off == true ? ". OFF: it drops nowhere until /zonecontrol bountyweight " + wcid + " on" : "")}." };
            var parts = new List<string>();
            foreach (var place in AllPlaces.Where(x => CanDropAt(e, x)))
            {
                var hasSet = set?.Places != null && set.Places.ContainsKey(place);
                if (!hasSet && !NaturalAt(e, place)) continue;
                var w = WeightAt(e, place, set);
                var pool = PoolAt(table, place, sets);
                var total = pool.Sum(x => (long)x.Weight);
                var source = hasSet ? (NaturalAt(e, place) ? "set" : "added") : "own";
                parts.Add(w > 0 && total > 0 ? $"{PlaceLabel(place)} {w:N0} ({source}, {100.0 * w / total:0.#}%)" : $"{PlaceLabel(place)} 0 ({source})");
            }
            lines.Add(parts.Count > 0 ? "  " + string.Join(" | ", parts) : "  It is in no pool.");
            lines.Add(BwLine(wcid, e.Weight, set, e.Name));
            return lines;
        }

        /// <summary>
        /// /zonecontrol bountyweight wcid (weight | clear) places, and wcid (off | on | reset): changes one bounty's Zone Control
        /// weights. A weight is refused where the bounty can't drop (a tier bounty in a region, a region bounty in a tier, a
        /// fixed-tier bounty in another tier) - except under a group (all / tiers / regions), which just skips those. Saved at
        /// once; the reply gives the new state and the undo commands. The caller checks Admin access and posts the audit.
        /// </summary>
        public static WeightEditResult EditWeights(uint wcid, string action, IReadOnlyList<string> placeTokens)
        {
            var r = new WeightEditResult();
            var id = wcid.ToString(CultureInfo.InvariantCulture);
            action = (action ?? "").Trim().ToLowerInvariant();
            placeTokens ??= Array.Empty<string>();
            var name = RoomAssignManager.ItemName(wcid);
            var weenie = ACE.Database.DatabaseManager.World.GetCachedWeenie(wcid);
            var entry = EntryFor(weenie, overridden: true);

            int? value = null;
            var clear = action == "clear";
            var switchAction = action == "off" || action == "on" || action == "reset";
            if (switchAction)
            {
                if (placeTokens.Count > 0) { r.Error = $"'{action}' takes no places: /zonecontrol bountyweight {id} {action}"; return r; }
            }
            else if (!clear)
            {
                if (!int.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out var v) || v > BountyRewardTable.MaxWeight)
                {
                    r.Error = $"'{action}' isn't a weight: a whole number 0-{BountyRewardTable.MaxWeight:N0}, clear, off, on or reset.";
                    return r;
                }
                value = v;
            }
            // a weight only on a bounty that could drop (the drop table's own test); clear / on / reset always work, to clean
            // up. off needs a bounty too - or an entry to switch, or one the drop table still holds - so a mistyped WCID in an
            // emergency is refused instead of looking done while the real bounty keeps dropping.
            if (action == "off" && !entry.HasValue && !ZoneControlManager.BountyPlaceWeightSnapshot().ContainsKey(wcid) && !DropTable().Any(x => x.Wcid == wcid))
            {
                r.Error = weenie == null ? $"No weenie {id}: nothing to turn off. Nothing changed."
                    : $"{name} ({id}) isn't a bounty that could drop (incomplete bounty terms), so there is nothing to turn off. Nothing changed.";
                return r;
            }
            if (value.HasValue && !entry.HasValue)
            {
                r.Error = weenie == null ? $"No weenie {id}. Nothing changed."
                    : $"{name} ({id}) could never drop as a bounty: it needs complete bounty terms - a reward (or a valid mystery table name), a kill count or range, a known region if it names one. Nothing changed.";
                return r;
            }

            List<string> places = null;
            var skipped = new List<string>();
            if (value.HasValue || clear)
            {
                places = ParsePlaces(placeTokens, out var placeError);
                if (places == null) { r.Error = placeError; return r; }
                if (value.HasValue)
                {
                    var bad = places.Where(x => !CanDropAt(entry.Value, x)).ToList();
                    if (bad.Count > 0)
                    {
                        var grouped = placeTokens.SelectMany(t => (t ?? "").Split(',')).Any(t => t.Trim().ToLowerInvariant() is "all" or "tiers" or "regions");
                        if (!grouped)
                        {
                            r.Error = $"{name} ({id}) can't drop at {string.Join(", ", bad.Select(PlaceLabel))}: {WhereItCanDrop(entry.Value)}. Nothing changed.";
                            return r;
                        }
                        skipped = bad;
                        places = places.Except(bad).ToList();
                        if (places.Count == 0) { r.Error = $"{name} ({id}) can't drop at any of those places: {WhereItCanDrop(entry.Value)}. Nothing changed."; return r; }
                    }
                }
            }

            var after = ZoneControlManager.EditBountyPlaceWeights(wcid, set =>
            {
                switch (action)
                {
                    case "off": set.Off = true; break;
                    case "on": set.Off = false; break;
                    case "reset": set.Off = false; set.Places.Clear(); break;
                    case "clear": foreach (var x in places) set.Places.Remove(x); break;
                    // an explicit 0 is kept even where the item has no built-in share today: if a world update later puts that place in
                    // its band, the stored 0 still keeps it out (CodeRabbit 2026-11-19). "clear" is the way back to the built-in weight.
                    default: foreach (var x in places) set.Places[x] = value.Value; break;
                }
                return null;
            }, out var before, out _);
            InvalidateDropTable();   // a bounty only Zone Control gives a weight joins the table on the next roll

            if (WeightsText(before) == WeightsText(after))
            {
                r.Lines.Add($"{name} ({id}): nothing changed ({WeightsText(after)}).");
                return r;
            }

            var token = places != null ? PlacesToken(places) : "";
            r.Lines.Add(action switch
            {
                "off" => $"{name} ({id}) is OFF: it drops nowhere (its weights are kept for when it is back on).",
                "on" => $"{name} ({id}) is on again: it drops by its weights.",
                "reset" => $"{name} ({id}): every Zone Control weight removed - its own weight {OwnWeight(wcid):N0} in its own places again.",
                "clear" => $"{name} ({id}): back to its built-in weight at {token}.",
                _ => $"{name} ({id}): weight {value.Value:N0} at {token}{(value.Value == 0 ? " - it no longer drops there" : "")}."
                    + (skipped.Count > 0 ? $" Skipped {string.Join(", ", skipped.Select(PlaceLabel))}: {WhereItCanDrop(entry.Value)}." : ""),
            });
            if (entry.HasValue && after.Off == false && places != null)
            {
                var table = DropTable().Where(x => x.Wcid != wcid).Append(entry.Value).ToList();
                var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
                var shares = places.Select(x =>
                {
                    var pool = PoolAt(table, x, sets);
                    var total = pool.Sum(y => (long)y.Weight);
                    var w = WeightAt(entry.Value, x, after);
                    return total > 0 ? $"{PlaceLabel(x)} {100.0 * w / total:0.#}%" : $"{PlaceLabel(x)} EMPTY";
                });
                r.Lines.Add("  Its share of each pool now: " + string.Join(", ", shares) + ".");
            }
            r.Lines.Add(BwLine(wcid, OwnWeight(wcid), after, name));
            foreach (var undo in UndoLines(wcid, before, after))
                r.Lines.Add("  Undo: " + undo);
            r.Audit = $"bountyweight {name} ({id}) {action}{(token.Length > 0 ? " " + token : "")}: {WeightsText(before)} -> {WeightsText(after)}";
            return r;
        }

        /// <summary>
        /// /zonecontrol bountypool place: one place's pool - every bounty that can drop there with its weight, share and
        /// where the weight comes from (its own / set for that place / added there), and for a region "1 in N kills" from
        /// its itemodds. Null with <paramref name="error"/> when the text isn't exactly one place.
        /// </summary>
        public static List<string> PoolLines(string placeText, out string error)
        {
            var parsed = ParsePlaces(new[] { placeText }, out error);
            if (parsed == null) return null;
            if (parsed.Count != 1) { error = "Name one place: t11-t25, " + string.Join(", ", ZoneControlManager.BountyRegions.Select(x => x.Key)) + "."; return null; }

            var place = parsed[0];
            var sets = ZoneControlManager.BountyPlaceWeightSnapshot();
            var pool = PoolAt(DropTable(), place, sets).OrderByDescending(x => x.Weight).ToList();
            var total = pool.Sum(x => (long)x.Weight);
            var region = !TryPlaceTier(place, out var tier);
            var odds = region ? ZoneControlManager.RegionItemBountyOdds(place) : 0;
            var lines = new List<string>
            {
                pool.Count == 0
                    ? $"{PlaceLabel(place)} pool: EMPTY - when a kill's bounty roll hits here, nothing drops. Add one: /zonecontrol bountyweight <wcid> <weight> {place}"
                    : $"{PlaceLabel(place)} pool: {pool.Count} bount{(pool.Count == 1 ? "y" : "ies")}, total weight {total:N0}.",
            };
            foreach (var (e, w) in pool)
            {
                sets.TryGetValue(e.Wcid, out var set);
                var source = set?.Places != null && set.Places.ContainsKey(place) ? (NaturalAt(e, place) ? $"set for {PlaceLabel(place)}" : $"added to {PlaceLabel(place)}") : "its own weight";
                var perKill = region && odds > 0 ? $", 1 in {Math.Round((double)odds * total / w):N0} kills" : "";
                lines.Add($"  {e.Name} ({e.Wcid}): {w:N0} = {100.0 * w / total:0.#}% ({source}){perKill}");
            }
            lines.Add(region
                ? (odds > 0 ? $"A {RegionName(place)} kill rolls for a bounty 1 in {odds:N0} (/zonecontrol regionbounty {place} itemodds)." : $"No {RegionName(place)} kill rolls for a bounty yet: /zonecontrol regionbounty {place} itemodds N.")
                : $"How often a T{tier} kill rolls for a bounty: bounty_odds, per zone and rank (/zonecontrol default {tier} show).");
            return lines;
        }

        /// <summary>
        /// /bounty make wcid [tier] (Developer): a bounty into the admin's pack, made the way loot makes it (its kill count
        /// rolled; a mystery count or reward left for later) and - for a bounty that takes the kill's
        /// tier - stamped with <paramref name="tier"/> (default: where the admin stands, else 11). A region bounty ignores
        /// the tier. The reply names the item's guid, its place and its terms (a mystery's range and choices, for testing).
        /// </summary>
        public static void Make(Player admin, uint wcid, int? tier)
        {
            if (admin == null) return;
            LandblockManager.RunOnThreadFor(admin, ActionType.ItemBounty_Command, () =>
            {
                try
                {
                    var item = Factories.WorldObjectFactory.CreateNewWorldObject(wcid);
                    if (item == null) { Tell(admin, $"No weenie {wcid}."); return; }
                    if (!IsBountyItem(item)) { item.Destroy(); Tell(admin, $"{wcid} ({item.Name}) isn't a bounty (no kill count)."); return; }

                    var isRegion = !string.IsNullOrWhiteSpace(item.GetProperty(PropertyString.ItemBountyRegion));
                    var fixedTier = item.GetProperty(PropertyInt.ItemBountyTier) is int ft && ft >= MinTier && ft <= MaxTier;
                    if (isRegion)
                    {
                        if (tier.HasValue)
                            Tell(admin, $"{item.Name} is a region bounty (its weenie names the region); the tier was ignored.");
                    }
                    else if (!fixedTier)
                    {
                        var t = tier ?? (StandingTier(admin) is var st && st != 0 ? st : MinTier);
                        StampTier(item, Math.Clamp(t, MinTier, MaxTier));
                    }
                    else if (tier.HasValue && tier.Value != item.GetProperty(PropertyInt.ItemBountyTier))
                        Tell(admin, $"{item.Name} always has Tier {item.GetProperty(PropertyInt.ItemBountyTier)} (its weenie sets it); made at that tier.");

                    var terms = TermsOf(item);
                    if (terms == null) { item.Destroy(); Tell(admin, $"{wcid} ({item.Name}) has incomplete bounty terms (tier or region, kills, reward)."); return; }

                    if (!admin.TryCreateInInventoryWithNetworking(item)) { item.Destroy(); Tell(admin, "No room in your pack."); return; }
                    // the guid lets a test script use the bounty (use <bounty> twice starts it)
                    var killsText = KillsHidden(terms) ? $"mystery kills ({terms.KillsMin:N0}-{terms.KillsMax:N0}, rolled when started)" : $"{terms.Kills:N0} kills";
                    var rewardText = RewardText(terms);
                    if (terms.IsMysteryReward)
                    {
                        var options = MysteryOptions(terms, out var tableUsed);
                        rewardText = options.Count > 0
                            ? $"mystery reward from Zone Control table {tableUsed} ({options.Count} possible now, rolled when done)"
                            : $"mystery reward, but table '{terms.RewardTableName}' has nothing to pay at {PlaceKey(terms)} yet: /zonecontrol bountytable {terms.RewardTableName} add <wcid> <amount> <weight>";
                    }
                    Tell(admin, $"Made {item.Name} (0x{item.Guid.Full:X8}): {PlaceName(terms)}, {killsText}, {rewardText}.");
                    // a tradeable item made from nothing: on the record, like @ci
                    PlayerManager.BroadcastToAuditChannel(admin, $"{admin.Name} made bounty {item.Name} ({wcid}, 0x{item.Guid.Full:X8}) with /bounty make: {PlaceShort(terms)}.");
                    log.Info($"[ItemBounty] make {admin.Name} {item.Name} ({wcid}) 0x{item.Guid.Full:X8} {PlaceShort(terms)} kills={terms.Kills}");
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] Make: {ex}");
                }
            });
        }

        // ── The Bounty Ledger (2026-11-12) ──────────────────────────────────
        //
        // One thing players look at and act on, instead of commands. The ledger is a BOOK, attuned STICKY and bonded so no
        // player can get rid of it - no drop, trade, give (not even to an NPC that takes anything), sale, container outside
        // the pack, salvage or mana drain, and it stays through death (its weenie is item_bounty_ledger_wcid; 0 = no ledgers):
        //   - a bounty used ON it starts: double-click the bounty, then click the ledger (HandleUse) - at once in its own tier
        //     or region or a town; standing below its tier or in another region, after a second use on the ledger;
        //   - double-clicked, it opens as a book: a summary page, then one page per bounty with a progress bar - written from
        //     the reader's slots every time it opens, as the Monster-Dex does, never stored on the item (OpenLedger); one chat
        //     line sums it up as well, for a client that draws no book;
        //   - appraised by the player carrying it, its description lists the bounties going and their progress (AppraisalText).
        // Nothing lives ON the ledger - the slots, and the slots it has grown (item_bounty_ledger_growth), stay on the character -
        // so even one an admin deletes loses nothing: a new one is handed over the next time a bounty is used, and at login
        // while bounties are going (OnLogin).

        /// <summary>The Bounty Ledger's weenie (item_bounty_ledger_wcid); 0 = no ledgers.</summary>
        internal static uint LedgerWcid
        {
            get
            {
                var v = ServerConfig.item_bounty_ledger_wcid.Value;
                return v > 0 && v <= uint.MaxValue ? (uint)v : 0;
            }
        }

        /// <summary>True while ledgers are on (item_bounty_ledger_wcid names a weenie).</summary>
        internal static bool LedgersOn => LedgerWcid != 0;

        /// <summary>True for a Bounty Ledger: an item made from item_bounty_ledger_wcid.</summary>
        public static bool IsLedger(WorldObject wo) => wo != null && LedgersOn && wo.WeenieClassId == LedgerWcid;

        /// <summary>A Bounty Ledger in the player's pack (main pack or a side pack), or null.</summary>
        private static WorldObject FindLedger(Player player)
            => LedgersOn ? player.GetInventoryItemsOfWCID(LedgerWcid).FirstOrDefault() : null;

        /// <summary>Player guid -> when a ledger was last tried for them outside login (GrantLedger's throttle).</summary>
        private static readonly ConcurrentDictionary<uint, double> _ledgerTried = new();

        /// <summary>
        /// At most one ledger attempt per player this often outside login: a forged client repeating bounty uses can't make the
        /// server build and destroy a ledger (or log a warning) per packet. Long enough for that, short enough that a player
        /// who just made room in a full pack is not kept waiting.
        /// </summary>
        private const double LedgerRetrySeconds = 3;

        /// <summary>1 once the missing-ledger-weenie warning has been logged: once per server run, not once per use.</summary>
        private static int _ledgerMissingLogged;

        /// <summary>
        /// A new Bounty Ledger into the player's pack, or null: ledgers off, a character that can't take bounties, tried for
        /// them within LedgerRetrySeconds, the ledger's weenie missing (logged once: import the Bounty Ledger SQL, or set
        /// item_bounty_ledger_wcid 0), or no room (the player is told, except at login). At login (<paramref name="atLogin"/>)
        /// it is added without networking - SendSelf sends the pack right after; otherwise it is created in the pack with
        /// networking.
        /// </summary>
        private static WorldObject GrantLedger(Player player, bool atLogin)
        {
            var wcid = LedgerWcid;
            if (wcid == 0 || player == null || player.IsMule || player.IsOlthoiPlayer)
                return null;

            if (!atLogin)
            {
                var now = Time.GetUnixTime();
                if (_ledgerTried.TryGetValue(player.Guid.Full, out var last) && now - last < LedgerRetrySeconds)
                    return null;
                _ledgerTried[player.Guid.Full] = now;
            }

            var ledger = Factories.WorldObjectFactory.CreateNewWorldObject(wcid);
            if (ledger == null)
            {
                if (Interlocked.Exchange(ref _ledgerMissingLogged, 1) == 0)
                    log.Warn($"[ItemBounty] ledger: weenie {wcid} (item_bounty_ledger_wcid) doesn't exist - import the Bounty Ledger SQL and @clearcache, or set item_bounty_ledger_wcid 0. Until then bounties start with two uses. (Logged once.)");
                return null;
            }
            if (!(atLogin ? player.TryAddToInventory(ledger) : player.TryCreateInInventoryWithNetworking(ledger)))
            {
                ledger.Destroy();
                if (!atLogin)
                    Tell(player, "There is no room in your pack for a Bounty Ledger, which keeps track of your bounties. Make room to get one.");
                return null;
            }
            log.Info($"[ItemBounty] ledger: given to {player.Name}{(atLogin ? " at login" : "")}");
            return ledger;
        }

        /// <summary>
        /// The ItemUseable a bounty carries, which decides what the client does when it is double-clicked: with ledgers on, a
        /// cursor to use it ON something (the ledger starts it; the player themself or a ring get the how-to); with ledgers
        /// off, a plain use (the two-use start).
        /// </summary>
        internal static Usable BountyUseable => LedgersOn ? Usable.SourceContainedTargetSelfOrContained : Usable.Contained;

        /// <summary>
        /// What the client lets a bounty be used on with ledgers on: the ledger (a book: Writable), the player themself (no
        /// ledger yet? one is handed over) and jewelry (the habit from before the rework). The client refuses anything else.
        /// </summary>
        internal const ItemType BountyTargets = ItemType.Writable | ItemType.Creature | ItemType.Jewelry;

        /// <summary>
        /// Gives a bounty item the ItemUseable above - and, with ledgers on, the TargetType - whatever its weenie says; true
        /// when anything changed. At creation (OnNewItem), at login for the bounties a player carries (OnLogin), and when a
        /// bounty is used (HandleUse), for one that was elsewhere at login.
        /// </summary>
        internal static bool MakeUsable(WorldObject wo)
        {
            var changed = false;
            var useable = BountyUseable;
            if (wo.ItemUseable != useable)
            {
                wo.ItemUseable = useable;
                changed = true;
            }
            if (LedgersOn && wo.TargetType != BountyTargets)
            {
                wo.TargetType = BountyTargets;
                changed = true;
            }
            return changed;
        }

        /// <summary>One page of the ledger: its title (the book draws it as the page's author line) and its text.</summary>
        internal readonly record struct LedgerPage(string Title, string Text);

        /// <summary>A dashed line across a book page (the Monster-Dex's width).</summary>
        private const string Rule = "-----------------------------\n";

        /// <summary>
        /// The ledger's pages for a character's slots: a summary, then one page per bounty going, in slot order. Pure - the
        /// tests read it; OpenLedger sends it. <paramref name="on"/>: item_bounty_enabled. <paramref name="growth"/>: how far
        /// the ledger is toward its next slot (GrowthLine), or null.
        /// </summary>
        internal static List<LedgerPage> BuildLedger(IReadOnlyDictionary<string, Slot> slots, int max, bool on, string growth = null)
        {
            var pages = new List<LedgerPage> { new("Bounty Ledger", SummaryPage(slots, max, on, growth)) };
            foreach (var key in SlotKeys)
                if (slots.TryGetValue(key, out var s))
                    pages.Add(new($"Bounty #{key}", BountyPage(key, s)));
            return pages;
        }

        /// <summary>
        /// The ledger's first page: how many are going, one line per slot ("#2  T15  64%  640/1,000"), how far the ledger is
        /// toward its next slot (<paramref name="growth"/>, when it can grow), and how to add one.
        /// </summary>
        internal static string SummaryPage(IReadOnlyDictionary<string, Slot> slots, int max, bool on, string growth = null)
        {
            var sb = new StringBuilder();
            sb.Append($"Bounties going: {slots.Count} of {max}\n").Append(Rule);
            if (!on)
                sb.Append("Paused by the admins: nothing counts or pays until they are back on.\n").Append(Rule);
            foreach (var key in ShownKeys(slots, max))
            {
                slots.TryGetValue(key, out var s);
                sb.Append(s == null ? $"#{key}  empty\n" : $"#{key}  {PlaceShort(s)}  {Percent(s)}%  {ShortProgress(s)}\n");
            }
            sb.Append(Rule);
            if (growth != null)
                sb.Append(growth).Append('\n').Append(Rule);
            if (slots.Count > 0)
                sb.Append("Turn the page for each bounty.\n\n");
            sb.Append("To add a bounty: double-click it, then click this ledger.");
            return sb.ToString();
        }

        /// <summary>One bounty's page: its name, what and where to kill, the progress with a bar, the reward, and how to drop it.</summary>
        internal static string BountyPage(string key, Slot s)
        {
            var sb = new StringBuilder();
            sb.Append(s.Name).Append('\n').Append(Rule);
            sb.Append("Kill: ").Append(s.Kind == KindSpecies ? s.TargetName : "any creature").Append('\n');
            sb.Append("Where: ").Append(CountsIn(s)).Append('\n');
            sb.Append("Progress: ").Append(ProgressText(s)).Append('\n');
            sb.Append(ProgressBar(s)).Append(' ').Append(Percent(s).ToString(CultureInfo.InvariantCulture)).Append("%\n");
            sb.Append("Reward: ").Append(s.IsMysteryReward ? "a mystery, revealed when it is done" : RewardText(s)).Append('\n');
            if (s.AppliedUnix > 0 && s.AppliedUnix < 253_402_300_800)   // a readable date (a hand-edited slot could hold anything)
                sb.Append("Started: ").Append(DateTimeOffset.FromUnixTimeSeconds(s.AppliedUnix).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
            if (IsWaitingMystery(s))
                sb.Append("Done! Its mystery reward is paid as soon as the admins set it up.\n");
            sb.Append(Rule);
            sb.Append(s.IsRegion
                ? $"Only your own kills in {CountsIn(s)} count, each one in full.\n"
                : $"Only your own kills in {CountsIn(s)} count (the tier dip applies).\n");
            sb.Append($"\nTo abandon it (forfeits it):\n/bounty abandon {key}");
            return sb.ToString();
        }

        /// <summary>How far a bounty is, 0-100: rounded down, so 100 only once it is done.</summary>
        internal static int Percent(Slot s)
        {
            if (s == null || s.Kills <= 0) return 0;
            if (s.Progress >= s.Kills) return 100;
            return Math.Clamp((int)Math.Floor(100.0 * s.Progress / s.Kills), 0, 99);
        }

        /// <summary>"[############--------]": twenty cells, one per 5%, plain ASCII.</summary>
        internal static string ProgressBar(Slot s)
        {
            const int cells = 20;
            var filled = Math.Clamp(Percent(s) * cells / 100, 0, cells);
            return "[" + new string('#', filled) + new string('-', cells - filled) + "]";
        }

        /// <summary>"640/1,000": the progress and the kill count, short.</summary>
        internal static string ShortProgress(Slot s) => $"{TierRewardScale.FormatProgress(s.Progress)}/{s.Kills:N0}";

        /// <summary>
        /// The chat line opening the ledger also prints, for a client that draws no book: "Bounty Ledger: 2 of 4 going - #1
        /// T16 4%, #2 T15 64%." or, with none going, how to add one - then how far the ledger is toward its next slot
        /// (<paramref name="growth"/>), when it can grow.
        /// </summary>
        internal static string LedgerChatLine(IReadOnlyDictionary<string, Slot> slots, int max, string growth = null)
        {
            var next = growth != null ? $" {growth}." : "";
            if (slots.Count == 0)
                return $"Bounty Ledger: none going (you can have up to {max}). To add one, double-click the bounty, then click the ledger.{next}";
            var parts = SlotKeys.Where(slots.ContainsKey).Select(k => $"#{k} {PlaceShort(slots[k])} {Percent(slots[k])}%");
            return $"Bounty Ledger: {slots.Count} of {max} going - {string.Join(", ", parts)}.{next}";
        }

        /// <summary>
        /// The ledger's description for the player carrying it: one line per slot with the progress and the reward, how far
        /// the ledger is toward its next slot (<paramref name="growth"/>, when it can grow), then how to use it.
        /// <paramref name="on"/>: item_bounty_enabled.
        /// </summary>
        internal static string LedgerDescription(IReadOnlyDictionary<string, Slot> slots, int max, bool on, string growth = null)
        {
            var sb = new StringBuilder();
            sb.Append($"Your bounties: {slots.Count} of {max} going.\n");
            if (!on)
                sb.Append("Paused by the admins: nothing counts or pays until they are back on.\n");
            foreach (var key in ShownKeys(slots, max))
            {
                slots.TryGetValue(key, out var s);
                sb.Append(s == null ? $"#{key} empty\n" : $"#{key} {PlaceShort(s)}: {ProgressText(s)} ({Percent(s)}%) -> {RewardText(s)}\n");
            }
            if (growth != null)
                sb.Append(growth).Append(".\n");
            sb.Append("\nTo add a bounty, double-click it and then click this ledger. Double-click the ledger to read a page for each bounty.");
            return sb.ToString();
        }

        /// <summary>
        /// Appraisal (AppraiseInfo): the description to show instead of the stored one - a bounty's own terms (DescribeItem), or
        /// a ledger's summary of the examiner's bounties when the examiner carries it - or null to keep the stored text.
        /// Display only: nothing is written. On the examiner's thread.
        /// </summary>
        public static string AppraisalText(WorldObject wo, Player examiner)
        {
            if (!IsLedger(wo))
                return DescribeItem(wo, examiner);
            try
            {
                if (examiner == null || examiner.FindObject(wo.Guid.Full, Player.SearchLocations.MyInventory) == null)
                    return null;
                return LedgerDescription(LoadSlots(examiner), MaxActiveFor(examiner), ServerConfig.item_bounty_enabled.Value, GrowthLineFor(examiner));
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] AppraisalText: {ex}");
                return null;
            }
        }

        /// <summary>Player guid -> when their ledger was last opened (OpenLedger's throttle).</summary>
        private static readonly ConcurrentDictionary<uint, double> _ledgerOpened = new();

        /// <summary>The least time between two ledger opens for one player, in seconds.</summary>
        private const double LedgerReopenSeconds = 1;

        /// <summary>
        /// A Bounty Ledger opened (Book.ActOnUse, Player.ReadBook): its pages written from the reader's bounties and sent as
        /// the book's contents - nothing stored on the item, as the Monster-Dex does - with as many pages as it has, so the
        /// client offers no blank page to write on. One chat line sums it up too. A done mystery waiting for its reward table
        /// is paid first if it can be now, as /bounty does. On the reader's thread.
        /// </summary>
        public static void OpenLedger(Player player, WorldObject ledger, int maxChars)
        {
            try
            {
                if (player?.Session == null || ledger == null) return;

                // once a second at most: the book-data request (0x00AA, Player.ReadBook) has no throttle of its own, and each
                // open builds the pages, sends them and a chat line, and may pay a waiting mystery. A legit double-click and a
                // client re-request a moment later lose nothing: the first answer already carried the pages.
                var now = Time.GetUnixTime();
                if (_ledgerOpened.TryGetValue(player.Guid.Full, out var last) && now - last < LedgerReopenSeconds)
                    return;
                _ledgerOpened[player.Guid.Full] = now;

                if (maxChars < 100) maxChars = 1000;   // as the Monster-Dex: an unset page size reads 0

                var on = ServerConfig.item_bounty_enabled.Value;
                if (on)
                    PayWaitingMysteries(player);

                var slots = LoadSlots(player);
                var max = MaxActiveFor(player);
                var growth = GrowthLineFor(player);
                var pages = BuildLedger(slots, max, on, growth)
                    .Select(p => new ACE.Entity.Models.PropertiesBookPageData
                    {
                        AuthorId = 0xFFFFFFFF,
                        AuthorName = p.Title,
                        AuthorAccount = "",
                        IgnoreAuthor = false,
                        PageText = p.Text.Length > maxChars ? p.Text.Substring(0, maxChars) : p.Text,
                    })
                    .ToList();
                player.Session.Network.EnqueueSend(new ACE.Server.Network.GameEvent.Events.GameEventBookDataResponse(
                    player.Session, ledger.Guid.Full, maxChars, pages.Count, pages, "", 0xFFFFFFFF, "", false));
                Tell(player, LedgerChatLine(slots, max, growth));
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] OpenLedger: {ex}");
            }
        }

        // ── Login ────────────────────────────────────────────────────────────

        /// <summary>
        /// Login (Player.PlayerEnterWorld), BEFORE SendSelf sends the character and its pack to the client: the bounties a
        /// player carries are given the ItemUseable of the current mode (NormalizeHeldBounties), a character whose bounties
        /// went through the login fold (FoldAtLoad, before it was made) is marked done and told what was folded
        /// (NoteLoginFold), the Bounty Tracker's stored display is brought to the current format (RefreshStoredDisplay), and a
        /// player with bounties - going, or in the pack - but no Bounty Ledger is given one (GiveLedgerAtLogin).
        /// </summary>
        public static void OnLogin(Player player)
        {
            var held = NormalizeHeldBounties(player);
            NoteLoginFold(player);
            RefreshStoredDisplay(player);
            GiveLedgerAtLogin(player, held);
        }

        /// <summary>
        /// At login, before the pack is sent: a Bounty Ledger for a player who has bounties going or carries
        /// <paramref name="heldBounties"/> bounty items and has no ledger - the players from before ledgers existed, and
        /// anyone who lost theirs. Added without networking (the pack goes out with it); a full pack just waits for the next
        /// bounty use.
        /// </summary>
        private static void GiveLedgerAtLogin(Player player, int heldBounties)
        {
            try
            {
                if (!LedgersOn || player == null || player.IsMule || player.IsOlthoiPlayer)
                    return;
                if (heldBounties == 0 && string.IsNullOrEmpty(player.GetProperty(PropertyString.ItemBountySlots)))
                    return;
                if (FindLedger(player) != null)
                    return;
                if (GrantLedger(player, atLogin: true) != null)
                    Tell(player, "A Bounty Ledger was added to your pack: double-click it to see your bounties and their progress. To start a bounty, double-click it and then click the ledger.");
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] GiveLedgerAtLogin: {ex}");
            }
        }

        /// <summary>
        /// The character's stored ItemBountyDisplay rebuilt in the current format (v3, slots #1..#cap), when it has one and it
        /// differs - a character that used bounties before the rework stored a v2 one with R1..B2. Set on the character only,
        /// nothing is sent: at login the property goes out with the character ([SendOnLogin]).
        /// </summary>
        private static void RefreshStoredDisplay(Player player)
        {
            try
            {
                var stored = player?.GetProperty(PropertyString.ItemBountyDisplay);
                if (stored == null)
                    return;
                var current = BuildDisplay(LoadSlots(player), MaxActiveFor(player));
                if (current != stored)
                    player.SetProperty(PropertyString.ItemBountyDisplay, current);
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] RefreshStoredDisplay: {ex}");
            }
        }

        /// <summary>
        /// Login (OnLogin, BEFORE the pack is sent to the client - the client keeps an item's ItemUseable from when it was
        /// first told about it): every bounty the player carries gets the ItemUseable and TargetType of the current mode
        /// (MakeUsable), as OnNewItem gives new ones - a bounty from before the 2026-11-12 rework targets jewelry. Only what the
        /// player carries (GetAllPossessions); a bounty kept elsewhere (a house chest, a corpse) is fixed the first time it is
        /// used (HandleUse), which also sends it to the client again. Returns how many bounty items the player carries.
        /// </summary>
        public static int NormalizeHeldBounties(Player player)
        {
            var held = 0;
            try
            {
                if (player == null)
                    return 0;
                var changed = 0;
                foreach (var item in player.GetAllPossessions())
                {
                    if (item == null || !IsBountyItem(item))
                        continue;
                    held++;
                    if (MakeUsable(item))
                        changed++;
                }
                if (changed > 0)
                    log.Info($"[ItemBounty] login {player.Name}: {changed} bounty item(s) given the current use ({BountyUseable})");
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] NormalizeHeldBounties: {ex}");
            }
            return held;
        }

        // -- The login fold (owner 2026-12-05) --------------------------------
        //
        // The bounties carried from before they stacked were each a stack of 1 - every CraftTool bounty until 2026-12-05. At a
        // character's first login with this build, its bounties with the very same terms are folded into stacks IN THE
        // DATABASE, before the character is made from its possessions (FoldAtLoad, from WorldManager.PlayerEnterWorld):
        //   - planned from the rows just read (HeldStacks, PlanFold) by the rules a merge keeps: a bounty joins the first stack
        //     before it, in the order the client shows the pack, with the same terms (TermsKey) and room for all of it;
        //   - written in ONE transaction on the save queue (ShardDatabase.FoldStacks), after every save queued before it: each
        //     target's size, burden and value set and the stacks folded into it deleted - only if every one is still as it was
        //     read, else nothing changes;
        //   - the character then made from its possessions read again, so what it carries is what the database holds (a fold
        //     that committed is read up to FoldRereads times, then the login fails; the next one reads the folded stacks);
        //   - marked done on the character at OnLogin (ItemBountyStacksFolded = FoldVersion), so it never runs again for it,
        //     and the player told what was folded a few seconds later. Off with item_bounty_restack_at_login.

        /// <summary>The login fold's version: a character whose ItemBountyStacksFolded is below it is folded at its next login.</summary>
        internal const int FoldVersion = 1;

        /// <summary>What a login fold did, for OnLogin: how many stacks were folded into how many (0 and 0: nothing to fold).</summary>
        internal readonly record struct LoginFold(int Stacks, int Into);

        /// <summary>What a login attempt's fold did, for that character.</summary>
        private sealed record LoginNote(uint CharacterId, LoginFold Fold);

        /// <summary>
        /// FoldAtLoad's results by login attempt - the session that asked to enter - until that attempt's OnLogin takes its own
        /// (TakeLoginFold), so one login never takes another's (CodeRabbit on PR #668). Held weakly: an attempt that never gets
        /// in leaves nothing behind.
        /// </summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, LoginNote> loginFolds = new();

        /// <summary>A bounty stack a character carries, as read from the database at login (HeldStacks): all a fold needs.</summary>
        internal sealed record HeldStack(uint Id, uint Container, string Terms, int Size, int Limit, int UnitBurden, int UnitValue);

        /// <summary>
        /// Login, as the character's possessions come from the database and before the character is made from them
        /// (WorldManager.PlayerEnterWorld): the bounties it carries with the very same terms are folded into stacks - once per
        /// character (its ItemBountyStacksFolded below FoldVersion), when item_bounty_restack_at_login is on.
        /// <paramref name="loginAttempt"/> is the session that asked to enter: its OnLogin takes what was done. Exactly one of
        /// <paramref name="enterWorld"/> (with what the character is to be made from) and <paramref name="failLogin"/> is called,
        /// once: the login fails only when, after a fold that committed, the possessions can't be read again.
        /// </summary>
        public static void FoldAtLoad(uint characterId, string name, object loginAttempt, OfflinePlayer offlinePlayer, PossessedBiotas possessed,
            Action<PossessedBiotas> enterWorld, Action failLogin)
        {
            var due = false;
            try
            {
                due = ServerConfig.item_bounty_restack_at_login.Value
                    && (offlinePlayer?.GetProperty(PropertyInt.ItemBountyStacksFolded) ?? 0) < FoldVersion;
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] fold at login for {name}: {ex}");
            }

            FoldAtLoad(due, characterId, name, loginAttempt, possessed,
                (folds, done) => ACE.Database.DatabaseManager.Shard.FoldStacks(characterId, folds, done),
                reread => ACE.Database.DatabaseManager.Shard.TryGetPossessedBiotasInParallel(characterId, reread),
                enterWorld, failLogin);
        }

        /// <summary>How many times FoldAtLoad reads the possessions after a fold that committed before it fails the login.</summary>
        internal const int FoldRereads = 3;

        /// <summary>
        /// FoldAtLoad with its database calls passed in. When <paramref name="due"/>, the fold planned from
        /// <paramref name="possessed"/> goes to <paramref name="fold"/> (FoldStacks, on the save queue), and the character is
        /// then made from what <paramref name="reread"/> reads (null: the read failed) - the database as it is now, folded or
        /// not. A fold that committed is read up to FoldRereads times, and what was read before it is never used: if no read
        /// comes back, <paramref name="failLogin"/> (the player logs in again, and that login reads the folded stacks). A fold
        /// that didn't commit changed nothing, so a failed read falls back to <paramref name="possessed"/>. Not due, or nothing
        /// to fold: the character is made from <paramref name="possessed"/> as it was read. Exactly one of
        /// <paramref name="enterWorld"/> and <paramref name="failLogin"/> is called, once. Tested.
        /// </summary>
        internal static void FoldAtLoad(bool due, uint characterId, string name, object loginAttempt, PossessedBiotas possessed,
            Action<IReadOnlyList<StackFold>, Action<bool>> fold, Action<Action<PossessedBiotas>> reread,
            Action<PossessedBiotas> enterWorld, Action failLogin)
        {
            var finished = 0;
            void Enter(PossessedBiotas biotas)
            {
                if (Interlocked.Exchange(ref finished, 1) == 0)
                    enterWorld(biotas);
            }
            void Fail()
            {
                if (Interlocked.Exchange(ref finished, 1) == 0)
                    failLogin?.Invoke();
            }
            void Note(LoginFold done)
            {
                if (loginAttempt != null)
                    loginFolds.AddOrUpdate(loginAttempt, new LoginNote(characterId, done));
            }

            List<StackFold> folds;
            try
            {
                if (loginAttempt != null)
                    loginFolds.Remove(loginAttempt);   // nothing left from an earlier try of this attempt
                if (!due)
                {
                    Enter(possessed);
                    return;
                }

                folds = PlanFold(HeldStacks(characterId, possessed?.Inventory));
                if (folds.Count == 0)
                {
                    Note(new LoginFold(0, 0));   // done: nothing to fold
                    Enter(possessed);
                    return;
                }
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] fold at login for {name}: {ex}");
                Enter(possessed);
                return;
            }

            // the character made from the possessions read again; a fold that committed is read up to FoldRereads times
            void ReadAgain(bool committed, int tries)
            {
                void Got(PossessedBiotas fresh)
                {
                    if (fresh != null)
                        Enter(fresh);
                    else if (!committed)
                    {
                        log.Error($"[ItemBounty] fold at login for {name}: reading the possessions again failed; the fold changed nothing, so the first read is used");
                        Enter(possessed);
                    }
                    else if (tries + 1 < FoldRereads)
                    {
                        log.Warn($"[ItemBounty] fold at login for {name}: reading the possessions again after the fold failed; trying again");
                        ReadAgain(true, tries + 1);
                    }
                    else
                    {
                        log.Error($"[ItemBounty] fold at login for {name}: the possessions could not be read again after the fold; the login fails, and the next one reads the folded stacks");
                        Fail();
                    }
                }

                try
                {
                    reread(Got);
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] fold at login for {name}: {ex}");
                    Got(null);
                }
            }

            try
            {
                fold(folds, committed =>
                {
                    try
                    {
                        if (committed)
                        {
                            var stacks = folds.Count + folds.Sum(f => f.Sources.Count);
                            Note(new LoginFold(stacks, folds.Count));
                            log.Info($"[ItemBounty] login {name}: {stacks} bounty stacks with the same terms folded into {folds.Count}");
                            foreach (var f in folds)
                                log.Info($"[ItemBounty] login {name}: stack 0x{f.TargetId:X8} grew from {f.TargetSize} to {f.NewSize}; deleted "
                                    + string.Join(", ", f.Sources.Select(s => $"0x{s.Id:X8} ({s.Size})")));
                        }
                        else
                            log.Warn($"[ItemBounty] login {name}: the bounty fold did not commit; nothing changed, it runs again at the next login");
                    }
                    catch (Exception ex)
                    {
                        log.Error($"[ItemBounty] fold at login for {name}: {ex}");
                    }

                    ReadAgain(committed, 0);
                });
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] fold at login for {name}: the fold could not be queued; nothing changed: {ex}");
                Enter(possessed);
            }
        }

        /// <summary>
        /// The bounty stacks a fold may join among <paramref name="inventory"/> - a character's possessions as read at login, not
        /// what it wields - in the order the client shows them: the main pack's by slot, then each side pack's by slot, the
        /// packs in the order they sit. Only in the character's own packs, only what FoldsAsBounty takes, and not a broken
        /// stack of 0 (the merge rules refuse one). A stack's limit is the one it loads with (MakeStackable), and its burden and
        /// value per bounty the ones Stackable.SetEphemeralValues gives it, which a merge uses (SetStackSize). Pure, tested.
        /// </summary>
        internal static List<HeldStack> HeldStacks(uint characterId, IEnumerable<DbBiota> inventory)
        {
            if (inventory == null)
                return new List<HeldStack>();

            var items = inventory.Where(b => b != null).ToList();

            // the side packs in the order they sit: 1, 2, ... (the main pack is 0)
            var packs = new Dictionary<uint, int>();
            foreach (var pack in items.Where(b => b.WeenieType == (int)WeenieType.Container && DbIid(b, PropertyInstanceId.Container) == characterId)
                .OrderBy(b => DbInt(b, PropertyInt.PlacementPosition) ?? 0).ThenBy(b => b.Id))
                packs.TryAdd(pack.Id, packs.Count + 1);

            var held = new List<(int Pack, int Slot, HeldStack Stack)>();
            foreach (var b in items)
            {
                if (!FoldsAsBounty(b))
                    continue;

                var container = DbIid(b, PropertyInstanceId.Container) ?? 0;
                var pack = 0;
                if (container != characterId && !packs.TryGetValue(container, out pack))
                    continue;   // not in the character's own packs

                var size = DbInt(b, PropertyInt.StackSize) ?? 1;
                if (size < 1)
                    continue;

                var burden = DbInt(b, PropertyInt.EncumbranceVal) ?? 0;
                var value = DbInt(b, PropertyInt.Value) ?? 0;
                held.Add((pack, DbInt(b, PropertyInt.PlacementPosition) ?? 0, new HeldStack(b.Id, container, TermsKey(b), size,
                    Math.Max(DbInt(b, PropertyInt.MaxStackSize) ?? 1, MaxStack),
                    DbInt(b, PropertyInt.StackUnitEncumbrance) ?? (size > 1 ? burden / size : burden),
                    DbInt(b, PropertyInt.StackUnitValue) ?? (size > 1 ? value / size : value))));
            }

            return held.OrderBy(h => h.Pack).ThenBy(h => h.Slot).ThenBy(h => h.Stack.Id).Select(h => h.Stack).ToList();
        }

        /// <summary>
        /// HeldStacks: a bounty the server makes a bounty stack from (StacksAsBounty: a bounty of a plain item type, read off its
        /// rows as IsBountyWeenie reads a biota) that a merge may join - no Unique carry limit (a merge skips the carry-limit
        /// check), and no expiry, neither a Lifespan nor an ItemExpirationTimestamp (IsLifespanSpent reads either): a fold would
        /// put the ones joining on the target's clock, or take theirs away. Tested against StacksAsBounty.
        /// </summary>
        internal static bool FoldsAsBounty(DbBiota b)
            => b != null && (WeenieType)b.WeenieType is WeenieType.Generic or WeenieType.Stackable or WeenieType.CraftTool or WeenieType.Gem
                && ((DbInt(b, PropertyInt.ItemBountyKills) ?? 0) > 0 || (DbInt(b, PropertyInt.ItemBountyKillsMin) ?? 0) > 0
                    || (DbInt(b, PropertyInt.ItemBountyKillsMax) ?? 0) > 0)
                && DbInt(b, PropertyInt.Unique) == null && DbInt(b, PropertyInt.Lifespan) == null
                && DbInt(b, PropertyInt.ItemExpirationTimestamp) == null;

        /// <summary>
        /// A bounty's terms as one string, read off its database rows as the item it loads as reads them - its weenie, then
        /// every TermInts and TermStrings value, a missing one apart from any value and each text with its length - so two
        /// bounties have the same key exactly when StacksMatch matches them (tested). PlanFold groups by it.
        /// </summary>
        internal static string TermsKey(DbBiota b)
        {
            var sb = new StringBuilder();
            sb.Append(b.WeenieClassId.ToString(CultureInfo.InvariantCulture));
            foreach (var p in TermInts)
            {
                var value = DbInt(b, p);
                sb.Append('|').Append(value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "-");
            }
            foreach (var p in TermStrings)
            {
                var value = DbString(b, p);
                sb.Append('|');
                if (value == null)
                    sb.Append('-');
                else
                    sb.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Which carried stacks fold into which (FoldAtLoad): going through <paramref name="carried"/> in order (HeldStacks), a
        /// stack joins the first stack before it with the very same terms (TermsKey) and room for all of it - a stack that
        /// doesn't fit whole joins none - else later ones may join it. Returns a fold per stack that others join, in the order
        /// those came, with what it becomes: the size of them all, and the burden and value of that many bounties (as
        /// SetStackSize gives a merged stack). Pure, tested.
        /// </summary>
        internal static List<StackFold> PlanFold(IEnumerable<HeldStack> carried)
        {
            var folds = new List<StackFold>();
            if (carried == null)
                return folds;

            var alikeByTerms = new Dictionary<string, List<HeldStack>>(StringComparer.Ordinal);
            var sizes = new Dictionary<uint, long>();   // each target's size once the ones joining it have
            var sourcesOf = new Dictionary<uint, List<HeldStack>>();
            var targets = new List<HeldStack>();
            var seen = new HashSet<uint>();
            foreach (var item in carried)
            {
                if (item == null || item.Terms == null || item.Size < 1 || item.Limit <= 1 || !seen.Add(item.Id))
                    continue;

                if (!alikeByTerms.TryGetValue(item.Terms, out var alike))
                    alikeByTerms[item.Terms] = alike = new List<HeldStack>();
                var target = alike.FirstOrDefault(t => sizes[t.Id] + item.Size <= t.Limit);
                if (target != null)
                {
                    sourcesOf[target.Id].Add(item);
                    sizes[target.Id] += item.Size;
                }
                else
                {
                    alike.Add(item);
                    targets.Add(item);
                    sizes[item.Id] = item.Size;
                    sourcesOf[item.Id] = new List<HeldStack>();
                }
            }

            foreach (var target in targets)
            {
                var sources = sourcesOf[target.Id];
                if (sources.Count == 0)
                    continue;

                var size = (int)sizes[target.Id];
                folds.Add(new StackFold(target.Id, target.Container, target.Size, size, Times(target.UnitBurden, size),
                    Times(target.UnitValue, size), sources.Select(s => new StackFoldSource(s.Id, s.Container, s.Size)).ToList()));
            }
            return folds;
        }

        /// <summary>PlanFold: an amount per bounty times a stack size, kept within an int.</summary>
        private static int Times(int perBounty, int size)
            => (int)Math.Clamp((long)perBounty * size, int.MinValue, int.MaxValue);

        /// <summary>
        /// What FoldAtLoad did in <paramref name="loginAttempt"/> for <paramref name="characterId"/>, taken: false when that
        /// attempt didn't fold or check it - or did so for another character.
        /// </summary>
        internal static bool TakeLoginFold(object loginAttempt, uint characterId, out LoginFold fold)
        {
            fold = default;
            if (loginAttempt == null || !loginFolds.TryGetValue(loginAttempt, out var note))
                return false;

            loginFolds.Remove(loginAttempt);
            if (note.CharacterId != characterId)
                return false;

            fold = note.Fold;
            return true;
        }

        /// <summary>
        /// Login (OnLogin): after FoldAtLoad, the character is marked done (ItemBountyStacksFolded = FoldVersion, saved with
        /// it), so its bounties are never folded again, and a player whose bounties were folded is told so a few seconds later,
        /// once the client has settled.
        /// </summary>
        private static void NoteLoginFold(Player player)
        {
            try
            {
                if (player == null || !TakeLoginFold(player.Session, player.Guid.Full, out var fold))
                    return;

                player.SetProperty(PropertyInt.ItemBountyStacksFolded, FoldVersion);
                if (fold.Into <= 0)
                    return;

                var chain = new ActionChain();
                chain.AddDelaySeconds(5);
                chain.AddAction(player, ActionType.ItemBounty_LoginNote, () =>
                    Tell(player, $"Your bounties with the same terms now share stacks: {fold.Stacks:N0} stacks became {fold.Into:N0}."));
                chain.EnqueueChain();
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] NoteLoginFold: {ex}");
            }
        }

        private static int? DbInt(DbBiota b, PropertyInt p) => ACE.Database.Models.Shard.BiotaExtensions.GetProperty(b, p);

        private static uint? DbIid(DbBiota b, PropertyInstanceId p) => ACE.Database.Models.Shard.BiotaExtensions.GetProperty(b, p);

        private static string DbString(DbBiota b, PropertyString p) => ACE.Database.Models.Shard.BiotaExtensions.GetProperty(b, p);

        // ── Storage ──────────────────────────────────────────────────────────

        /// <summary>The character's slots as stored (PropertyString.ItemBountySlots); entries that can't be read are left out.</summary>
        private static Dictionary<string, Slot> LoadSlots(Player player)
            => ParseSlots(player.GetProperty(PropertyString.ItemBountySlots));

        /// <summary>Stores the slots, then pushes the tracker's display to the client if it changed (every apply, counted kill,
        /// completion and removal comes through here).</summary>
        private static void SaveSlots(Player player, IReadOnlyDictionary<string, Slot> slots)
        {
            var text = FormatSlots(slots);
            if (text.Length == 0)
                player.RemoveProperty(PropertyString.ItemBountySlots);
            else if (text != player.GetProperty(PropertyString.ItemBountySlots))
                player.SetProperty(PropertyString.ItemBountySlots, text);

            try
            {
                PushDisplay(player, slots, force: false);
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] PushDisplay: {ex}");   // the window can always resync; the slots are saved
            }
        }

        /// <summary>A name as a field: the separators the slot string uses are taken out.</summary>
        private static string Clean(string s) => (s ?? "").Replace('|', ' ').Replace(';', ' ').Trim();

        /// <summary>One console (broadcast chat) line to the player, if they are connected.</summary>
        private static void Tell(Player player, string text)
            => player?.Session?.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));

        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
    }
}
