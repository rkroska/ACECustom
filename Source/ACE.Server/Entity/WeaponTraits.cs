using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum.Properties;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>The traits a Salvage Bag can put on a T11+ weapon, as stored in PropertyInt.ZcWeaponTraits. The values are
    /// saved on items: never renumber one. Fillers use the low byte, banes the second.</summary>
    [Flags]
    public enum WeaponTraitFlags
    {
        None = 0,
        Scholar = 0x1,
        Fortunate = 0x2,
        Chronicler = 0x4,
        Impoverished = 0x100,
        Unlucky = 0x200,
        Feeble = 0x400,
        Vulnerable = 0x800,
    }

    /// <summary>One weapon trait: a bag-only filler or a bane. A trait has no grade and no band - it is on the weapon or it
    /// is not, and what it does is one Zone Control number (<see cref="WeaponTraits.SettingsAt"/>).</summary>
    public sealed class WeaponTrait
    {
        /// <summary>The trait's key wherever the bag code keys a property (a lock, a planned add). Inside the weapon key
        /// block (-11..-30) but NEVER written to the ZcModifiers record: the flags property is the only store.</summary>
        public required int Key { get; init; }
        public required WeaponTraitFlags Flag { get; init; }
        public required string Name { get; init; }
        /// <summary>Filler or Bane (ZoneStatResolver.BagRole). Required, like a card's.</summary>
        public required ZoneStatResolver.BagRole Role { get; init; }
        /// <summary>A filler's pick weight stat (bag_filler_weight_*); null on a bane (banes share bag_bane_chance evenly).</summary>
        public string WeightStat { get; init; }
        public bool IsBane => Role == ZoneStatResolver.BagRole.Bane;
    }

    /// <summary>
    /// Weapon traits (owner 2026-11-28, weapon crafting v2): the bag-only fillers Scholar, Fortunate and Chronicler, and the
    /// banes Impoverished, Unlucky, Feeble and Vulnerable. They never drop. A bag's add on a weapon lands a bane
    /// bag_bane_chance of the time (GearEssences.WeaponAddPool); the common bags remove both kinds.
    ///
    /// Every effect applies only while the weapon is WIELDED and its Zone power is not suppressed (the zone lock that turns
    /// its cards off turns its traits off too). With two weapons wielded a trait counts once: the larger value.
    ///   Scholar / Impoverished  - the kill XP a player RECEIVES, their own share of a fellowship or Zone Share kill
    ///                             included (never quest XP, never luminance, never a pet's bond XP): Player.GrantXP and
    ///                             Fellowship.ShareXpAmong.
    ///   Fortunate / Unlucky     - the per-kill Salvage Bag roll, for the kill's top damager, read at the kill:
    ///                             Creature.Die -> GearEssences.TryRollDrop.
    ///   Feeble                  - the health damage of a hit made with THAT weapon: a melee or missile hit (DamageEvent),
    ///                             a spell projectile or a weapon's Cast on Strike arc (SpellProjectile), a ring
    ///                             (Player.ApplyRingSpellAreaDamage).
    ///   Vulnerable              - the same three kinds of hit, taken by the wielder.
    ///   Chronicler              - counts the kills its wielder makes as the top damager (PropertyInt.ZcWeaponKills).
    /// NOT covered, on purpose: damage over time, and the direct life spells (Harm, Drain) - they have no projectile and
    /// their own damage paths.
    /// </summary>
    public static class WeaponTraits
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        // -20..-27: the trait keys. -23 is kept for a future cosmetic filler (Radiant).
        public const int ScholarKey = -20;
        public const int FortunateKey = -21;
        public const int ChroniclerKey = -22;
        public const int ImpoverishedKey = -24;
        public const int UnluckyKey = -25;
        public const int FeebleKey = -26;
        public const int VulnerableKey = -27;

        public static readonly WeaponTrait Scholar = new()
        { Key = ScholarKey, Flag = WeaponTraitFlags.Scholar, Name = "Scholar", Role = ZoneStatResolver.BagRole.Filler, WeightStat = ZoneStat.BagFillerWeightScholar };

        public static readonly WeaponTrait Fortunate = new()
        { Key = FortunateKey, Flag = WeaponTraitFlags.Fortunate, Name = "Fortunate", Role = ZoneStatResolver.BagRole.Filler, WeightStat = ZoneStat.BagFillerWeightFortunate };

        public static readonly WeaponTrait Chronicler = new()
        { Key = ChroniclerKey, Flag = WeaponTraitFlags.Chronicler, Name = "Chronicler", Role = ZoneStatResolver.BagRole.Filler, WeightStat = ZoneStat.BagFillerWeightChronicler };

        public static readonly WeaponTrait Impoverished = new()
        { Key = ImpoverishedKey, Flag = WeaponTraitFlags.Impoverished, Name = "Impoverished", Role = ZoneStatResolver.BagRole.Bane };

        public static readonly WeaponTrait Unlucky = new()
        { Key = UnluckyKey, Flag = WeaponTraitFlags.Unlucky, Name = "Unlucky", Role = ZoneStatResolver.BagRole.Bane };

        public static readonly WeaponTrait Feeble = new()
        { Key = FeebleKey, Flag = WeaponTraitFlags.Feeble, Name = "Feeble", Role = ZoneStatResolver.BagRole.Bane };

        public static readonly WeaponTrait Vulnerable = new()
        { Key = VulnerableKey, Flag = WeaponTraitFlags.Vulnerable, Name = "Vulnerable", Role = ZoneStatResolver.BagRole.Bane };

        /// <summary>Every trait, fillers first: the order a weapon's traits are listed in.</summary>
        public static readonly IReadOnlyList<WeaponTrait> All = new[] { Scholar, Fortunate, Chronicler, Impoverished, Unlucky, Feeble, Vulnerable };

        private static readonly WeaponTraitFlags KnownMask = All.Aggregate(WeaponTraitFlags.None, (m, t) => m | t.Flag);

        /// <summary>The default pick weight of a bag-only filler: Biting Strike's and Crushing Blow's loot chance.</summary>
        public const double DefaultFillerWeight = 0.18;

        /// <summary>The default chance a bag's add on a weapon is a bane: 1 in 3.</summary>
        public const double DefaultBaneChance = 1.0 / 3.0;

        public static bool TryGet(int key, out WeaponTrait trait)
        {
            foreach (var t in All)
                if (t.Key == key) { trait = t; return true; }
            trait = null;
            return false;
        }

        // -- the store ----------------------------------------------------------------------------

        /// <summary>The traits on <paramref name="wo"/> (bits this build does not know are ignored, and kept).</summary>
        public static WeaponTraitFlags FlagsOf(WorldObject wo)
            => (WeaponTraitFlags)(wo?.GetProperty(PropertyInt.ZcWeaponTraits) ?? 0) & KnownMask;

        public static bool Has(WorldObject wo, WeaponTrait trait) => (FlagsOf(wo) & trait.Flag) != 0;

        /// <summary>The traits on <paramref name="wo"/>, in <see cref="All"/> order.</summary>
        public static List<WeaponTrait> On(WorldObject wo)
        {
            var flags = FlagsOf(wo);
            var list = new List<WeaponTrait>();
            if (flags == WeaponTraitFlags.None)
                return list;
            foreach (var t in All)
                if ((flags & t.Flag) != 0)
                    list.Add(t);
            return list;
        }

        /// <summary>Puts <paramref name="trait"/> on or takes it off. Bits of a newer build are left as they are; the
        /// property is removed when nothing is left.</summary>
        public static void Set(WorldObject wo, WeaponTrait trait, bool on)
        {
            var raw = wo.GetProperty(PropertyInt.ZcWeaponTraits) ?? 0;
            var next = on ? raw | (int)trait.Flag : raw & ~(int)trait.Flag;
            if (next == raw)
                return;
            if (next == 0)
                wo.RemoveProperty(PropertyInt.ZcWeaponTraits);
            else
                wo.SetProperty(PropertyInt.ZcWeaponTraits, next);
        }

        // -- settings -------------------------------------------------------------------------------

        /// <summary>What each trait does, as fractions (0.05 = 5%).</summary>
        public readonly record struct TraitSettings(double ScholarXp, double FortunateBags, double ImpoverishedXp,
            double UnluckyBags, double FeebleDamage, double VulnerableDamage);

        /// <summary>The owner's numbers (2026-11-28): +5% kill XP, +1% bags; -10% kill XP, -5% bags, -3% damage dealt,
        /// +3% damage taken.</summary>
        public static readonly TraitSettings Defaults = new(0.05, 0.01, 0.10, 0.05, 0.03, 0.03);

        /// <summary>The trait sizes from a tier Default (<paramref name="p"/>, null = none). Unset or not a real number =
        /// the default. Each is held to 0..1: a penalty can't pass 100%, and a bonus can't more than double.</summary>
        internal static TraitSettings SettingsFrom(EvaluatedProfile p, int tier)
        {
            double Read(string stat, double fallback)
            {
                var v = p?.GetT(stat, fallback, tier) ?? fallback;
                if (!double.IsFinite(v))
                    return fallback;
                return v <= 0.0 ? 0.0 : Math.Min(v, 1.0);   // not Math.Clamp: it keeps the sign of -0, which then prints "+-0%"
            }
            var d = Defaults;
            return new TraitSettings(
                Read(ZoneStat.BagTraitScholarXp, d.ScholarXp), Read(ZoneStat.BagTraitFortunateBags, d.FortunateBags),
                Read(ZoneStat.BagTraitImpoverishedXp, d.ImpoverishedXp), Read(ZoneStat.BagTraitUnluckyBags, d.UnluckyBags),
                Read(ZoneStat.BagTraitFeebleDamage, d.FeebleDamage), Read(ZoneStat.BagTraitVulnerableDamage, d.VulnerableDamage));
        }

        /// <summary>How long a hit, a kill or an appraisal reuses a tier's trait sizes. Building the tier profile is the
        /// expensive part and Feeble / Vulnerable are read per hit; an admin change lands within this.</summary>
        private const long SettingsCacheForMs = 10_000;

        /// <summary>Tier -> its trait sizes and when they were read, in <see cref="Environment.TickCount64"/> milliseconds:
        /// elapsed time, so a change of the host clock can not stretch the cache.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (TraitSettings Settings, long AtMs)> SettingsCache = new();

        /// <summary>The trait sizes of <paramref name="tier"/>'s Default, cached for a few seconds.</summary>
        public static TraitSettings SettingsAt(int tier)
        {
            var now = Environment.TickCount64;
            if (SettingsCache.TryGetValue(tier, out var hit) && now - hit.AtMs < SettingsCacheForMs)
                return hit.Settings;
            var s = SettingsFrom(GearEssences.TierDefaultProfile(tier), tier);
            SettingsCache[tier] = (s, now);
            return s;
        }

        /// <summary>The size of <paramref name="trait"/> under <paramref name="s"/>; 0 for Chronicler (it has none).</summary>
        internal static double SizeOf(WeaponTrait trait, TraitSettings s)
        {
            if (trait == Scholar) return s.ScholarXp;
            if (trait == Fortunate) return s.FortunateBags;
            if (trait == Impoverished) return s.ImpoverishedXp;
            if (trait == Unlucky) return s.UnluckyBags;
            if (trait == Feeble) return s.FeebleDamage;
            if (trait == Vulnerable) return s.VulnerableDamage;
            return 0.0;
        }

        // -- text -----------------------------------------------------------------------------------

        private static string Pct(double fraction) => FormattableString.Invariant($"{fraction * 100:0.##}%");

        /// <summary>What <paramref name="trait"/> does, as the player reads it: "+5% kill XP". <paramref name="kills"/> is
        /// only used by Chronicler.</summary>
        public static string Effect(WeaponTrait trait, TraitSettings s, int kills = 0)
        {
            if (trait == Scholar) return $"+{Pct(s.ScholarXp)} kill XP";
            if (trait == Fortunate) return $"+{Pct(s.FortunateBags)} Salvage Bag drops";
            if (trait == Chronicler) return FormattableString.Invariant($"{kills:N0} slain");
            if (trait == Impoverished) return $"-{Pct(s.ImpoverishedXp)} kill XP";
            if (trait == Unlucky) return $"-{Pct(s.UnluckyBags)} Salvage Bag drops";
            if (trait == Feeble) return $"-{Pct(s.FeebleDamage)} damage dealt";
            if (trait == Vulnerable) return $"+{Pct(s.VulnerableDamage)} damage taken";
            return "";
        }

        /// <summary>A trait in chat, like a card: "Scholar (+5% kill XP)", "Feeble, a bane (-3% damage dealt)".</summary>
        public static string Describe(WorldObject wo, WeaponTrait trait)
        {
            var s = SettingsAt(ZoneStatResolver.TierOf(wo));
            var kills = wo?.GetProperty(PropertyInt.ZcWeaponKills) ?? 0;
            return $"{(trait.IsBane ? trait.Name + ", a bane" : trait.Name)} ({Effect(trait, s, kills)})";
        }

        /// <summary>The marker on a trait's appraisal line while the weapon's Zone power is suppressed where its holder stands.</summary>
        public const string OffHereMarker = " (off here)";

        /// <summary>The appraisal bullets for the traits on <paramref name="weapon"/>: "- Scholar: +5% kill XP",
        /// "- Bane, Feeble: -3% damage dealt". <paramref name="locked"/> = the zone lock is on for this weapon here.</summary>
        public static List<string> AppraisalLines(WorldObject weapon, bool locked)
            => FlagsOf(weapon) == WeaponTraitFlags.None ? new List<string>() : AppraisalLines(weapon, locked, SettingsAt(ZoneStatResolver.TierOf(weapon)));

        /// <summary><see cref="AppraisalLines(WorldObject, bool)"/> with the sizes given (the tier's are not looked up).</summary>
        internal static List<string> AppraisalLines(WorldObject weapon, bool locked, TraitSettings s)
        {
            var traits = On(weapon);
            var lines = new List<string>(traits.Count);
            if (traits.Count == 0)
                return lines;
            var kills = weapon.GetProperty(PropertyInt.ZcWeaponKills) ?? 0;
            foreach (var t in traits)
            {
                // Chronicler's count is a fact about the weapon, so it never reads "off": only the counting pauses
                var off = locked && t != Chronicler ? OffHereMarker : "";
                lines.Add($"- {(t.IsBane ? "Bane, " + t.Name : t.Name)}: {Effect(t, s, kills)}{off}");
            }
            return lines;
        }

        // -- effects --------------------------------------------------------------------------------
        // Every effect reads only the weapons its wielder HOLDS whose Zone power is on where they stand. The pure halves
        // (flags + sizes in, a multiplier out) are what the tests pin; the live halves only gather the weapons.

        /// <summary>1 + bonus - penalty, never below 0: the multiplier of a trait pair (Scholar / Impoverished, Fortunate /
        /// Unlucky; Feeble alone is 1 - penalty).</summary>
        internal static double Net(double bonus, double penalty) => Math.Max(0.0, 1.0 + bonus - penalty);

        /// <summary>The largest <paramref name="size"/> among the weapons that carry <paramref name="flag"/>; 0 = none. A
        /// trait on two wielded weapons counts once: the larger value.</summary>
        internal static double Largest(IReadOnlyList<(WeaponTraitFlags Flags, TraitSettings Settings)> weapons, WeaponTraitFlags flag, Func<TraitSettings, double> size)
        {
            var best = 0.0;
            if (weapons == null)
                return best;
            foreach (var (flags, settings) in weapons)
                if ((flags & flag) != 0)
                    best = Math.Max(best, size(settings));
            return best;
        }

        /// <summary>The kill XP multiplier of a set of wielded weapons: Scholar up, Impoverished down.</summary>
        internal static double KillXpMultiplier(IReadOnlyList<(WeaponTraitFlags Flags, TraitSettings Settings)> weapons)
            => Net(Largest(weapons, WeaponTraitFlags.Scholar, static s => s.ScholarXp), Largest(weapons, WeaponTraitFlags.Impoverished, static s => s.ImpoverishedXp));

        /// <summary>The Salvage Bag drop-chance multiplier of a set of wielded weapons: Fortunate up, Unlucky down.</summary>
        internal static double BagDropMultiplier(IReadOnlyList<(WeaponTraitFlags Flags, TraitSettings Settings)> weapons)
            => Net(Largest(weapons, WeaponTraitFlags.Fortunate, static s => s.FortunateBags), Largest(weapons, WeaponTraitFlags.Unlucky, static s => s.UnluckyBags));

        /// <summary>The damage multiplier of a hit made with a weapon that carries <paramref name="flags"/>: Feeble lowers it.</summary>
        internal static float FeebleMod(WeaponTraitFlags flags, TraitSettings s)
            => (flags & WeaponTraitFlags.Feeble) != 0 ? (float)Net(0.0, s.FeebleDamage) : 1.0f;

        /// <summary>The multiplier on damage taken by the wielder of these weapons: Vulnerable raises it.</summary>
        internal static float VulnerableMod(IReadOnlyList<(WeaponTraitFlags Flags, TraitSettings Settings)> weapons)
            => (float)(1.0 + Largest(weapons, WeaponTraitFlags.Vulnerable, static s => s.VulnerableDamage));

        /// <summary>The wielded weapons of <paramref name="wielder"/> that carry any of <paramref name="wanted"/> and whose
        /// Zone power is on here, with their tier's sizes. Null when there is none (the usual case: no list is made). The
        /// flag test comes first, so a weapon without the trait costs one type check and one property read.</summary>
        private static List<(WeaponTraitFlags Flags, TraitSettings Settings)> ActiveWeapons(Creature wielder, WeaponTraitFlags wanted)
        {
            List<(WeaponTraitFlags, TraitSettings)> list = null;
            if (wielder == null)
                return null;
            foreach (var wo in wielder.EquippedObjects.Values)
            {
                if (!GearEssences.IsWeapon(wo))
                    continue;
                var flags = FlagsOf(wo);
                if ((flags & wanted) == 0 || WorldObject.ZcPowerSuppressed(wo, wielder))
                    continue;
                (list ??= new List<(WeaponTraitFlags, TraitSettings)>()).Add((flags, SettingsAt(ZoneStatResolver.TierOf(wo))));
            }
            return list;
        }

        /// <summary>The kill XP multiplier from <paramref name="player"/>'s wielded weapons: Scholar up, Impoverished down.</summary>
        public static double KillXpMultiplier(Player player)
        {
            var weapons = ActiveWeapons(player, WeaponTraitFlags.Scholar | WeaponTraitFlags.Impoverished);
            return weapons == null ? 1.0 : KillXpMultiplier(weapons);
        }

        /// <summary>
        /// <paramref name="amount"/> of kill XP as <paramref name="recipient"/> receives it: times their own Scholar /
        /// Impoverished multiplier. PER RECIPIENT - each player's own share of a kill, a fellowship or Zone Share member's
        /// included - so a bane never taxes the fellows and a fellow's own trait is never skipped (review 2026-11-28).
        /// Called on the recipient's own thread. A failed read costs the kill nothing: the amount comes back unchanged.
        /// </summary>
        public static long ScaleKillXp(long amount, Player recipient)
        {
            if (amount <= 0 || recipient == null)
                return amount;
            double mult;
            try { mult = KillXpMultiplier(recipient); }
            catch (Exception ex)
            {
                log.Warn($"[WEAPON TRAITS] kill XP multiplier of {recipient.Name} could not be read, XP unchanged: {ex.Message}");
                return amount;
            }
            return ScaleAmount(amount, mult);
        }

        /// <summary><paramref name="amount"/> times <paramref name="mult"/>, rounded, saturating at long.MaxValue. A multiplier
        /// of exactly 1, or one that is not a real number, leaves the amount as it is.</summary>
        internal static long ScaleAmount(long amount, double mult)
        {
            if (mult == 1.0 || !double.IsFinite(mult))
                return amount;
            var scaled = Math.Round(amount * Math.Max(0.0, mult));
            return scaled >= 9.2233720368547748E18 ? long.MaxValue : (long)scaled;
        }

        /// <summary>The Salvage Bag drop-chance multiplier from <paramref name="player"/>'s wielded weapons: Fortunate up,
        /// Unlucky down.</summary>
        public static double BagDropMultiplier(Player player)
        {
            var weapons = ActiveWeapons(player, WeaponTraitFlags.Fortunate | WeaponTraitFlags.Unlucky);
            return weapons == null ? 1.0 : BagDropMultiplier(weapons);
        }

        /// <summary>The damage multiplier of a hit made with <paramref name="weapon"/> by <paramref name="wielder"/>: Feeble
        /// lowers it. 1 for any weapon without the bane (one property read), for a monster's weapon, and where the weapon's
        /// Zone power is off.</summary>
        public static float DamageDealtMod(WorldObject weapon, Creature wielder)
        {
            if (weapon == null || !(wielder is Player))
                return 1.0f;
            var flags = FlagsOf(weapon);
            if ((flags & WeaponTraitFlags.Feeble) == 0 || WorldObject.ZcPowerSuppressed(weapon, wielder))
                return 1.0f;
            return FeebleMod(flags, SettingsAt(ZoneStatResolver.TierOf(weapon)));
        }

        /// <summary>The multiplier on damage <paramref name="defender"/> takes from a hit: Vulnerable on a wielded weapon
        /// raises it. 1 for anyone who is not a player. Read per hit taken: no allocation unless a wielded weapon carries
        /// the bane.</summary>
        public static float DamageTakenMod(Creature defender)
        {
            if (!(defender is Player))
                return 1.0f;
            var weapons = ActiveWeapons(defender, WeaponTraitFlags.Vulnerable);
            return weapons == null ? 1.0f : VulnerableMod(weapons);
        }

        /// <summary>Chronicler: the wielded weapons that count a kill made NOW - they carry the trait and their Zone power is
        /// on. Read at the kill, like the bag multiplier, so a weapon swapped in before the count runs on the killer's
        /// thread takes no kill it did not make (reviews 2026-11-28). Null when there is none - the usual case, and then
        /// nothing is queued.</summary>
        public static List<WorldObject> ChroniclerWeapons(Player killer)
        {
            if (killer == null)
                return null;
            List<WorldObject> list = null;
            foreach (var wo in killer.EquippedObjects.Values)
                if (GearEssences.IsWeapon(wo) && (FlagsOf(wo) & WeaponTraitFlags.Chronicler) != 0 && !WorldObject.ZcPowerSuppressed(wo, killer))
                    (list ??= new List<WorldObject>()).Add(wo);
            return list;
        }

        /// <summary>Chronicler: one more kill on each weapon captured at the kill (<see cref="ChroniclerWeapons"/>). Called on
        /// the killer's own thread. A weapon that has left the killer since - traded, dropped, destroyed - is skipped: it is
        /// no longer this thread's to write. One that only went back into the pack still counts its kill.</summary>
        public static void CountKill(Player killer, List<WorldObject> weapons)
        {
            if (killer == null || weapons == null)
                return;
            foreach (var wo in weapons)
            {
                if (wo == null || killer.FindObject(wo.Guid.Full, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems) == null)
                    continue;
                wo.SetProperty(PropertyInt.ZcWeaponKills, NextKillCount(wo.GetProperty(PropertyInt.ZcWeaponKills)));
            }
        }

        /// <summary>A weapon's kill count after one more kill: stops at int.MaxValue; a missing or negative count starts at 1. Pure.</summary>
        internal static int NextKillCount(int? kills)
            => kills is int k && k > 0 ? (k < int.MaxValue ? k + 1 : int.MaxValue) : 1;
    }
}
