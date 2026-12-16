using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Managers.ZoneControl;

namespace ACE.Server.Managers
{
    public static partial class VaultManager
    {
        /// <summary>12-14 (owner: "We can allow the Search to find items with those keywords tho. Such as Rend, Slayer, etc"): the words of a
        /// search that look at what an item has (rend, olthoi slayer, dr, set, t16, ...). All of them must fit; the other words must be in its
        /// name, as before. "fire rend bow" = Fire Rending and "bow" in the name.</summary>
        public sealed class SearchWords
        {
            /// <summary>What is left for the name; empty = any name.</summary>
            public string NameText { get; }
            /// <summary>The whole search as typed (no quotes): an item with all of it in its name is found too, so "slayer essence" or
            /// "rare coin" still finds the item named so.</summary>
            public string WholeText { get; private set; } = "";
            public bool HasKeywords => tests.Count > 0;
            /// <summary>The keywords as read, for a page to show.</summary>
            public IReadOnlyList<string> Keywords => shown;

            private readonly List<Func<Func<PropertyInt, int>, bool>> tests = new();
            private readonly List<string> shown = new();
            private readonly HashSet<PropertyInt> needed = new();

            /// <summary>The properties these keywords read: a database read takes only those.</summary>
            public IReadOnlyCollection<PropertyInt> NeededNow => needed;

            /// <summary>More keywords than <see cref="MostKeywords"/>: refuse the search.</summary>
            public bool TooMany { get; private set; }

            /// <summary>A search is at most this long; a longer one is refused (every keyword is a test on every item).</summary>
            public const int MostLetters = 100;
            public const int MostKeywords = 6;

            private static readonly PropertyInt[] ImbueSlots = { PropertyInt.ImbuedEffect, PropertyInt.ImbuedEffect2, PropertyInt.ImbuedEffect3, PropertyInt.ImbuedEffect4, PropertyInt.ImbuedEffect5 };
            private static readonly PropertyInt[] TierStamps = { PropertyInt.ZcTier, PropertyInt.WeaponAugScaleTier };
            private static readonly PropertyInt[] RareFlags = { PropertyInt.ZcRare, PropertyInt.RareId };

            private const ImbuedEffectType AnyRend = ImbuedEffectType.ArmorRending | ImbuedEffectType.SlashRending | ImbuedEffectType.PierceRending
                | ImbuedEffectType.BludgeonRending | ImbuedEffectType.AcidRending | ImbuedEffectType.ColdRending | ImbuedEffectType.ElectricRending
                | ImbuedEffectType.FireRending | ImbuedEffectType.NetherRending;

            private static readonly Dictionary<string, ImbuedEffectType> Rends = new(StringComparer.OrdinalIgnoreCase)
            {
                ["armor"] = ImbuedEffectType.ArmorRending, ["slash"] = ImbuedEffectType.SlashRending, ["pierce"] = ImbuedEffectType.PierceRending,
                ["bludgeon"] = ImbuedEffectType.BludgeonRending, ["acid"] = ImbuedEffectType.AcidRending, ["cold"] = ImbuedEffectType.ColdRending,
                ["frost"] = ImbuedEffectType.ColdRending, ["lightning"] = ImbuedEffectType.ElectricRending, ["electric"] = ImbuedEffectType.ElectricRending,
                ["fire"] = ImbuedEffectType.FireRending, ["nether"] = ImbuedEffectType.NetherRending, ["void"] = ImbuedEffectType.NetherRending,
            };

