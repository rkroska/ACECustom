using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// What a player wants in a strongbox (owner 12-13: "a way to put all T16 bows in a certain box. Or all acid bows into a box, sort based on
    /// tier... either lowest tier first or highest tier first (users choice)"):
    ///   /storage rule 3 t16 bows            /storage rule 4 acid bows low            /storage rule "Good Rings" t11-t16 rings name:pathwarden
    /// The words are kinds and worn slots (what it is), damage types, tiers and parts of a name. Words of one sort widen it (fire acid = either),
    /// words of different sorts narrow it (t16 acid bows = all three). "high" / "low" / "kind" is the order inside that strongbox.
    /// The rule is kept on the strongbox as the words themselves, so it reads the same in every place it is shown. /storage sort uses it.
    /// </summary>
    public static partial class VaultManager
    {
        public sealed class SortRule
        {
            public string Text = "";
            /// <summary>The same with one word for each thing ("wands" is "casters"), for the website: its buttons have those words.</summary>
            public string PlainText = "";
            public readonly HashSet<string> Kinds = new();
            public EquipMask Slots;
            public DamageType Elements;
            public readonly List<(int From, int To)> Tiers = new();
            public readonly List<string> Names = new();
            public TierOrder? Order;

            public bool AsksSomething => Kinds.Count > 0 || Slots != 0 || Elements != 0 || Tiers.Count > 0 || Names.Count > 0;

            /// <summary>How much it asks for: an item that fits several strongboxes goes to the one that asks for the most.</summary>
            public int Asks
            {
                get
                {
                    var asks = 0;
                    if (Names.Count > 0)
                        asks += 4000;   // a name is the most exact thing to ask for
                    if (Kinds.Count > 0 || Slots != 0)
                        asks += 1000 - 10 * Math.Min(50, Kinds.Count) + (Kinds.Count == 0 ? 50 : 0);   // a worn slot is less than a kind
                    if (Elements != 0)
                        asks += 1000 - 10 * System.Numerics.BitOperations.PopCount((uint)Elements);
                    if (Tiers.Count > 0)
                        asks += 1000 - Math.Min(500, Tiers.Sum(t => t.To - t.From + 1));
                    return asks;
                }
            }

            private bool IsWhatItAsks(WireItem item) => Kinds.Contains(item.Kind) || ((EquipMask)item.Slots & Slots) != 0;

            internal bool Fits(WireItem item) =>
                ((Kinds.Count == 0 && Slots == 0) || IsWhatItAsks(item))
                && (Elements == 0 || ((DamageType)item.Damage & Elements) != 0)
                && (Tiers.Count == 0 || Tiers.Any(t => item.Tier >= t.From && item.Tier <= t.To))
                && (Names.Count == 0 || Names.Any(n => item.Name.Contains(n, StringComparison.OrdinalIgnoreCase)));
        }

        private static readonly string[] MeleeKinds = { "Swords", "Axes", "Maces", "Spears", "Daggers", "Staves", "Unarmed", "Two-Handed" };
        private static readonly string[] MissileKinds = { "Bows", "Crossbows", "Thrown Weapons" };

        /// <summary>The words for what an item is: the sort's own kinds (Classify), one or more to a word. The first word of each kind is the one shown.</summary>
        private static readonly Dictionary<string, string[]> KindWords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["bows"] = new[] { "Bows" }, ["bow"] = new[] { "Bows" },
            ["crossbows"] = new[] { "Crossbows" }, ["crossbow"] = new[] { "Crossbows" }, ["xbows"] = new[] { "Crossbows" }, ["xbow"] = new[] { "Crossbows" },
            ["thrown"] = new[] { "Thrown Weapons" }, ["atlatls"] = new[] { "Thrown Weapons" }, ["atlatl"] = new[] { "Thrown Weapons" },
            ["casters"] = new[] { "Casters" }, ["caster"] = new[] { "Casters" }, ["wands"] = new[] { "Casters" }, ["wand"] = new[] { "Casters" }, ["orbs"] = new[] { "Casters" }, ["orb"] = new[] { "Casters" },
            ["swords"] = new[] { "Swords" }, ["sword"] = new[] { "Swords" }, ["axes"] = new[] { "Axes" }, ["axe"] = new[] { "Axes" },
            ["maces"] = new[] { "Maces" }, ["mace"] = new[] { "Maces" }, ["spears"] = new[] { "Spears" }, ["spear"] = new[] { "Spears" },
            ["daggers"] = new[] { "Daggers" }, ["dagger"] = new[] { "Daggers" }, ["staves"] = new[] { "Staves" }, ["staff"] = new[] { "Staves" }, ["staffs"] = new[] { "Staves" },
            ["unarmed"] = new[] { "Unarmed" }, ["ua"] = new[] { "Unarmed" }, ["claws"] = new[] { "Unarmed" },
            ["twohanded"] = new[] { "Two-Handed" }, ["two-handed"] = new[] { "Two-Handed" }, ["2h"] = new[] { "Two-Handed" },
            ["melee"] = MeleeKinds, ["missile"] = MissileKinds,
            ["weapons"] = MeleeKinds.Concat(MissileKinds).Append("Casters").Append("Weapons").ToArray(), ["weapon"] = MeleeKinds.Concat(MissileKinds).Append("Casters").Append("Weapons").ToArray(),
            ["armor"] = new[] { "Armor" }, ["shields"] = new[] { "Shields" }, ["shield"] = new[] { "Shields" },
            ["jewelry"] = new[] { "Jewelry" }, ["clothing"] = new[] { "Clothing" }, ["clothes"] = new[] { "Clothing" },
            ["pets"] = new[] { "Pets" }, ["pet"] = new[] { "Pets" },
            ["essences"] = new[] { "Essences" }, ["essence"] = new[] { "Essences" },
            ["auggems"] = new[] { "Aug Gems" }, ["auggem"] = new[] { "Aug Gems" },
            ["salvage"] = new[] { "Salvage" }, ["gems"] = new[] { "Gems" }, ["gem"] = new[] { "Gems" },
            ["consumables"] = new[] { "Consumables" }, ["food"] = new[] { "Consumables" },
            ["components"] = new[] { "Components" }, ["comps"] = new[] { "Components" },
            ["keys"] = new[] { "Keys and Notes" }, ["key"] = new[] { "Keys and Notes" }, ["notes"] = new[] { "Keys and Notes" },
            ["other"] = new[] { "Other", "Weapons" },
        };

        private static readonly Dictionary<string, EquipMask> SlotWords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["helms"] = EquipMask.HeadWear, ["helm"] = EquipMask.HeadWear, ["head"] = EquipMask.HeadWear,
            ["chest"] = EquipMask.ChestArmor, ["breastplates"] = EquipMask.ChestArmor, ["girth"] = EquipMask.AbdomenArmor, ["abdomen"] = EquipMask.AbdomenArmor,
            ["pauldrons"] = EquipMask.UpperArmArmor, ["bracers"] = EquipMask.LowerArmArmor, ["gauntlets"] = EquipMask.HandWear, ["gloves"] = EquipMask.HandWear, ["hands"] = EquipMask.HandWear,
            ["tassets"] = EquipMask.UpperLegArmor, ["greaves"] = EquipMask.LowerLegArmor, ["boots"] = EquipMask.FootWear, ["feet"] = EquipMask.FootWear,
            ["necklaces"] = EquipMask.NeckWear, ["necklace"] = EquipMask.NeckWear, ["bracelets"] = EquipMask.WristWear, ["bracelet"] = EquipMask.WristWear,
            ["rings"] = EquipMask.FingerWear, ["ring"] = EquipMask.FingerWear, ["trinkets"] = EquipMask.TrinketOne, ["trinket"] = EquipMask.TrinketOne,
            ["cloaks"] = EquipMask.Cloak, ["cloak"] = EquipMask.Cloak, ["aetheria"] = EquipMask.Sigil, ["sigils"] = EquipMask.Sigil,
            ["ammo"] = EquipMask.MissileAmmo,
        };

        private static readonly Dictionary<string, DamageType> ElementWords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["slashing"] = DamageType.Slash, ["slash"] = DamageType.Slash, ["piercing"] = DamageType.Pierce, ["pierce"] = DamageType.Pierce,
            ["bludgeoning"] = DamageType.Bludgeon, ["bludgeon"] = DamageType.Bludgeon, ["bludge"] = DamageType.Bludgeon,
            ["cold"] = DamageType.Cold, ["frost"] = DamageType.Cold, ["fire"] = DamageType.Fire, ["acid"] = DamageType.Acid,
            ["lightning"] = DamageType.Electric, ["electric"] = DamageType.Electric, ["void"] = DamageType.Nether, ["nether"] = DamageType.Nether,
        };

        private static readonly Dictionary<string, TierOrder> OrderWords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["high"] = TierOrder.HighFirst, ["low"] = TierOrder.LowFirst, ["kind"] = TierOrder.ByKind,
        };

        /// <summary>The words the plugins show as buttons, in order; the others are second words for the same things.</summary>
        private static readonly (string Group, string[] Words)[] WordGroups =
        {
            ("Weapons", new[] { "weapons", "melee", "missile", "bows", "crossbows", "thrown", "casters", "swords", "axes", "maces", "spears", "daggers", "staves", "unarmed", "twohanded" }),
            ("Armor", new[] { "armor", "shields", "clothing" }),
            ("Jewelry", new[] { "jewelry", "aetheria" }),
            ("Things", new[] { "pets", "essences", "auggems", "gems", "salvage", "components", "consumables", "keys", "ammo", "other" }),
        };
        // owner 12-14: "Lets not give that much sorting power. Players can do the rest with a plugin on their own." The worn slots
        // (helms, rings), damage types and parts of a name have no button any more; a rule that has them still works.

        /// <summary>Any word for what an item is -> the one the plugins and the website have a button for ("wands" -> "casters").</summary>
        private static readonly Dictionary<string, string> ShownWords = KindWords.Keys.Concat(SlotWords.Keys).Concat(ElementWords.Keys).ToDictionary(w => w,
            w => WordGroups.SelectMany(g => g.Words).FirstOrDefault(s => SlotWords.GetValueOrDefault(s) == SlotWords.GetValueOrDefault(w) && ElementWords.GetValueOrDefault(s) == ElementWords.GetValueOrDefault(w)
                && (KindWords.GetValueOrDefault(s) ?? Array.Empty<string>()).SequenceEqual(KindWords.GetValueOrDefault(w) ?? Array.Empty<string>())) ?? w, StringComparer.OrdinalIgnoreCase);

        /// <summary>Every word for what an item is, with what it means, for the plugins ([[VSR]]).</summary>
        private static readonly string RuleWordRows = string.Join(";", WordGroups.SelectMany(g => g.Words.Select(w => (Word: w, g.Group)))
            .Concat(KindWords.Keys.Concat(SlotWords.Keys).Concat(ElementWords.Keys).Except(WordGroups.SelectMany(g => g.Words)).Select(w => (Word: w, Group: "")))
            .Select(w => $"{w.Word}~{w.Group}~{string.Join(",", KindWords.GetValueOrDefault(w.Word) ?? Array.Empty<string>())}"
                + $"~{Hex((uint)SlotWords.GetValueOrDefault(w.Word))}~{Hex((uint)ElementWords.GetValueOrDefault(w.Word))}"));

        /// <summary>The same words for the website. Here, below WordGroups: static fields are set file by file, and in a file before this one it is still null.</summary>
        private static readonly List<SiteRuleWord> SiteRuleWords = WordGroups.SelectMany(g => g.Words.Select(w => new SiteRuleWord(w, g.Group))).ToList();

        private const int MaxRuleLength = 240;   // every kind of weapon by its own word is 90
        private const int MaxRuleTier = 99;
        private const int FirstTier = 11;   // items below it carry no tier (ZoneCraftGate.TierOf)
        private const string NoTier = "notier";   // T10 and lower carry no tier stamp, so they cannot be told apart: one word for all of them
        /// <summary>owner 12-14: "If we need to limit the number of types to available to sort by, we can. IE only 3". A word for several
        /// (melee, weapons) is one.</summary>
        private const int MaxRuleKinds = 3;
        private const string RuleHelp = "Up to 3 kinds: weapons, melee, missile, casters, swords, axes, maces, spears, daggers, staves, unarmed, twohanded, bows, crossbows, thrown, armor, shields, clothing, "
            + "jewelry, aetheria, pets, essences, auggems, gems, salvage, components, consumables, keys, ammo, other. Tiers: t16, t11-t15, t16+, notier (no tier: T10 and lower). "
            + "Order in the box: high, low (tier first) or kind.";

        /// <summary>"t16 acid bows high" - every word must be known. <paramref name="why"/> says which is not.</summary>
        public static SortRule ParseRule(string text, out string why)
        {
            why = null;
            var rule = new SortRule();
            var shown = new List<string>();
            var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // what it is, one for each thing ("bow bows" is one)
            foreach (var word in SplitWords(text))
            {
                var (name, isName) = word.StartsWith("name:", StringComparison.OrdinalIgnoreCase) ? (word.Substring(5).Trim(), true) : (word, word.Contains(' '));
                if (isName)
                {
                    if (name.Any(c => c is '|' or '~' or ';' or '='))   // the plugins' wire uses them
                    {
                        why = "A name may not contain | ~ ; or =.";
                        return null;
                    }
                    if (name.Length < 2 || name.Any(c => c < ' ' || c > '~' || c == '"'))
                    {
                        why = "Part of a name needs at least 2 plain letters.";
                        return null;
                    }
                    rule.Names.Add(name);
                    shown.Add(name.Contains(' ') || name.Contains(',') ? $"\"name:{name}\"" : "name:" + name);   // read back the same (RuleOf)
                }
                else if (KindWords.TryGetValue(word, out var itsKinds))
                {
                    rule.Kinds.UnionWith(itsKinds);
                    shown.Add(word.ToLowerInvariant());
                    kinds.Add("kind:" + string.Join(",", itsKinds.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)));   // by what it means: aliases count once
                }
                else if (SlotWords.TryGetValue(word, out var slot))
                {
                    rule.Slots |= slot;
                    shown.Add(word.ToLowerInvariant());
                    kinds.Add($"slot:{(uint)slot}");   // ring and rings, helm and head: one
                }
                else if (word.Equals(NoTier, StringComparison.OrdinalIgnoreCase))
                {
                    if (!rule.Tiers.Contains((0, 0)))
                    {
                        rule.Tiers.Add((0, 0));
                        shown.Add(NoTier);
                    }
                }
                else if (ElementWords.TryGetValue(word, out var element))
                {
                    rule.Elements |= element;
                    shown.Add(word.ToLowerInvariant());
                }
                else if (OrderWords.TryGetValue(word, out var order))
                {
                    if (rule.Order.HasValue && rule.Order != order)
                    {
                        why = "Pick one order: high, low or kind.";
                        return null;
                    }
                    if (!rule.Order.HasValue)
                        shown.Add(word.ToLowerInvariant());
                    rule.Order = order;
                }
                else if (TryTiers(word, out var from, out var to))
                {
                    if (to < FirstTier)
                    {
                        why = $"Only items of tier {FirstTier} and higher have a tier, so nothing is '{word}'. {NoTier} takes the items with none.";
                        return null;
                    }
                    rule.Tiers.Add((from, to));
                    shown.Add(word.ToLowerInvariant());
                }
                else
                {
                    why = $"'{word}' is not a word for a rule. {RuleHelp}";
                    return null;
                }
            }
            if (kinds.Count > MaxRuleKinds)
            {
                why = $"A strongbox takes at most {MaxRuleKinds} kinds of things, like: melee bows pets (a word like weapons or melee is one).";
                return null;
            }
            if (rule.Slots == 0 && rule.Kinds.Count > 0 && rule.Tiers.Any(t => t.To > 0) && rule.Kinds.All(NeverTiered.Contains))
            {
                why = "Only weapons, armor, clothing and jewelry have a tier.";
                return null;
            }
            if ((rule.Slots & ~EquipMask.MissileAmmo) == rule.Slots && rule.Elements != 0 && (rule.Kinds.Count > 0 || rule.Slots != 0) && !rule.Kinds.Overlaps(WeaponKinds))
            {
                why = "Only weapons have a damage type.";
                return null;
            }
            rule.Text = string.Join(" ", shown);
            rule.PlainText = string.Join(" ", shown.Select(w => ShownWords.GetValueOrDefault(w, w)).Distinct());
            if (rule.Text.Length > MaxRuleLength)
            {
                why = $"That rule is too long (at most {MaxRuleLength} letters).";
                return null;
            }
            if (!rule.AsksSomething)
            {
                why = "Say what goes in it, like: t16 bows. " + RuleHelp;
                return null;
            }
            return rule;
        }

        private static readonly HashSet<string> NeverTiered = new() { "Salvage", "Essences", "Gems", "Consumables", "Components", "Keys and Notes" };
        private static readonly HashSet<string> WeaponKinds = new(MeleeKinds.Concat(MissileKinds).Append("Casters").Append("Weapons"));

        private static bool IsRuleWord(string w) =>
            KindWords.ContainsKey(w) || SlotWords.ContainsKey(w) || ElementWords.ContainsKey(w) || OrderWords.ContainsKey(w) || TryTiers(w, out _, out _)
            || w.Equals(NoTier, StringComparison.OrdinalIgnoreCase);

        private static List<string> SplitWords(string text)
        {
            var words = new List<string>();
            var parts = (text ?? "").Split('"');
            for (var i = 0; i < parts.Length; i++)
            {
                var plain = parts[i].Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                // inside quotes: part of a name, one word or several - unless every word is one for a rule ("t16 bows" typed in quotes; "name:acid axe" is a name)
                if (i % 2 == 1 && !(plain.Length > 0 && plain.All(IsRuleWord)))
                    words.Add(parts[i].StartsWith("name:", StringComparison.OrdinalIgnoreCase) ? parts[i].Trim() : "name:" + parts[i].Trim());
                else
                    words.AddRange(plain);
            }
            return words;
        }

        /// <summary>t16, t11-t15 (or t11-15), t16+.</summary>
        private static bool TryTiers(string word, out int from, out int to)
        {
            from = to = 0;
            if (word.Length < 2 || (word[0] != 't' && word[0] != 'T'))
                return false;
            bool Tier(string text, out int tier)
            {
                text = text.TrimStart('t', 'T');
                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out tier) && tier >= 1 && tier <= MaxRuleTier;
            }
            if (word.EndsWith('+'))
            {
                to = MaxRuleTier;
                return Tier(word.Substring(0, word.Length - 1), out from);
            }
            var dash = word.IndexOf('-');
            if (dash < 0)
            {
                var one = Tier(word, out from);
                to = from;
                return one;
            }
            if (!Tier(word.Substring(0, dash), out from) || !Tier(word.Substring(dash + 1), out to))
                return false;
            if (from > to)
                (from, to) = (to, from);
            return true;
        }

        /// <summary>The strongbox's rule, null = none (or one this server no longer understands: the strongbox is then left alone, as a named one).</summary>
        private static SortRule RuleOf(VaultPage page)
        {
            var text = page.GetProperty(PropertyString.VaultPageRule);
            return string.IsNullOrEmpty(text) ? null : ParseRule(text, out _);
        }

        /// <summary>The order in the strongboxes whose rule names none: /storage sort high | low | kind, kept on the account's first strongbox.</summary>
        private static TierOrder OrderOf(IEnumerable<VaultPage> pages)
        {
            var first = pages.OrderBy(p => p.VaultPageNumber).FirstOrDefault();
            return OrderOf(first?.GetProperty(PropertyInt.VaultSortOrder));
        }

        private static TierOrder OrderOf(int? saved) => saved is int o && Enum.IsDefined(typeof(TierOrder), o) ? (TierOrder)o : TierOrder.ByKind;

        /// <summary>/storage rule 3 t16 bows; "clear" takes it away. Nothing moves until the next /storage sort.</summary>
        public static void SetRule(Player player, PageKind kind, int number, string text)
        {
            if (kind == PageKind.Attuned)
            {
                Say(player, "A Personal Strongbox is never sorted, so it has no rule.");
                return;
            }
            SortRule rule = null;
            if (!text.Trim().Equals("clear", StringComparison.OrdinalIgnoreCase) && (rule = ParseRule(text, out var why)) == null)
            {
                Say(player, why);
                return;
            }
            var accountId = player.Account.AccountId;
            ChangeLook(player, kind, number, page =>
            {
                SetRuleText(page, rule);
                lock (Sync)
                    SortLine.FirstOrDefault(r => r.AccountId == accountId)?.NewRules.Remove(number);   // a waiting sort has an older one
            }, page => rule == null
                ? $"{PageName(page)} has no rule any more."
                : $"{PageName(page)} takes: {rule.Text}. The next /storage sort fills it.");
        }

        private static void SetRuleText(VaultPage page, SortRule rule)
        {
            if (rule == null)
                page.RemoveProperty(PropertyString.VaultPageRule);
            else
                page.SetProperty(PropertyString.VaultPageRule, rule.Text);
        }

        /// <summary>/storage rule with nothing after it: the strongboxes that have one.</summary>
        public static void ListRules(Player player)
        {
            if (player.Account == null)
                return;
            Query(player, (pages, items) =>
            {
                var ruled = pages.Where(p => !p.Attuned && !string.IsNullOrEmpty(p.Rule)).OrderBy(p => p.Number).ToList();
                foreach (var p in ruled)
                    Say(player, $"{PageName(false, p.Number, LabelOf(p))} takes: {p.Rule}");
                Say(player, (ruled.Count == 0 ? "None of your strongboxes has a rule. " : "") + "/storage rule <box> <what> sets one (/storage rule <box> clear takes it away). " + RuleHelp);
            });
        }
    }
}
