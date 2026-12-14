using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// Reads an object's emote script the way EmoteManager runs it, for the Recipes page: every way through the script
    /// is kept apart, so what one branch takes or stamps is never shown against what another branch hands out.
    /// </summary>
    internal sealed class ScriptWalker
    {
        // Bounds for pathological scripts: ways through one set, and sets read for one starting action.
        private const int MaxOutcomes = 64;
        private const int MaxSetReads = 4000;

        private readonly ILookup<(uint Category, string Quest), EmoteRow> branches;
        private readonly Dictionary<uint, List<ActionRow>> actions;
        private readonly Dictionary<uint, List<Outcome>> done = new();
        private readonly HashSet<uint> running = new();
        private int reads;
        private int loops;

        public ScriptWalker(ILookup<(uint Category, string Quest), EmoteRow> branches, Dictionary<uint, List<ActionRow>> actions)
        {
            this.branches = branches;
            this.actions = actions;
        }

        /// <summary>
        /// The ways through a group of sets answering the same thing. As GetEmoteSet does, one set is drawn: the first
        /// whose probability is above the roll, so sets sharing a probability never both run and a highest probability
        /// below 1 leaves a chance of none.
        /// </summary>
        public List<Outcome> Pick(List<EmoteRow> sets)
        {
            var choices = new List<EmoteRow>();
            var reached = 0f;
            foreach (var set in sets.OrderBy(s => s.Probability))
            {
                if (set.Probability <= reached || reached >= 1f)
                    continue;
                choices.Add(set);
                reached = set.Probability;
            }
            var maybeNothing = reached < 1f;
            if (choices.Count == 0)
                return Nothing();
            if (choices.Count == 1 && !maybeNothing)
                return Run(choices[0]);

            var drawn = choices.SelectMany(Run).ToList();
            if (maybeNothing)
                drawn.Add(new Outcome());

            // A reward is certain only when every possible draw hands out the same number of it.
            bool Certain(Reward reward) => drawn.All(o => o.Gives.Any(g => g.Wcid == reward.Wcid && g.Parts.SequenceEqual(reward.Parts) && !g.Chance));

            // Draws that cost and stamp the same are one entry listing everything it can pay.
            return Limit(drawn.GroupBy(o => o.CostKey()).Select(group =>
            {
                var merged = group.First().Copy();
                merged.Gives = group.SelectMany(o => o.Gives).GroupBy(g => g.Wcid)
                    .Select(g => { var most = g.MaxBy(x => x.Amount); return most with { Chance = !Certain(most) }; })
                    .ToList();
                return merged;
            }));
        }

        private static List<Outcome> Nothing() => new() { new Outcome() };

        private List<Outcome> Run(EmoteRow set)
        {
            if (done.TryGetValue(set.Id, out var known))
                return known;
            if (reads >= MaxSetReads || !running.Add(set.Id))
            {
                loops++;
                return Nothing();
            }
            reads++;
            var loopsBefore = loops;

            var ways = Nothing();
            var rows = actions.GetValueOrDefault(set.Id) ?? new List<ActionRow>();
            // Everything this set takes itself, and what it has taken so far.
            var allTaken = new Outcome();
            foreach (var a in rows)
                if ((EmoteType)a.Type == EmoteType.TakeItems)
                    Apply(allTaken, EmoteType.TakeItems, a);
            var taken = new Outcome();
            // The branches to add, per question asked. The same inquiry repeated with nothing changed in between gets
            // the same answer, so its branches are kept per answer rather than combined across answers.
            var asked = new List<Dictionary<EmoteCategory, List<Outcome>>>();
            var answered = new Dictionary<(EmoteType, string, uint?, int?, int?, int), Dictionary<EmoteCategory, List<Outcome>>>();
            var changes = 0;
            foreach (var a in rows)
            {
                var type = (EmoteType)a.Type;
                if (type == EmoteType.TakeItems)
                    Apply(taken, type, a);
                foreach (var way in ways)
                    Apply(way, type, a);

                var categories = BranchesOf(type);
                if (ChangesState(type))
                    changes++;
                if (categories == null || string.IsNullOrEmpty(a.Message))
                    continue;

                // Only inquiries whose whole question is in the key; everything else is answered afresh each time.
                var repeatable = type is EmoteType.InqQuest or EmoteType.InqMyQuest or EmoteType.InqAccountQuest
                    or EmoteType.InqIPQuest or EmoteType.InqFellowQuest or EmoteType.InqOwnsItems or EmoteType.InqEvent;
                var key = (type, a.Message.ToUpperInvariant(), a.WeenieClassId, a.StackSize, a.Amount, changes);
                Dictionary<EmoteCategory, List<Outcome>> answers = null;
                var again = repeatable && answered.TryGetValue(key, out answers);
                if (!again)
                {
                    answers = new Dictionary<EmoteCategory, List<Outcome>>();
                    asked.Add(answers);
                    if (repeatable)
                        answered[key] = answers;
                }

                // The branch runs after this set; the rest of this set runs whichever branch is taken.
                foreach (var category in categories)
                {
                    var next = new List<Outcome>();
                    var targets = branches?[((uint)category, a.Message.ToUpperInvariant())].ToList();
                    var results = targets == null || targets.Count == 0 ? Nothing() : Pick(targets);
                    foreach (var result in results)
                    {
                        var branch = result.Copy();
                        // A branch runs after this whole set, so its item checks come after everything taken here.
                        branch.CheckedAfter(allTaken);
                        branch.Conditional |= IsCondition(type, category);
                        // Passing an item check means the player has to bring those items, taken or not.
                        if (type == EmoteType.InqOwnsItems && category == EmoteCategory.TestSuccess
                            && a.WeenieClassId is uint owned && owned != 0 && (a.StackSize ?? 1) > 0)
                            branch.Own(owned, (a.StackSize ?? 1) + taken.Taken(owned));
                        // Failing it means having fewer; two checks that cannot both hold never happen on one way.
                        if (type == EmoteType.InqOwnsItems && category == EmoteCategory.TestFailure
                            && a.WeenieClassId is uint fewer && fewer != 0 && (a.StackSize ?? 1) > 0)
                            branch.Fewer(fewer, (a.StackSize ?? 1) + taken.Taken(fewer));
                        // UpdateQuest and its variants stamp on the way to success only.
                        if (category == EmoteCategory.QuestSuccess && UpdateOwner(type) is StampOwner owner)
                            branch.Stamped.Add((QuestManager.GetQuestName(a.Message), owner));
                        next.Add(branch);
                    }
                    answers[category] = again ? Limit(answers[category].SelectMany(first => next.Select(first.Then)).Where(w => !w.Contradicts())) : Limit(next);
                }
            }

            foreach (var answers in asked)
            {
                var next = Limit(answers.Values.SelectMany(l => l));
                ways = Limit(ways.SelectMany(way => next.Select(way.Then)).Where(w => !w.Contradicts()));
            }

            running.Remove(set.Id);
            // A result cut short by a loop depends on where the walk came from, so it is not reused.
            if (loops == loopsBefore)
                done[set.Id] = ways;
            return ways;
        }

        private static void Apply(Outcome way, EmoteType type, ActionRow a)
        {
            if (type == EmoteType.Give && a.WeenieClassId is uint gw && gw != 0)
                way.Give(gw, Math.Max(1, a.StackSize ?? 1));
            else if (type == EmoteType.TakeItems && a.WeenieClassId is uint tw && tw != 0)
            {
                // -1 takes all; EmoteManager ignores 0 and anything below -1.
                var amount = a.StackSize ?? 1;
                if (amount > 0 || amount == -1)
                    way.Take(tw, amount);
            }

            if (string.IsNullOrEmpty(a.Message))
                return;
            var quest = QuestManager.GetQuestName(a.Message);
            switch (type)
            {
                case EmoteType.StampQuest:
                case EmoteType.IncrementQuest:
                case EmoteType.SetQuestCompletions:
                    way.Stamped.Add((quest, StampOwner.Player));
                    break;
                case EmoteType.StampMyQuest:
                case EmoteType.IncrementMyQuest:
                case EmoteType.SetMyQuestCompletions:
                    way.Stamped.Add((quest, StampOwner.Self));
                    break;
                case EmoteType.StampFellowQuest:
                    way.Stamped.Add((quest, StampOwner.Fellowship));
                    break;
                case EmoteType.InqAccountQuest:
                    way.AccountChecked.Add(quest);
                    break;
                case EmoteType.InqIPQuest:
                    // As EmoteManager: at most Amount per address in the quest's wait.
                    way.CheckIp(quest, a.Amount ?? 2);
                    break;
            }
        }

        /// <summary>Whether an action can change what a later inquiry in the same set answers.</summary>
        private static bool ChangesState(EmoteType type) =>
            type == EmoteType.Give || type == EmoteType.TakeItems || type == EmoteType.StartEvent || type == EmoteType.StopEvent || UpdateOwner(type) != null
            || (BranchesOf(type) == null && type.ToString().Contains("Quest"));

        private static StampOwner? UpdateOwner(EmoteType type) => type switch
        {
            EmoteType.UpdateQuest => StampOwner.Player,
            EmoteType.UpdateMyQuest => StampOwner.Self,
            EmoteType.UpdateFellowQuest => StampOwner.Fellowship,
            _ => null,
        };

        private static readonly EmoteCategory[] Goto = { EmoteCategory.GotoSet };
        private static readonly EmoteCategory[] Quest = { EmoteCategory.QuestSuccess, EmoteCategory.QuestFailure };
        private static readonly EmoteCategory[] FellowQuest = { EmoteCategory.QuestSuccess, EmoteCategory.QuestFailure, EmoteCategory.QuestNoFellow };
        private static readonly EmoteCategory[] Test = { EmoteCategory.TestSuccess, EmoteCategory.TestFailure };
        private static readonly EmoteCategory[] Stat = { EmoteCategory.TestSuccess, EmoteCategory.TestFailure, EmoteCategory.TestNoQuality };
        private static readonly EmoteCategory[] Event = { EmoteCategory.EventSuccess, EmoteCategory.EventFailure };
        private static readonly EmoteCategory[] FellowNum = { EmoteCategory.NumFellowsSuccess, EmoteCategory.NumFellowsFailure, EmoteCategory.TestNoFellow };

        /// <summary>The set categories an action can run by its name; null when it does not branch.</summary>
        private static EmoteCategory[] BranchesOf(EmoteType type) => type switch
        {
            EmoteType.Goto => Goto,
            EmoteType.InqQuest or EmoteType.InqMyQuest or EmoteType.InqAccountQuest or EmoteType.InqIPQuest
                or EmoteType.InqQuestSolves or EmoteType.InqMyQuestSolves or EmoteType.InqServerQuestSolves
                or EmoteType.InqQuestBitsOn or EmoteType.InqQuestBitsOff or EmoteType.InqMyQuestBitsOn or EmoteType.InqMyQuestBitsOff
                or EmoteType.UpdateQuest or EmoteType.UpdateMyQuest
                or EmoteType.InqPetRegistryCount or EmoteType.InqPetRegistryCreatureType => Quest,
            EmoteType.InqFellowQuest or EmoteType.UpdateFellowQuest => FellowQuest,
            // InqNumCharacterTitles does nothing in EmoteManager, so it has no branches here.
            EmoteType.InqOwnsItems or EmoteType.InqPackSpace or EmoteType.InqContractsFull
                or EmoteType.InqYesNo => Test,
            EmoteType.InqBoolStat or EmoteType.InqIntStat or EmoteType.InqInt64Stat or EmoteType.InqFloatStat or EmoteType.InqStringStat
                or EmoteType.InqAttributeStat or EmoteType.InqRawAttributeStat or EmoteType.InqSecondaryAttributeStat
                or EmoteType.InqRawSecondaryAttributeStat or EmoteType.InqSkillStat or EmoteType.InqRawSkillStat
                or EmoteType.InqSkillTrained or EmoteType.InqSkillSpecialized => Stat,
            EmoteType.InqEvent => Event,
            EmoteType.InqFellowNum => FellowNum,
            _ => null,
        };

        /// <summary>Whether taking this branch depends on something other than the items and the player's own choice.</summary>
        private static bool IsCondition(EmoteType type, EmoteCategory category) => type switch
        {
            EmoteType.Goto => false,
            EmoteType.InqOwnsItems or EmoteType.InqYesNo or EmoteType.InqPackSpace => category != EmoteCategory.TestSuccess,
            EmoteType.UpdateQuest or EmoteType.UpdateMyQuest or EmoteType.UpdateFellowQuest => category != EmoteCategory.QuestSuccess,
            _ => true,
        };

        private static List<Outcome> Limit(IEnumerable<Outcome> ways) =>
            // Bounded before de-duplicating, so a product of branches can't grow without end.
            ways.Take(MaxOutcomes * MaxOutcomes).GroupBy(o => o.Key()).Select(g => g.First())
                .OrderBy(o => o.Gives.Count > 0 ? 0 : 1).Take(MaxOutcomes).ToList();
    }

    /// <summary>
    /// An item handed out. Parts are the amounts of the separate Give actions: the game scales each on its own.
    /// </summary>
    internal readonly record struct Reward(uint Wcid, int[] Parts, bool Chance)
    {
        public int Amount => Parts.Sum();
    }

    /// <summary>Whose quest registry a stamp goes into.</summary>
    internal enum StampOwner { Player, Self, Fellowship }

    /// <summary>One way through a script: what it hands out, takes and stamps.</summary>
    internal sealed class Outcome
    {
        public List<Reward> Gives = new();
        public List<(uint Wcid, int Amount)> Takes = new();
        /// <summary>Items the player is checked for having on this way.</summary>
        public List<(uint Wcid, int Amount)> Owns = new();
        /// <summary>Items the player is checked for having fewer than this many of (same count basis as Owns).</summary>
        public List<(uint Wcid, int Below)> Lacks = new();
        public bool Conditional;
        /// <summary>Quests stamped (names without their @comment).</summary>
        public HashSet<(string Name, StampOwner Owner)> Stamped = new();
        public HashSet<string> AccountChecked = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Quests limited per IP address, with how many are allowed.</summary>
        public Dictionary<string, int> IpChecked = new(StringComparer.OrdinalIgnoreCase);

        public void CheckIp(string quest, int limit) =>
            IpChecked[quest] = IpChecked.TryGetValue(quest, out var other) ? Math.Min(other, limit) : limit;

        public void Give(uint wcid, int amount, bool chance = false) => Give(new Reward(wcid, new[] { amount }, chance));

        public void Give(Reward reward)
        {
            var at = Gives.FindIndex(g => g.Wcid == reward.Wcid);
            if (at < 0)
                Gives.Add(reward);
            else
                // An amount that is partly down to a draw is not certain.
                Gives[at] = new Reward(reward.Wcid, Gives[at].Parts.Concat(reward.Parts).OrderBy(x => x).ToArray(), Gives[at].Chance || reward.Chance);
        }

        /// <summary>Takes add up; -1 (take all) stays.</summary>
        public void Take(uint wcid, int amount)
        {
            var at = Takes.FindIndex(t => t.Wcid == wcid);
            if (at < 0)
                Takes.Add((wcid, amount));
            else
                Takes[at] = (wcid, amount < 0 || Takes[at].Amount < 0 ? -1 : Takes[at].Amount + amount);
        }

        /// <summary>Two checks for the same item need the larger number, not the sum.</summary>
        public void Own(uint wcid, int amount)
        {
            var at = Owns.FindIndex(o => o.Wcid == wcid);
            if (at < 0)
                Owns.Add((wcid, amount));
            else
                Owns[at] = (wcid, Math.Max(Owns[at].Amount, amount));
        }

        public void Fewer(uint wcid, int below)
        {
            var at = Lacks.FindIndex(o => o.Wcid == wcid);
            if (at < 0)
                Lacks.Add((wcid, below));
            else
                Lacks[at] = (wcid, Math.Min(Lacks[at].Below, below));
        }

        /// <summary>Whether one way asks for at least as many of an item as another says the player lacks.</summary>
        public bool Contradicts() => Lacks.Any(l => Owns.Any(o => o.Wcid == l.Wcid && o.Amount >= l.Below));

        /// <summary>How many of an item are taken; 0 when none or all of them.</summary>
        public int Taken(uint wcid) => Math.Max(0, Takes.FirstOrDefault(t => t.Wcid == wcid).Amount);

        /// <summary>Adds what was taken before these checks ran to what the player has to start with.</summary>
        public void CheckedAfter(Outcome earlier)
        {
            for (var i = 0; i < Owns.Count; i++)
                Owns[i] = (Owns[i].Wcid, Owns[i].Amount + earlier.Taken(Owns[i].Wcid));
            for (var i = 0; i < Lacks.Count; i++)
                Lacks[i] = (Lacks[i].Wcid, Lacks[i].Below + earlier.Taken(Lacks[i].Wcid));
        }

        public Outcome Copy() => new()
        {
            Gives = new(Gives),
            Takes = new(Takes),
            Owns = new(Owns),
            Lacks = new(Lacks),
            Conditional = Conditional,
            Stamped = new(Stamped),
            AccountChecked = new(AccountChecked, StringComparer.OrdinalIgnoreCase),
            IpChecked = new(IpChecked, StringComparer.OrdinalIgnoreCase),
        };

        /// <summary>This way followed by a branch.</summary>
        public Outcome Then(Outcome branch)
        {
            var both = Copy();
            foreach (var g in branch.Gives)
                both.Give(g);
            foreach (var t in branch.Takes)
                both.Take(t.Wcid, t.Amount);
            foreach (var o in branch.Owns)
                both.Own(o.Wcid, o.Amount);
            foreach (var l in branch.Lacks)
                both.Fewer(l.Wcid, l.Below);
            both.Conditional |= branch.Conditional;
            both.Stamped.UnionWith(branch.Stamped);
            both.AccountChecked.UnionWith(branch.AccountChecked);
            foreach (var ip in branch.IpChecked)
                both.CheckIp(ip.Key, ip.Value);
            return both;
        }

        /// <summary>Everything but the rewards.</summary>
        public string CostKey() =>
            string.Join(",", Takes.OrderBy(t => t.Wcid).Select(t => $"{t.Wcid}x{t.Amount}"))
            + "|" + string.Join(",", Owns.OrderBy(o => o.Wcid).Select(o => $"{o.Wcid}x{o.Amount}"))
            + "|" + string.Join(",", Lacks.OrderBy(l => l.Wcid).Select(l => $"{l.Wcid}<{l.Below}"))
            + "|" + Conditional
            + "|" + string.Join(",", Stamped.Select(s => $"{s.Name.ToUpperInvariant()}:{s.Owner}").OrderBy(s => s, StringComparer.Ordinal))
            + "|" + string.Join(",", AccountChecked.Select(s => s.ToUpperInvariant()).OrderBy(s => s, StringComparer.Ordinal))
            + "|" + string.Join(",", IpChecked.Select(s => $"{s.Key.ToUpperInvariant()}:{s.Value}").OrderBy(s => s, StringComparer.Ordinal));

        public string Key() => string.Join(",", Gives.OrderBy(g => g.Wcid).Select(g => $"{g.Wcid}x{string.Join("+", g.Parts)}{(g.Chance ? "c" : "")}")) + "|" + CostKey();
    }

    internal sealed class EmoteRow
    {
        public uint Id, ObjectId, Category;
        public float Probability;
        public uint? WeenieClassId;
        public string Quest;
    }

    internal sealed class ActionRow
    {
        public uint EmoteId, Order, Type;
        public string Message;
        public uint? WeenieClassId;
        public int? StackSize;
        public int? Amount;
    }
}
