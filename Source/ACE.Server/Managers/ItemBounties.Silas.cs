using System;
using System.Collections.Generic;
using System.Threading;

using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    // ── The ledger's growth quests: the Projection of Silas (owner 2026-12-04) ──────────────────
    //
    // Each step of item_bounty_ledger_growth is a quest. Once this is live, a character's NEXT completed bounty brings the
    // Projection of Silas (item_bounty_silas_wcid; SilasProjection.cs): seen and usable by that character only, he appears
    // at their side and follows them - across portals and logins - until they double-click him. Then he gives the quest for
    // the next slot (100 completed bounties for #5 by default), the count starts at 0, and he leaves. When the count is
    // reached he comes back and follows them again until they double-click him; then their ledger grows that slot, he names
    // the next quest - the count starting again - and leaves. So on to the last step (#10), after which he never comes again
    // unless the server adds a step. Bounties completed while he waits to be used don't count toward anything ("the count
    // begins once the ledger upgrades"). While the ledger can't grow (no readable steps, or the cap at MaxSlots) whatever he
    // was bringing waits - the quest, or the slot with its count - and he doesn't come for it until it can.
    //
    // Where a character stands is kept on the character: PropertyInt.ItemBountyLedgerQuest (LedgerQuest below), with
    // ItemBountyExtraSlots (slots grown) and ItemBountyGrowthProgress (the count). Only that state is saved; the projection
    // never is. SilasHeartbeat brings him back whenever the state says he should be there and he isn't (a login, a portal,
    // a recall, a death, a server restart).
    //
    // With item_bounty_silas_wcid 0, or its weenie missing from the world database, the same quests start and the same
    // slots grow at once, told by chat (ChatLines) - nothing is ever stuck waiting for a projection that can't come.
    public static partial class ItemBounties
    {
        /// <summary>Where a character stands in their ledger's growth quests (PropertyInt.ItemBountyLedgerQuest).</summary>
        internal enum LedgerQuest
        {
            /// <summary>Not met yet: their next completed bounty brings Silas with the quest for the next slot.</summary>
            None = 0,
            /// <summary>Silas has come with the quest for the next slot; he follows them until they use him.</summary>
            Offer = 1,
            /// <summary>The quest is on: completed bounties count toward the step (ItemBountyGrowthProgress).</summary>
            Hunting = 2,
            /// <summary>The step is done: Silas has come with the slot; he follows them until they use him.</summary>
            Reward = 3,
            /// <summary>The ledger can't grow any more; Silas comes again only if the server adds a step.</summary>
            Done = 4,
        }

        /// <summary>What Silas has to say when he is used (SilasLines, ChatLines).</summary>
        internal enum SilasNews
        {
            /// <summary>Nothing: he wasn't needed after all.</summary>
            Leave,
            /// <summary>The first quest: he introduces himself.</summary>
            FirstQuest,
            /// <summary>A quest for a character he has met before (a step the server added later).</summary>
            Quest,
            /// <summary>The ledger grew a slot, and here is the next quest.</summary>
            Grew,
            /// <summary>The ledger grew its last slot.</summary>
            GrewLast,
            /// <summary>The ledger can't grow right now (the server's steps or cap changed meanwhile): what he brought waits.</summary>
            NoRoom,
        }

        /// <summary>A character's LedgerQuest; unset, or a value that isn't one, reads as None.</summary>
        internal static LedgerQuest QuestOf(Player player)
        {
            var value = player?.GetProperty(PropertyInt.ItemBountyLedgerQuest) ?? 0;
            return value >= (int)LedgerQuest.None && value <= (int)LedgerQuest.Done ? (LedgerQuest)value : LedgerQuest.None;
        }

        /// <summary>Stores where a character stands: the quest (unset for None) and its count (unset for 0).</summary>
        private static void StoreQuest(Player player, LedgerQuest quest, int progress)
        {
            if (quest == LedgerQuest.None)
                player.RemoveProperty(PropertyInt.ItemBountyLedgerQuest);
            else if ((int)quest != (player.GetProperty(PropertyInt.ItemBountyLedgerQuest) ?? 0))
                player.SetProperty(PropertyInt.ItemBountyLedgerQuest, (int)quest);

            if (progress <= 0)
                player.RemoveProperty(PropertyInt.ItemBountyGrowthProgress);
            else if (progress != (player.GetProperty(PropertyInt.ItemBountyGrowthProgress) ?? 0))
                player.SetProperty(PropertyInt.ItemBountyGrowthProgress, progress);
        }

        // ── The rules (pure; unit-tested) ────────────────────────────────────

        /// <summary>
        /// Where a character stands after <paramref name="completed"/> more completed bounties, and whether Silas should come
        /// now (Call). Not met (None), or every slot grown when the server has added a step (Done): Silas comes with the quest
        /// (Offer, the count at 0). On the quest (Hunting): they count; reaching the step - or a step lowered below the count -
        /// sends him with the slot (Reward); what was counted past the step isn't carried over. While he is on his way (Offer,
        /// Reward) nothing counts. While the ledger can't grow (CanGrow: every step grown, MaxSlots reached, or no readable
        /// steps) nothing changes and the count is kept. Bad stored values (below 0) read as 0.
        /// </summary>
        internal static (LedgerQuest Quest, int Progress, bool Call) QuestCompleted(LedgerQuest quest, int extra, int progress, int completed,
            IReadOnlyList<int> steps, long setting)
        {
            extra = Math.Max(0, extra);
            progress = Math.Max(0, progress);
            if (completed <= 0)
                return (quest, progress, false);

            var canGrow = CanGrow(extra, steps, setting);
            switch (quest)
            {
                case LedgerQuest.Hunting:
                {
                    if (!canGrow)
                        return (quest, progress, false);
                    var step = steps[extra];
                    return (long)progress + completed >= step
                        ? (LedgerQuest.Reward, step, true)
                        : (quest, progress + completed, false);
                }
                case LedgerQuest.None:
                case LedgerQuest.Done:
                    return canGrow ? (LedgerQuest.Offer, 0, true) : (quest, progress, false);
                default:
                    return (quest, progress, false);
            }
        }

        /// <summary>
        /// What using Silas does. With the quest (Offer): it starts, the count at 0 (Hunting). With the slot (Reward): the
        /// ledger grows it, and the next quest starts at 0 (Hunting) - or, at the last step, the ledger is done (Done). If the
        /// ledger can't grow right now (CanGrow: the server's steps or cap changed meanwhile), NoRoom and nothing changes: the
        /// quest or the slot - with its count - waits for him to bring it again once it can (SilasWanted). Any other state: he
        /// had nothing (Leave), nothing changes. Bad stored values (below 0) read as 0.
        /// </summary>
        internal static (LedgerQuest Quest, int Extra, int Progress, SilasNews News) QuestUsed(LedgerQuest quest, int extra, int progress,
            IReadOnlyList<int> steps, long setting)
        {
            extra = Math.Max(0, extra);
            progress = Math.Max(0, progress);
            if (quest != LedgerQuest.Offer && quest != LedgerQuest.Reward)
                return (quest, extra, progress, SilasNews.Leave);

            if (!CanGrow(extra, steps, setting))
                return (quest, extra, progress, SilasNews.NoRoom);

            if (quest == LedgerQuest.Offer)
                return (LedgerQuest.Hunting, extra, 0, extra == 0 ? SilasNews.FirstQuest : SilasNews.Quest);

            extra++;
            return CanGrow(extra, steps, setting)
                ? (LedgerQuest.Hunting, extra, 0, SilasNews.Grew)
                : (LedgerQuest.Done, extra, 0, SilasNews.GrewLast);
        }

        /// <summary>
        /// The ledger's line about its next slot (the ledger's page and description, /bounty), or null when it can't grow. On
        /// the quest: "Next slot (#5): 12 of 100 bounties completed" (GrowthLine). Otherwise where Silas is with it -
        /// <paramref name="silas"/> false (no projection, item_bounty_silas_wcid 0) words it without him. No final period: the
        /// callers add one.
        /// </summary>
        internal static string QuestLine(LedgerQuest quest, int extra, int progress, IReadOnlyList<int> steps, long setting, bool silas)
        {
            extra = Math.Max(0, extra);
            if (!CanGrow(extra, steps, setting))
                return null;

            var next = $"Next slot (#{MaxActive(setting, extra) + 1})";
            switch (quest)
            {
                case LedgerQuest.Hunting:
                    return GrowthLine(extra, progress, steps, setting);
                case LedgerQuest.Offer:
                    return silas ? $"{next}: the Projection of Silas has its quest for you - double-click him" : $"{next}: its quest starts now";
                case LedgerQuest.Reward:
                    return silas ? $"{next}: done - double-click the Projection of Silas to grow your ledger" : $"{next}: done - your ledger grows now";
                default:
                    return silas ? $"{next}: complete a bounty and the Projection of Silas will find you with its quest"
                        : $"{next}: its quest starts at your next completed bounty";
            }
        }

        /// <summary>"second" to "tenth" (the ledger's slots past the first); any other number as "#n".</summary>
        internal static string Ordinal(int n)
        {
            string[] words = { "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth" };
            return n >= 1 && n <= words.Length ? words[n - 1] : $"#{n}";
        }

        /// <summary>
        /// What the Projection of Silas says when he is used, a tell per line, for a ledger that has <paramref name="extra"/>
        /// slots grown after it (QuestUsed). <paramref name="done"/>: the bounties the quest just finished took - the count
        /// recorded when it was done, which a step changed since doesn't alter. A dark, stealthy bounty hunter (the owner,
        /// 2026-12-04). Plain ASCII.
        /// </summary>
        internal static string[] SilasLines(SilasNews news, int extra, int done, IReadOnlyList<int> steps, long setting)
        {
            extra = Math.Max(0, extra);
            var max = MaxActive(setting, extra);
            var next = extra < steps.Count ? steps[extra] : 0;   // the next quest's count

            switch (news)
            {
                case SilasNews.FirstQuest:
                    return new[]
                    {
                        "Easy. Leave your blade where it is - I am only a projection, and no eyes but yours can see me. The name is Silas.",
                        $"I have watched you work that Bounty Ledger. You are good. Too good to be held to {max} bounties at a time.",
                        $"Complete {next:N0} bounties and I will find you again, and open a {Ordinal(max + 1)} slot in your ledger. The count starts now.",
                    };
                case SilasNews.Quest:
                    return new[]
                    {
                        "We meet again. It seems a ledger can be pushed further than I thought.",
                        $"Complete {next:N0} more bounties and I will open slot #{max + 1} in your ledger. The count starts now.",
                    };
                case SilasNews.Grew:
                    return new[]
                    {
                        $"{done:N0} bounties, as promised. Hold out your ledger.",
                        $"There. It holds {max} bounties at once now.",
                        $"And it can grow further. Complete {next:N0} more bounties and I will come back to open slot #{max + 1}. Good hunting.",
                    };
                case SilasNews.GrewLast:
                    // "as many as any ledger can hold" only at MaxSlots: the server's steps may end below it
                    return max >= MaxSlots
                        ? new[]
                        {
                            $"{done:N0} bounties. I had my doubts anyone would see it through. Hold out your ledger.",
                            $"There. {max} bounties at once - as many as any ledger can hold.",
                            "There is nothing left for me to teach you. Good hunting, bounty hunter.",
                        }
                        : new[]
                        {
                            $"{done:N0} bounties, as promised. Hold out your ledger.",
                            $"There. It holds {max} bounties at once now.",
                            "That was the last of my quests for your ledger. Good hunting, bounty hunter.",
                        };
                case SilasNews.NoRoom:
                    return new[] { "Hm. Your ledger has no room left to grow. Nothing for me to do here - for now." };
                default:
                    return Array.Empty<string>();
            }
        }

        /// <summary>The same news told by chat when there is no projection (item_bounty_silas_wcid 0). Plain ASCII.</summary>
        internal static string[] ChatLines(SilasNews news, int extra, IReadOnlyList<int> steps, long setting)
        {
            extra = Math.Max(0, extra);
            var max = MaxActive(setting, extra);
            switch (news)
            {
                case SilasNews.FirstQuest:
                case SilasNews.Quest:
                    return extra < steps.Count
                        ? new[] { $"Your Bounty Ledger can grow: complete {steps[extra]:N0} bounties, counted from now, to open slot #{max + 1}." }
                        : Array.Empty<string>();
                case SilasNews.Grew:
                case SilasNews.GrewLast:
                    return new[] { GrewText(extra, steps, setting) };
                default:
                    return Array.Empty<string>();
            }
        }

        // ── Bringing him, and using him ──────────────────────────────────────

        /// <summary>Whether Silas comes as a projection (item_bounty_silas_wcid set): how the ledger's lines word it.</summary>
        private static bool SilasOn => ServerConfig.item_bounty_silas_wcid.Value > 0;

        /// <summary>The item_bounty_silas_wcid value last logged as unusable, so it is logged once.</summary>
        private static long silasMissingLogged;

        /// <summary>When a projection that couldn't enter the world was last logged (one warning a minute at most).</summary>
        private static long silasSummonWarnTicks;

        /// <summary>
        /// item_bounty_silas_wcid's weenie - a creature - or null: 0, or not in the world database, or not a creature (logged
        /// once for each value).
        /// </summary>
        private static Weenie SilasWeenie()
        {
            var wcid = ServerConfig.item_bounty_silas_wcid.Value;
            if (wcid <= 0 || wcid > uint.MaxValue)
                return null;

            var weenie = DatabaseManager.World.GetCachedWeenie((uint)wcid);
            if (weenie != null && (weenie.WeenieType == WeenieType.Creature || weenie.WeenieType == WeenieType.Pet))
                return weenie;

            if (Interlocked.Exchange(ref silasMissingLogged, wcid) != wcid)
                log.Warn($"[ItemBounty] item_bounty_silas_wcid {wcid} is {(weenie == null ? "not in the world database" : "not a creature")} (Database/Updates/World/2026-12-04-00-Projection-Of-Silas.sql): no Projection of Silas - his quests start and his slots grow at once, told by chat.");
            return null;
        }

        /// <summary>
        /// Whether the Projection of Silas still has something for this player that he can hand over now: a quest to give, or a
        /// slot - while the ledger can grow (CanGrow). While it can't, what he brings waits and he doesn't come for it.
        /// </summary>
        internal static bool SilasWanted(Player player)
        {
            var quest = QuestOf(player);
            return SilasOn && (quest == LedgerQuest.Offer || quest == LedgerQuest.Reward) && CanHandOver(player);
        }

        /// <summary>Whether this player's ledger can grow right now (CanGrow at the live steps and cap).</summary>
        private static bool CanHandOver(Player player)
            => CanGrow(ExtraSlots(player), GrowthSteps, ServerConfig.item_bounty_max_active.Value);

        /// <summary>
        /// Silas is needed (Offer, Reward): the projection is sent for (RequestSilas), or with none (SilasWeenie) it is settled
        /// at once and told by chat. On the player's thread.
        /// </summary>
        private static void SilasCome(Player player)
        {
            try
            {
                if (SilasWeenie() == null)
                    SilasUsed(player, null);
                else
                    RequestSilas(player);
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] SilasCome {player?.Name}: {ex}");
            }
        }

        /// <summary>
        /// Sends for the projection, on the world thread between landblock ticks (as the prestige guide wisp): he comes if the
        /// player can have him now (SilasProjection.CanCome), still has something from him, and none is with them yet.
        /// Otherwise nothing: SilasHeartbeat asks again every few seconds.
        /// </summary>
        private static void RequestSilas(Player player)
        {
            if (!SilasProjection.CanCome(player))
                return;

            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.ItemBounty_Silas, () =>
            {
                try
                {
                    if (!SilasProjection.CanCome(player) || !SilasWanted(player) || SilasProjection.For(player.Guid.Full) != null)
                        return;

                    var weenie = SilasWeenie();
                    if (weenie == null)
                        return;   // gone meanwhile: the next heartbeat settles it by chat

                    if (SilasProjection.Summon(player, weenie) == null)
                    {
                        var now = DateTime.UtcNow.Ticks;
                        var last = Interlocked.Read(ref silasSummonWarnTicks);
                        if (now - last >= TimeSpan.TicksPerMinute && Interlocked.CompareExchange(ref silasSummonWarnTicks, now, last) == last)
                            log.Warn($"[ItemBounty] the Projection of Silas couldn't enter the world beside {player.Name} at {player.Location}; he tries again at their next heartbeat");
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] RequestSilas {player.Name}: {ex}");
                }
            }));
        }

        /// <summary>
        /// Every player heartbeat (Player.Heartbeat, about every 5 s): brings the projection back to a player he still has a
        /// quest or a slot for - after a login, a portal, a recall, a death or a restart, or when one was left behind where
        /// nothing ticks to send it away - or, with no projection, settles it by chat. One property read for everyone else.
        /// On the player's thread.
        /// </summary>
        public static void SilasHeartbeat(Player player)
        {
            var quest = QuestOf(player);
            if (quest != LedgerQuest.Offer && quest != LedgerQuest.Reward)
                return;

            try
            {
                // the ledger can't grow right now: what he brings waits, and he doesn't come for it (not even by chat)
                if (!CanHandOver(player))
                    return;

                if (SilasWeenie() == null)
                {
                    SilasUsed(player, null);
                    return;
                }

                var silas = SilasProjection.For(player.Guid.Full);
                if (silas != null)
                {
                    if (silas.Leaving || silas.IsWithPlayer())
                        return;
                    silas.SendAway();
                }

                RequestSilas(player);
            }
            catch (Exception ex)
            {
                log.Error($"[ItemBounty] SilasHeartbeat {player.Name}: {ex}");
            }
        }

        /// <summary>
        /// The player used their Projection of Silas (<paramref name="silas"/>) - or, with no projection (null), Silas is
        /// settled for them by chat: QuestUsed is stored at once (the quest starts; or the ledger grows and the next quest
        /// starts), the tracker shows a slot grown, and then he says so - a tell per line, a bow, and he goes - or the chat
        /// does. On the player's thread.
        /// </summary>
        internal static void SilasUsed(Player player, SilasProjection silas)
        {
            if (player == null)
                return;

            var steps = GrowthSteps;
            var setting = ServerConfig.item_bounty_max_active.Value;
            var quest = QuestOf(player);
            var extra = ExtraSlots(player);
            var progress = player.GetProperty(PropertyInt.ItemBountyGrowthProgress) ?? 0;
            var (newQuest, newExtra, newProgress, news) = QuestUsed(quest, extra, progress, steps, setting);

            // what the finished quest took: the count recorded when it was done (a step changed since doesn't alter it)
            var done = progress > 0 ? progress : extra < steps.Count ? steps[extra] : 0;

            if (newExtra != extra)
                player.SetProperty(PropertyInt.ItemBountyExtraSlots, newExtra);
            StoreQuest(player, newQuest, newProgress);

            if (news != SilasNews.Leave)
                log.Info($"[ItemBounty] ledger quest {player.Name}: {quest} -> {newQuest}, {news}"
                    + (newExtra != extra ? $", the ledger grew to {MaxActiveFor(player)} bounties at once" : "")
                    + (silas == null ? " (told by chat)" : ""));

            if (newExtra != extra)
            {
                try
                {
                    PushDisplay(player, LoadSlots(player), force: false);   // the Bounty Tracker lists the slot grown now
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] PushDisplay: {ex}");
                }
            }

            if (silas != null)
                silas.SpeakAndLeave(player, SilasLines(news, newExtra, done, steps, setting));
            else
                foreach (var line in ChatLines(news, newExtra, steps, setting))
                    Tell(player, line);
        }

        // ── /bounty silas ────────────────────────────────────────────────────

        /// <summary>
        /// /bounty silas: where the player stands in their ledger's growth quest, and the Projection of Silas sent for at once
        /// if he should be with them and isn't. Developer: /bounty silas set &lt;0-4&gt; [count] [slots grown] - a state to test
        /// with (0 not met, 1 he has the quest, 2 on the quest, 3 he has the slot, 4 done). On the player's thread.
        /// </summary>
        public static void SilasCommand(Player player, string[] args, bool isDev)
        {
            if (player == null)
                return;

            LandblockManager.RunOnThreadFor(player, ActionType.ItemBounty_Command, () =>
            {
                try
                {
                    if (args != null && args.Length >= 1 && args[0].Equals("set", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!isDev)
                        {
                            Tell(player, "Usage: /bounty silas");
                            return;
                        }
                        SilasSet(player, args);
                        return;
                    }

                    var line = GrowthLineFor(player);
                    Tell(player, line != null ? line + "."
                        : $"Your Bounty Ledger holds {MaxActiveFor(player)} bounties at once - it can't grow any further.");

                    if (SilasWanted(player) && SilasProjection.For(player.Guid.Full) == null)
                        SilasCome(player);
                }
                catch (Exception ex)
                {
                    log.Error($"[ItemBounty] /bounty silas {player.Name}: {ex}");
                }
            });
        }

        /// <summary>/bounty silas set &lt;0-4&gt; [count] [slots grown] (Developer): stores the state given, then brings Silas if it says so.</summary>
        private static void SilasSet(Player player, string[] args)
        {
            const string usage = "Usage: /bounty silas set <0-4> [count] [slots grown]  (0 not met, 1 Silas has the quest, 2 on the quest, 3 Silas has the slot, 4 done)";

            if (args.Length < 2 || !int.TryParse(args[1], out var q) || q < (int)LedgerQuest.None || q > (int)LedgerQuest.Done)
            {
                Tell(player, usage);
                return;
            }

            var progress = 0;
            if (args.Length >= 3 && (!int.TryParse(args[2], out progress) || progress < 0))
            {
                Tell(player, usage);
                return;
            }

            var extra = ExtraSlots(player);
            if (args.Length >= 4 && (!int.TryParse(args[3], out extra) || extra < 0 || extra > MaxGrowthSteps))
            {
                Tell(player, usage);
                return;
            }

            var grew = extra != ExtraSlots(player);
            if (extra == 0)
                player.RemoveProperty(PropertyInt.ItemBountyExtraSlots);
            else
                player.SetProperty(PropertyInt.ItemBountyExtraSlots, extra);
            StoreQuest(player, (LedgerQuest)q, progress);
            if (grew)
                PushDisplay(player, LoadSlots(player), force: false);

            log.Info($"[ItemBounty] /bounty silas set {player.Name}: {(LedgerQuest)q}, {progress} counted, {extra} extra slot(s)");
            Tell(player, $"Ledger quest set: {(LedgerQuest)q}, {progress} counted, {extra} slot(s) grown ({MaxActiveFor(player)} bounties at once).");

            // a projection already out stays or goes by the state on its own; one that should come is sent for now
            if (SilasWanted(player) && SilasProjection.For(player.Guid.Full) == null)
                SilasCome(player);
        }
    }
}
