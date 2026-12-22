using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;

namespace ACE.Server.Market
{
    /// <summary>
    /// What a listing shows about its item, taken once when the item goes into escrow (unbuffed: the escrowed row carries
    /// no enchantments). Every appraisal-visible property plus spell ids and names, so the portal can draw stats, wield
    /// requirements, spells, ratings and set without loading the item again.
    /// </summary>
    public sealed class MarketSnapshot
    {
        public uint Wcid { get; set; }
        public string Name { get; set; }
        public int StackSize { get; set; }
        public int ItemType { get; set; }
        public int WeenieType { get; set; }
        public int? Tier { get; set; }
        public int? Rare { get; set; }
        public int? SetId { get; set; }
        public int? WieldReq { get; set; }
        public uint Icon { get; set; }
        public uint IconUnderlay { get; set; }
        public uint IconOverlay { get; set; }
        public uint IconOverlaySecondary { get; set; }
        public int UiEffects { get; set; }
        public Dictionary<string, int> Ints { get; set; } = new();
        public Dictionary<string, long> Int64s { get; set; } = new();
        public Dictionary<string, double> Floats { get; set; } = new();
        public Dictionary<string, bool> Bools { get; set; } = new();
        public Dictionary<string, string> Strings { get; set; } = new();
        public List<SpellEntry> Spells { get; set; } = new();
        public DateTime TakenAtUtc { get; set; }
        /// <summary>The game's own appraisal of the item as the seller handed it in (MarketService.Stash), so the portal can
        /// print the same ID panel the client shows. Null on listings made before it existed.</summary>
        public AppraisalCopy Appraisal { get; set; }

        /// <summary>What AppraiseInfo sent for the item: the properties as the client receives them (Zone Control values
        /// resolved, staff strings dropped), the spell ids, and the weapon and armor profiles at their base values.</summary>
        public sealed class AppraisalCopy
        {
            public Dictionary<string, int> Ints { get; set; } = new();
            public Dictionary<string, long> Int64s { get; set; } = new();
            public Dictionary<string, double> Floats { get; set; } = new();
            public Dictionary<string, bool> Bools { get; set; } = new();
            public Dictionary<string, string> Strings { get; set; } = new();
            public List<int> Spells { get; set; } = new();
            public WeaponCopy Weapon { get; set; }
            public ArmorCopy Armor { get; set; }
        }

        public sealed class WeaponCopy
        {
            public int DamageType { get; set; }
            public uint Speed { get; set; }
            public uint MaxDamage { get; set; }
            public double Variance { get; set; }
            public double DamageMod { get; set; }
            public double Offense { get; set; }
            public double Defense { get; set; }
        }

        public sealed class ArmorCopy
        {
            public double Slashing { get; set; }
            public double Piercing { get; set; }
            public double Bludgeoning { get; set; }
            public double Cold { get; set; }
            public double Fire { get; set; }
            public double Acid { get; set; }
            public double Nether { get; set; }
            public double Lightning { get; set; }
        }

