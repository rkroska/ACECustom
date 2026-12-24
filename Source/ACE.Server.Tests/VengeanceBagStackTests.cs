using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.WorldObjects;

using BiotaConverter = ACE.Database.Adapter.BiotaConverter;

namespace ACE.Server.Tests
{
    /// <summary>Bags of Vengeance stack like the other salvage bags, one species per stack (owner 2026-12-12).</summary>
    [TestClass]
    public class VengeanceBagStackTests
    {
        private static uint nextGuid = 0xF0005A00;

        private const string OldUseText = "Use on a tier 11 or higher Zone weapon in your pack to make it a Slayer of the kind of monster that "
            + "dropped this bag. A weapon that already has a Slayer keeps its strength; a new Slayer needs a free property slot.";

        /// <summary>The Bag of Vengeance weenie as live had it before 2026-12-12: a CraftTool, stacks of 1, the old text.</summary>
        private static Weenie OldWeenie() => new Weenie
        {
            WeenieClassId = GearEssences.HuntWcid, ClassName = "ace78780317-vengeancebag", WeenieType = WeenieType.CraftTool,
            PropertiesInt = new Dictionary<PropertyInt, int> { [PropertyInt.MaxStackSize] = 1, [PropertyInt.StackSize] = 1 },
            PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Bag of Vengeance", [PropertyString.Use] = OldUseText },
        };

