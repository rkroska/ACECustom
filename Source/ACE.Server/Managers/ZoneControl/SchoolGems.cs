using System.Linq;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// The T15+ attack-school gains (owner 2026-11-01, locked; one stat since 2026-11-22): War / Void / Melee / Missile and,
    /// since 2026-12-14, Summon each roll their own chance on an own-tier kill, at the tier's floor (T15+: the 4,000 luminance
    /// cap) and under its ceiling (base + the summed Points of T15..tier: 4,500 at T15 ... 9,500 at T25). The chance follows
    /// the same weekly kill bands as the hunting rewards, on the tier's own gem weeks; past both bands the second band's chance
    /// goes on for the rest of the week (owner 2026-12-03: no hard stop for the attack skills, TriuneEarning.SkillChance;
    /// '/zonecontrol triune skillstop on' stops them there with Creature / Item / Life). Off unless /zonecontrol triune gems
    /// on. Pace settings live in TriuneEarning's store. T15+ only since 2026-11-25 (the T11-T14 aug pool grows the schools
    /// there).
    /// A hit adds +1 straight onto the school's aug (AutoGain) - or, with '/zonecontrol triune gemloot on' (owner 2026-12-04),
    /// drops an earned Gem of War / Void / Melee / Missile / Summon Augmentation in the top damager's corpse like every other
    /// hunting gain. The gems themselves - stamps, stacks, use, pickup - are AugGems'.
    /// </summary>
    public static class SchoolGems
    {
        public sealed class School
        {
            /// <summary>The school as players read it: "War" -> "Your War augmentations grow to 4,501."</summary>
            public string Name;
            public uint GemWcid;
            /// <summary>The gem's name since 2026-11-22 (world SQL renames the weenie; held EARNED copies are renamed at login).</summary>
            public string GemName;
            /// <summary>The ONE count (owner 2026-11-22): luminance bought, kills and gems all add here.</summary>
            public PropertyInt64 AugCount;
        }

        public static readonly School[] Schools =
        {
            new School { Name = "War",     GemWcid = 777700052, GemName = "Gem of War Augmentation",     AugCount = PropertyInt64.LumAugWarCount },
            new School { Name = "Void",    GemWcid = 777700057, GemName = "Gem of Void Augmentation",    AugCount = PropertyInt64.LumAugVoidCount },
            new School { Name = "Melee",   GemWcid = 777700062, GemName = "Gem of Melee Augmentation",   AugCount = PropertyInt64.LumAugMeleeCount },
            new School { Name = "Missile", GemWcid = 777700067, GemName = "Gem of Missile Augmentation", AugCount = PropertyInt64.LumAugMissileCount },
            new School { Name = "Summon",  GemWcid = AugGems.SummonGemWcid, GemName = "Gem of Summon Augmentation", AugCount = PropertyInt64.LumAugSummonCount },
        };

        public static School ForGem(uint wcid) => Schools.FirstOrDefault(s => s.GemWcid == wcid);

        /// <summary>A school's count (the one stat).</summary>
        public static long Total(Player p, School s) => p.GetProperty(s.AugCount) ?? 0;

        /// <summary>The school's count as power and the gates read it: the stored count plus a retired charm still held (not
        /// moved yet; 0 once moved). Floors and ceilings test this; a gem still writes Total + 1. Summon never had a charm: its
        /// stored count.</summary>
        public static long Power(Player p, School s) => s.AugCount switch
        {
            PropertyInt64.LumAugWarCount => p.EffectiveWarAugCount,
            PropertyInt64.LumAugVoidCount => p.EffectiveVoidAugCount,
            PropertyInt64.LumAugMeleeCount => p.EffectiveMeleeAugCount,
            PropertyInt64.LumAugMissileCount => p.EffectiveMissileAugCount,
            _ => Total(p, s),
        };

        /// <summary>Do attack schools gain (or gems drop) at <paramref name="tier"/>? T15+ only since 2026-11-25: the T11-T14 aug
        /// pool grows the schools there.</summary>
        public static bool GemsDropAt(TriuneEarning.Config cfg, int tier) =>
            cfg.GemsEnabled && tier >= TriuneEarning.MinTier && tier <= TriuneEarning.MaxTier;

        // ---- pure rules (tested) ----------------------------------------------------------------------------------------

        /// <summary>Does a school roll a gem at this tier? At the tier's floor, still under its ceiling.</summary>
        public static bool Qualifies(long count, long floor, long ceiling) => count >= floor && count < ceiling;

        /// <summary>True when the school gains are on and at least one school can still gain (or drop a gem) for this player
        /// at this tier - read with the earner's own carried gems while gems drop (AugGems.EarnCounts).</summary>
        public static bool CanEarnAny(Player player, TriuneEarning.Config cfg, int tier)
        {
            if (!GemsDropAt(cfg, tier))
                return false;
            var ceiling = TriuneEarning.GemCeiling(cfg, tier);
            var floor = TriuneEarning.GemFloor(cfg, tier);
            var counts = AugGems.EarnCounts(player, cfg);
            return Schools.Any(s => Qualifies(counts[AugGems.CounterOf(s.AugCount)], floor, ceiling));
        }

        // ---- the gain (the player's thread, from TriuneEarning.Credit) ----------------------------------------------------

        /// <summary>
        /// One own-tier kill (owner 2026-11-25): each attack school at the tier's floor and under its ceiling rolls the tier's
        /// gem chance for this kill (the week count BEFORE the kill) and, on a hit, gains +1 straight onto its aug with one chat
        /// line - or, with 'gemloot on' (<paramref name="drop"/> given, owner 2026-12-04), drops one earned gem of it in the
        /// corpse, deciding with the school's carried gems counted (AugGems.EarnCounts). Past both weekly bands the second
        /// band's chance goes on (TriuneEarning.SkillChance, owner 2026-12-03) unless 'skillstop' is on.
        /// </summary>
        public static void AutoGain(Player player, TriuneEarning.Config cfg, int tier, TriuneTierRow row, double killsBefore, AugGems.Drop drop = null)
        {
            if (player == null || row == null || row.Points <= 0 || !GemsDropAt(cfg, tier))
                return;
            var chance = TriuneEarning.SkillChance(cfg, row, killsBefore);
            if (!(chance > 0))
                return;

            var ceiling = TriuneEarning.GemCeiling(cfg, tier);
            var floor = TriuneEarning.GemFloor(cfg, tier);
            var counts = drop != null ? AugGems.EarnCounts(player, cfg, drop) : null;
            foreach (var school in Schools)
            {
                var counter = AugGems.CounterOf(school.AugCount);
                if (!Qualifies(counts != null ? counts[counter] : Power(player, school), floor, ceiling))
                    continue;
                if (ThreadSafeRandom.Next(0.0f, 1.0f) >= chance)
                    continue;

                if (drop != null)
                {
                    drop.Add(counter);   // a gem for the corpse instead of the +1
                    continue;
                }

                var newCount = Total(player, school) + 1;   // the stored count (Power also adds a held charm: never written back)
                player.SetProperty(school.AugCount, newCount);
                AugPool.SendCount(player, school.AugCount, newCount);
                player.SendMessage($"Your {school.Name} augmentations grow to {newCount:N0}.", ChatMessageType.Broadcast);
            }
        }
    }
}