            /// <summary>Keywords of one or more words, each to the property it needs above 0 or the bits it needs.</summary>
            private static readonly (string Words, string Shown, PropertyInt[] Reads, Func<Func<PropertyInt, int>, bool> Test)[] Fixed =
            {
                ("rend", "Rend", ImbueSlots, p => (Imbues(p) & AnyRend) != 0),
                ("rending", "Rend", ImbueSlots, p => (Imbues(p) & AnyRend) != 0),
                ("crit strike", "Crit Strike", ImbueSlots, p => (Imbues(p) & ImbuedEffectType.CriticalStrike) != 0),
                ("critical strike", "Crit Strike", ImbueSlots, p => (Imbues(p) & ImbuedEffectType.CriticalStrike) != 0),
                ("cs", "Crit Strike", ImbueSlots, p => (Imbues(p) & ImbuedEffectType.CriticalStrike) != 0),
                ("crippling blow", "Crippling Blow", ImbueSlots, p => (Imbues(p) & ImbuedEffectType.CripplingBlow) != 0),
                ("cb", "Crippling Blow", ImbueSlots, p => (Imbues(p) & ImbuedEffectType.CripplingBlow) != 0),
                ("imbued", "Imbued", ImbueSlots, p => Imbues(p) != 0),
                ("slayer", "Slayer", new[] { PropertyInt.SlayerCreatureType }, p => SlayerName((uint)p(PropertyInt.SlayerCreatureType), false) != null),   // a creature's slayer (All Creatures is staff-only)
                ("damage rating", "Damage Rating", new[] { PropertyInt.GearDamage }, p => p(PropertyInt.GearDamage) > 0),
                ("dr", "Damage Rating", new[] { PropertyInt.GearDamage }, p => p(PropertyInt.GearDamage) > 0),
                ("damage resist", "Damage Resist", new[] { PropertyInt.GearDamageResist }, p => p(PropertyInt.GearDamageResist) > 0),
                ("damage resist rating", "Damage Resist", new[] { PropertyInt.GearDamageResist }, p => p(PropertyInt.GearDamageResist) > 0),
                ("damage resistance", "Damage Resist", new[] { PropertyInt.GearDamageResist }, p => p(PropertyInt.GearDamageResist) > 0),
                ("damage reduction", "Damage Resist", new[] { PropertyInt.GearDamageResist }, p => p(PropertyInt.GearDamageResist) > 0),
                ("drr", "Damage Resist", new[] { PropertyInt.GearDamageResist }, p => p(PropertyInt.GearDamageResist) > 0),
                ("crit", "Crit", new[] { PropertyInt.GearCrit }, p => p(PropertyInt.GearCrit) > 0),
                ("crit rating", "Crit", new[] { PropertyInt.GearCrit }, p => p(PropertyInt.GearCrit) > 0),
                ("crit resist", "Crit Resist", new[] { PropertyInt.GearCritResist }, p => p(PropertyInt.GearCritResist) > 0),
                ("crit resist rating", "Crit Resist", new[] { PropertyInt.GearCritResist }, p => p(PropertyInt.GearCritResist) > 0),
                ("cr", "Crit Resist", new[] { PropertyInt.GearCritResist }, p => p(PropertyInt.GearCritResist) > 0),
                ("crit damage", "Crit Damage", new[] { PropertyInt.GearCritDamage }, p => p(PropertyInt.GearCritDamage) > 0),
                ("crit damage rating", "Crit Damage", new[] { PropertyInt.GearCritDamage }, p => p(PropertyInt.GearCritDamage) > 0),
                ("cd", "Crit Damage", new[] { PropertyInt.GearCritDamage }, p => p(PropertyInt.GearCritDamage) > 0),
                ("crit damage resist", "Crit Damage Resist", new[] { PropertyInt.GearCritDamageResist }, p => p(PropertyInt.GearCritDamageResist) > 0),
                ("crit damage resist rating", "Crit Damage Resist", new[] { PropertyInt.GearCritDamageResist }, p => p(PropertyInt.GearCritDamageResist) > 0),
                ("cdr", "Crit Damage Resist", new[] { PropertyInt.GearCritDamageResist }, p => p(PropertyInt.GearCritDamageResist) > 0),
                ("heal boost", "Heal Boost", new[] { PropertyInt.GearHealingBoost }, p => p(PropertyInt.GearHealingBoost) > 0),
                ("heal boost rating", "Heal Boost", new[] { PropertyInt.GearHealingBoost }, p => p(PropertyInt.GearHealingBoost) > 0),
                ("healing boost rating", "Heal Boost", new[] { PropertyInt.GearHealingBoost }, p => p(PropertyInt.GearHealingBoost) > 0),
                ("healing boost", "Heal Boost", new[] { PropertyInt.GearHealingBoost }, p => p(PropertyInt.GearHealingBoost) > 0),
                ("max health", "Max Health", new[] { PropertyInt.GearMaxHealth }, p => p(PropertyInt.GearMaxHealth) > 0),
                ("set", "Set", new[] { PropertyInt.EquipmentSetId }, p => p(PropertyInt.EquipmentSetId) > 0),
                ("attuned", "Attuned", new[] { PropertyInt.Attuned }, p => p(PropertyInt.Attuned) > 0),
                ("bonded", "Bonded", new[] { PropertyInt.Bonded }, p => p(PropertyInt.Bonded) == (int)BondedStatus.Bonded),
                ("rare", "Rare", RareFlags, p => IsRare(p)),
                ("no tier", "No tier", TierStamps, p => TierOf(p) < FirstTier),
                ("notier", "No tier", TierStamps, p => TierOf(p) < FirstTier),
            };

