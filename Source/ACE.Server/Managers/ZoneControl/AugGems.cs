using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using log4net;

using ACE.Common;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// Earned augmentation gems (owner 2026-12-04: "we want to go back to dropped gems"). With '/zonecontrol triune gemloot on'
    /// every hunting aug gain - the Creature / Item / Life rewards, the kill roll, the T11-T14 pool and the T15+ attack-skill
    /// gains - drops as a gem in the top damager's corpse instead of adding +1 straight onto the aug, at the same pace:
    ///   - one gem per aug: Gem of Creature / Item / Life Augmentation (98760550-98760552) and the attack-school gems
    ///     (Gem of War / Void / Melee / Missile Augmentation, and Gem of Summon Augmentation 98760553 since 2026-12-14,
    ///     SchoolGems);
    ///   - a gem is stamped with its earner and the tier it dropped at. It adds +1 for its earner while that aug is under the
    ///     end of the gem's own tier (Ceiling); one that can never add anything again crumbles, and so does anyone else's;
    ///   - an earned gem is bound to its earner (owner 2026-12-05, Protect): sticky attuned, bonded and not sellable. It cannot
    ///     be dropped, given, traded, stored, sold or handed to any NPC, the Town Crier included - only used;
    ///   - while gems drop, the rewards decide with each aug's count PLUS the earner's own gems of it, carried or held by the
    ///     server (EarnCounts): an aug whose gems already fill the tier is full, exactly as if they had been used;
    ///   - held gems count as used for pay too (owner 2026-12-05): the tier the dip and the rare odds pay a player as
    ///     (TierHitGate.PayTier, HeldCounts), and a luminance buy of an aug waits until its gems are used (UseGemsFirstLine);
    ///   - gems the corpse never gets - no corpse, a full one, one placed nowhere, a creature gone before its corpse is made -
    ///     go to their earner instead (Hand, AddToCorpse, RescueFromCorpse, OnVictimGone), and so do the gems still in a
    ///     monster corpse when it rots or its landblock unloads (Corpse.Destroy) and anyone else's gems taken off a corpse
    ///     (SendHomeOnPickup). Gems that cannot reach their earner's pack - offline, or no room - the server holds on the
    ///     character and gives at its next login (PropertyString.AugGemsOwed, PayOwedSoon): none is thrown away, and none is
    ///     put on the ground;
    ///   - gems stack to 1,000 with one earner and tier per stack (the stacking of PR #624);
    ///   - using a gem, or every gem with /usegems, asks Yes / No first and says what the gems save: the luminance the luminance
    ///     NPC would charge for the same augs bought one 1x gem at a time from the player's count (its own price rule, read from
    ///     its own gems), and the Enlightened Coins the Ancient Statue charges for those 1x gems.
    /// </summary>
    public static class AugGems
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public sealed class Kind
        {
            /// <summary>The aug as players read it, and the message of the luminance NPC's 1x gem for it ("Creature").</summary>
            public string Name;
            public uint GemWcid;
            public string GemName;
            /// <summary>This aug's index in AugPool.Counters (its count, power, tier end and price steps).</summary>
            public int Counter;
            public bool IsSchool;
            /// <summary>The luminance NPC's 1x gem for this aug: its Use emote holds the price, the Ancient Statue sells it.</summary>
            public uint PurchaseGemWcid;
            /// <summary>The Ancient Statue's price of that gem (the Aug Planner's GEM_COINS), used only when the weenies cannot be
            /// read.</summary>
            public long FallbackCoins;

            public AugPool.Counter Aug => AugPool.Counters[Counter];
        }

        public const uint CreatureGemWcid = 98760550;
        public const uint ItemGemWcid = 98760551;
        public const uint LifeGemWcid = 98760552;
        /// <summary>Gem of Summon Augmentation (2026-12-14): Summon is an attack school since then.</summary>
        public const uint SummonGemWcid = 98760553;

        /// <summary>The Ancient Statue of unknown origin: sells the luminance NPC's gems for Enlightened Coins.</summary>
        public const uint AncientStatueWcid = 300002;
        public const uint EnlightenedCoinWcid = 300004;

        /// <summary>The eight gems, in AugPool.Counters order. The attack-school gems are SchoolGems.Schools' (tested).</summary>
        public static readonly Kind[] Kinds =
        {
            new Kind { Name = "Creature", GemWcid = CreatureGemWcid, GemName = "Gem of Creature Augmentation", Counter = 0, PurchaseGemWcid = 300005, FallbackCoins = 3 },
            new Kind { Name = "Item",     GemWcid = ItemGemWcid,     GemName = "Gem of Item Augmentation",     Counter = 1, PurchaseGemWcid = 300006, FallbackCoins = 18 },
            new Kind { Name = "Life",     GemWcid = LifeGemWcid,     GemName = "Gem of Life Augmentation",     Counter = 2, PurchaseGemWcid = 300007, FallbackCoins = 12 },
            new Kind { Name = "War",      GemWcid = 777700052, GemName = "Gem of War Augmentation",     Counter = 3, IsSchool = true, PurchaseGemWcid = 300008,  FallbackCoins = 5 },
            new Kind { Name = "Void",     GemWcid = 777700057, GemName = "Gem of Void Augmentation",    Counter = 4, IsSchool = true, PurchaseGemWcid = 300009,  FallbackCoins = 5 },
            new Kind { Name = "Melee",    GemWcid = 777700062, GemName = "Gem of Melee Augmentation",   Counter = 5, IsSchool = true, PurchaseGemWcid = 2003002, FallbackCoins = 5 },
            new Kind { Name = "Missile",  GemWcid = 777700067, GemName = "Gem of Missile Augmentation", Counter = 6, IsSchool = true, PurchaseGemWcid = 2003003, FallbackCoins = 5 },
            new Kind { Name = "Summon",   GemWcid = SummonGemWcid, GemName = "Gem of Summon Augmentation", Counter = 7, IsSchool = true, PurchaseGemWcid = 2003001, FallbackCoins = 36 },
        };

        /// <summary>The index in Kinds of the gem with this wcid, or -1.</summary>
        public static int IndexOfGem(uint wcid) => Array.FindIndex(Kinds, k => k.GemWcid == wcid);

        public static Kind ForGem(uint wcid)
        {
            var i = IndexOfGem(wcid);
            return i < 0 ? null : Kinds[i];
        }

        /// <summary>True for an augmentation gem of any kind (earned, or an old unstamped one).</summary>
        public static bool IsAugGem(WorldObject wo) => wo != null && IndexOfGem(wo.WeenieClassId) >= 0;

        /// <summary>The AugPool.Counters index of the aug that this count property is, or -1.</summary>
        public static int CounterOf(PropertyInt64 augProperty) => Array.FindIndex(AugPool.Counters, c => c.AugProperty == augProperty);

        /// <summary>What a retired gem (an unstamped one) says when used (owner 2026-11-22). It stays put.</summary>
        public const string RetiredGemLine = "This gem is no longer used. Its power now lives in your augmentations.";

        /// <summary>Text the client shows, made printable 7-bit ASCII: any other character - control characters such as a
        /// carriage return included - becomes '?' (a player name can hold them, and the appraisal panel cannot draw them).
        /// Pure, tested.</summary>
        public static string AsciiOnly(string text) => text == null ? null : new string(text.Select(c => c >= ' ' && c <= '~' ? c : '?').ToArray());

        // ---- the stamp -------------------------------------------------------------------------------------------------

        /// <summary>The earned stamp of a gem: (earner guid, tier), or null for a gem that was never earned (an old vendor gem).</summary>
        public static (uint Earner, int Tier)? Stamp(WorldObject gem)
        {
            var tier = gem?.GetProperty(PropertyInt.EarnedGemTier) ?? 0;
            var earner = gem?.AllowedActivator ?? 0;
            return tier > 0 && earner != 0 ? (earner, tier) : null;
        }

        /// <summary>
        /// The aug count a gem earned at <paramref name="tier"/> can raise its aug to: the end of that tier, where the rewards
        /// stop (AugPool.Target: Creature 7,000 at T16, the rest 5,000). An attack school at T15+ also reaches the T15+ gem
        /// ceiling (TriuneEarning.GemCeiling, the same number with the default rows), so a gem from either path always counts.
        /// </summary>
        public static long Ceiling(TriuneEarning.Config cfg, int tier, Kind k)
        {
            var end = AugPool.Target(cfg, tier, k.Aug);
            return k.IsSchool && !TriuneEarning.IsDripTier(tier) ? Math.Max(end, TriuneEarning.GemCeiling(cfg, tier)) : end;
        }

        // ---- bound to the earner (owner 2026-12-05: sticky attuned, bonded, never sold, trashed, given to the Town Crier or
        // destroyed) ------------------------------------------------------------------------------------------------------------
        //
        // An earned gem leaves its earner only by being used. On the gem itself (Protect, on every gem made or met):
        //   - sticky attuned: no drop, no split onto the ground, no give or trade, no chest, house storage or any container that
        //     is not the player's own (Player_Inventory's attuned checks), and no accept-everything NPC such as the Town Crier;
        //   - bonded: kept on death, so never left in the player's corpse;
        //   - not sellable.
        // And around it: no NPC takes one at all - a collector, a community goal, a forge smith, a Give emote - nor a pack holding
        // one, whose contents would go with it (Player.GiveObjectToNPC); no vendor buys one (Player.VerifySellItems); the server
        // holds new gems a full pack cannot take instead of dropping them at the feet (GiveToPlayer); a monster corpse that rots
        // or unloads gives the gems still in it to their earners (Corpse.Destroy, RescueFromCorpse); someone else's gem taken off
        // a corpse goes to its earner (SendHomeOnPickup). Old unstamped (retired) gems keep their weenie's rules, so they can
        // still be cleared out. A gem crumbles only when it can never add anything again (its earner uses or loots it) or when
        // someone else uses it - one that reached another pack before gems were bound.

        /// <summary>An earned (stamped) augmentation gem: one with an earner and a tier.</summary>
        public static bool IsEarnedGem(WorldObject wo) => IsAugGem(wo) && Stamp(wo) != null;

        /// <summary>An earned gem, or a pack holding one: what no NPC and no vendor takes.</summary>
        public static bool HoldsEarnedGem(WorldObject wo)
            => IsEarnedGem(wo) || (wo is Container pack && pack.Inventory.Values.Any(HoldsEarnedGem));

        /// <summary>This player's own earned gem, or a pack holding one (RefreshCardSoon).</summary>
        public static bool HoldsOwnEarnedGem(Player player, WorldObject wo)
            => player != null && ((IsAugGem(wo) && Stamp(wo)?.Earner == player.Guid.Full)
                || (wo is Container pack && pack.Inventory.Values.Any(i => HoldsOwnEarnedGem(player, i))));

        /// <summary>
        /// Binds an earned gem to its earner: sticky attuned, bonded (a Sticky bond is kept) and not sellable. On every gem the
        /// server makes or meets (MakeStackable, MakeGems, CopyStamp); idempotent. An unstamped (retired) gem is left as its
        /// weenie made it. True when anything changed. Tested.
        /// </summary>
        public static bool Protect(WorldObject gem)
        {
            if (!IsEarnedGem(gem))
                return false;
            var changed = false;
            if ((gem.Attuned ?? AttunedStatus.Normal) < AttunedStatus.Sticky)
            {
                gem.Attuned = AttunedStatus.Sticky;
                changed = true;
            }
            if ((gem.Bonded ?? BondedStatus.Normal) < BondedStatus.Bonded)
            {
                gem.Bonded = BondedStatus.Bonded;
                changed = true;
            }
            if (gem.IsSellable)
            {
                gem.IsSellable = false;
                changed = true;
            }
            return changed;
        }

        /// <summary>What a player is told when an NPC is offered an earned gem, or a pack holding one (ASCII; tested).</summary>
        public static string NoGiveLine(string packName)
            => packName == null
                ? "Augmentation gems are bound to the one who earned them. Use them with /usegems."
                : $"Take the augmentation gems out of the {AsciiOnly(packName)} first - they are bound to you.";

        /// <summary>What a looter is told when someone else's earned gem they took off a corpse goes to its earner instead (ASCII;
        /// tested). <paramref name="earner"/> null: the name could not be read.</summary>
        public static string SentHomeLine(long count, string earner)
        {
            var who = string.IsNullOrWhiteSpace(earner) ? "someone else" : AsciiOnly(earner);
            return count == 1
                ? $"That augmentation gem was earned by {who}, so it went to them."
                : $"Those {Num(count)} augmentation gems were earned by {who}, so they went to them.";
        }

        /// <summary>The earner's name from a gem's "Earned by X." line (MakeGems), or null. Pure, tested.</summary>
        public static string EarnerNameFrom(string earnedBy)
        {
            const string prefix = "Earned by ";
            if (earnedBy == null || !earnedBy.StartsWith(prefix, StringComparison.Ordinal))
                return null;
            var name = earnedBy.Substring(prefix.Length).Trim();
            if (name.EndsWith(".", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - 1).TrimEnd();
            return name.Length > 0 ? name : null;
        }

        // ---- stacks of 1,000 (PR #624's stacking, every gem) -------------------------------------------------------------

        /// <summary>The most gems one stack holds.</summary>
        public const int MaxStack = 1000;

        /// <summary>Lets a gem stack to MaxStack, and binds an earned one to its earner (Protect). Set on every gem the server
        /// makes or meets - the drop, a split, a merge, the login pass over the packs - so gems made before the world SQL raised
        /// the weenies stack too, and gems made before 2026-12-05 are bound as well.</summary>
        public static void MakeStackable(WorldObject gem)
        {
            if (gem is Stackable && IsAugGem(gem) && (gem.MaxStackSize ?? 1) < MaxStack)
                gem.MaxStackSize = (ushort)MaxStack;
            Protect(gem);
        }

        /// <summary>Can gems with these two stamps share a stack? Only the same earner and the same tier: a merge keeps the
        /// target's stamp, so anything else would move gems to another tier's end or to another earner. Unstamped (retired)
        /// gems only stack with each other. Pure, tested.</summary>
        public static bool StampsMatch((uint Earner, int Tier)? a, (uint Earner, int Tier)? b)
            => a.HasValue == b.HasValue && (!a.HasValue || (a.Value.Earner == b.Value.Earner && a.Value.Tier == b.Value.Tier));

        /// <summary>May <paramref name="source"/> merge into <paramref name="target"/>? Items that are not augmentation gems are
        /// not this rule's business (true); a gem only joins the same aug's gems with the same stamp.</summary>
        public static bool StacksMatch(WorldObject source, WorldObject target)
        {
            if (!IsAugGem(source) && !IsAugGem(target))
                return true;
            return source != null && target != null && source.WeenieClassId == target.WeenieClassId && StampsMatch(Stamp(source), Stamp(target));
        }

        /// <summary>A stack this player carries that can take <paramref name="amount"/> more of <paramref name="gem"/>: the same
        /// aug and stamp, room left, not the gem itself and not offered in a trade. Null when there is none.</summary>
        public static WorldObject FindStackFor(Player player, WorldObject gem, int amount)
        {
            if (player == null || !IsAugGem(gem))
                return null;
            foreach (var stack in player.GetInventoryItemsOfWCID(gem.WeenieClassId))
            {
                if (stack == gem || stack.IsDestroyed || !(stack is Stackable) || !StampsMatch(Stamp(stack), Stamp(gem)))
                    continue;
                if (player.IsTrading && (player.ItemsInTradeWindow.Contains(stack.Guid) || (stack.Container != null && player.ItemsInTradeWindow.Contains(stack.Container.Guid))))
                    continue;
                if ((stack.StackSize ?? 1) + amount > MaxStack)
                    continue;
                MakeStackable(stack);
                return stack;
            }
            return null;
        }

        /// <summary>Copies a gem's stamp (earner, tier, the "Earned by" line, its name), its stack limit and its binding onto a
        /// stack split off it: a split makes the new stack from the weenie, which knows none of them.</summary>
        public static void CopyStamp(WorldObject from, WorldObject to)
        {
            if (from == null || to == null || !IsAugGem(from) || to.WeenieClassId != from.WeenieClassId)
                return;
            MakeStackable(to);
            var stamp = Stamp(from);
            if (stamp == null)
                return;   // an unstamped (retired) gem splits into one just like it
            to.AllowedActivator = from.AllowedActivator;
            to.SetProperty(PropertyInt.EarnedGemTier, stamp.Value.Tier);
            var earnedBy = from.GetProperty(PropertyString.LongDesc);
            if (earnedBy != null)
                to.SetProperty(PropertyString.LongDesc, AsciiOnly(earnedBy));
            if (to.Name != from.Name)
                to.Name = from.Name;
            Protect(to);   // stamped only now: bound like the stack it came off
        }

        /// <summary>The stack sizes <paramref name="count"/> gems are made in: full stacks of <paramref name="perStack"/>, then
        /// the rest. Pure, tested.</summary>
        public static List<int> StackSizes(long count, int perStack)
        {
            var sizes = new List<int>();
            perStack = Math.Max(1, perStack);
            for (var left = count; left > 0; left -= perStack)
                sizes.Add((int)Math.Min(left, perStack));
            return sizes;
        }

        // ---- what the rewards decide with while gems drop ----------------------------------------------------------------

        /// <summary>
        /// How far a count reaches once these piles of gems are used in the best order - lowest end first, each pile adding
        /// only until its own end (a pile whose end the count already passed adds nothing). Pure, tested.
        /// </summary>
        public static long Reach(long count, IEnumerable<(long Ceiling, long Count)> piles)
        {
            var reach = count;
            foreach (var p in piles.Where(p => p.Count > 0).OrderBy(p => p.Ceiling))
                if (reach < p.Ceiling)
                    reach = Math.Min(p.Ceiling, reach + p.Count);
            return reach;
        }

        /// <summary>The player's own earned gems by aug (Kinds order): one (end, how many) pile per stack they carry, every gem
        /// counted, and one per pile the server holds for them (HeldPiles, owner 2026-12-05): a full pack makes the server hold
        /// new gems instead of dropping them at the feet, and a held gem is as sure to arrive as a carried one.</summary>
        private static List<(long Ceiling, long Count)>[] CarriedPiles(Player player, TriuneEarning.Config cfg, WorldObject except = null)
        {
            var piles = new List<(long Ceiling, long Count)>[Kinds.Length];
            for (var i = 0; i < piles.Length; i++)
                piles[i] = new List<(long Ceiling, long Count)>();

            foreach (var item in player.GetAllPossessions())
            {
                if (item == except)
                    continue;
                var i = IndexOfGem(item.WeenieClassId);
                if (i < 0)
                    continue;
                var stamp = Stamp(item);
                if (stamp == null || stamp.Value.Earner != player.Guid.Full)
                    continue;
                piles[i].Add((Ceiling(cfg, stamp.Value.Tier, Kinds[i]), item.StackSize ?? 1));
            }

            foreach (var o in HeldPiles(player))
            {
                var i = IndexOfGem(o.Wcid);
                if (i >= 0 && o.Tier > 0 && o.Count > 0)
                    piles[i].Add((Ceiling(cfg, o.Tier, Kinds[i]), o.Count));
            }
            return piles;
        }

        /// <summary>
        /// The counts the hunting rewards decide with (AugPool.Counters order). Without gem drops: each aug's count as power
        /// reads it. With 'gemloot on': that count plus how far the player's own gems of that aug reach - carried, or held by the
        /// server (CarriedPiles) - plus the gems this kill has dropped so far (<paramref name="drop"/>), so an aug is full once
        /// its gems fill it, as if used. Gems still lying in a corpse do not count.
        /// </summary>
        public static long[] EarnCounts(Player player, TriuneEarning.Config cfg, Drop drop = null)
        {
            var counts = AugPool.Counters.Select(c => c.Power(player)).ToArray();
            if (cfg == null || !cfg.GemsAsLoot)
                return counts;

            var piles = CarriedPiles(player, cfg);
            for (var i = 0; i < Kinds.Length; i++)
            {
                var k = Kinds[i];
                if (drop != null && drop.Gems[k.Counter] > 0)
                    piles[i].Add((Ceiling(cfg, drop.Tier, k), drop.Gems[k.Counter]));
                counts[k.Counter] = Reach(counts[k.Counter], piles[i]);
            }
            return counts;
        }

        // ---- held gems count as used: pay and luminance buys (owner 2026-12-05) ----------------------------------------------
        //
        // A gem a player holds is a +1 already earned. Two more places read it as used:
        //   - the tier a player is PAID as (TierHitGate.PayTier: the tier dip on coins, kill tasks and bounties, and the rare
        //     odds). Holding the gems that finish a tier no longer keeps a player paid in full there ("tier parking"). Hunting
        //     progress, the hit gate and the portals still read used augs only: the gems must be used to fight the next tier;
        //   - a luminance buy of an aug (EmoteManager.CheckAugmentationCap): refused while the player carries gems that can still
        //     raise it. The T11-T14 pool values each gem at the slot it fills as if used, so a buy made under carried gems pushed
        //     them up into dearer slots (Creature x8 -> x16 at 4,750 and x16 -> x24 at 5,250; Life and the attack skills x16 -> x24
        //     at 3,750).

        /// <summary>The player's own earned gems as last read on their thread: each aug's count then, and its (stamp tier, how
        /// many) piles, Kinds order. Never changed once made, so any thread may read it.</summary>
        private sealed class HeldSeen
        {
            public readonly long[] Power;
            public readonly (int Tier, long Count)[][] Piles;

            public HeldSeen(long[] power, (int Tier, long Count)[][] piles)
            {
                Power = power;
                Piles = piles;
            }
        }

        private static readonly ConditionalWeakTable<Player, HeldSeen> LastHeld = new();

        /// <summary>Reads the player's own earned gems from their packs, and remembers them for reads off their thread. On the
        /// player's thread only.</summary>
        private static HeldSeen ReadHeld(Player player)
        {
            var piles = new List<(int Tier, long Count)>[Kinds.Length];
            for (var i = 0; i < piles.Length; i++)
                piles[i] = new List<(int Tier, long Count)>();

            foreach (var item in player.GetAllPossessions())
            {
                var i = IndexOfGem(item.WeenieClassId);
                if (i < 0)
                    continue;
                var stamp = Stamp(item);
                if (stamp == null || stamp.Value.Earner != player.Guid.Full)
                    continue;
                piles[i].Add((stamp.Value.Tier, item.StackSize ?? 1));
            }

            var seen = new HeldSeen(Kinds.Select(k => k.Aug.Power(player)).ToArray(), piles.Select(p => p.ToArray()).ToArray());
            LastHeld.AddOrUpdate(player, seen);
            return seen;
        }

        /// <summary>Remembers the gems the player carries now, for the pay tier and luminance buys read off their thread: after a
        /// gem moves, a use, a delivery, a luminance buy, at login. On the player's thread only. Never throws (CodeRabbit #665:
        /// a delivery calls it before holding what it could not give): a reading that fails is dropped, so reads off the
        /// player's thread count the held piles alone until the next good one.</summary>
        public static void NoteHeld(Player player)
        {
            if (player == null)
                return;
            try
            {
                ReadHeld(player);
            }
            catch (Exception ex)
            {
                LastHeld.Remove(player);
                WarnOnce("note " + ex.GetType().Name, $"reading the gems {player.Name} carries failed - their last reading is dropped: {ex}");
            }
        }

        /// <summary>NoteHeld on the player's own thread: now when the calling thread owns them, else the world queue (a luminance
        /// buy's Yes, EmoteManager).</summary>
        public static void NoteHeldSoon(Player player)
        {
            if (player != null)
                LandblockManager.RunOnThreadFor(player, ActionType.AugGems_Refresh, () =>
                {
                    NoteHeld(player);
                    // a buy can lift the own tier: the hunting card moves to the new tier's week now, not on the next kill there.
                    // Online check as TriuneEarning.PushAllOnline; this can run inline in the buy's callback, which must not throw
                    try
                    {
                        if (!player.IsLoggingOut && ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid), player))
                            TriuneEarning.PushHuntState(player, false);
                    }
                    catch (Exception ex)
                    {
                        WarnOnce("hunt push " + ex.GetType().Name, $"refreshing the hunting card for {player.Name} after a buy failed: {ex}");
                    }
                });
        }

        /// <summary>
        /// How far an aug reaches with the player's own gems used. <paramref name="exact"/> (the packs were read just now, on the
        /// player's thread): from the count now. Otherwise the gems are as last read and may have changed since, so the answer
        /// never claims more than they can give: the count now, or what those gems reached from the count then (a gem used since
        /// moved into the count, a luminance buy only raised it), whichever is higher. Pure, tested.
        /// </summary>
        public static long HeldReach(long powerNow, long powerSeen, IEnumerable<(long Ceiling, long Count)> piles, bool exact)
            => HeldReach(powerNow, powerSeen, piles, Array.Empty<(long Ceiling, long Count)>(), exact);

        /// <summary>
        /// HeldReach with the piles the server holds (<paramref name="held"/>: AugGemsOwed and payouts on their way, read just
        /// now on any thread) apart from the packs as last read (<paramref name="carried"/>). Off the player's thread the held
        /// piles also reach from the count now (CodeRabbit #665: a luminance buy since the packs were read cannot hide them) -
        /// never more than they give, as carried gems only add to them. Pure, tested.
        /// </summary>
        public static long HeldReach(long powerNow, long powerSeen, IEnumerable<(long Ceiling, long Count)> carried,
            IEnumerable<(long Ceiling, long Count)> held, bool exact)
        {
            var all = carried.Concat(held).ToList();
            if (exact)
                return Reach(powerNow, all);
            return Math.Max(Math.Max(powerNow, Reach(powerSeen, all)), Reach(powerNow, held));
        }

        /// <summary>
        /// Each aug's count (Kinds order) as if the player's own earned gems were used: the ones in their packs and, with
        /// <paramref name="withOwed"/>, the ones the server holds for them (HeldPiles: AugGemsOwed, and a login payout on its way).
        /// Exact on the player's thread, where the packs are read (and remembered); elsewhere the packs as last read there
        /// (HeldReach). Gems in a corpse do not count.
        /// Never throws: if the gems cannot be read, the counts alone (as before held gems counted), logged once.
        /// </summary>
        public static long[] HeldCounts(Player player, bool withOwed)
        {
            if (player == null)
                return new long[Kinds.Length];
            var power = Kinds.Select(k => k.Aug.Power(player)).ToArray();
            try
            {
                var cfg = TriuneEarning.Current;
                var exact = LandblockManager.IsOnThreadFor(player);
                HeldSeen seen = null;
                if (exact)
                    seen = ReadHeld(player);
                else
                    LastHeld.TryGetValue(player, out seen);

                var owed = withOwed ? HeldPiles(player) : null;
                var counts = new long[Kinds.Length];
                for (var i = 0; i < Kinds.Length; i++)
                {
                    var k = Kinds[i];
                    var carried = seen == null
                        ? new List<(long Ceiling, long Count)>()
                        : seen.Piles[i].Select(p => (Ceiling(cfg, p.Tier, k), p.Count)).ToList();
                    var held = owed == null
                        ? new List<(long Ceiling, long Count)>()
                        : owed.Where(o => o.Wcid == k.GemWcid && o.Tier > 0).Select(o => (Ceiling(cfg, o.Tier, k), o.Count)).ToList();
                    counts[i] = HeldReach(power[i], seen?.Power[i] ?? power[i], carried, held, exact);
                }
                return counts;
            }
            catch (Exception ex)
            {
                // a pay or a buy never fails on this: the counts alone, as before held gems counted
                WarnOnce("held " + ex.GetType().Name, $"reading held gems for {player.Name} failed - counts alone used: {ex}");
                return power;
            }
        }

        /// <summary>
        /// The line that refuses a luminance buy of <paramref name="aug"/> (the luminance NPC's name: "Creature" ... "Summon")
        /// while the player carries their own earned gems that can still raise it, or null when the buy may go ahead: no such
        /// gems, an aug without gems (Duration, Specialize), or counts still waiting for the move (no gem can be used yet). Gems
        /// the server holds do not stop a buy: they cannot be used before they arrive.
        /// </summary>
        public static string UseGemsFirstLine(Player player, string aug)
        {
            var i = Array.FindIndex(Kinds, k => k.Name == aug);
            if (player == null || i < 0 || AugMove.AwaitsMove(player))
                return null;
            var room = HeldCounts(player, withOwed: false)[i] - Kinds[i].Aug.Power(player);
            return room > 0 ? GemsFirstLine(Kinds[i], room) : null;
        }

        /// <summary>"You carry 250 Gems of Creature Augmentation that can still raise your Creature augmentations. ..." The gems
        /// counted are the ones that would add, not every one carried. Pure, tested.</summary>
        public static string GemsFirstLine(Kind kind, long gems)
        {
            var name = gems == 1 ? kind.GemName : $"Gems of {kind.Name} Augmentation";
            return $"You carry {Num(gems)} {name} that can still raise your {kind.Name} augmentations. "
                + $"Use {(gems == 1 ? "it" : "them")} first (/usegems), then buy more with luminance.";
        }

        /// <summary>The line for /aug, /tierdip and /zcrare when a player's own gems (carried, or held by the server) pay them a
        /// tier above the one their used augs reach (each narrowed to the enabled zone tiers), or null. Pure, tested.</summary>
        public static string PayTierLine(int ownTier, int payTier)
            => payTier > ownTier
                ? $"Your augmentation gems make you T{payTier} for coins, kill tasks, bounties and rare odds. Use them (/usegems) to fight T{payTier} monsters."
                : null;

        /// <summary>PayTierLine for this player (TierRewardScale.OwnTier and PayTier).</summary>
        public static string PayTierLine(Player player)
            => player == null ? null : PayTierLine(TierRewardScale.OwnTier(player), TierRewardScale.PayTier(player));

        // ---- the drop -----------------------------------------------------------------------------------------------------

        /// <summary>The gems one kill drops (AugPool.Counters order), collected by TriuneEarning.Credit in place of the +1s.</summary>
        public sealed class Drop
        {
            public readonly int Tier;
            public readonly long[] Gems = new long[AugPool.Counters.Length];

            public Drop(int tier) => Tier = tier;

            public void Add(int counter, long n = 1)
            {
                if (counter >= 0 && counter < Gems.Length && n > 0)
                    Gems[counter] += n;
            }

            public bool Any => Gems.Any(g => g > 0);
        }

        /// <summary>Gems on their way to a corpse: made only when the corpse takes them, so a death that never makes one leaves
        /// no objects behind.</summary>
        public sealed class GemSpec
        {
            public int Kind;
            public int Tier;
            public uint Earner;
            public string EarnerName;
            public long Count;
        }

        /// <summary>Guards Creature.PendingAugGems / AugGemsClosed between the killer's thread (Hand) and the victim's (AddToCorpse,
        /// OnVictimGone).</summary>
        private static readonly object HandLock = new object();

        /// <summary>
        /// The end of a kill's credit (TriuneEarning.Credit, the killer's thread): this kill's gems go to the corpse, which the
        /// victim's thread fills after the death animation. A credit that runs after that (another thread's queue), a victim
        /// already gone, or a creature that makes no corpse at all hands them to the player instead.
        /// </summary>
        public static void Hand(Player player, Creature victim, Drop drop)
        {
            if (player == null || drop == null || !drop.Any)
                return;

            var specs = new List<GemSpec>();
            for (var i = 0; i < Kinds.Length; i++)
            {
                var n = drop.Gems[Kinds[i].Counter];
                if (n > 0)
                    specs.Add(new GemSpec { Kind = i, Tier = drop.Tier, Earner = player.Guid.Full, EarnerName = player.Name, Count = n });
            }

            // a no-corpse creature (Creature.CreateCorpse: its loot goes on the ground, or nowhere for a generator's no-corpse
            // spawn): its gems go to the player instead (CodeRabbit #662)
            if (victim != null && !victim.NoCorpse)
            {
                lock (HandLock)
                {
                    if (!victim.AugGemsClosed)
                    {
                        (victim.PendingAugGems ??= new List<GemSpec>()).AddRange(specs);
                        return;
                    }
                }
            }

            GiveToPlayer(player, specs.SelectMany(MakeGems), _ => KillGemsLine);
        }

        /// <summary>
        /// Called from Creature.GenerateTreasure (the victim's thread) as the corpse is filled: the gems the killer's credit
        /// handed over go into it. Any it cannot take - a full corpse, or no corpse at all - go to their earner instead
        /// (CodeRabbit #662). A corpse that then cannot enter the world gives them back too (RescueFromCorpse).
        /// </summary>
        public static void AddToCorpse(Creature victim, Corpse corpse)
        {
            var specs = Close(victim);
            if (specs == null)
                return;

            foreach (var earner in specs.GroupBy(s => s.Earner))
            {
                List<WorldObject> left = null;
                try
                {
                    foreach (var gem in earner.SelectMany(MakeGems))
                    {
                        if (corpse == null || !corpse.TryAddToInventory(gem))
                            (left ??= new List<WorldObject>()).Add(gem);
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"[AugGems] AddToCorpse for {victim.Name}: {ex}");
                }
                if (left != null)
                    Deliver(earner.Key, victim.Name, null, left);
            }
        }

        /// <summary>
        /// The victim leaves the world (Creature.Destroy, its own thread). Normally its corpse took the gems first and this finds
        /// nothing. Gems still waiting for a corpse that will never be made - a death emote that deleted the creature (its
        /// corpse action is then dropped), a landblock unloaded during the death animation, an Olthoi killer's corpse - go to
        /// their earner instead (CodeRabbit #662), and a credit that runs after this hands its gems to the player.
        /// </summary>
        public static void OnVictimGone(Creature victim)
        {
            var specs = Close(victim);   // the usual case: the corpse already took them, and this finds the list empty
            if (specs == null)
                return;

            foreach (var earner in specs.GroupBy(s => s.Earner))
                Deliver(earner.Key, victim.Name, earner.ToList(), null);
        }

        /// <summary>
        /// The earned gems still in a monster corpse come back out and go to their earners (their pack, or held for the next
        /// login): a corpse that could enter the world neither at the death spot nor at the killer's feet (Creature.CreateCorpse,
        /// the victim's thread; CodeRabbit #662), and one that leaves the world with gems nobody looted - it rotted, its landblock
        /// unloaded, or it was deleted (Corpse.Destroy, owner 2026-12-05: no gem goes away with its corpse;
        /// <paramref name="leftInCorpse"/>: the earner is told LeftInCorpseLine).
        /// </summary>
        public static void RescueFromCorpse(Corpse corpse, bool leftInCorpse = false)
        {
            if (corpse == null)
                return;

            List<WorldObject> gems;
            try
            {
                gems = corpse.Inventory.Values.Where(IsEarnedGem).ToList();
                gems.RemoveAll(g => !corpse.TryRemoveFromInventory(g.Guid));
            }
            catch (Exception ex)
            {
                log.Error($"[AugGems] RescueFromCorpse for {corpse.Name}: {ex}");
                return;
            }

            foreach (var earner in gems.GroupBy(g => Stamp(g).Value.Earner))
            {
                try
                {
                    Deliver(earner.Key, corpse.Name, null, earner.ToList(), leftInCorpse ? LeftInCorpseLine : null);
                }
                catch (Exception ex)
                {
                    // never stops the corpse leaving the world (Corpse.Destroy): the piles are in the log, to be given by hand
                    log.Error($"[AugGems] RescueFromCorpse for {corpse.Name}: {OwedText(earner.Select(OwedOf))} for 0x{earner.Key:X8} not delivered: {ex}");
                }
            }
        }

        /// <summary>Closes a victim's gem list (a credit after this hands its gems to the player) and takes what waits in it.</summary>
        private static List<GemSpec> Close(Creature victim)
        {
            if (victim == null)
                return null;
            lock (HandLock)
            {
                victim.AugGemsClosed = true;
                var specs = victim.PendingAugGems;
                victim.PendingAugGems = null;
                return specs;
            }
        }

        /// <summary>
        /// Gems for their earner - still to be made (<paramref name="specs"/>) or already made (<paramref name="made"/>) - given
        /// on the earner's own thread (now when the calling thread owns them, else the world queue), then the hunting card sent
        /// again: carried gems count toward it. An earner who is not online gets them held by the server until the next login
        /// (HoldOffline). <paramref name="line"/> is what the earner is told when they arrive (KillGemsLine when null).
        /// </summary>
        private static void Deliver(uint earner, string from, List<GemSpec> specs, List<WorldObject> made, string line = null)
        {
            var player = PlayerManager.GetOnlinePlayer(earner);
            if (player == null)
            {
                HoldOffline(earner, $"offline when the gems from {from} came", TakeBack(specs, made));
                return;
            }

            LandblockManager.RunOnThreadFor(player, ActionType.AugGems_Deliver, () =>
            {
                try
                {
                    // read again: only the world queue runs this late (no landblock ticking then), so a character that logged
                    // off - or off and on again - since is served where it is now
                    var now = PlayerManager.GetOnlinePlayer(earner);
                    if (now == null)
                    {
                        HoldOffline(earner, $"offline when the gems from {from} came", TakeBack(specs, made));
                        return;
                    }
                    GiveToPlayer(now, made ?? specs.SelectMany(MakeGems), _ => line ?? KillGemsLine);
                    TriuneEarning.PushHuntState(now, full: false);
                }
                catch (Exception ex)
                {
                    log.Error($"[AugGems] delivering the gems from {from} to 0x{earner:X8}: {ex}");
                }
            });
        }

        /// <summary>What a kill's gems say when they reach the player's pack instead of a corpse.</summary>
        public const string KillGemsLine = "Your augmentation gems from that kill came straight to you.";

        /// <summary>What gems say that reach their earner from a monster corpse that rotted or unloaded with them still inside
        /// (Corpse.Destroy, RescueFromCorpse).</summary>
        public const string LeftInCorpseLine = "Your augmentation gems left in a corpse came to you.";

        /// <summary>What gems say that reach their earner after someone else took them off a corpse (SendHomeOnPickup).</summary>
        public const string TakenForYouLine = "Someone else took your augmentation gems off a corpse - they came to you.";

        /// <summary>
        /// Gems for an online player, on their own thread: into the pack; any the pack cannot take the server holds for the next
        /// login (HoldOn) - never the ground, where a gem would rot or be picked up by someone else (owner 2026-12-05). A
        /// character object that is no longer the online one (a kill credit that ran after its logout), or one that is leaving,
        /// gets them held instead (Owe).
        /// <paramref name="line"/> makes the line said for the gems that arrived, from how many did (CodeRabbit #662: never the
        /// ones held again).
        /// </summary>
        private static void GiveToPlayer(Player player, IEnumerable<WorldObject> gems, Func<long, string> line)
        {
            if (!ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid.Full), player) || Leaving(player))
            {
                Owe(player.Guid.Full, "you were logging off", TakeBack(null, gems.ToList()));
                return;
            }

            long arrived = 0;
            List<OwedGems> owed = null;
            foreach (var gem in gems)
            {
                var size = gem.StackSize ?? 1;   // read before the gem merges into a carried stack
                if (player.TryCreateInInventoryWithNetworking(gem))
                {
                    arrived += size;
                    continue;
                }
                (owed ??= new List<OwedGems>()).Add(OwedOf(gem));
                gem.Destroy();   // never placed, never saved: the server holds what it stood for
            }
            // what could not be given is held first: nothing after the gems were destroyed may stand between them and the record
            // (CodeRabbit #665)
            if (owed != null)
                HoldOn(player, "your pack had no room for them", owed);
            NoteHeld(player);   // the pay tier and luminance buys read the packs as they are now (never throws)
            if (arrived > 0 && line != null)
                player.SendMessage(line(arrived), ChatMessageType.Broadcast);
        }

        // ---- gems the server holds ----------------------------------------------------------------------------------------
        //
        // Earned gems that cannot be handed over - their earner offline when a delayed hand-off runs, a pack with no room, a
        // gem the world database cannot make - are never thrown away: the server holds them on the character
        // (PropertyString.AugGemsOwed, saved at once) and gives them at its next login (PayOwedSoon). Held gems count as
        // carried ones do (HeldPiles, read by CarriedPiles and HeldCounts: owner 2026-12-05), and so does a payout on its way
        // (Paying) - they are as sure to arrive - but gems still lying in a corpse do not count until they are looted.

        /// <summary>A pile the server holds for a character: Count of the gem Wcid, earned at Tier.</summary>
        public readonly record struct OwedGems(uint Wcid, int Tier, long Count);

        /// <summary>Guards the read-modify-write of AugGemsOwed: an offline record can be written from any thread.</summary>
        private static readonly object OwedLock = new object();

        /// <summary>Seconds after login before held gems are given: the client then has the character and its pack.</summary>
        public const double OwedPayDelaySeconds = 5.0;

        /// <summary>The most gems of one held pile a login pays (100 stacks of 1,000). A bigger pile is paid in batches: this
        /// many now, the rest at the following logins (SplitPayout), so a login never makes more objects than that per pile.
        /// Only a hand edit, a fault or a very long absence builds one.</summary>
        public const long MaxOwedPile = 100_000;

        /// <summary>Seconds between tries while a payout or a hold waits: for the character's own save to finish, or for a
        /// character that is logging out to be offline.</summary>
        public const double OwedRetrySeconds = 2.0;

        /// <summary>How many times a payout or a hold waits (OwedRetrySeconds apart) before it stops waiting (logged).</summary>
        public const int OwedMaxTries = 300;

        /// <summary>
        /// What a login pays now and what stays held: a pile of a gem that is no longer an augmentation gem stays whole; a pile
        /// over MaxOwedPile pays MaxOwedPile and keeps the rest. Pure, tested.
        /// </summary>
        public static (List<OwedGems> Pay, List<OwedGems> Keep) SplitPayout(IEnumerable<OwedGems> owed)
        {
            var pay = new List<OwedGems>();
            var keep = new List<OwedGems>();
            foreach (var o in owed ?? Enumerable.Empty<OwedGems>())
            {
                if (o.Count <= 0)
                    continue;
                if (IndexOfGem(o.Wcid) < 0)
                    keep.Add(o);
                else if (o.Count > MaxOwedPile)
                {
                    pay.Add(o with { Count = MaxOwedPile });
                    keep.Add(o with { Count = o.Count - MaxOwedPile });
                }
                else
                    pay.Add(o);
            }
            return (pay, keep);
        }

        /// <summary>The gems in piles added up, staying at long.MaxValue instead of overflowing; piles of 0 or less add nothing.
        /// Pure, tested.</summary>
        public static long SumCounts(IEnumerable<OwedGems> owed)
            => (owed ?? Enumerable.Empty<OwedGems>()).Aggregate(0L, (sum, o) => o.Count <= 0 ? sum : sum > long.MaxValue - o.Count ? long.MaxValue : sum + o.Count);

        /// <summary>
        /// Reads PropertyString.AugGemsOwed: "wcid:tier:count" entries joined by ';'. An entry that is not three plain numbers
        /// with a count above 0 is skipped and counted in <paramref name="bad"/>. Pure, tested.
        /// </summary>
        public static List<OwedGems> ParseOwed(string text, out int bad)
        {
            bad = 0;
            var owed = new List<OwedGems>();
            if (string.IsNullOrWhiteSpace(text))
                return owed;
            foreach (var entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = entry.Split(':');
                if (parts.Length == 3
                    && uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var wcid)
                    && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var tier)
                    && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                    && count > 0)
                    owed.Add(new OwedGems(wcid, tier, count));
                else
                    bad++;
            }
            return owed;
        }

        /// <summary>
        /// Writes piles as PropertyString.AugGemsOwed: one entry per gem and tier, their counts added up (SumCounts), piles of 0
        /// or less left out, in gem then tier order. Null when nothing is owed. Pure, tested.
        /// </summary>
        public static string OwedText(IEnumerable<OwedGems> owed)
        {
            var entries = (owed ?? Enumerable.Empty<OwedGems>())
                .Where(o => o.Count > 0)
                .GroupBy(o => (o.Wcid, o.Tier))
                .OrderBy(g => g.Key.Wcid).ThenBy(g => g.Key.Tier)
                .Select(g => FormattableString.Invariant($"{g.Key.Wcid}:{g.Key.Tier}:{SumCounts(g)}"))
                .ToList();
            return entries.Count == 0 ? null : string.Join(";", entries);
        }

        /// <summary>The line a player is told when the server holds gems for them (no promise of which login: one that has
        /// just started still pays them). Pure, tested.</summary>
        public static string OwedHeldLine(long count, string why)
            => $"{Num(count)} augmentation gem{(count == 1 ? "" : "s")} could not reach you ({why}). The server is holding {(count == 1 ? "it" : "them")} for you; held gems are given a few seconds after you log in.";

        /// <summary>The line a player is told when the gems the server held arrive. Pure, tested.</summary>
        public static string OwedPaidLine(long count)
            => $"The server gave you the {Num(count)} augmentation gem{(count == 1 ? "" : "s")} it held for you.";

        /// <summary>The /aug line for what the server holds: given a few seconds after a login - this one's, while its payout is
        /// still to come. Pure, tested.</summary>
        public static string OwedTotalLine(long count)
            => $"The server is holding {Num(count)} augmentation gem{(count == 1 ? "" : "s")} for you. Held gems are given a few seconds after you log in.";

        /// <summary>A character leaving: logging out, or already out of the world for its logout save. A change made to it from
        /// then on may miss that save, so held gems wait for it to be offline.</summary>
        private static bool Leaving(Player player) => player.IsLoggingOut || player.HasLeftWorldToLogOut;

        /// <summary>Runs work on the world queue after a delay (no landblock ticking then); an error is logged.</summary>
        private static void After(double seconds, Action work)
        {
            var chain = new ActionChain();
            chain.AddDelaySeconds(seconds);
            chain.AddAction(WorldManager.ActionQueue, ActionType.AugGems_Owed, () =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    log.Error($"[AugGems] held gems: {ex}");
                }
            });
            chain.EnqueueChain();
        }

        /// <summary>The pile a made gem stands for (its stamp's tier, its stack size).</summary>
        private static OwedGems OwedOf(WorldObject gem) => new OwedGems(gem.WeenieClassId, Stamp(gem)?.Tier ?? 0, gem.StackSize ?? 1);

        /// <summary>The piles for gems that could not be handed over: specs as they are; made gems by their stamps, and the gems
        /// themselves destroyed (never placed, never saved: the piles stand for them now).</summary>
        private static List<OwedGems> TakeBack(List<GemSpec> specs, List<WorldObject> made)
        {
            if (made == null)
                return specs?.Select(s => new OwedGems(Kinds[s.Kind].GemWcid, s.Tier, s.Count)).ToList() ?? new List<OwedGems>();
            var owed = made.Select(OwedOf).ToList();
            foreach (var gem in made)
                gem.Destroy();
            return owed;
        }

        /// <summary>The character's held piles with <paramref name="add"/> added, as text. Entries that cannot be read are dropped
        /// and logged with the old text, so they can be put back by hand.</summary>
        private static string AddOwed(string current, IEnumerable<OwedGems> add, string who)
        {
            var owed = ParseOwed(current, out var bad);
            if (bad > 0)
                log.Error($"[AugGems] {who}: {bad} unreadable held-gem entries dropped from \"{current}\"");
            return OwedText(owed.Concat(add));
        }

        /// <summary>
        /// The server holds gems for their earner (any thread): an online character's record is written on its own thread
        /// (HoldOn), an offline one's at once (HoldOffline).
        /// </summary>
        private static void Owe(uint earner, string why, List<OwedGems> owed)
        {
            if (owed == null || owed.Count == 0)
                return;
            var player = PlayerManager.GetOnlinePlayer(earner);
            if (player == null)
            {
                HoldOffline(earner, why, owed);
                return;
            }
            LandblockManager.RunOnThreadFor(player, ActionType.AugGems_Owed, () =>
            {
                try
                {
                    // read again, as Deliver does: logged off (or off and on again) since, the character is written where it is now
                    var now = PlayerManager.GetOnlinePlayer(earner);
                    if (now != null)
                        HoldOn(now, why, owed);
                    else
                        HoldOffline(earner, why, owed);
                }
                catch (Exception ex)
                {
                    log.Error($"[AugGems] holding {OwedText(owed)} for 0x{earner:X8} ({why}): {ex}");
                }
            });
        }

        /// <summary>
        /// Holds gems for an online player (their own thread): added to their record, which is saved now - the whole character
        /// with its pack, so gems a login payout already gave are saved with the record that no longer holds them - and they
        /// are told. A character that is leaving gets them on its offline record once it is offline (HoldWhenOffline): a write
        /// now could miss its logout save (CodeRabbit #662).
        /// </summary>
        private static void HoldOn(Player player, string why, List<OwedGems> owed)
        {
            if (Leaving(player))
            {
                HoldWhenOffline(player.Guid.Full, why, owed, 0);
                return;
            }
            lock (OwedLock)
            {
                var text = AddOwed(player.GetProperty(PropertyString.AugGemsOwed), owed, player.Name);
                if (text == null)
                    return;
                player.SetProperty(PropertyString.AugGemsOwed, text);
            }
            player.SavePlayerToDatabase();
            log.Warn($"[AugGems] holding {OwedText(owed)} for {player.Name} until the next login ({why})");
            player.SendMessage(OwedHeldLine(SumCounts(owed), why), ChatMessageType.Broadcast);
        }

        /// <summary>Waits (world queue, OwedRetrySeconds apart) for a leaving character to be offline, then holds the gems on its
        /// offline record (HoldOffline); back in the world, on the character again (HoldOn).</summary>
        private static void HoldWhenOffline(uint earner, string why, List<OwedGems> owed, int tries)
        {
            After(OwedRetrySeconds, () =>
            {
                var now = PlayerManager.GetOnlinePlayer(earner);
                if (now == null)
                    HoldOffline(earner, why, owed);
                else if (!Leaving(now))
                    HoldOn(now, why, owed);
                else if (tries < OwedMaxTries)
                    HoldWhenOffline(earner, why, owed, tries + 1);
                else
                {
                    // a logout that has not finished in ten minutes: the record is written anyway, and its next save keeps it
                    log.Error($"[AugGems] {now.Name} still logging out after {OwedMaxTries} tries - holding {OwedText(owed)} on the live character ({why})");
                    lock (OwedLock)
                    {
                        var text = AddOwed(now.GetProperty(PropertyString.AugGemsOwed), owed, now.Name);
                        if (text != null)
                            now.SetProperty(PropertyString.AugGemsOwed, text);
                    }
                }
            });
        }

        /// <summary>Holds gems for a character that is offline (any thread): added to its offline record, which is saved now.
        /// Only a character that no longer exists loses them (logged with the piles).</summary>
        private static void HoldOffline(uint earner, string why, List<OwedGems> owed)
        {
            if (owed == null || owed.Count == 0)
                return;
            var offline = PlayerManager.GetOfflinePlayer(earner);
            if (offline == null)
            {
                log.Error($"[AugGems] {OwedText(owed)} for 0x{earner:X8} ({why}) lost: no such character");
                return;
            }
            lock (OwedLock)
            {
                var text = AddOwed(offline.GetProperty(PropertyString.AugGemsOwed), owed, offline.Name);
                if (text == null)
                    return;
                offline.SetProperty(PropertyString.AugGemsOwed, text);
            }
            PlayerManager.SaveOfflinePlayerNow(offline);
            log.Info($"[AugGems] holding {OwedText(owed)} for {offline.Name} until the next login ({why})");
        }

        /// <summary>
        /// Login (AugMove.OnLogin, before the client has the character): the gems the server holds for this character are
        /// given a few seconds later, once the client has its pack (PayOwed, on the world queue).
        /// </summary>
        public static void PayOwedSoon(Player player)
        {
            if (player == null)
                return;
            lock (OwedLock)
                Paying.TryRemove(player.Guid.Full, out _);   // a payout an earlier session never finished: the record read now is what counts
            if (string.IsNullOrEmpty(player.GetProperty(PropertyString.AugGemsOwed)))
                return;
            After(OwedPayDelaySeconds, () => PayOwed(player, 0));
        }

        /// <summary>
        /// The piles a login payout took off the record and has not given yet, by character (PayOwed to PayOwedSaved: the save
        /// round trip). They still count as held (HeldPiles, CodeRabbit #665): they are on their way. Changed only under OwedLock:
        /// PayOwed and a failed save's restore move a payout between it and the record in one step, and a delivery takes it off
        /// inside the one world-queue action that gives the gems (PayOwedSaved) - a reader never sees a pile in both places or in
        /// neither (CodeRabbit #665, second review).
        /// </summary>
        private static readonly ConcurrentDictionary<uint, List<OwedGems>> Paying = new ConcurrentDictionary<uint, List<OwedGems>>();

        /// <summary>The piles the server holds for a player (any thread): their record (AugGemsOwed) and a payout on its way, read
        /// together under OwedLock (PayOwed moves a payout from one to the other under it).</summary>
        private static List<OwedGems> HeldPiles(Player player)
        {
            lock (OwedLock)
            {
                var held = ParseOwed(player.GetProperty(PropertyString.AugGemsOwed), out _);
                if (Paying.TryGetValue(player.Guid.Full, out var paying))
                    held.AddRange(paying);
                return held;
            }
        }

        /// <summary>
        /// Gives the gems the server holds (world queue). The record without this payout is SAVED FIRST, and the gems are made
        /// only once that save has succeeded (PayOwedSaved): a restart can then never pay the same pile twice (CodeRabbit
        /// #662). A character busy saving is waited for; one that is offline or leaving keeps everything held. What a login
        /// does not pay (SplitPayout) stays held.
        /// </summary>
        private static void PayOwed(Player player, int tries)
        {
            if (!ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid.Full), player) || Leaving(player))
                return;   // the record stays as it is, and goes with the character's own saves

            if (player.SaveInProgress)
            {
                if (tries < OwedMaxTries)
                    After(OwedRetrySeconds, () => PayOwed(player, tries + 1));
                else
                    log.Error($"[AugGems] {player.Name}: still saving after {OwedMaxTries} tries - the held gems wait for the next login");
                return;
            }

            List<OwedGems> pay;
            lock (OwedLock)
            {
                var text = player.GetProperty(PropertyString.AugGemsOwed);
                var owed = ParseOwed(text, out var bad);
                if (bad > 0)
                    log.Error($"[AugGems] {player.Name}: {bad} unreadable held-gem entries in \"{text}\" are not paid (put them back by hand)");
                var split = SplitPayout(owed);
                pay = split.Pay;
                var unknown = split.Keep.Where(o => IndexOfGem(o.Wcid) < 0).ToList();
                if (unknown.Count > 0)
                    log.Error($"[AugGems] {player.Name}: held gems {OwedText(unknown)} are no longer augmentation gems - kept held");
                if (pay.Count == 0)
                    return;   // nothing payable: the record is left as it is

                var keep = OwedText(split.Keep);
                if (keep != null)
                    player.SetProperty(PropertyString.AugGemsOwed, keep);
                else
                    player.RemoveProperty(PropertyString.AugGemsOwed);
                Paying[player.Guid.Full] = pay;   // off the record, not given yet: still counted until PayOwedSaved
            }

            // the onCompleted call comes from the database thread (or at once, when a save was already running): back to the
            // world queue for the rest
            player.SaveBiotaToDatabase(true, saved => WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.AugGems_Owed, () =>
            {
                try
                {
                    PayOwedSaved(player, pay, saved, tries);
                }
                catch (Exception ex)
                {
                    StopPaying(player.Guid.Full, pay);   // never counted on as on its way after a failure: the log keeps the piles
                    log.Error($"[AugGems] {player.Name}: paying the held gems {OwedText(pay)} failed: {ex}");
                }
            })));
        }

        /// <summary>
        /// After the save of the record without this payout (world queue). Not saved: nothing was given, so the piles go back on
        /// the record and the payout tries again. Saved: the gems are made and given (GiveToPlayer: the pack, or held
        /// again); a character that went offline or is leaving in the meantime gets them held again instead (Owe).
        /// </summary>
        private static void PayOwedSaved(Player player, List<OwedGems> pay, bool saved, int tries)
        {
            var earner = player.Guid.Full;
            var here = ReferenceEquals(PlayerManager.GetOnlinePlayer(earner), player) && !Leaving(player);
            if (!saved)
            {
                // nothing was given: the piles go back on the record - on this character, which tries again; or, gone or going,
                // wherever the character is now (Owe)
                log.Warn($"[AugGems] {player.Name}: the record could not be saved before the payout - {OwedText(pay)} held again");
                if (!here)
                {
                    StopPaying(earner, pay);
                    Owe(earner, "the payout could not start", pay);
                    return;
                }
                lock (OwedLock)
                {
                    // back on the record and off the way in one step: a reader sees them in exactly one place
                    var text = AddOwed(player.GetProperty(PropertyString.AugGemsOwed), pay, player.Name);
                    if (text != null)
                        player.SetProperty(PropertyString.AugGemsOwed, text);
                    Paying.TryRemove(new KeyValuePair<uint, List<OwedGems>>(earner, pay));
                }
                if (tries < OwedMaxTries)
                    After(OwedRetrySeconds, () => PayOwed(player, tries + 1));
                return;
            }

            if (!here)
            {
                StopPaying(earner, pay);
                Owe(earner, "you logged off before they came", pay);
                return;
            }

            // given now: into the pack (the reading of the packs is renewed at the end, NoteHeld) or held again (HoldOn, the
            // record). This whole method is one world-queue action, and the only reads off the player's thread run on landblock
            // threads, which never run beside the world queue (LandblockManager.RunOnThreadFor): no reader sees the payout
            // both on its way and arrived, or neither (CodeRabbit #665, second review)
            StopPaying(earner, pay);
            var specs = pay.Select(o => new GemSpec { Kind = IndexOfGem(o.Wcid), Tier = o.Tier, Earner = earner, EarnerName = player.Name, Count = o.Count }).ToList();
            GiveToPlayer(player, specs.SelectMany(MakeGems), OwedPaidLine);
            TriuneEarning.PushHuntState(player, full: false);
        }

        /// <summary>This payout is no longer on its way (Paying): only its own entry, under OwedLock.</summary>
        private static void StopPaying(uint earner, List<OwedGems> pay)
        {
            lock (OwedLock)
                Paying.TryRemove(new KeyValuePair<uint, List<OwedGems>>(earner, pay));
        }

        /// <summary>The /aug line for the gems the server holds for this player (OwedTotalLine), or null when it holds none.</summary>
        public static string OwedLine(Player player)
        {
            var n = SumCounts(ParseOwed(player?.GetProperty(PropertyString.AugGemsOwed), out _));
            return n <= 0 ? null : OwedTotalLine(n);
        }

        /// <summary>Makes a spec's gems: stamped with the earner and tier, in stacks of up to MaxStack.</summary>
        private static List<WorldObject> MakeGems(GemSpec spec)
        {
            var gems = new List<WorldObject>();
            var kind = Kinds[spec.Kind];
            var left = spec.Count;
            while (left > 0)
            {
                var gem = WorldObjectFactory.CreateNewWorldObject(kind.GemWcid);
                if (gem == null)
                {
                    // the server holds what could not be made (a world database without the gem SQL): given at a later login
                    log.Warn($"[AugGems] gem {kind.GemWcid} ({kind.GemName}) could not be created - is the gem SQL imported?");
                    Owe(spec.Earner, "the gem could not be made", new List<OwedGems> { new OwedGems(kind.GemWcid, spec.Tier, left) });
                    break;
                }
                MakeStackable(gem);
                var size = gem is Stackable ? StackSizes(left, gem.MaxStackSize ?? 1)[0] : 1;
                gem.AllowedActivator = spec.Earner;
                gem.SetProperty(PropertyInt.EarnedGemTier, spec.Tier);
                gem.SetProperty(PropertyString.LongDesc, $"Earned by {AsciiOnly(spec.EarnerName)}.");
                if (gem.Name != kind.GemName)
                    gem.Name = kind.GemName;
                Protect(gem);   // stamped only now: bound to its earner from the start
                if (size > 1)
                    gem.SetStackSize(size);
                gems.Add(gem);
                left -= size;
            }
            return gems;
        }

        // ---- what gems save -------------------------------------------------------------------------------------------------

        /// <summary>
        /// The luminance the luminance NPC charges to add <paramref name="count"/> augs from <paramref name="from"/>, bought one
        /// 1x gem at a time: its own loop, step for step (EmoteManager, PromptAddAugment). Per aug n: baseCost + n x (baseCost x
        /// (1 + percentIncrease)), times 24 / 16 / 8 / 4 from the aug's own steps (AugPool.Counter X24 / X16 / X8 / X4, the
        /// same numbers the NPC's cases hold), and each purchase spends (long) of its price. Pure, tested.
        /// </summary>
        public static long Luminance(double baseCost, double percentIncrease, AugPool.Counter steps, long from, long count)
        {
            long total = 0;
            for (long i = 0; i < count; i++)
            {
                long currentAugCount = from + i;
                double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                double multiplier = 1.0;
                if (currentAugCount >= steps.X24)
                    multiplier = 24;
                else if (currentAugCount >= steps.X16)
                    multiplier = 16;
                else if (currentAugCount >= steps.X8)
                    multiplier = 8;
                else if (currentAugCount >= steps.X4)
                    multiplier = 4;

                // one 1x gem: the NPC sums into 0.0 and spends (long)totalCost
                double totalCost = 0;
                totalCost += augCost * multiplier;
                total += (long)totalCost;
            }
            return total;
        }

        /// <summary>The Enlightened Coins <paramref name="count"/> of the Ancient Statue's 1x gems cost: the vendor's own price
        /// for one (Vendor.SellCostFor) times the count. Pure, tested.</summary>
        public static long Coins(long count, double? statueSellPrice, int? gemValue, ItemType? gemItemType)
            => count <= 0 ? 0 : count * Vendor.SellCostFor(statueSellPrice, gemValue, gemItemType);

        /// <summary>The luminance NPC's numbers for one aug (its 1x gem) and the Ancient Statue's coins for that gem.</summary>
        public readonly struct Price
        {
            public readonly double Base;
            public readonly double Pct;
            public readonly double? StatueSellPrice;
            public readonly int? GemValue;
            public readonly ItemType? GemItemType;
            public readonly long FallbackCoins;

            public Price(double baseCost, double pct, double? statueSellPrice, int? gemValue, ItemType? gemItemType, long fallbackCoins)
            {
                Base = baseCost;
                Pct = pct;
                StatueSellPrice = statueSellPrice;
                GemValue = gemValue;
                GemItemType = gemItemType;
                FallbackCoins = fallbackCoins;
            }

            public long CoinsFor(long count) => GemItemType.HasValue ? Coins(count, StatueSellPrice, GemValue, GemItemType) : count * FallbackCoins;
        }

        /// <summary>The luminance NPC's price row in its gem's Use emote: PromptAddAugment with this aug's name, the highest
        /// Amount, then Percent - the row EmoteManager.GetPromptAddAugmentEconomy picks.</summary>
        public static PropertiesEmoteAction PriceRow(Weenie gem, string message)
        {
            if (gem?.PropertiesEmote == null)
                return null;
            return gem.PropertiesEmote
                .Where(set => set.Category == EmoteCategory.Use && set.PropertiesEmoteAction != null)
                .SelectMany(set => set.PropertiesEmoteAction)
                .Where(a => a.Type == (uint)EmoteType.PromptAddAugment && string.Equals(a.Message?.Trim(), message, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => a.Amount ?? int.MinValue)
                .ThenByDescending(a => a.Percent ?? double.MinValue)
                .FirstOrDefault();
        }

        private static readonly ConcurrentDictionary<string, bool> Warned = new();

        private static void WarnOnce(string key, string text)
        {
            if (Warned.TryAdd(key, true))
                log.Warn($"[AugGems] {text}");
        }

        /// <summary>
        /// Reads one aug's prices from the world cache: the base and percent from the luminance NPC's 1x gem (as the NPC does
        /// when that gem is used), and the Ancient Statue's coins for that gem (as the statue prices it). AugPool's copy of the
        /// NPC's numbers and the Aug Planner's coins stand in only when those weenies cannot be read (logged once).
        /// </summary>
        public static Price PriceOf(Kind k)
        {
            double baseCost = k.Aug.Base, pct = k.Aug.Pct;
            var gem = DatabaseManager.World.GetCachedWeenie(k.PurchaseGemWcid);
            var row = PriceRow(gem, k.Name);
            if (row?.Amount != null)
                baseCost = row.Amount.Value;
            else
                WarnOnce("lum" + k.PurchaseGemWcid, $"no PromptAddAugment '{k.Name}' price on {k.PurchaseGemWcid} - luminance saved uses AugPool's {k.Aug.Base:0} / {k.Aug.Pct}");
            if (row?.Percent != null)
                pct = row.Percent.Value;

            if (gem == null)
            {
                WarnOnce("coin" + k.PurchaseGemWcid, $"no weenie {k.PurchaseGemWcid} - coins saved use {k.FallbackCoins} an aug");
                return new Price(baseCost, pct, null, null, null, k.FallbackCoins);
            }

            var statue = DatabaseManager.World.GetCachedWeenie(AncientStatueWcid);
            if (statue == null)
                WarnOnce("statue", $"no Ancient Statue {AncientStatueWcid} - coins saved use SellPrice 1");
            else
            {
                if (statue.GetProperty(PropertyDataId.AlternateCurrency) != EnlightenedCoinWcid)
                    WarnOnce("currency", $"the Ancient Statue {AncientStatueWcid} does not sell for Enlightened Coins ({EnlightenedCoinWcid})");
                if (statue.PropertiesCreateList == null || !statue.PropertiesCreateList.Any(c => c.WeenieClassId == k.PurchaseGemWcid && c.DestinationType.HasFlag(DestinationType.Shop)))
                    WarnOnce("shop" + k.PurchaseGemWcid, $"the Ancient Statue {AncientStatueWcid} does not list {k.PurchaseGemWcid} in its shop");
            }
            return new Price(baseCost, pct, statue?.GetProperty(PropertyFloat.SellPrice), gem.GetValue(), gem.GetItemType(), k.FallbackCoins);
        }

        /// <summary>
        /// Re-reads the luminance NPC's gems for these augs from the database, as the NPC does on every purchase (so a price
        /// edited in the database shows at once), off the world thread - then runs <paramref name="then"/> on the world queue.
        /// </summary>
        private static void ReloadPricesThen(Player player, IEnumerable<Kind> kinds, Action then)
        {
            var wcids = kinds.Select(k => k.PurchaseGemWcid).Distinct().ToList();
            Task.Run(() =>
            {
                foreach (var wcid in wcids)
                {
                    try
                    {
                        DatabaseManager.World.GetWeenie(wcid);
                    }
                    catch (Exception ex)
                    {
                        log.Warn($"[AugGems] re-reading the luminance gem {wcid}: {ex.Message}");
                    }
                }
            }).ContinueWith(_ => WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.AugGems_Prompt, () =>
            {
                try
                {
                    if (player.IsLoggingOut || !ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid), player))
                        return;
                    then();
                }
                catch (Exception ex)
                {
                    log.Error($"[AugGems] {player.Name}: {ex}");
                }
            })));
        }

        private static string Num(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>The Yes / No for one gem (ASCII; tested).</summary>
        public static string OneGemText(Kind kind, long luminance, long coins)
            => $"You are about to use 1 {kind.GemName}. This will save you {Num(luminance)} luminance and {Num(coins)} Enlightened Coins."
               + "\n\nYou can use all of your augmentation gems at once with /usegems.";

        /// <summary>The Yes / No for /usegems (ASCII; tested).</summary>
        public static string AllGemsText(long gems, long luminance, long coins, long dead, long foreign)
        {
            var text = gems > 0
                ? $"You are about to use {Num(gems)} gem{(gems == 1 ? "" : "s")}. This will save you {Num(luminance)} luminance and {Num(coins)} Enlightened Coins."
                : "None of your gems can add anything more.";
            if (dead > 0)
                text += $"\n{Num(dead)} gem{(dead == 1 ? "" : "s")} can add nothing more and will crumble.";
            if (foreign > 0)
                text += $"\n{Num(foreign)} gem{(foreign == 1 ? "" : "s")} earned by someone else will crumble.";
            return text;
        }

        // ---- using one gem (Gem.ActOnUse) ---------------------------------------------------------------------------------

        private static readonly string[] NotYoursLines =
        {
            "The gem crumbles in your hand. It remembers who really earned it, and it was not you.",
            "You feel nothing. Somewhere, the one who earned this gem is laughing.",
            "The gem goes dark. It was never yours, and now it is no one's.",
            "The gem sighs, unimpressed, and turns to dust. Try earning one.",
        };

        /// <summary>
        /// A player uses an augmentation gem. Returns false for a gem that was never earned (an old unstamped one: the caller
        /// says it is retired); true when this handled it. Someone else's gem, or one that can never add anything again,
        /// crumbles with its whole stack at once; otherwise the Yes / No says what one gem saves, and Yes uses one.
        /// </summary>
        public static bool TryUse(Player player, WorldObject gem)
        {
            var i = IndexOfGem(gem?.WeenieClassId ?? 0);
            var stamp = Stamp(gem);
            if (player == null || i < 0 || stamp == null)
                return false;

            if (!Usable(player, gem))
                return true;
            if (Crumbled(player, gem, i))
                return true;

            var gemGuid = gem.Guid.Full;
            ReloadPricesThen(player, new[] { Kinds[i] }, () => PromptOne(player, gemGuid, i));
            return true;
        }

        /// <summary>The checks every use repeats: the old counters moved, the gem not offered in a trade.</summary>
        private static bool Usable(Player player, WorldObject gem)
        {
            if (AugMove.AwaitsMove(player))
            {
                // old counters not moved yet: the gem waits (kept) until the move has run
                player.SendMessage("The gem is quiet for now - your augmentations are being brought up to date.", ChatMessageType.Broadcast);
                return false;
            }
            if (player.IsTrading && gem.IsBeingTradedOrContainsItemBeingTraded(player.ItemsInTradeWindow))
            {
                player.SendTransientError("That gem is in your trade window.");
                return false;
            }
            return true;
        }

        /// <summary>Someone else's gem, or one that can never add anything again: the whole stack crumbles (true).</summary>
        private static bool Crumbled(Player player, WorldObject gem, int i)
        {
            var kind = Kinds[i];
            var stamp = Stamp(gem).Value;
            var size = gem.StackSize ?? 1;

            if (stamp.Earner != player.Guid.Full)
            {
                if (player.TryConsumeFromInventoryWithNetworking(gem, size))
                    player.SendMessage(size > 1
                        ? $"The {Num(size)} gems crumble in your hand. They remember who really earned them, and it was not you."
                        : NotYoursLines[ThreadSafeRandom.Next(0, NotYoursLines.Length - 1)], ChatMessageType.Broadcast);
                return true;
            }

            // no floor at use (PR #662): a T15+ attack-skill gem had its floor checked when it dropped, as the +1 it stands for
            // did, and kill-roll gems never had one (a T16 roll gives War gems below 4,000, as it gave +1s there). A floor here
            // would refuse some of those and make the order gems are used in matter
            if (kind.Aug.Power(player) < Ceiling(TriuneEarning.Current, stamp.Tier, kind))
                return false;

            // counts never go down: this gem can never add anything again - nor can the rest of its stack (one stamp per stack)
            if (player.TryConsumeFromInventoryWithNetworking(gem, size))
                player.SendMessage(size > 1
                    ? $"The {Num(size)} gems crumble. Your {kind.Name} augmentations have already taken all they can from the lands these gems came from."
                    : $"The gem crumbles. Your {kind.Name} augmentations have already taken all they can from the lands this gem came from.", ChatMessageType.Broadcast);
            return true;
        }

        private static void PromptOne(Player player, uint gemGuid, int i)
        {
            var gem = player.FindObject(gemGuid, Player.SearchLocations.MyInventory);
            if (gem == null || IndexOfGem(gem.WeenieClassId) != i || Stamp(gem) == null || !Usable(player, gem) || Crumbled(player, gem, i))
                return;

            var kind = Kinds[i];
            var price = PriceOf(kind);
            var stored = player.GetProperty(kind.Aug.AugProperty) ?? 0;   // the count the NPC prices from
            var text = OneGemText(kind, Luminance(price.Base, price.Pct, kind.Aug, stored, 1), price.CoinsFor(1));

            var confirm = new Confirmation_Custom(player.Guid, (response, _) =>
            {
                if (response)
                    UseOne(player, gemGuid, i, stored);
            });
            if (!player.ConfirmationManager.EnqueueSend(confirm, text))
                player.SendWeenieError(WeenieError.ConfirmationInProgress);
        }

        /// <summary>Yes on one gem: every check again, then the gem is used up BEFORE its +1, so a failed take never gives one.
        /// A count that moved since the box was shown (the price it quoted, <paramref name="quotedFrom"/>, no longer holds) asks
        /// again with the new price instead.</summary>
        private static void UseOne(Player player, uint gemGuid, int i, long quotedFrom)
        {
            var gem = player.FindObject(gemGuid, Player.SearchLocations.MyInventory);
            if (gem == null || IndexOfGem(gem.WeenieClassId) != i || Stamp(gem) == null)
            {
                player.SendMessage("The gem is no longer in your pack.", ChatMessageType.Broadcast);
                return;
            }
            if (!Usable(player, gem) || Crumbled(player, gem, i))
                return;

            var kind = Kinds[i];
            if ((player.GetProperty(kind.Aug.AugProperty) ?? 0) != quotedFrom)
            {
                player.SendMessage($"Your {kind.Name} augmentations changed while the box was open - here is the new price.", ChatMessageType.Broadcast);
                ReloadPricesThen(player, new[] { kind }, () => PromptOne(player, gemGuid, i));
                return;
            }

            if (!player.TryConsumeFromInventoryWithNetworking(gem, 1))
            {
                player.SendMessage("Failed to use the gem. Please try again.", ChatMessageType.Broadcast);
                return;
            }

            // the stored count + 1: power also adds a retired counter still held, which is never written back
            var newCount = (player.GetProperty(kind.Aug.AugProperty) ?? 0) + 1;
            player.SetProperty(kind.Aug.AugProperty, newCount);
            AugPool.SendCount(player, kind.Aug.AugProperty, newCount);
            player.SendMessage($"Your {kind.Name} augmentations grow to {Num(newCount)}.", ChatMessageType.Broadcast);
            NoteHeld(player);
            TriuneEarning.PushHuntState(player, full: false);
        }

        // ---- /usegems ---------------------------------------------------------------------------------------------------------

        /// <summary>One stack /usegems weighs: its aug (Kinds index), size and stamp (Earner 0 = unstamped) and its end.</summary>
        public readonly record struct GemStack(int Kind, uint Guid, int Size, uint Earner, int Tier, long Ceiling);

        /// <summary>What /usegems does with one stack: gems used, gems that crumble (no room left ever, or not the user's).</summary>
        public readonly record struct GemTake(int Use, int Crumble, bool Foreign);

        /// <summary>
        /// Decides what /usegems does with every stack (pure, tested). Unstamped (retired) gems are left alone; anyone else's
        /// crumble; the user's own are used per aug lowest end first (then tier), each stack only up to the room its end leaves
        /// over the count so far, and the rest of a stack whose end is reached crumbles - counts never go down, so it could
        /// never add anything again. <paramref name="power"/> is each aug's count (Kinds order).
        /// </summary>
        public static GemTake[] Decide(uint me, IReadOnlyList<long> power, IReadOnlyList<GemStack> stacks)
        {
            var takes = new GemTake[stacks.Count];
            var reach = power.ToArray();
            var order = Enumerable.Range(0, stacks.Count)
                .Where(i => stacks[i].Earner != 0 && stacks[i].Tier > 0 && stacks[i].Size > 0)
                .OrderBy(i => stacks[i].Kind).ThenBy(i => stacks[i].Ceiling).ThenBy(i => stacks[i].Tier).ThenBy(i => stacks[i].Guid);
            foreach (var i in order)
            {
                var s = stacks[i];
                if (s.Earner != me)
                {
                    takes[i] = new GemTake(0, s.Size, true);
                    continue;
                }
                var room = Math.Max(0, s.Ceiling - reach[s.Kind]);
                var use = (int)Math.Min(s.Size, room);
                reach[s.Kind] += use;
                takes[i] = new GemTake(use, s.Size - use, false);
            }
            return takes;
        }

        private sealed class Plan
        {
            public readonly List<(WorldObject Gem, int Kind, GemTake Take)> Stacks = new();
            public readonly long[] Stored = new long[Kinds.Length];
            public readonly long[] Use = new long[Kinds.Length];
            public long Dead, Foreign;
            public string Key = "";

            public long Gems => Use.Sum();
        }

        /// <summary>/usegems as things stand now: every gem in the pack, decided (Decide), with a key that changes if anything
        /// that matters does.</summary>
        private static Plan BuildPlan(Player player)
        {
            var cfg = TriuneEarning.Current;
            var plan = new Plan();
            var items = player.GetAllPossessions().Where(IsAugGem).ToList();
            var stacks = items.Select(w =>
            {
                var i = IndexOfGem(w.WeenieClassId);
                var st = Stamp(w);
                return new GemStack(i, w.Guid.Full, w.StackSize ?? 1, st?.Earner ?? 0, st?.Tier ?? 0, st != null ? Ceiling(cfg, st.Value.Tier, Kinds[i]) : 0);
            }).ToList();
            var power = Kinds.Select(k => k.Aug.Power(player)).ToArray();
            var takes = Decide(player.Guid.Full, power, stacks);

            for (var i = 0; i < Kinds.Length; i++)
                plan.Stored[i] = player.GetProperty(Kinds[i].Aug.AugProperty) ?? 0;
            for (var s = 0; s < stacks.Count; s++)
            {
                var t = takes[s];
                if (t.Use + t.Crumble <= 0)
                    continue;
                plan.Stacks.Add((items[s], stacks[s].Kind, t));
                plan.Use[stacks[s].Kind] += t.Use;
                if (t.Foreign)
                    plan.Foreign += t.Crumble;
                else
                    plan.Dead += t.Crumble;
            }
            plan.Key = string.Join(";", plan.Stored.Concat(power).Select(n => n.ToString(CultureInfo.InvariantCulture)))
                + "|" + string.Join(";", plan.Stacks.Select(s => $"{s.Gem.Guid.Full:X8}:{s.Gem.StackSize ?? 1}:{s.Take.Use}:{s.Take.Crumble}"));
            return plan;
        }

        /// <summary>/usegems: every augmentation gem in the pack, after one Yes / No that says what they save.</summary>
        public static void UseAll(Player player)
        {
            if (player == null)
                return;
            if (AugMove.AwaitsMove(player))
            {
                player.SendMessage("Your gems are quiet for now - your augmentations are being brought up to date.", ChatMessageType.Broadcast);
                return;
            }
            if (player.IsTrading)
            {
                player.SendTransientError("Finish your trade first.");
                return;
            }

            var plan = BuildPlan(player);
            if (plan.Stacks.Count == 0)
            {
                player.SendMessage(player.GetAllPossessions().Any(IsAugGem)
                    ? "None of your augmentation gems can be used: they are old ones that are no longer used."
                    : "You carry no augmentation gems.", ChatMessageType.Broadcast);
                return;
            }

            var kinds = Enumerable.Range(0, Kinds.Length).Where(i => plan.Use[i] > 0).Select(i => Kinds[i]).ToList();
            ReloadPricesThen(player, kinds, () => PromptAll(player));
        }

        private static void PromptAll(Player player)
        {
            if (AugMove.AwaitsMove(player) || player.IsTrading)
                return;
            var plan = BuildPlan(player);   // as things stand once the prices are read
            if (plan.Stacks.Count == 0)
                return;

            long luminance = 0, coins = 0;
            for (var i = 0; i < Kinds.Length; i++)
            {
                if (plan.Use[i] <= 0)
                    continue;
                var kind = Kinds[i];
                var price = PriceOf(kind);
                var lum = Luminance(price.Base, price.Pct, kind.Aug, plan.Stored[i], plan.Use[i]);
                var coin = price.CoinsFor(plan.Use[i]);
                luminance += lum;
                coins += coin;
                player.SendMessage($"{kind.Name}: {Num(plan.Use[i])} gem{(plan.Use[i] == 1 ? "" : "s")}, {Num(plan.Stored[i])} -> {Num(plan.Stored[i] + plan.Use[i])} (saves {Num(lum)} luminance and {Num(coin)} Enlightened Coins).", ChatMessageType.Broadcast);
            }

            var key = plan.Key;
            var confirm = new Confirmation_Custom(player.Guid, (response, _) =>
            {
                if (response)
                    ApplyAll(player, key);
            });
            if (!player.ConfirmationManager.EnqueueSend(confirm, AllGemsText(plan.Gems, luminance, coins, plan.Dead, plan.Foreign)))
                player.SendWeenieError(WeenieError.ConfirmationInProgress);
        }

        /// <summary>Yes on /usegems: the same plan as shown, or nothing at all. Each stack is used up BEFORE its gems are added.</summary>
        private static void ApplyAll(Player player, string shownKey)
        {
            if (AugMove.AwaitsMove(player) || player.IsTrading)
            {
                player.SendMessage("Your gems were not used - try /usegems again in a moment.", ChatMessageType.Broadcast);
                return;
            }
            var plan = BuildPlan(player);
            if (plan.Key != shownKey)
            {
                player.SendMessage("Your gems or augmentations changed while the box was open - type /usegems again.", ChatMessageType.Broadcast);
                return;
            }

            var added = new long[Kinds.Length];
            long dead = 0, foreign = 0, failed = 0;
            foreach (var s in plan.Stacks)
            {
                var take = s.Take.Use + s.Take.Crumble;
                if (!player.TryConsumeFromInventoryWithNetworking(s.Gem, take))
                {
                    failed += take;
                    continue;
                }
                added[s.Kind] += s.Take.Use;
                if (s.Take.Foreign)
                    foreign += s.Take.Crumble;
                else
                    dead += s.Take.Crumble;
            }

            for (var i = 0; i < Kinds.Length; i++)
            {
                if (added[i] <= 0)
                    continue;
                var aug = Kinds[i].Aug;
                var newCount = (player.GetProperty(aug.AugProperty) ?? 0) + added[i];
                player.SetProperty(aug.AugProperty, newCount);
                AugPool.SendCount(player, aug.AugProperty, newCount);
                player.SendMessage($"Your {Kinds[i].Name} augmentations grow to {Num(newCount)}.", ChatMessageType.Broadcast);
            }
            if (dead > 0)
                player.SendMessage($"{Num(dead)} gem{(dead == 1 ? "" : "s")} that could add nothing more crumbled.", ChatMessageType.Broadcast);
            if (foreign > 0)
                player.SendMessage($"{Num(foreign)} gem{(foreign == 1 ? "" : "s")} earned by someone else crumbled.", ChatMessageType.Broadcast);
            if (failed > 0)
                player.SendMessage($"{Num(failed)} gem{(failed == 1 ? "" : "s")} could not be used - type /usegems again.", ChatMessageType.Broadcast);
            NoteHeld(player);
            TriuneEarning.PushHuntState(player, full: false);
        }

        // ---- pickup (the player's thread) -------------------------------------------------------------------------------

        /// <summary>
        /// Called when a player takes an item off a corpse. True = the gem crumbled (it was destroyed and the player told):
        /// their own earned gem that could add nothing, because the aug plus the earned gems of it they already carry or the
        /// server holds for them, with an end no higher than this gem's, fill this gem's end. Someone else's gem: SendHomeOnPickup.
        /// </summary>
        public static bool CrumbleOnPickup(Player player, WorldObject item, Container itemRootOwner)
        {
            try
            {
                var i = IndexOfGem(item?.WeenieClassId ?? 0);
                var stamp = Stamp(item);
                if (player == null || i < 0 || stamp == null || stamp.Value.Earner != player.Guid.Full)
                    return false;

                if (AugMove.AwaitsMove(player))
                    return false;   // old counters not moved yet: never destroy a gem on a count about to change

                var cfg = TriuneEarning.Current;
                var kind = Kinds[i];
                var ceiling = Ceiling(cfg, stamp.Value.Tier, kind);
                // used in the best order, gems with a higher end come after this one: only those up to its end compete for it
                var before = CarriedPiles(player, cfg, except: item)[i].Where(p => p.Ceiling <= ceiling);
                if (Reach(kind.Aug.Power(player), before) < ceiling)
                    return false;

                // the gem may have left the corpse during the pickup animation (another looter, the corpse rotting) - then this is
                // not ours to destroy: the normal pickup path reports its usual failure
                if (itemRootOwner == null || !itemRootOwner.TryRemoveFromInventory(item.Guid))
                    return false;
                var size = item.StackSize ?? 1;
                var name = item.Name;
                // the client is told before the guid is freed: the pending pickup is released (as every other abort of this
                // pickup does) and the gem leaves the open corpse window - Destroy sends nothing for an item inside a container
                player.Session?.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(player.Session, item.Guid.Full));
                player.Session?.Network.EnqueueSend(new GameMessageDeleteObject(item));
                item.Destroy();
                player.SendMessage(size > 1
                    ? $"The {Num(size)} gems crumble as you touch them - you already carry all the {kind.Name} augmentations these lands can give you."
                    : $"The {name} crumbles as you touch it - you already carry all the {kind.Name} augmentations these lands can give you.", ChatMessageType.Broadcast);
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[AugGems] CrumbleOnPickup for {player?.Name}: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Called when a player takes an item off a corpse, after CrumbleOnPickup. True = someone else's earned gem (a shared
        /// corpse, or one open to all at half rot): it comes off the corpse and goes to its earner - their pack, or held for their
        /// next login (Deliver) - instead of into this pack, where nobody could hand it back and it could only crumble (owner
        /// 2026-12-05: no gem is thrown away). The looter is told.
        /// </summary>
        public static bool SendHomeOnPickup(Player player, WorldObject item, Container itemRootOwner)
        {
            uint earner;
            try
            {
                if (player == null || !IsAugGem(item))
                    return false;
                var stamp = Stamp(item);
                if (stamp == null || stamp.Value.Earner == player.Guid.Full)
                    return false;
                earner = stamp.Value.Earner;

                // the gem may have left the corpse during the pickup animation (its earner took it, the corpse rotted) - then the
                // normal pickup path reports its usual failure
                if (itemRootOwner == null || !itemRootOwner.TryRemoveFromInventory(item.Guid))
                    return false;
            }
            catch (Exception ex)
            {
                log.Error($"[AugGems] SendHomeOnPickup for {player?.Name}: {ex}");
                return false;
            }

            // off the corpse now: this pickup is over whatever happens next (true), and the gem goes to its earner
            var size = item.StackSize ?? 1;
            var earnerName = EarnerNameFrom(item.GetProperty(PropertyString.LongDesc));
            try
            {
                // told as CrumbleOnPickup tells it, before the gem moves on: the pending pickup is released and the gem leaves
                // the open corpse window
                player.Session?.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(player.Session, item.Guid.Full));
                player.Session?.Network.EnqueueSend(new GameMessageDeleteObject(item));
            }
            catch (Exception ex)
            {
                log.Error($"[AugGems] SendHomeOnPickup for {player.Name}: telling the client failed: {ex}");
            }
            try
            {
                Deliver(earner, itemRootOwner.Name, null, new List<WorldObject> { item }, TakenForYouLine);
            }
            catch (Exception ex)
            {
                log.Error($"[AugGems] SendHomeOnPickup for {player.Name}: {OwedText(new[] { OwedOf(item) })} for 0x{earner:X8} not delivered: {ex}");
            }
            player.SendMessage(SentHomeLine(size, earnerName), ChatMessageType.Broadcast);
            return true;
        }

        /// <summary>
        /// The player's own earned gem - or a pack holding one (CodeRabbit #665) - moves into their pack or out of it (a pickup, a
        /// loot merge or split, a drop, a give, a chest: Player_Inventory). Once the move is done - queued behind the inventory
        /// action this is called from - the packs are noted for the pay tier and luminance buys (NoteHeld, whether gems drop or
        /// not), and with 'gemloot on' the hunting card is sent again, as after a kill: carried gems count toward its numbers
        /// (EarnCounts, CodeRabbit #662). Bound gems, and packs holding them, can no longer leave (Protect); this still notes it
        /// if one ever does.
        /// </summary>
        public static void RefreshCardSoon(Player player, WorldObject item)
        {
            if (player == null || !HoldsOwnEarnedGem(player, item))
                return;
            var chain = new ActionChain();
            chain.AddAction(player, ActionType.AugGems_Refresh, () =>
            {
                NoteHeld(player);
                if (TriuneEarning.Current.GemsAsLoot)
                    TriuneEarning.PushHuntState(player, full: false);
            });
            chain.EnqueueChain();
        }

        /// <summary>The /aug line for the earned gems a player carries (their own), or null when they carry none.</summary>
        public static string CarriedLine(Player player)
        {
            if (player == null)
                return null;
            var counts = new long[Kinds.Length];
            foreach (var item in player.GetAllPossessions())
            {
                var i = IndexOfGem(item.WeenieClassId);
                var stamp = i < 0 ? null : Stamp(item);
                if (stamp == null || stamp.Value.Earner != player.Guid.Full)
                    continue;
                counts[i] += item.StackSize ?? 1;
            }
            if (counts.All(c => c <= 0))
                return null;
            return "Augmentation gems in your pack: "
                + string.Join(", ", Enumerable.Range(0, Kinds.Length).Where(i => counts[i] > 0).Select(i => $"{Kinds[i].Name} {Num(counts[i])}"))
                + ". /usegems uses them all.";
        }

        /// <summary>Are Creature, Item and Life at the tier's end by their applied counts alone, without the gems the player
        /// carries (AugRoll.TierDone counts those)? For /aug: a tier that only carried gems fill says so.</summary>
        public static bool CilFullWithoutGems(Player player, TriuneEarning.Config cfg, int tier)
        {
            var counters = AugPool.Counters;
            var open = AugRoll.OpenMask(counters.Select(c => c.Power(player)).ToArray(), counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray());
            return AugRoll.CilDone(open, counters);
        }

        // ---- login ------------------------------------------------------------------------------------------------------------

        /// <summary>Brings the gems this player carries up to date. Every login, before the client first sees the pack; cheap
        /// when nothing to do. Every gem stacks to MaxStack, earned copies are bound to their earner (MakeStackable: Protect,
        /// 2026-12-05) and take the gem names (2026-11-22 for the attack schools), so copies made before read the same as new
        /// ones.</summary>
        public static void UpdateHeldGems(Player player)
        {
            if (player == null)
                return;
            foreach (var gem in player.GetAllPossessions())
            {
                var i = IndexOfGem(gem.WeenieClassId);
                if (i < 0)
                    continue;
                MakeStackable(gem);
                // only EARNED gems take the new name: an old vendor gem of the same wcid keeps its name (it is no longer used)
                if (Stamp(gem) != null && gem.Name != Kinds[i].GemName)
                    gem.Name = Kinds[i].GemName;
            }
            NoteHeld(player);   // the pay tier and luminance buys, read off the player's thread before their first kill
        }
    }
}