        /// <summary>Copies an appraisal built for the live item. Strings are made plain ASCII here, once.</summary>
        public static AppraisalCopy CopyOf(ACE.Server.Network.Structure.AppraiseInfo a)
        {
            var c = new AppraisalCopy();
            if (a.PropertiesInt != null) foreach (var kv in a.PropertiesInt) c.Ints[kv.Key.ToString()] = kv.Value;
            if (a.PropertiesInt64 != null) foreach (var kv in a.PropertiesInt64) c.Int64s[kv.Key.ToString()] = kv.Value;
            if (a.PropertiesFloat != null) foreach (var kv in a.PropertiesFloat) c.Floats[kv.Key.ToString()] = kv.Value;
            if (a.PropertiesBool != null) foreach (var kv in a.PropertiesBool) c.Bools[kv.Key.ToString()] = kv.Value;
            if (a.PropertiesString != null)
                foreach (var kv in a.PropertiesString.Where(kv => !StaffOnlyStrings.Contains(kv.Key)))
                    c.Strings[kv.Key.ToString()] = MarketText.Ascii(kv.Value, 8000);
            if (a.SpellBook != null) c.Spells.AddRange(a.SpellBook.Select(id => (int)(id & 0x7FFFFFFF)));
            if (a.WeaponProfile is { } w)
                c.Weapon = new WeaponCopy
                {
                    DamageType = (int)w.DamageType, Speed = w.WeaponTime, MaxDamage = w.Damage, Variance = w.DamageVariance,
                    DamageMod = w.DamageMod, Offense = w.WeaponOffense, Defense = w.WeaponDefense,
                };
            if (a.ArmorProfile is { } ar)
                c.Armor = new ArmorCopy
                {
                    Slashing = ar.SlashingProtection, Piercing = ar.PiercingProtection, Bludgeoning = ar.BludgeoningProtection,
                    Cold = ar.ColdProtection, Fire = ar.FireProtection, Acid = ar.AcidProtection, Nether = ar.NetherProtection,
                    Lightning = ar.LightningProtection,
                };
            return c;
        }

        public sealed class SpellEntry
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        private static readonly JsonSerializerSettings JsonSettings = new()
        {
            ContractResolver = new DefaultContractResolver(), // PascalCase on purpose: never follow global camelCase settings
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Ignore,
        };

        public string ToJson() => JsonConvert.SerializeObject(this, JsonSettings);

