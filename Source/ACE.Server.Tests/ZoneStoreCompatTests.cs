using System.Collections.Generic;
using System.Text.RegularExpressions;

using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Store round-trip compatibility for the 2026-07-30 Default-layer change (and, at the end, the 2026-09-26 Bounty rename).
    ///
    /// The zone store is a single JSON blob in shard config (`zonecontrol_data`). Two things in that change
    /// could silently destroy authored data on load rather than failing loudly:
    ///   * the `Boss` slot was DELETED — stored profiles still carry a "Boss" key
    ///   * the zone layer is still serialized under the legacy key "Minion"
    /// If either mis-binds, every zone loads with no stats and the only symptom is monsters quietly
    /// reverting to weenie baselines. Hence a test rather than an assumption.
    ///
    /// The JSON below is shaped exactly like the live store read on 2026-07-30.
    /// </summary>
    [TestClass]
    public class ZoneStoreCompatTests
    {
        private const string LegacyAreaJson = @"{
            ""Name"": ""Tou Tou"",
            ""Landblocks"": [62809, 62810],
            ""Variation"": 11,
            ""Enabled"": true,
            ""Bounded"": true,
            ""Notes"": null,
            ""TerrainOverrides"": { ""62809"": ""obsidian"" },
            ""Profile"": {
                ""ScopeType"": 0,
                ""Landblock"": null,
                ""Variation"": null,
                ""ZoneName"": null,
                ""Enabled"": true,
                ""Notes"": null,
                ""Minion"": {
                    ""Stats"": {
                        ""percent_hp_base"": { ""Base"": 10.0, ""Growth"": 1.0, ""Additive"": false, ""Overrides"": null },
                        ""max_health"": { ""Base"": 5000.0, ""Growth"": 1.0, ""Additive"": false, ""Overrides"": null }
                    },
                    ""BodyParts"": {},
                    ""CustomCantrips"": [],
                    ""CurrencyDrops"": [],
                    ""SpellRules"": [],
                    ""PropInts"": {},
                    ""PropInt64s"": {},
                    ""PropFloats"": {},
                    ""PropBools"": {}
                },
                ""Boss"": {
                    ""Stats"": { ""max_health"": { ""Base"": 999999.0, ""Growth"": 1.0, ""Additive"": false, ""Overrides"": null } },
                    ""BodyParts"": {}
                },
                ""WcidOverrides"": {
                    ""730000116"": {
                        ""Stats"": { ""attack_damage"": { ""Base"": 1234.0, ""Growth"": 1.0, ""Additive"": false, ""Overrides"": null } },
                        ""BodyParts"": {}
                    }
                }
            },
            ""Effects"": { ""DotEnabled"": true, ""DotDamage"": 5.0, ""DotPercent"": false, ""DotIntervalSeconds"": 3.0, ""DotDamageType"": 16 },
            ""AppearanceDefault"": {},
            ""AppearanceByWcid"": {}
        }";

        /// <summary>The kill luminance switch: a store from before it loads as "not set", and on / off / not set survive a save.</summary>
        [TestMethod]
        public void KillLuminance_OldStoreIsUnset_AndTheSwitchSurvivesASave()
        {
            Assert.IsNull(JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson).KillLuminance);
            foreach (var on in new bool?[] { true, false, null })
            {
                var saved = JsonConvert.SerializeObject(new ControlledArea { Name = "z", Variation = 16, KillLuminance = on });
                var area = JsonConvert.DeserializeObject<ControlledArea>(saved);
                Assert.AreEqual(on, area.KillLuminance);
            }
        }

        [TestMethod]
        public void LegacyStore_ZoneStatsStillLoad()
        {
            var area = JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson);

            Assert.IsNotNull(area);
            Assert.AreEqual("Tou Tou", area.Name);
            Assert.AreEqual(11, area.Variation);
            Assert.IsTrue(area.Bounded);
            Assert.AreEqual(2, area.Landblocks.Count);
            Assert.AreEqual("obsidian", area.TerrainOverrides[62809]);

            // the zone layer still binds from the legacy "Minion" key
            Assert.AreEqual(2, area.Profile.Minion.Stats.Count);
            Assert.AreEqual(5000.0, area.Profile.Minion.Stats["max_health"].Base);
            Assert.AreEqual(10.0, area.Profile.Minion.Stats["percent_hp_base"].Base);
        }

        [TestMethod]
        public void LegacyStore_DeletedBossSlotIsIgnoredNotFatal()
        {
            // Newtonsoft ignores unknown members by default, so a stored "Boss" key simply drops.
            var area = JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson);

            Assert.IsNotNull(area);
            Assert.AreEqual(5000.0, area.Profile.Minion.Stats["max_health"].Base,
                "the Boss block must not bleed into the zone layer");
        }

        [TestMethod]
        public void LegacyStore_WcidOverridesStillLoad()
        {
            var area = JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson);

            Assert.AreEqual(1, area.Profile.WcidOverrides.Count);
            var bucket = area.Profile.VariantForWcid(730000116);
            Assert.IsNotNull(bucket);
            Assert.AreEqual(1234.0, bucket.Stats["attack_damage"].Base);
        }

        [TestMethod]
        public void VariantForWcid_ReturnsNullForAnUnauthoredMonster()
        {
            // Changed 2026-07-30: it used to fall back to the zone profile, which is wrong now that
            // resolution LAYERS — the bucket accessor reports only what this monster authors.
            var area = JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson);

            Assert.IsNull(area.Profile.VariantForWcid(999999));
            Assert.IsNotNull(area.Profile.VariantForWcid(999999, create: true));
        }

        [TestMethod]
        public void VariantForWcid_SurvivesNullMapAndNullBucket()
        {
            // persisted JSON can carry an explicit null map, or a null bucket inside the map; neither may throw,
            // and both read as "absent"
            var nullMap = JsonConvert.DeserializeObject<ZoneScalingProfile>("{\"WcidOverrides\": null}");
            Assert.IsNull(nullMap.VariantForWcid(12345));

            var nullBucket = JsonConvert.DeserializeObject<ZoneScalingProfile>("{\"WcidOverrides\": {\"5\": null}}");
            Assert.IsNull(nullBucket.VariantForWcid(5));
        }

        [TestMethod]
        public void VariantForWcid_CreatesAndStoresFromNullMapAndNullBucket()
        {
            // Fresh instances: the create call must be the FIRST touch, so the null map is what it
            // normalizes - a prior non-creating lookup would have done that already and hidden the path.
            var nullMap = JsonConvert.DeserializeObject<ZoneScalingProfile>("{\"WcidOverrides\": null}");
            var created = nullMap.VariantForWcid(12345, create: true);
            Assert.IsNotNull(created);
            Assert.IsNotNull(nullMap.WcidOverrides, "create must materialize the map");
            Assert.AreSame(created, nullMap.VariantForWcid(12345), "a later non-creating lookup must return the stored bucket");
            Assert.AreEqual(1, nullMap.WcidOverrides.Count);

            var nullBucket = JsonConvert.DeserializeObject<ZoneScalingProfile>("{\"WcidOverrides\": {\"5\": null}}");
            var replaced = nullBucket.VariantForWcid(5, create: true);
            Assert.IsNotNull(replaced);
            Assert.AreSame(replaced, nullBucket.VariantForWcid(5), "the null bucket must be replaced in the map, not just returned");
            Assert.AreSame(replaced, nullBucket.WcidOverrides[5]);
        }

        [TestMethod]
        public void LegacyStore_EffectsBindToNullableFields()
        {
            var area = JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson);

            Assert.IsTrue(area.Effects.EffectiveDotEnabled);
            Assert.AreEqual(5.0, area.Effects.EffectiveDotDamage);
            Assert.AreEqual(3.0, area.Effects.EffectiveDotIntervalSeconds);
            Assert.AreEqual(16, area.Effects.EffectiveDotDamageType);
            Assert.IsFalse(area.Effects.EffectiveDotPercent);

            // unauthored reserved fields stay null so they can inherit
            Assert.IsNull(area.Effects.SlowEnabled);
            Assert.IsNull(area.Effects.CharmEnabled);
        }

        [TestMethod]
        public void RoundTrip_SurvivesSerializeAndReload()
        {
            var area = JsonConvert.DeserializeObject<ControlledArea>(LegacyAreaJson);
            var again = JsonConvert.DeserializeObject<ControlledArea>(JsonConvert.SerializeObject(area));

            Assert.AreEqual(5000.0, again.Profile.Minion.Stats["max_health"].Base);
            Assert.AreEqual(1234.0, again.Profile.WcidOverrides[730000116].Stats["attack_damage"].Base);
            Assert.IsTrue(again.Effects.EffectiveDotEnabled);
            Assert.AreEqual(3.0, again.Effects.EffectiveDotIntervalSeconds);
            Assert.IsTrue(again.Bounded);
            Assert.AreEqual("obsidian", again.TerrainOverrides[62809]);
        }

        [TestMethod]
        public void NewStore_VariationDefaultRoundTrips()
        {
            var def = new VariationDefault();
            def.Profile.Stats["max_health"] = new StatCurve { Base = 1100 };
            def.Effects.DotEnabled = true;
            def.Effects.DotDamage = 4;

            var back = JsonConvert.DeserializeObject<VariationDefault>(JsonConvert.SerializeObject(def));

            Assert.AreEqual(1100.0, back.Profile.Stats["max_health"].Base);
            Assert.IsTrue(back.Effects.EffectiveDotEnabled);
            Assert.AreEqual(4.0, back.Effects.EffectiveDotDamage);
            Assert.IsFalse(back.IsEmpty);
        }

        /// <summary>
        /// Bounty (renamed from KillReward 2026-09-26): stored under the key "Bounty". Bound directly, an old "KillReward"
        /// block would be ignored - the load path renames it first (see the next test).
        /// </summary>
        [TestMethod]
        public void Bounty_RoundTripsUnderBountyKey_OldKeyNotBoundWithoutUpgrade()
        {
            const string json = @"{ ""Name"": ""Quarry"", ""Bounty"": { ""Enabled"": true, ""NextId"": 2,
                ""Entries"": [ { ""Id"": 1, ""Wcid"": 273, ""Amount"": 50, ""Kills"": 96, ""CooldownMinutes"": 40 } ] } }";

            var area = JsonConvert.DeserializeObject<ControlledArea>(json);
            Assert.IsTrue(area.Bounty.Active);
            Assert.AreEqual(96, area.Bounty.Entries[0].Kills);

            var saved = JsonConvert.SerializeObject(area);
            StringAssert.Contains(saved, "\"Bounty\":");
            StringAssert.DoesNotMatch(saved, new Regex("\"KillReward\""));

            var legacy = JsonConvert.DeserializeObject<ControlledArea>(json.Replace("\"Bounty\"", "\"KillReward\""));
            Assert.IsFalse(legacy.Bounty.Active, "bound directly, the old key does not bind - the load path must rename it");
        }

        /// <summary>
        /// QB bounty (2026-10-07): a reward's MinQb survives the zone store (JSON) and the dungeon string; data saved before it
        /// (no MinQb in the JSON, a 5-field dungeon row) reads 0 = everyone, and a row without one is written exactly as before.
        /// </summary>
        [TestMethod]
        public void Bounty_MinQb_RoundTrips_And_OldDataReadsZero()
        {
            const string json = @"{ ""Name"": ""Quarry"", ""Bounty"": { ""Enabled"": true, ""NextId"": 3,
                ""Entries"": [ { ""Id"": 1, ""Wcid"": 273, ""Amount"": 50, ""Kills"": 96, ""CooldownMinutes"": 40 },
                               { ""Id"": 2, ""Wcid"": 273, ""Amount"": 5, ""Kills"": 10, ""CooldownMinutes"": 0, ""MinQb"": 500 } ] } }";

            var area = JsonConvert.DeserializeObject<ControlledArea>(json);
            Assert.AreEqual(0, area.Bounty.Entries[0].MinQb, "a row saved before the QB bounty is open to everyone");
            Assert.AreEqual(500, area.Bounty.Entries[1].MinQb);
            Assert.AreEqual(500, JsonConvert.DeserializeObject<ControlledArea>(JsonConvert.SerializeObject(area)).Bounty.Entries[1].MinQb);
            Assert.AreEqual(500, area.Bounty.Clone().Entries[1].MinQb, "the kill hook reads clones");

            // dungeon string: an old 5-field row reads 0 and is written back unchanged; a QB row keeps its 6th field
            var old = BountyConfig.Parse("1;#2;273|50|96|40|1");
            Assert.AreEqual(0, old.Entries[0].MinQb);
            Assert.AreEqual("1;#2;273|50|96|40|1", old.Format());
            var qb = BountyConfig.Parse("1;#3;273|50|96|40|1;273|5|10|0|2|500");
            Assert.AreEqual(500, qb.Entries[1].MinQb);
            Assert.AreEqual(500, BountyConfig.Parse(qb.Format()).Entries[1].MinQb);

            // review 2026-10-07: a row at 0 writes no MinQb to the zone store (a store without QB rows saves as before)
            var saved = JsonConvert.SerializeObject(area);
            Assert.AreEqual(1, Regex.Matches(saved, "\"MinQb\"").Count, "only the QB row writes MinQb");
        }

        /// <summary>QB bounty edge cases (review 2026-10-07): hand-edited data cannot store a QB outside 0..MaxQb, and a bad 6th
        /// field in a dungeon row fails CLOSED at MaxQb (never opens a QB reward to everyone) while keeping the row.</summary>
        [TestMethod]
        public void Bounty_MinQb_ClampedAndBadFieldsReadZero()
        {
            const string json = @"{ ""Name"": ""Quarry"", ""Bounty"": { ""Enabled"": true, ""NextId"": 3,
                ""Entries"": [ { ""Id"": 1, ""Wcid"": 273, ""Amount"": 1, ""Kills"": 1, ""CooldownMinutes"": 0, ""MinQb"": -5 },
                               { ""Id"": 2, ""Wcid"": 273, ""Amount"": 1, ""Kills"": 1, ""CooldownMinutes"": 0, ""MinQb"": 2000000 } ] } }";
            var safe = JsonConvert.DeserializeObject<ControlledArea>(json).Bounty.Clone();   // the kill hook only reads clones
            Assert.AreEqual(0, safe.Entries[0].MinQb);
            Assert.AreEqual(ACE.Server.Managers.BountyManager.MaxQb, safe.Entries[1].MinQb);

            var parsed = BountyConfig.Parse("1;#5;273|1|1|0|1|abc;273|1|1|0|2|-5;273|1|1|0|3|2000000;273|1|1|0|4|");
            Assert.AreEqual(4, parsed.Entries.Count, "a bad QB field never drops the row");
            Assert.AreEqual(ACE.Server.Managers.BountyManager.MaxQb, parsed.Entries[0].MinQb, "junk fails closed");
            Assert.AreEqual(ACE.Server.Managers.BountyManager.MaxQb, parsed.Entries[1].MinQb, "negative fails closed");
            Assert.AreEqual(ACE.Server.Managers.BountyManager.MaxQb, parsed.Entries[2].MinQb, "over the max is clamped");
            Assert.AreEqual(0, parsed.Entries[3].MinQb, "an empty field = no requirement");
        }

        /// <summary>
        /// The load path's key upgrade (UpgradeLegacyStoreKeys), read through Store's "Areas" shape: a store saved before the
        /// rename keeps its zone bounties (review 2026-09-26: carried over, not silently dropped).
        /// </summary>
        [TestMethod]
        public void Bounty_OldKillRewardKey_CarriedOverByTheLoadPath()
        {
            const string json = @"{ ""Areas"": [ { ""Name"": ""Quarry"", ""KillReward"": { ""Enabled"": true, ""NextId"": 2,
                ""Entries"": [ { ""Id"": 1, ""Wcid"": 273, ""Amount"": 50, ""Kills"": 96, ""CooldownMinutes"": 40 } ] } } ] }";

            // Store is private to ZoneControlManager: read the upgraded JSON through the same "Areas" shape.
            var store = JsonConvert.DeserializeAnonymousType(ZoneControlManager.UpgradeLegacyStoreKeys(json), new { Areas = new List<ControlledArea>() });
            var area = store.Areas[0];
            Assert.IsTrue(area.Bounty.Active);
            Assert.AreEqual(273u, area.Bounty.Entries[0].Wcid);
            Assert.AreEqual(96, area.Bounty.Entries[0].Kills);
        }

        /// <summary>Only the KEY is renamed: a zone that happens to be NAMED KillReward keeps its name (review 2026-09-26 round 2).</summary>
        [TestMethod]
        public void Bounty_Upgrade_RenamesTheKeyOnly_NotAValue()
        {
            const string json = @"{ ""Areas"": [ { ""Name"": ""KillReward"", ""KillReward"" : { ""Enabled"": true } } ] }";

            var upgraded = ZoneControlManager.UpgradeLegacyStoreKeys(json);
            var store = JsonConvert.DeserializeAnonymousType(upgraded, new { Areas = new List<ControlledArea>() });
            Assert.AreEqual("KillReward", store.Areas[0].Name);
            Assert.IsTrue(store.Areas[0].Bounty.Enabled);
        }

        /// <summary>Running the upgrade on an already-upgraded store changes nothing.</summary>
        [TestMethod]
        public void Bounty_Upgrade_IsIdempotent()
        {
            const string json = @"{ ""Areas"": [ { ""Name"": ""Quarry"", ""KillReward"": { ""Enabled"": true } } ] }";

            var once = ZoneControlManager.UpgradeLegacyStoreKeys(json);
            Assert.AreEqual(once, ZoneControlManager.UpgradeLegacyStoreKeys(once));
        }

        /// <summary>An escaped "KillReward": inside a string value (a zone's notes) is not a key and is left alone.</summary>
        [TestMethod]
        public void Bounty_Upgrade_LeavesAnEscapedKeyInsideAStringAlone()
        {
            const string json = "{ \"Areas\": [ { \"Name\": \"Quarry\", \"Notes\": \"was \\\"KillReward\\\": on\" } ] }";

            Assert.AreEqual(json, ZoneControlManager.UpgradeLegacyStoreKeys(json));
        }

        /// <summary>
        /// The both-keys warning counts ZONES that carry both blocks (a hand edit), not a store where different zones carry
        /// different names.
        /// </summary>
        [TestMethod]
        public void Bounty_BothKeys_CountedPerZone()
        {
            const string split = @"{ ""Areas"": [ { ""Name"": ""A"", ""KillReward"": { ""Enabled"": true } },
                                                  { ""Name"": ""B"", ""Bounty"": { ""Enabled"": true } } ] }";
            const string both = @"{ ""Areas"": [ { ""Name"": ""A"", ""KillReward"": { ""Enabled"": true }, ""Bounty"": { ""Enabled"": false } } ] }";

            Assert.AreEqual(0, ZoneControlManager.CountBothBountyKeys(split));
            Assert.AreEqual(1, ZoneControlManager.CountBothBountyKeys(both));
            Assert.AreEqual(0, ZoneControlManager.CountBothBountyKeys("{ not json"));
        }
    }
}