            private const int LongestPhrase = 4;   // "crit damage resist rating"

            private SearchWords(string nameText) => NameText = nameText;

            /// <summary>Reads a search. Words are matched as whole words, the longest phrase first ("crit damage resist" before "crit").
            /// Words in double quotes are always name words: "set" finds "Set" in a name. The same keyword twice counts once.</summary>
            public static SearchWords Read(string query)
            {
                query ??= "";
                if (query.Length > MostLetters)
                    query = query[..MostLetters];   // the caller refuses a longer one; this only bounds the work
                var rest = new List<string>();
                var found = new List<(string Shown, PropertyInt[] Reads, Func<Func<PropertyInt, int>, bool> Test)>();
                var pieces = query.Split('"');   // odd pieces were in quotes
                for (var q = 0; q < pieces.Length; q++)
                {
                    var words = pieces[q].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (q % 2 == 1)
                    {
                        rest.AddRange(words);
                        continue;
                    }
                    for (var i = 0; i < words.Length;)
                    {
                        var took = 0;
                        for (var n = Math.Min(LongestPhrase, words.Length - i); n >= 1 && took == 0; n--)
                        {
                            if (Keyword(string.Join(' ', words, i, n)) is { } k)
                            {
                                if (!found.Any(f => f.Shown == k.Shown))
                                    found.Add(k);
                                took = n;
                            }
                        }
                        if (took == 0)
                        {
                            rest.Add(words[i]);
                            took = 1;
                        }
                        i += took;
                    }
                }
                var search = new SearchWords(string.Join(' ', rest))
                {
                    TooMany = found.Count > MostKeywords,
                    WholeText = string.Join(' ', query.Replace("\"", " ").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)),
                };
                foreach (var (shown, reads, test) in found.Take(MostKeywords))
                {
                    search.tests.Add(test);
                    search.shown.Add(shown);
                    search.needed.UnionWith(reads);
                }
                return search;
            }

            /// <summary>One keyword, or null: the fixed ones, "fire rend", "olthoi slayer", "adepts set", t16 / t11-t15 / t16+.</summary>
            private static (string Shown, PropertyInt[] Reads, Func<Func<PropertyInt, int>, bool> Test)? Keyword(string phrase)
            {
                foreach (var f in Fixed)
                    if (f.Words.Equals(phrase, StringComparison.OrdinalIgnoreCase))
                        return (f.Shown, f.Reads, f.Test);
                var parts = phrase.Split(' ');
                if (parts.Length >= 2)
                {
                    var last = parts[^1];
                    var before = string.Concat(parts[..^1]).Replace("'", "");   // "Adept's set", as the details sheet names it
                    if ((last.Equals("rend", StringComparison.OrdinalIgnoreCase) || last.Equals("rending", StringComparison.OrdinalIgnoreCase))
                        && parts.Length == 2 && Rends.TryGetValue(parts[0], out var bit))
                        return (bit.DisplayName().Replace("Rending", "Rend"), ImbueSlots, p => (Imbues(p) & bit) != 0);   // as appraisal names it; frost = cold: one keyword
                    if (last.Equals("slayer", StringComparison.OrdinalIgnoreCase) && EnumByName<CreatureType>(before) is { } creature && SlayerName((uint)creature, false) is { } slayerName)   // Unknown, Player ...: name words
                        return (slayerName, new[] { PropertyInt.SlayerCreatureType }, p => p(PropertyInt.SlayerCreatureType) == (int)creature);
                    if (last.Equals("set", StringComparison.OrdinalIgnoreCase) && EnumByName<EquipmentSet>(before) is { } set && set != EquipmentSet.Invalid)
                        return ($"{set} set", new[] { PropertyInt.EquipmentSetId }, p => p(PropertyInt.EquipmentSetId) == (int)set);
                }
                else if (TryTiers(phrase, out var from, out var to) && to >= FirstTier)
                {
                    var tierFrom = Math.Max(from, FirstTier);
                    return (tierFrom == to ? $"T{to}" : to >= MaxRuleTier ? $"T{tierFrom}+" : $"T{tierFrom}-T{to}", TierStamps, p => TierOf(p) >= tierFrom && TierOf(p) <= to);
                }
                return null;
            }