        public static MarketSnapshot FromJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                var s = JsonConvert.DeserializeObject<MarketSnapshot>(json, JsonSettings);
                // snapshots taken before staff-only strings were left out: never show them to other players
                foreach (var hidden in StaffOnlyStrings)
                    s?.Strings?.Remove(hidden.ToString());
                return s;
            }
            catch { return null; }
        }

        /// <summary>Appraisal strings that normal appraisal shows only to staff (AppraiseInfo): account names.</summary>
        private static readonly PropertyString[] StaffOnlyStrings = { PropertyString.ScribeAccount, PropertyString.HouseOwnerAccount };

        /// <summary>Builds a snapshot from an item biota, reading under <paramref name="rwLock"/>.</summary>
        public static MarketSnapshot From(Biota biota, ReaderWriterLockSlim rwLock, Func<int, string> spellName)
        {
            var s = new MarketSnapshot { Wcid = biota.WeenieClassId, WeenieType = (int)biota.WeenieType, TakenAtUtc = DateTime.UtcNow };
            rwLock.EnterReadLock();
            try
            {
                int? I(PropertyInt p) => biota.PropertiesInt != null && biota.PropertiesInt.TryGetValue(p, out var v) ? v : null;
                uint D(PropertyDataId p) => biota.PropertiesDID != null && biota.PropertiesDID.TryGetValue(p, out var v) ? v : 0;

                s.Name = biota.PropertiesString != null && biota.PropertiesString.TryGetValue(PropertyString.Name, out var n) ? n : "Unknown Item";
                s.StackSize = I(PropertyInt.StackSize) ?? 1;
                s.ItemType = I(PropertyInt.ItemType) ?? 0;
                // older gear carries its tier only as the weapon scaling tier (the wield check reads it the same way)
                s.Tier = I(PropertyInt.ZcTier) ?? (I(PropertyInt.WeaponAugScaleTier) is int wt && wt > 0 ? wt : null);
                s.Rare = I(PropertyInt.ZcRare);
                s.SetId = I(PropertyInt.EquipmentSetId);
                s.WieldReq = HighestLevelReq(I);
                s.Icon = D(PropertyDataId.Icon);
                s.IconUnderlay = D(PropertyDataId.IconUnderlay);
                s.IconOverlay = D(PropertyDataId.IconOverlay);
                s.IconOverlaySecondary = D(PropertyDataId.IconOverlaySecondary);
                s.UiEffects = I(PropertyInt.UiEffects) ?? 0;

                if (biota.PropertiesInt != null)
                    foreach (var kv in biota.PropertiesInt.Where(kv => AssessmentProperties.PropertiesInt.Contains(kv.Key)))
                        s.Ints[kv.Key.ToString()] = kv.Value;
                if (biota.PropertiesInt64 != null)
                    foreach (var kv in biota.PropertiesInt64.Where(kv => AssessmentProperties.PropertiesInt64.Contains(kv.Key)))
                        s.Int64s[kv.Key.ToString()] = kv.Value;
                if (biota.PropertiesFloat != null)
                    foreach (var kv in biota.PropertiesFloat.Where(kv => AssessmentProperties.PropertiesDouble.Contains(kv.Key)))
                        s.Floats[kv.Key.ToString()] = kv.Value;
                if (biota.PropertiesBool != null)
                    foreach (var kv in biota.PropertiesBool.Where(kv => AssessmentProperties.PropertiesBool.Contains(kv.Key)))
                        s.Bools[kv.Key.ToString()] = kv.Value;
                if (biota.PropertiesString != null)
                    foreach (var kv in biota.PropertiesString.Where(kv => AssessmentProperties.PropertiesString.Contains(kv.Key) && !StaffOnlyStrings.Contains(kv.Key)))
                        s.Strings[kv.Key.ToString()] = MarketText.Ascii(kv.Value, 4000);
                if (biota.PropertiesSpellBook != null)
                    foreach (var id in biota.PropertiesSpellBook.Keys.OrderBy(k => k))
                        s.Spells.Add(new SpellEntry { Id = id, Name = spellName?.Invoke(id) ?? $"Spell {id}" });
            }
            finally { rwLock.ExitReadLock(); }
            s.Name = MarketText.Ascii(s.Name, 128);
            return s;
        }

        /// <summary>The highest character-level wield requirement (WieldRequirements* = Level), or null.</summary>
        private static int? HighestLevelReq(Func<PropertyInt, int?> I)
        {
            int? best = null;
            void Check(PropertyInt req, PropertyInt diff)
            {
                if (I(req) == (int)WieldRequirement.Level && I(diff) is int d)
                    best = Math.Max(best ?? 0, d);
            }
            Check(PropertyInt.WieldRequirements, PropertyInt.WieldDifficulty);
            Check(PropertyInt.WieldRequirements2, PropertyInt.WieldDifficulty2);
            Check(PropertyInt.WieldRequirements3, PropertyInt.WieldDifficulty3);
            Check(PropertyInt.WieldRequirements4, PropertyInt.WieldDifficulty4);
            return best;
        }

        /// <summary>Comma list of spell ids, for search and price comparisons.</summary>
        public string SpellList() => string.Join(",", Spells.Select(x => x.Id));
    }

    public static class MarketText
    {
        /// <summary>"A Lump of Coal" -> "Lump of Coal", for lines like "your Lump of Coal sold".</summary>
        public static string NoArticle(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (name.Length > 2 && name.StartsWith("A ", StringComparison.Ordinal)) return name[2..];
            if (name.Length > 3 && name.StartsWith("An ", StringComparison.Ordinal)) return name[3..];
            return name;
        }

        /// <summary>Plain 7-bit ASCII for anything the client may draw: dashes and quotes mapped, everything else dropped.</summary>
        public static string Ascii(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var sb = new System.Text.StringBuilder(Math.Min(s.Length, max));
            foreach (var ch in s)
            {
                if (sb.Length >= max) break;
                var c = ch switch
                {
                    '–' or '—' or '−' => '-',
                    '‘' or '’' => '\'',
                    '“' or '”' => '"',
                    '×' => 'x',
                    '\r' => '\0',
                    _ => ch,
                };
                if (c == '\0') continue;
                if (c == '\n' || c == '\t' || (c >= 32 && c < 127))
                    sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
