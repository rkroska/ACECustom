using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    ///     (Gem of War / Void / Melee / Missile Augmentation, SchoolGems);
    ///   - a gem is stamped with its earner and the tier it dropped at. It adds +1 for its earner while that aug is under the
    ///     end of the gem's own tier (Ceiling); one that can never add anything again crumbles, and so does anyone else's;
    ///   - while gems drop, the rewards decide with each aug's count PLUS the earner's own carried gems of it (EarnCounts): an
    ///     aug whose gems already fill the tier is full, exactly as if they had been used;
    ///   - gems the corpse never gets - no corpse, a full one, one placed nowhere, a creature gone before its corpse is made -
    ///     go to their earner instead: the pack, or the earner's feet when it is full (Hand, AddToCorpse, RescueFromCorpse,
    ///     OnVictimGone);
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

        /// <summary>The Ancient Statue of unknown origin: sells the luminance NPC's gems for Enlightened Coins.</summary>
        public const uint AncientStatueWcid = 300002;
        public const uint EnlightenedCoinWcid = 300004;

        /// <summary>The seven gems, in AugPool.Counters order. The attack-school gems are SchoolGems.Schools' (tested).</summary>
        public static readonly Kind[] Kinds =
        {
            new Kind { Name = "Creature", GemWcid = CreatureGemWcid, GemName = "Gem of Creature Augmentation", Counter = 0, PurchaseGemWcid = 300005, FallbackCoins = 3 },
            new Kind { Name = "Item",     GemWcid = ItemGemWcid,     GemName = "Gem of Item Augmentation",     Counter = 1, PurchaseGemWcid = 300006, FallbackCoins = 18 },
            new Kind { Name = "Life",     GemWcid = LifeGemWcid,     GemName = "Gem of Life Augmentation",     Counter = 2, PurchaseGemWcid = 300007, FallbackCoins = 12 },
            new Kind { Name = "War",      GemWcid = 777700052, GemName = "Gem of War Augmentation",     Counter = 3, IsSchool = true, PurchaseGemWcid = 300008,  FallbackCoins = 5 },
            new Kind { Name = "Void",     GemWcid = 777700057, GemName = "Gem of Void Augmentation",    Counter = 4, IsSchool = true, PurchaseGemWcid = 300009,  FallbackCoins = 5 },
            new Kind { Name = "Melee",    GemWcid = 777700062, GemName = "Gem of Melee Augmentation",   Counter = 5, IsSchool = true, PurchaseGemWcid = 2003002, FallbackCoins = 5 },
            new Kind { Name = "Missile",  GemWcid = 777700067, GemName = "Gem of Missile Augmentation", Counter = 6, IsSchool = true, PurchaseGemWcid = 2003003, FallbackCoins = 5 },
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

        // ---- stacks of 1,000 (PR #624's stacking, every gem) -------------------------------------------------------------

        /// <summary>The most gems one stack holds.</summary>
        public const int MaxStack = 1000;

        /// <summary>Lets a gem stack to MaxStack. Set on every gem the server makes or meets - the drop, a split, a merge, the
        /// login pass over the packs - so gems made before the world SQL raised the weenies stack too.</summary>
        public static void MakeStackable(WorldObject gem)
        {
            if (gem is Stackable && IsAugGem(gem) && (gem.MaxStackSize ?? 1) < MaxStack)
                gem.MaxStackSize = (ushort)MaxStack;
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

        /// <summary>Copies a gem's stamp (earner, tier, the "Earned by" line, its name) and its stack limit onto a stack split
        /// off it: a split makes the new stack from the weenie, which knows none of them.</summary>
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

        /// <summary>The player's own earned gems by aug (Kinds order): one (end, how many) pile per stack, every gem counted.</summary>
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
            return piles;
        }

        /// <summary>
        /// The counts the hunting rewards decide with (AugPool.Counters order). Without gem drops: each aug's count as power
        /// reads it. With 'gemloot on': that count plus how far the player's own carried gems of that aug reach, plus the gems
        /// this kill has dropped so far (<paramref name="drop"/>) - so an aug is full once its gems fill it, as if used.
        /// Gems still lying in a corpse do not count.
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

            GiveToPlayer(player, specs.SelectMany(MakeGems));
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
        /// A monster corpse that could enter the world neither at the death spot nor at the killer's feet (Creature.CreateCorpse,
        /// the victim's thread): its earned gems come back out and go to their earners, not onto a corpse nobody can reach
        /// (CodeRabbit #662). A corpse that entered the world keeps them.
        /// </summary>
        public static void RescueFromCorpse(Corpse corpse)
        {
            if (corpse == null)
                return;

            List<WorldObject> gems;
            try
            {
                gems = corpse.Inventory.Values.Where(w => IsAugGem(w) && Stamp(w) != null).ToList();
                gems.RemoveAll(g => !corpse.TryRemoveFromInventory(g.Guid));
            }
            catch (Exception ex)
            {
                log.Error($"[AugGems] RescueFromCorpse for {corpse.Name}: {ex}");
                return;
            }

            foreach (var earner in gems.GroupBy(g => Stamp(g).Value.Earner))
                Deliver(earner.Key, corpse.Name, null, earner.ToList());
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
        /// again: carried gems count toward it. An earner who logged off in the seconds since the kill gets none (Undelivered).
        /// </summary>
        private static void Deliver(uint earner, string from, List<GemSpec> specs, List<WorldObject> made)
        {
            var player = PlayerManager.GetOnlinePlayer(earner);
            if (player == null)
            {
                Undelivered(earner, from, specs, made);
                return;
            }

            LandblockManager.RunOnThreadFor(player, ActionType.AugGems_Deliver, () =>
            {
                try
                {
                    // the world queue runs this later: still the same character online?
                    if (!ReferenceEquals(PlayerManager.GetOnlinePlayer(earner), player))
                    {
                        Undelivered(earner, from, specs, made);
                        return;
                    }
                    GiveToPlayer(player, made ?? specs.SelectMany(MakeGems));
                    TriuneEarning.PushHuntState(player, full: false);
                }
                catch (Exception ex)
                {
                    log.Error($"[AugGems] delivering the gems from {from} to {player.Name}: {ex}");
                }
            });
        }

        /// <summary>Gems for an earner who is no longer online: logged, and any already made are destroyed (never placed).</summary>
        private static void Undelivered(uint earner, string from, List<GemSpec> specs, List<WorldObject> made)
        {
            var count = made != null ? made.Sum(g => (long)(g.StackSize ?? 1)) : specs?.Sum(s => s.Count) ?? 0;
            log.Warn($"[AugGems] {count} gem(s) from {from} for 0x{earner:X8} not delivered: the earner is offline");
            made?.ForEach(g => g.Destroy());
        }

        /// <summary>The gems for the player's pack (the player's own thread); a full pack drops them at their feet. One that can go
        /// neither place is logged.</summary>
        private static void GiveToPlayer(Player player, IEnumerable<WorldObject> gems)
        {
            var any = false;
            foreach (var gem in gems)
            {
                any = true;
                if (player.TryCreateInInventoryWithNetworking(gem))
                    continue;
                if (player.Location != null && player.CurrentLandblock != null)
                {
                    gem.Location = new Position(player.Location);
                    if (LandblockManager.AddObject(gem))
                        continue;
                }
                log.Error($"[AugGems] {gem.Name} x{gem.StackSize ?? 1} for {player.Name} could not be placed anywhere");
                gem.Destroy();
            }
            if (any)
                player.SendMessage("Your augmentation gems from that kill came straight to you.", ChatMessageType.Broadcast);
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
                    log.Warn($"[AugGems] gem {kind.GemWcid} ({kind.GemName}) could not be created - is the gem SQL imported?");
                    break;
                }
                MakeStackable(gem);
                var size = gem is Stackable ? StackSizes(left, gem.MaxStackSize ?? 1)[0] : 1;
                gem.AllowedActivator = spec.Earner;
                gem.SetProperty(PropertyInt.EarnedGemTier, spec.Tier);
                gem.SetProperty(PropertyString.LongDesc, $"Earned by {AsciiOnly(spec.EarnerName)}.");
                if (gem.Name != kind.GemName)
                    gem.Name = kind.GemName;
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
            TriuneEarning.PushHuntState(player, full: false);
        }

        // ---- pickup (the player's thread) -------------------------------------------------------------------------------

        /// <summary>
        /// Called when a player takes an item off a corpse. True = the gem crumbled (it was destroyed and the player told):
        /// their own earned gem that could add nothing, because the aug plus the earned gems of it they already carry with an
        /// end no higher than this gem's fill this gem's end.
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
        /// The player's own earned gem moves into their pack from outside it (a pickup, a loot merge or split: Player_Inventory).
        /// Carried gems count toward the hunting card's numbers (EarnCounts), so the card is sent again once the move is done -
        /// queued behind the inventory action this is called from - as after a kill (CodeRabbit #662).
        /// </summary>
        public static void RefreshCardSoon(Player player, WorldObject item)
        {
            if (player == null || !IsAugGem(item) || Stamp(item)?.Earner != player.Guid.Full || !TriuneEarning.Current.GemsAsLoot)
                return;
            var chain = new ActionChain();
            chain.AddAction(player, ActionType.AugGems_Refresh, () => TriuneEarning.PushHuntState(player, full: false));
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
        /// when nothing to do. Every gem stacks to MaxStack, and earned copies take the gem names (2026-11-22 for the attack
        /// schools), so copies made before read the same as new ones.</summary>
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
        }
    }
}