        private static WorldObject Bag(CreatureType species)
        {
            var bag = WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++));
            bag.SetProperty(PropertyInt.GearEssenceHuntCreatureType, (int)species);
            bag.Name = $"Bag of Vengeance ({GearEssences.SpeciesName(species)})";
            return bag;
        }

        /// <summary>A bag from before 2026-12-12 as the database still holds it - a limit of 1 and the old text, with its species
        /// and name - loaded as the server loads whatever a character, a chest or a corpse holds.</summary>
        private static WorldObject OldBag(CreatureType? species)
        {
            var bag = ACE.Entity.Adapter.WeenieConverter.ConvertToBiota(OldWeenie(), nextGuid++);
            if (species.HasValue)
            {
                bag.PropertiesInt[PropertyInt.GearEssenceHuntCreatureType] = (int)species.Value;
                bag.PropertiesString[PropertyString.Name] = $"Bag of Vengeance ({GearEssences.SpeciesName(species.Value)})";
            }
            return WorldObjectFactory.CreateWorldObject(BiotaConverter.ConvertToEntityBiota(BiotaConverter.ConvertFromEntityBiota(bag)));
        }

        [TestMethod]
        public void NewAndLoadedBags_AreStacksOf100_WithTheNewText()
        {
            Assert.AreEqual(100, GearEssences.VengeanceMaxStack, "the same as every other salvage bag");

            var bag = WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++));
            Assert.IsInstanceOfType<CraftTool>(bag);
            Assert.AreEqual((ushort)100, bag.MaxStackSize);
            Assert.AreEqual(1, bag.StackSize);
            Assert.AreEqual(GearEssences.VengeanceUseText, bag.GetProperty(PropertyString.Use));

            // a bag saved before this, its limit of 1 and the old text saved with it
            var saved = ACE.Entity.Adapter.WeenieConverter.ConvertToBiota(OldWeenie(), nextGuid++);
            var loaded = WorldObjectFactory.CreateWorldObject(saved);
            Assert.IsInstanceOfType<CraftTool>(loaded);
            Assert.AreEqual((ushort)100, loaded.MaxStackSize);
            Assert.AreEqual(GearEssences.VengeanceUseText, loaded.GetProperty(PropertyString.Use));

            // another weenie of the same type is made as before
            var other = OldWeenie();
            other.WeenieClassId = GearEssences.HuntWcid + 1;
            Assert.IsFalse(GearEssences.StacksAsVengeance(other));
        }

        [TestMethod]
        public void UseText_IsPlainAscii_AndSaysTheBagOverwrites()
        {
            Assert.IsTrue(GearEssences.VengeanceUseText.All(c => c >= 32 && c < 127), "the client shows it");
            StringAssert.Contains(GearEssences.VengeanceUseText, "imprinted on this bag");
            StringAssert.Contains(GearEssences.VengeanceUseText, "will be overwritten with the slayer on this bag");
        }

        [TestMethod]
        public void Bags_OnlyStackWithTheSameSpecies()
        {
            Assert.IsTrue(GearEssences.VengeanceStacksMatch(Bag(CreatureType.Banderling), Bag(CreatureType.Banderling)));
            Assert.IsFalse(GearEssences.VengeanceStacksMatch(Bag(CreatureType.Banderling), Bag(CreatureType.Olthoi)), "another species");

            var renamed = Bag(CreatureType.Banderling);
            renamed.Name = "Bag of Vengeance (Something Else)";
            Assert.IsFalse(GearEssences.VengeanceStacksMatch(Bag(CreatureType.Banderling), renamed), "a stack shows one name");

            var plain = Plain();
            Assert.IsTrue(GearEssences.VengeanceStacksMatch(plain, plain), "not a bag: not this rule's business");
            Assert.IsFalse(GearEssences.VengeanceStacksMatch(Bag(CreatureType.Banderling), plain));
            Assert.IsFalse(GearEssences.VengeanceStacksMatch(null, Bag(CreatureType.Banderling)), "nothing joins a missing stack");
        }

        [TestMethod]
        public void Client_SeesOneWcidPerSpecies()
        {
            var banderling = Bag(CreatureType.Banderling);
            Assert.AreEqual(78783000u + (uint)CreatureType.Banderling, GearEssences.ClientWcid(banderling));
            Assert.AreEqual(GearEssences.ClientWcid(Bag(CreatureType.Banderling)), GearEssences.ClientWcid(banderling), "the same species still stacks");
            Assert.AreNotEqual(GearEssences.ClientWcid(Bag(CreatureType.Olthoi)), GearEssences.ClientWcid(banderling), "nothing pairs two species");
            Assert.AreEqual(GearEssences.HuntWcid, banderling.WeenieClassId, "the server knows it by its own wcid as before");

            var seen = new HashSet<uint>();
            foreach (var species in System.Enum.GetValues<CreatureType>().Where(s => s != CreatureType.Invalid).Distinct())
            {
                var wcid = GearEssences.ClientWcid(Bag(species));
                Assert.IsTrue(wcid > 78783000 && wcid <= 78783999, $"{species} is shown as {wcid}, outside the reserved block");
                Assert.IsTrue(seen.Add(wcid), $"{species} shares {wcid} with another species");
            }
        }

        [TestMethod]
        public void Client_SeesTheItemsOwnWcid_WithoutASpecies_AndForAnyOtherItem()
        {
            var blank = WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++));   // as /create makes one
            Assert.AreEqual(GearEssences.HuntWcid, GearEssences.ClientWcid(blank));
            foreach (var notASpecies in new[] { 0, -1, 1000, int.MinValue, int.MaxValue })
            {
                blank.SetProperty(PropertyInt.GearEssenceHuntCreatureType, notASpecies);
                Assert.AreEqual(GearEssences.HuntWcid, GearEssences.ClientWcid(blank), $"species {notASpecies}");
            }

            var plain = Plain();
            plain.SetProperty(PropertyInt.GearEssenceHuntCreatureType, (int)CreatureType.Banderling);
            Assert.AreEqual(plain.WeenieClassId, GearEssences.ClientWcid(plain), "only a Bag of Vengeance");
        }

        [TestMethod]
        public void CreateMessage_CarriesTheSpeciesWcid()
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);   // item names go out in code page 1252

            Assert.AreEqual(78783000u + (uint)CreatureType.Banderling, SentWcid(Bag(CreatureType.Banderling)));
            Assert.AreEqual(78783000u + (uint)CreatureType.Anekshay, SentWcid(Bag(CreatureType.Anekshay)));
            Assert.AreEqual(GearEssences.HuntWcid, SentWcid(WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++))));
            Assert.AreEqual(Plain().WeenieClassId, SentWcid(Plain()));

            // a split is a new item to the client: the same number as the stack it came off
            var stack = Bag(CreatureType.Olthoi);
            var split = WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++));
            GearEssences.CopyVengeanceSpecies(stack, split);
            Assert.AreEqual(SentWcid(stack), SentWcid(split));
        }

        [TestMethod]
        public void OldBags_AreSentWithTheSpeciesWcidToo()
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            var old = OldBag(CreatureType.Banderling);
            Assert.AreEqual(78783000u + (uint)CreatureType.Banderling, SentWcid(old));
            Assert.AreEqual(SentWcid(Bag(CreatureType.Banderling)), SentWcid(old), "an old bag and a new one are the same item to the client");
            Assert.IsTrue(GearEssences.VengeanceStacksMatch(Bag(CreatureType.Banderling), old), "and the server lets them stack");
            Assert.AreEqual((ushort)100, old.MaxStackSize);

            // it is worked out as the bag is sent: the bag is still saved under its own wcid, and the client's is nowhere in its rows
            var rows = BiotaConverter.ConvertFromEntityBiota(old.Biota);
            Assert.AreEqual(GearEssences.HuntWcid, rows.WeenieClassId);
            Assert.IsFalse(rows.BiotaPropertiesInt.Any(p => p.Value >= 78783000 && p.Value <= 78783999));
        }

        [TestMethod]
        public void TwoBags_ShareAClientWcid_ExactlyWhenTheServerLetsThemStack()
        {
            // old and new bags of every species, and old and new ones that name none: a client pairs by wcid, so none it pairs is refused
            var bags = System.Enum.GetValues<CreatureType>().Where(s => s != CreatureType.Invalid).Distinct()
                .SelectMany(s => new[] { OldBag(s), Bag(s) }).ToList();
            bags.Add(OldBag(null));
            bags.Add(WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++)));

            foreach (var a in bags)
            foreach (var b in bags)
            {
                var paired = GearEssences.ClientWcid(a) == GearEssences.ClientWcid(b);
                if (paired != GearEssences.VengeanceStacksMatch(a, b))
                    Assert.Fail($"{a.Name} and {b.Name}: the client {(paired ? "pairs" : "doesn't pair")} them and the server disagrees");
            }
        }

        /// <summary>The wcid in the bytes a client is sent for an item: its guid, the header flags, its name, then the wcid.</summary>
        private static uint SentWcid(WorldObject wo)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            wo.SerializeGameDataOnly(writer);

            stream.Position = 0;
            using var reader = new BinaryReader(stream);
            Assert.AreEqual(wo.Guid.Full, reader.ReadUInt32());
            reader.ReadUInt32();
            var length = reader.ReadUInt16();
            Assert.AreEqual(wo.Name, System.Text.Encoding.ASCII.GetString(reader.ReadBytes(length)));
            while (stream.Position % 4 != 0)
                reader.ReadByte();

            // a packed dword: the high half first, its top bit set, then the low half; a small number is one half alone
            var first = reader.ReadUInt16();
            return (first & 0x8000) == 0 ? first : ((uint)(first & 0x7FFF) << 16) | reader.ReadUInt16();
        }

        private static WorldObject Plain() => new GenericObject(new Weenie { WeenieClassId = 99985300, ClassName = "plain", WeenieType = WeenieType.Generic,
            PropertiesInt = new Dictionary<PropertyInt, int>(),
            PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Plain" } }, new ObjectGuid(nextGuid++));

        [TestMethod]
        public void Split_KeepsTheSpecies()
        {
            var stack = Bag(CreatureType.Banderling);
            var split = WorldObjectFactory.CreateWorldObject(OldWeenie(), new ObjectGuid(nextGuid++));   // made from the weenie, as a split is
            Assert.IsNull(split.GetProperty(PropertyInt.GearEssenceHuntCreatureType));

            GearEssences.CopyVengeanceSpecies(stack, split);
            Assert.AreEqual((int)CreatureType.Banderling, split.GetProperty(PropertyInt.GearEssenceHuntCreatureType));
            Assert.AreEqual(stack.Name, split.Name);
            Assert.IsTrue(GearEssences.VengeanceStacksMatch(stack, split), "it can go back on the stack");
        }

        [TestMethod]
        public void LootedBag_GoesToACarriedStackOfTheSameSpecies()
        {
            var olthoi = Bag(CreatureType.Olthoi);
            var full = Bag(CreatureType.Banderling);
            full.SetStackSize(100);
            var banderlings = Bag(CreatureType.Banderling);
            banderlings.SetStackSize(5);
            var carried = new List<WorldObject> { olthoi, full, banderlings };

            Assert.AreSame(banderlings, GearEssences.PickVengeanceStackFor(carried, Bag(CreatureType.Banderling), 1, null), "skips the other species and the full stack");
            Assert.IsNull(GearEssences.PickVengeanceStackFor(carried, Bag(CreatureType.Banderling), 1, s => s == banderlings), "not one offered in a trade");
            Assert.IsNull(GearEssences.PickVengeanceStackFor(carried, Bag(CreatureType.Mosswart), 1, null), "no stack of that species: a stack of its own");
            Assert.IsNull(GearEssences.PickVengeanceStackFor(carried, Bag(CreatureType.Banderling), 0, null));
        }

        [TestMethod]
        public void EveryStackPath_KnowsTheRule()
        {
            var root = FindRoot();
            string Src(string rel) => File.ReadAllText(Path.Combine(root, "Source", "ACE.Server", rel));

            var inventory = Src(Path.Combine("WorldObjects", "Player_Inventory.cs"));
            Assert.AreEqual(Count(inventory, "ItemBounties.CopyTerms("), Count(inventory, "GearEssences.CopyVengeanceSpecies("), "every split copies the species");
            StringAssert.Contains(inventory, "GearEssences.FindVengeanceStackFor(this, sourceStack, amount)");
            StringAssert.Contains(inventory, "weenieClassId == ACE.Server.Entity.GearEssences.HuntWcid");
            StringAssert.Contains(Src(Path.Combine("WorldObjects", "Player_Death.cs")), "GearEssences.CopyVengeanceSpecies(stack, dropItem)");
            StringAssert.Contains(Src(Path.Combine("WorldObjects", "Player_House.cs")), "GearEssences.CopyVengeanceSpecies(item, newItem)");
            StringAssert.Contains(Src(Path.Combine("WorldObjects", "Container.cs")), "GearEssences.VengeanceStacksMatch(sourceItem, destinationItem)");

            // the pack-room check counts a give of several bags as stacks of 100, even while the world database says 1
            var receive = Src(Path.Combine("Entity", "ItemsToReceive.cs"));
            StringAssert.Contains(receive, "var vengeanceStack = GearEssences.StacksAsVengeance(item);");
            StringAssert.Contains(receive, "vengeanceStack ? Math.Max(GearEssences.VengeanceMaxStack, item.GetMaxStackSize())");

            // a stack never merges into itself, before the merge can consume the source
            var merge = inventory.IndexOf("private bool DoHandleActionStackableMerge", System.StringComparison.Ordinal);
            var self = inventory.IndexOf("ReferenceEquals(sourceStack, targetStack) || sourceStack.Guid == targetStack.Guid", merge, System.StringComparison.Ordinal);
            var consume = inventory.IndexOf("// The merge will consume the entire source stack", merge, System.StringComparison.Ordinal);
            Assert.IsTrue(merge > 0 && self > merge && consume > self, "the self-merge guard comes before the destructive merge");
        }

        private static int Count(string text, string what)
        {
            var n = 0;
            for (var i = text.IndexOf(what, System.StringComparison.Ordinal); i >= 0; i = text.IndexOf(what, i + what.Length, System.StringComparison.Ordinal))
                n++;
            return n;
        }

        private static string FindRoot()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Source", "ACE.Server")))
                dir = dir.Parent;
            Assert.IsNotNull(dir, "repository root");
            return dir.FullName;
        }
    }
}
