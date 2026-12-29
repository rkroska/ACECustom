using System;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// Kill luminance per zone (owner 2026-12-06, zc_lum_bank_max_tier): luminance is being phased out at the top tiers without
    /// punishing the players below them. In a zone whose kill luminance is off, a player with the augs and Enlightenment for that
    /// zone banks nothing from a kill: not their own share and not a fellow's share, and none of it passes up. In a zone above
    /// zc_lum_bank_max_tier that starts right above the setting: a T17 zone stops T16 augs too (<see cref="BlockTier"/>). The kill still
    /// makes its luminance, and every fellow or Zone Share member without them gets the same share as before. While they stand in
    /// such a zone they bank no share of a fellow's kill in another zone either (<see cref="BlocksShare"/>).
    ///
    /// Narrowed 2026-12-28 (owner: "the t16 player should still be able to receive all forms of lum, and pass up all forms of lum,
    /// except from the t16 kills and fellowship while on t16"): kills while in other zones or outside any zone, quest and item rewards,
    /// allegiance pass-up (received and passed on), transfers, sales, deposits and events all pay as normal.
    ///
    /// Per zone since 2026-12-28 (owner: "able to toggle on and off the ability to gain lum or not in any zone ... anything above
    /// t15 defaulting to off"): ControlledArea.KillLuminance switches one zone on or off; while it is not set,
    /// zc_lum_bank_max_tier decides - zones above it are off. Only an ENABLED zone can be off: a layer number alone blocks nothing.
    ///
    /// Tiers are zones, not characters: the player's number here is only the highest zone tier their augs and Enlightenment reach,
    /// <see cref="TierHitGate.RewardTier"/> - Creature/Item/Life plus each tier's Enlightenment - not
    /// TierRewardScale.OwnTier, which is narrowed to the enabled zone tiers and would move whenever a zone is switched off.
    /// On the live (Triune-folded) ladder T16 asks Creature 6,500 and Item / Life 4,500 plus Enlightenment 325, +500 a tier after
    /// that; T15 augs with ENL 325 are still T15 (checked in game 2026-12-06).
    /// </summary>
    public static class LumBankRule
    {
        /// <summary>
        /// The tier of augs and Enlightenment from which a player banks no luminance from kills in a zone; 0 = everyone banks.
        /// </summary>
        /// <param name="zoneTier">The zone's tier; anything outside T11-T25 is no zone and never blocks</param>
        /// <param name="zoneSwitch">The zone's own switch (ControlledArea.KillLuminance): on, off, or null = <paramref name="maxTier"/> decides</param>
        /// <param name="maxTier">zc_lum_bank_max_tier: zones above it are off unless switched on; 0 or less = no zone is off by itself</param>
        public static int BlockTier(int zoneTier, bool? zoneSwitch, long maxTier)
        {
            if (!HasSwitch(zoneTier))
                return 0;

            var aboveCap = maxTier > 0 && zoneTier > maxTier;
            if (zoneSwitch ?? !aboveCap)
                return 0;

            // above the cap the line stays right above it (T16 augs bank in no T17 zone either); below it, it is the zone's own tier
            return aboveCap ? (int)Math.Max(maxTier + 1, TierRewardScale.MinTier) : zoneTier;
        }

        /// <summary>True when a player of <paramref name="rewardTier"/> banks nothing under <paramref name="blockTier"/> (<see cref="BlockTier"/>).</summary>
        public static bool Blocks(int rewardTier, int blockTier) => blockTier > 0 && rewardTier >= blockTier;

        /// <summary>A zone's own switch as text: on, off, or auto (not set, the tier rule decides).</summary>
        public static string SwitchText(bool? zoneSwitch) => zoneSwitch == null ? "auto" : zoneSwitch.Value ? "on" : "off";

        /// <summary>True for a zone made of Tiered Colosseum copies only: OnDeath_GrantXP pays no luminance there, whatever the zone says.</summary>
        public static bool IsColosseum(ControlledArea zone)
            => zone.Landblocks is { Count: > 0 } blocks && blocks.All(lb => TieredDungeons.TieredDungeonRegistry.FindCopyAt(lb, zone.Variation) != null);

        /// <summary>Whether the zone counts as on: everyone banks from its kills (while it is enabled).</summary>
        public static bool IsOn(ControlledArea zone, long maxTier) => IsOn(zone.Variation, zone.KillLuminance, IsColosseum(zone), maxTier);

        /// <summary><see cref="IsOn(ControlledArea, long)"/> from the zone's values.</summary>
        public static bool IsOn(int zoneTier, bool? zoneSwitch, bool colosseum, long maxTier) => !colosseum && BlockTier(zoneTier, zoneSwitch, maxTier) == 0;

        /// <summary>One zone's kill luminance in words, for the command and the portal.</summary>
        public static string Describe(ControlledArea zone, long maxTier)
        {
            if (IsColosseum(zone))
                return "none: kills in the Tiered Colosseum pay no Luminance, with the switch on or off.";
            return Describe(zone.Variation, zone.KillLuminance, zone.Enabled, maxTier);
        }

        /// <summary>True for the zones the switch works on: T11-T25.</summary>
        public static bool HasSwitch(int zoneTier) => zoneTier >= TierRewardScale.MinTier && zoneTier <= ZoneRare.MaxTier;

        /// <summary><see cref="Describe(ControlledArea, long)"/> from the zone's values.</summary>
        public static string Describe(int zoneTier, bool? zoneSwitch, bool enabled, long maxTier)
        {
            if (!HasSwitch(zoneTier))
                return $"ON: everyone banks it (the switch is for T{TierRewardScale.MinTier}-T{ZoneRare.MaxTier} zones).";

            var blockTier = BlockTier(zoneTier, zoneSwitch, maxTier);
            return (blockTier == 0 ? "ON: everyone banks it" : $"OFF: players with the augs and Enlightenment for T{blockTier} bank none, everyone else as normal")
                + (zoneSwitch != null ? " (set for this zone)." : maxTier > 0 ? $" (by tier: zones above T{maxTier} are off)." : " (by tier: no zone is off).")
                + (blockTier == 0 || enabled ? "" : " The zone is disabled, so right now everyone banks there.");
        }

        /// <summary><see cref="BlockTier"/> for the enabled zone this object stands in; 0 outside every zone. Also for a creature
        /// Zone Control does not govern (an exempt WCID, generator or flag): the switch is about the place, not the monster.</summary>
        public static int BlockTierAt(WorldObject wo)
        {
            var zone = ZoneControlManager.ResolveKillLuminance(wo);
            return zone == null ? 0 : BlockTier(zone.Value.Tier, zone.Value.Switch, ServerConfig.zc_lum_bank_max_tier.Value);
        }

        /// <summary>The rule for this player's share of a kill that was made under <paramref name="blockTier"/>.</summary>
        public static bool BlocksKill(Player player, int blockTier)
            // the kill's side first: it is free, the player's own tier is not
            => player != null && blockTier > 0 && Blocks(TierHitGate.RewardTier(player), blockTier);

        /// <summary>
        /// Whether this player banks nothing from a share of a kill, their own or a fellow's: the zone of the kill pays them none, or
        /// the zone they stand in does. The second half is for an Auto Fellow area, which shares across tiers: a T15 kill must not pay
        /// a fellow who stands in T16 (owner 2026-12-29). Call on the player's own thread.
        /// </summary>
        /// <param name="killBlockTier"><see cref="BlockTierAt"/> the monster</param>
        public static bool BlocksShare(Player player, int killBlockTier)
            => BlocksKill(player, killBlockTier) || BlocksKill(player, BlockTierAt(player));

        /// <summary>A player back within this many seconds is not warned again, so crossing the zone's edge or dying does not repeat it.</summary>
        public const double WarnAgainSeconds = 300;

        /// <summary>Whether to warn a player who stands in a zone that pays them no kill luminance.</summary>
        /// <param name="lastSeen">When they last stood in one; 0 = not since login</param>
        /// <param name="lastTier">The <see cref="BlockTier"/> there; a zone that starts at another tier warns at once</param>
        public static bool ShouldWarn(double now, double lastSeen, int blockTier, int lastTier)
            => lastSeen <= 0 || blockTier != lastTier || now - lastSeen >= WarnAgainSeconds;

        /// <summary>
        /// Warns a player once when they enter a zone whose kills pay them no luminance (owner 2026-12-29: not after every kill).
        /// Also when it starts to be true where they stand: the switch goes off, or they reach the tier. Called each Player_Tick,
        /// self-timed to 2 seconds.
        /// </summary>
        public static void Tick(Player player, double now)
        {
            if (now < player.LumWarnNextTick)
                return;
            player.LumWarnNextTick = now + 2;

            if (player.IsDead || player.Teleporting)
                return;

            // the Tiered Colosseum pays nobody, whatever the zone says
            var blockTier = BlockTierAt(player);
            if (!BlocksKill(player, blockTier) || TieredDungeons.TieredDungeonRegistry.TierAt(player.Location) != 0)
                return;

            var warn = ShouldWarn(now, player.LumWarnLastSeen, blockTier, player.LumWarnTier);
            player.LumWarnLastSeen = now;
            player.LumWarnTier = blockTier;
            if (warn)
                player.SendMessage("You gain no Luminance from your kills or your fellowship's kills in this zone.", ChatMessageType.Broadcast);
        }
    }
}