            /// <summary>An enum value by its name without spaces, any case; only letters - never a number ("+5 set") or a list ("olthoi,undead").</summary>
            private static T? EnumByName<T>(string name) where T : struct, Enum =>
                name.Length > 0 && name.All(char.IsAsciiLetter) && Enum.TryParse<T>(name, true, out var v) && Enum.IsDefined(v) ? v : null;

            private static ImbuedEffectType Imbues(Func<PropertyInt, int> p) => (ImbuedEffectType)(uint)(p(PropertyInt.ImbuedEffect) | p(PropertyInt.ImbuedEffect2)
                | p(PropertyInt.ImbuedEffect3) | p(PropertyInt.ImbuedEffect4) | p(PropertyInt.ImbuedEffect5));

            /// <summary>As ZoneCraftGate.TierOf: the higher of the two stamps.</summary>
            private static int TierOf(Func<PropertyInt, int> p) => Math.Max(p(PropertyInt.ZcTier), p(PropertyInt.WeaponAugScaleTier));

            /// <summary>As ZoneRareItems.IsRare, plus the retail rares.</summary>
            private static bool IsRare(Func<PropertyInt, int> p) =>
                p(PropertyInt.ZcRare) is (int)ZoneRareTier.Pristine or (int)ZoneRareTier.Ascendant || p(PropertyInt.RareId) > 0;

            /// <summary>Do the keywords fit an item? <paramref name="property"/> gives a property's value, 0 when it has none.</summary>
            public bool KeywordsFit(Func<PropertyInt, int> property) => tests.All(t => t(property));

            /// <summary>Is the rest of the search in its name?</summary>
            public bool NameFits(string name) => NameText.Length == 0 || (name?.Contains(NameText, StringComparison.OrdinalIgnoreCase) ?? false);

            /// <summary>The search is also looked for as a name: "rare coin" finds Rare Coin. One word only as a whole word in it (owner 12-15):
            /// "slayer" finds a Golem Slayer Gem, while "cr" finds no Scroll and "set" no Tassets.</summary>
            public bool AlsoAName => WholeText.Length >= 2;

            /// <summary>Is all of the search in its name? (an item found by name alone, keywords or not)</summary>
            public bool WholeNameFits(string name) => AlsoAName && name != null && (WholeText.Contains(' ')
                ? name.Contains(WholeText, StringComparison.OrdinalIgnoreCase)
                : AsWord(name, WholeText));

            /// <summary>"Golem Slayer Gem" has "slayer" as a word, "Tassets" has no "set".</summary>
            public static bool AsWord(string name, string word)
            {
                for (var at = name.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = name.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    var end = at + word.Length;
                    if ((at == 0 || !char.IsLetterOrDigit(name[at - 1])) && (end == name.Length || !char.IsLetterOrDigit(name[end])))
                        return true;
                }
                return false;
            }

            public bool Fits(string name, Func<PropertyInt, int> property) => (NameFits(name) && KeywordsFit(property)) || WholeNameFits(name);
        }
    }
}
