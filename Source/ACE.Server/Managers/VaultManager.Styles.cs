using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Common;
using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Strongbox looks (owner 11-14: "Need several different bag styles inside the vault. So players can easily identify which bag/chest
    /// holds what type of gear. Need a way for them to change the bag / chest type"). A look is an icon: the strongbox's token in the
    /// Ledger and the open strongbox's own icon wear it. /storage style lists them, /storage style 3 quiver picks one, /storage style 3
    /// auto goes back to the plain chest. 11-14: ADMIN ONLY - players get a look by buying its Storage Pack. Retail icons only.
    /// The green chest (a new strongbox) and the purple tome (Sort) are kept for the Ledger's own lines.
    /// </summary>
    public static partial class VaultManager
    {
        public sealed record StoreStyle(string Key, string Name, uint Icon, string Group = "Chests and bags");

        /// <summary>A strongbox stores its look as its place in this list (PropertyInt.VaultPageStyle = index + 1): ONLY ADD AT THE END,
        /// never insert, reorder or remove, or saved strongboxes change look.</summary>
        public static readonly IReadOnlyList<StoreStyle> Styles = new List<StoreStyle>
        {
            new("chest",    "Storage Chest",  0x0600218D),   // the default (the weenie's own icon)
            new("wooden",   "Wooden Chest",   0x06001020),
            new("red",      "Red Chest",      0x060023E6),
            new("teal",     "Teal Chest",     0x060023E4),
            new("purple",   "Purple Chest",   0x060023D3),
            new("pink",     "Pink Chest",     0x060023E5),
            new("gold",     "Golden Chest",   0x06001FF8),
            new("noble",    "Noble Chest",    0x06003561),
            new("iron",     "Iron Chest",     0x0600344A),
            new("steel",    "Steel Chest",    0x06002B6A),
            new("crate",    "Crate",          0x060012F8),
            new("backpack", "Backpack",       0x06001BAF, "Backpacks"),
            new("redpack",  "Red Pack",       0x06001BB0, "Backpacks"),
            new("quiver",   "Quiver",         0x060030D3),
            new("sack",     "Sack",           0x0600102C),
            new("satchel",  "Satchel",        0x0600215E),
            new("purse",    "Coin Purse",     0x06001A82),
            new("gems",     "Gem Bag",        0x06003619),

            // 11-14 owner picks from C:\AI\TestRig\Storage_Icon_Choices_2026-11-14.html: "Gear kinds - a box can show what it holds.
            // Yes add these", a Battered Leather book, the Sclavus Cataloguing crate, Temple Gem in a Box, 0x06006678, "All the backpacks"
            new("sword",       "Sword",             0x06001661, "Gear"),
            new("broadsword",  "Broad Sword",       0x06001657, "Gear"),
            new("axe",         "Axe",               0x06001639, "Gear"),
            new("mace",        "Mace",              0x0600161B, "Gear"),
            new("spear",       "Spear",             0x0600164E, "Gear"),
            new("dagger",      "Dagger",            0x060015CB, "Gear"),
            new("katar",       "Katar",             0x060015FE, "Gear"),
            new("bow",         "Bow",               0x06001590, "Gear"),
            new("crossbow",    "Crossbow",          0x060015A4, "Gear"),
            new("atlatl",      "Atlatl",            0x06002374, "Gear"),
            new("wand",        "Wand",              0x06001075, "Gear"),
            new("orb",         "Orb",               0x06001532, "Gear"),
            new("baton",       "Baton",             0x0600608D, "Gear"),
            new("shield",      "Kite Shield",       0x060012F7, "Gear"),
            new("roundshield", "Round Shield",      0x060013FF, "Gear"),
            new("breastplate", "Breastplate",       0x060062F8, "Gear"),
            new("helm",        "Helm",              0x0600650D, "Gear"),
            new("gauntlets",   "Gauntlets",         0x06005C0D, "Gear"),
            new("sollerets",   "Sollerets",         0x06003006, "Gear"),
            new("leggings",    "Leggings",          0x060062E8, "Gear"),
            new("pants",       "Pants",             0x06000FEB, "Gear"),
            new("ring",        "Ring",              0x06001492, "Gear"),
            new("necklace",    "Necklace",          0x06001550, "Gear"),
            new("bracelet",    "Bracelet",          0x060014CE, "Gear"),
            new("amulet",      "Amulet",            0x060014BA, "Gear"),
            new("gemstone",    "Gem",               0x0600105A, "Gear"),
            new("manastone",   "Mana Stone",        0x060032D0, "Gear"),
            new("healkit",     "Healing Kit",       0x060032F3, "Gear"),
            new("potion",      "Potion",            0x060032E2, "Gear"),
            new("food",        "Food",              0x0600103F, "Gear"),
            new("pyreal",      "Pyreal",            0x06002150, "Gear"),
            new("tradenote",   "Trade Note",        0x06002761, "Gear"),
            new("key",         "Key",               0x06001417, "Gear"),
            new("salvage",     "Salvage",           0x060026C0, "Gear"),
            new("arrow",       "Arrow",             0x060010E6, "Gear"),
            new("quarrel",     "Quarrel",           0x060010C0, "Gear"),
            new("trophy",      "Trophy",            0x06006A74, "Gear"),
            new("journal",     "Leather Journal",   0x060012D5),
            new("catalogue",   "Cataloguing Crate", 0x06003565),
            new("gembox",      "Gem in a Box",      0x0600335D),
            new("phials",      "Phial Bundle",      0x06006678),
            new("bluepack",    "Blue Pack",         0x06001BB3, "Backpacks"),
            new("greypack",    "Black Pack",        0x06001BB4, "Backpacks"),   // 11-15: the pack table's Black (was named Grey)
            new("purplepack",  "Purple Pack",       0x06001BB5, "Backpacks"),
            new("shellpack",   "Shell Pack",        0x06001A67, "Backpacks"),
            new("pumpkin",     "Pumpkin Pack",      0x06001E2B, "Backpacks"),
            new("tusker",      "Tusker Pack",       0x060022AF, "Backpacks"),
            new("tuskerbrown", "Brown Tusker Pack", 0x060022B0, "Backpacks"),
            new("tuskerred",   "Red Tusker Pack",   0x060022B1, "Backpacks"),
            new("bandertan",   "Tan Banderling Pack",  0x06002D8A, "Backpacks"),
            new("bandergrey",  "Grey Banderling Pack", 0x06002D8B, "Backpacks"),
            new("banderblue",  "Blue Banderling Pack", 0x06002D8C, "Backpacks"),
            new("banderred",   "Red Banderling Pack",  0x06002D8D, "Backpacks"),
            new("tmonpack",    "T-Mon Pack",        0x06006547, "Backpacks"),

            // 11-14 owner picks from the Storage Pack Picker (C:\AI\TestRig\Storage_Pack_Picker_2026-11-14.html -> storage_picks.json),
            // named for the pack ("Storage Pack: <Name>"); the icon is the retail item's the owner ticked
            new("losthope",     "Sword of Lost Hope",    0x06001F5D, "Gear"),
            new("ashbane",      "Reforged Ashbane",      0x06001E19, "Gear"),
            new("dolabra",      "Runed Dolabra",         0x06005C4D, "Gear"),
            new("tuskedaxe",    "Tusked Axe",            0x06005BCE, "Gear"),
            new("nailboard",    "Board with Nails",      0x06006668, "Gear"),
            new("killagurg",    "Club of Killagurg",     0x06001D27, "Gear"),
            new("pitchfork",    "Pitchfork",             0x06001D2A, "Gear"),
            new("pitfighter",   "Pitfighter's Edge",     0x06005B9B, "Gear"),
            new("souldagger",   "Soul Bound Dagger",     0x060026B6, "Gear"),
            new("jo",           "Jo Staff",              0x060016B1, "Gear"),
            new("vilescourge",  "Vile Scourge",          0x06003153, "Gear"),
            new("oldstaff",     "Battered Old Staff",    0x06005FF7, "Gear"),
            new("nekode",       "Spectral Nekode",       0x06001A52, "Gear"),
            new("cestus",       "Cestus",                0x06001A40, "Gear"),
            new("shadowclaw",   "Claw of the Shadows",   0x06001C45, "Gear"),
            new("soulclaw",     "Soul Bound Claw",       0x060026B0, "Gear"),
            new("tetsubo",      "Tetsubo",               0x06006A44, "Gear"),
            new("greatsword",   "Greatsword of Iron Flame", 0x06006A9C, "Gear"),
            new("spectralbow",  "Spectral Bow",          0x060026B5, "Gear"),
            new("elaribow",     "Elari Wood Bow",        0x06002175, "Gear"),
            new("panaq",        "Mountain Panaq",        0x06003317, "Gear"),
            new("compoundxbow", "Compound Crossbow",     0x060060B7, "Gear"),
            new("soulxbow",     "Soul Bound Crossbow",   0x060026B2, "Gear"),
            new("coconut",      "Shadow Coconut",        0x0600153A, "Gear"),
            new("sceptre",      "Acid Sceptre",          0x06001578, "Gear"),
            new("niffispearl",  "Niffis Pearl",          0x06002A44, "Gear"),
            new("buadren",      "Buadren",               0x0600223B, "Gear"),
            new("amulilegs",    "Amuli Shadow Leggings", 0x06001BEB, "Gear"),
            new("amulicoat",    "Amuli Shadow Coat",     0x06001BE3, "Gear"),
            new("plainsollerets", "Plain Sollerets",     0x06000FAD, "Gear"),
            new("academycoat",  "Academy Coat",          0x06000FF1, "Gear"),
            new("knorrhelm",    "Helm of Knorr",         0x06002A58, "Gear"),
            new("plaguerobe",   "Plaguefang's Robe",     0x0600301D, "Gear"),
            new("bronzekite",   "Bronze Kite Shield",    0x06000FE0, "Gear"),
            new("pajamas",      "Beefy Pajamas",         0x060032C3, "Gear"),
            new("pizzacloak",   "Pizza Cloak",           0x06007090, "Gear"),
            new("contract",     "Artifact Contract",     0x06006FDA, "Gear"),
            new("madtoken",     "Token of the Mad",      0x0600107E, "Gear"),
            new("hieroglyph",   "Alchemy Hieroglyph",    0x06005B30, "Gear"),
            new("knowledgegem", "Gem of Knowledge",      0x060066F5, "Gear"),
            new("ember",        "Ember Essence",         0x060013E1, "Gear"),
            new("pea",          "Prismatic Pea",         0x0600262B, "Gear"),
            new("plainkey",     "Plain Key",             0x0600105E, "Gear"),
            new("goldkey",      "Golden Key",            0x0600201F, "Gear"),
            new("gatekey",      "Main Gate Key",         0x06001C9D, "Gear"),
            new("crest",        "Ancient Crest",         0x06001B6F, "Gear"),
            new("galvanic",     "Galvanic Chest",        0x06001FE7),
            new("plainpack",    "Plain Pack",            0x06005D15, "Backpacks"),
            new("rynthid",      "Rynthid Cache",         0x06001FE9),

            // 11-15 owner: "add all the bags on Bags Goes the Bagger" (Arwic vendor 310048: Pack 310049, ClothingBase 0x1000019B in ten
            // palettes) - each palette's own icon from the clothing table; the other five colors are backpack/redpack/bluepack/greypack/purplepack
            new("yellowpack",   "Yellow Pack",           0x06001BB1, "Backpacks"),
            new("greenpack",    "Green Pack",            0x06001BB2, "Backpacks"),
            new("ashpack",      "Grey Pack",             0x06001BB6, "Backpacks"),
            new("whitepack",    "White Pack",            0x06001BB7, "Backpacks"),
            new("tealpack",     "Teal Pack",             0x06001BB8, "Backpacks"),

            // 11-15 owner vendor layout (storage_layout (2).json, made with C:\AI\TestRig\Storage_Vendor_Layout_2026-11-15.html)
            new("coffer",                 "Coffer",                               0x06001018),
            new("mastersholding",         "Master's Holding",                     0x06001FE8),
            new("martinatesingularitytr", "Martinate Singularity Trove",          0x06002461),
            new("lockedrewardschest",     "Locked Rewards Chest",                 0x06002536),
            new("chestoftheelders",       "Chest of the Elders",                  0x06002A6D),
            new("chestofthesentinels",    "Chest of the Sentinels",               0x06002A6C),
            new("chestofthedefender",     "Chest of the Defender",                0x06002A6E),
            new("chest2",                 "Chest",                                0x060023E3),
            new("jalehsfinerychest",      "Jaleh's Finery Chest",                 0x06002AE4),
            new("icebox",                 "Ice Box",                              0x06002FBF),
            new("presentpack",            "Present Pack",                         0x06002975, "Backpacks"),
            new("trashbarrel",            "Trash Barrel",                         0x06002FE0),
            new("prismatictaper",         "Prismatic Taper",                      0x0600262A, "Gear"),
            new("darkscarab",             "Dark Scarab",                          0x060067A3, "Gear"),
            new("diamondscarab",          "Diamond Scarab",                       0x06001CE9, "Gear"),
            new("manascarab",             "Mana Scarab",                          0x060067A5, "Gear"),
            new("platinumscarab",         "Platinum Scarab",                      0x06001F61, "Gear"),
            new("pyrealscarab",           "Pyreal Scarab",                        0x060013E8, "Gear"),
            new("goldscarab",             "Gold Scarab",                          0x060013E5, "Gear"),
            new("silverscarab",           "Silver Scarab",                        0x060013E9, "Gear"),
            new("copperscarab",           "Copper Scarab",                        0x060013E4, "Gear"),
            new("ironscarab",             "Iron Scarab",                          0x060013E6, "Gear"),
            new("leverbox",               "Lever Box",                            0x06001061),
            new("keytodardanteschest",    "Key to Dardante's Chest",              0x06001419),
            new("keytoyaruldishoard",     "Key to Yaruldi's Hoard",               0x0600332F),
            new("prismaticshadowhelm",    "Prismatic Shadow Helm",                0x0600746B, "Gear"),
            new("prismaticshadowbreastp", "Prismatic Shadow Breastplate",         0x06007467, "Gear"),
            new("prismaticshadowgirth",   "Prismatic Shadow Girth",               0x06007469, "Gear"),
            new("prismaticshadowpauldro", "Prismatic Shadow Pauldrons",           0x0600746C, "Gear"),
            new("prismaticshadowbracers", "Prismatic Shadow Bracers",             0x06007466, "Gear"),
            new("prismaticshadowgauntle", "Prismatic Shadow Gauntlets",           0x06007468, "Gear"),
            new("prismaticshadowtassets", "Prismatic Shadow Tassets",             0x06007465, "Gear"),
            new("prismaticshadowgreaves", "Prismatic Shadow Greaves",             0x0600746A, "Gear"),
            new("prismaticshadowsollere", "Prismatic Shadow Sollerets",           0x0600746D, "Gear"),
            new("prismaticamulicoat",     "Prismatic Amuli Coat",                 0x060062E9, "Gear"),
            new("pathwardenhelm",         "Pathwarden Helm",                      0x06000FCF, "Gear"),
            new("pathwardengauntlets",    "Pathwarden Gauntlets",                 0x06000FCD, "Gear"),
            new("corruptednoblehelm",     "Corrupted Noble Helm",                 0x0600366C, "Gear"),
            new("corruptednoblecoat",     "Corrupted Noble Coat",                 0x0600364B, "Gear"),
            new("corruptednoblegauntlet", "Corrupted Noble Gauntlets",            0x06003677, "Gear"),
            new("corruptednobleleggings", "Corrupted Noble Leggings",             0x06003661, "Gear"),
            new("corruptednoblesolleret", "Corrupted Noble Sollerets",            0x06003656, "Gear"),
            new("blackelementalmasterro", "Black Elemental Master Robe",          0x060027BE, "Gear"),
            new("redelementalmasterrobe", "Red Elemental Master Robe",            0x060027BF, "Gear"),
            new("tanrobeofthetundra",     "Tan Robe of the Tundra",               0x060022E6, "Gear"),
            new("browngeliditerobe",      "Brown Gelidite Robe",                  0x06001B92, "Gear"),
            new("wintersilvergeliditero", "Winter Silver Gelidite Robe",          0x060022FD, "Gear"),
            new("blackgeliditerobe",      "Black Gelidite Robe",                  0x060023BD, "Gear"),
            new("darkgreengeliditerobe",  "Dark Green Gelidite Robe",             0x060022F5, "Gear"),
            new("botchedgeliditerobe",    "Botched Gelidite Robe",                0x060022F4, "Gear"),
            new("aquabluerobeofthetundr", "Aqua Blue Robe of the Tundra",         0x060022DF, "Gear"),
            new("aquablueshirt",          "Aqua Blue Shirt",                      0x06000FED, "Gear"),
            new("aquabluepants",          "Aqua Blue Pants",                      0x06000FF5, "Gear"),
            new("bluepurpletunic",        "Blue Purple Tunic",                    0x06000FF2, "Gear"),
            new("bluepurplepants",        "Blue Purple Pants",                    0x06000FE9, "Gear"),
            new("browntunic",             "Brown Tunic",                          0x06000FEF, "Gear"),
            new("brownpants",             "Brown Pants",                          0x06000FE6, "Gear"),
            new("deepgreentunic",         "Deep Green Tunic",                     0x06000FF0, "Gear"),
            new("deepgreenpants",         "Deep Green Pants",                     0x06000FE7, "Gear"),
            new("greyshirt",              "Grey Shirt",                           0x06000FF1, "Gear"),
            new("greypants",              "Grey Pants",                           0x06000FE8, "Gear"),
            new("redtunic",               "Red Tunic",                            0x06000FF3, "Gear"),
            new("maroonpants",            "Maroon Pants",                         0x06000FEA, "Gear"),
            new("club",                   "Club",                                 0x060015B7, "Gear"),
            new("budiaq",                 "Budiaq",                               0x0600164D, "Gear"),
            new("plainkatar",             "Plain Katar",                          0x060015FD, "Gear"),
            new("acidkatar",              "Acid Katar",                           0x060010CC, "Gear"),
            new("nekode2",                "Nekode",                               0x06001A4A, "Gear"),
            new("mattekarclaw",           "Mattekar Claw",                        0x0600201B, "Gear"),
            new("bunnychest",             "Bunny Chest",                          0x06001066),
            new("rosequartzweddingring",  "Rose Quartz Wedding Ring",             0x06001498, "Gear"),
            new("ringoflifemagicprotect", "Ring of Life Magic Protections",       0x060023E0, "Gear"),
            new("tanadagatemedallion",    "Tanada Gate Medallion",                0x06006638, "Gear"),
            new("spiritedapathyguard",    "Spirited Apathy Guard",                0x060074DC, "Gear"),
            new("spiritedbloodlustguard", "Spirited Bloodlust Guard",             0x060074DE, "Gear"),
            new("compass",                "Compass",                              0x06006AA7, "Gear"),
            new("goggles",                "Goggles",                              0x06006AAC, "Gear"),
            new("pocketwatch",            "Pocket Watch",                         0x06006AA0, "Gear"),
            new("puzzlebox",              "Puzzle Box",                           0x06006AE9, "Gear"),
            new("top",                    "Top",                                  0x06006AF5, "Gear"),
            new("mechanicalscarab",       "Mechanical Scarab",                    0x06006B13, "Gear"),
            new("purifiedcrimsonscarab",  "Purified Crimson Scarab",              0x060074EA, "Gear"),
        };

        /// <summary>The Quartermasters' shop, in order (owner 11-15: the vendor layout page - "put it on the vendor"). "bound" = the
        /// Bound Storage Pack. A look not listed is not sold: strongboxes that wear it keep it and a pack already bought still works.
        /// C:\AI\TestRig\make_storage_packs_sql.py reads this list; C:\AI\TestRig\import_storage_layout.py writes it.</summary>
        public static readonly IReadOnlyList<string> VendorOrder = new List<string>
        {
            "bound", "greypack", "ashpack", "whitepack", "redpack", "bluepack", "purplepack", "yellowpack", "greenpack",
            "tealpack", "plainpack", "backpack", "mastersholding", "galvanic", "rynthid", "martinatesingularitytr", "lockedrewardschest", "chestoftheelders", "chestofthesentinels",
            "chestofthedefender", "chest2", "jalehsfinerychest", "icebox", "presentpack", "trashbarrel", "pea", "prismatictaper", "darkscarab", "diamondscarab",
            "manascarab", "platinumscarab", "pyrealscarab", "goldscarab", "silverscarab", "copperscarab", "ironscarab", "tradenote", "knowledgegem", "trophy",
            "journal", "contract", "leverbox", "keytodardanteschest", "keytoyaruldishoard", "plainkey", "goldkey", "prismaticshadowhelm", "prismaticshadowbreastp", "prismaticshadowgirth",
            "prismaticshadowpauldro", "prismaticshadowbracers", "prismaticshadowgauntle", "prismaticshadowtassets", "prismaticshadowgreaves", "prismaticshadowsollere", "prismaticamulicoat", "leggings", "amulicoat", "amulilegs",
            "pathwardenhelm", "pathwardengauntlets", "plainsollerets", "corruptednoblehelm", "corruptednoblecoat", "corruptednoblegauntlet", "corruptednobleleggings", "corruptednoblesolleret", "knorrhelm", "plaguerobe",
            "blackelementalmasterro", "redelementalmasterrobe", "tanrobeofthetundra", "browngeliditerobe", "wintersilvergeliditero", "blackgeliditerobe", "darkgreengeliditerobe", "botchedgeliditerobe", "aquabluerobeofthetundr", "pizzacloak",
            "pants", "pajamas", "aquablueshirt", "aquabluepants", "bluepurpletunic", "bluepurplepants", "browntunic", "brownpants", "deepgreentunic", "deepgreenpants",
            "greyshirt", "greypants", "redtunic", "maroonpants", "sword", "axe", "club", "dagger", "pitfighter", "souldagger",
            "budiaq", "jo", "vilescourge", "oldstaff", "plainkatar", "acidkatar", "katar", "nekode", "cestus", "nekode2",
            "mattekarclaw", "shadowclaw", "soulclaw", "broadsword", "tetsubo", "arrow", "spectralbow", "bow", "soulxbow", "crossbow",
            "atlatl", "sceptre", "bunnychest", "coconut", "orb", "buadren", "bronzekite", "ring", "rosequartzweddingring", "ringoflifemagicprotect",
            "necklace", "tanadagatemedallion", "spiritedapathyguard", "spiritedbloodlustguard", "bracelet", "compass", "goggles", "pocketwatch", "puzzlebox", "top",
            "mechanicalscarab", "purifiedcrimsonscarab", "catalogue", "madtoken", "gembox", "ember",
        };

        public const string General = "General";

        /// <summary>The sort category each look belongs to (owner 11-14: "What they buy is what they get. This can also make it easier for
        /// the auto sort") - the names are /storage sort's own (VaultManager.Sort Classify). A look not listed here is General: it takes
        /// whatever has no box of its own kind. Items the sort calls "Weapons" or "Other" only ever go to General boxes.</summary>
        private static readonly Dictionary<string, string> CategoryByKey = new(StringComparer.OrdinalIgnoreCase)
        {
            ["bow"] = "Bows", ["quiver"] = "Bows", ["arrow"] = "Bows",
            ["crossbow"] = "Crossbows", ["quarrel"] = "Crossbows",
            ["atlatl"] = "Thrown Weapons",
            ["wand"] = "Casters", ["orb"] = "Casters", ["baton"] = "Casters",
            ["sword"] = "Swords", ["axe"] = "Axes", ["mace"] = "Maces", ["spear"] = "Spears", ["dagger"] = "Daggers",
            ["katar"] = "Unarmed", ["broadsword"] = "Two-Handed",
            ["breastplate"] = "Armor", ["helm"] = "Armor", ["gauntlets"] = "Armor", ["sollerets"] = "Armor", ["leggings"] = "Armor",
            ["shield"] = "Shields", ["roundshield"] = "Shields",
            ["ring"] = "Jewelry", ["necklace"] = "Jewelry", ["bracelet"] = "Jewelry", ["amulet"] = "Jewelry",
            ["pants"] = "Clothing",
            ["gemstone"] = "Gems", ["gems"] = "Gems", ["gembox"] = "Gems",
            ["salvage"] = "Salvage", ["catalogue"] = "Salvage",
            ["manastone"] = "Consumables", ["healkit"] = "Consumables", ["potion"] = "Consumables", ["food"] = "Consumables", ["phials"] = "Consumables",
            ["satchel"] = "Components",
            ["key"] = "Keys and Notes", ["tradenote"] = "Keys and Notes",
            // 11-14 picker looks
            ["losthope"] = "Swords", ["ashbane"] = "Swords", ["dolabra"] = "Axes", ["tuskedaxe"] = "Axes",
            ["nailboard"] = "Maces", ["killagurg"] = "Maces", ["pitchfork"] = "Spears", ["pitfighter"] = "Daggers", ["souldagger"] = "Daggers",
            ["jo"] = "Staves", ["vilescourge"] = "Staves", ["oldstaff"] = "Staves",
            ["nekode"] = "Unarmed", ["cestus"] = "Unarmed", ["shadowclaw"] = "Unarmed", ["soulclaw"] = "Unarmed",
            ["tetsubo"] = "Two-Handed", ["greatsword"] = "Two-Handed",
            ["spectralbow"] = "Bows", ["elaribow"] = "Bows", ["panaq"] = "Bows", ["compoundxbow"] = "Crossbows", ["soulxbow"] = "Crossbows",
            ["coconut"] = "Thrown Weapons", ["sceptre"] = "Casters", ["niffispearl"] = "Casters", ["buadren"] = "Casters",
            ["amulilegs"] = "Armor", ["amulicoat"] = "Armor", ["plainsollerets"] = "Armor", ["academycoat"] = "Armor", ["knorrhelm"] = "Armor",
            ["plaguerobe"] = "Armor", ["bronzekite"] = "Shields", ["pajamas"] = "Clothing", ["pizzacloak"] = "Clothing",
            ["contract"] = "Gems", ["madtoken"] = "Gems", ["hieroglyph"] = "Gems", ["knowledgegem"] = "Gems",
            ["ember"] = "Salvage", ["pea"] = "Components",
            ["plainkey"] = "Keys and Notes", ["goldkey"] = "Keys and Notes", ["gatekey"] = "Keys and Notes", ["crest"] = "Keys and Notes",
            // 11-15 vendor layout looks
            ["prismatictaper"] = "Components", ["darkscarab"] = "Components", ["diamondscarab"] = "Components", ["manascarab"] = "Components",
            ["platinumscarab"] = "Components", ["pyrealscarab"] = "Components", ["goldscarab"] = "Components", ["silverscarab"] = "Components",
            ["copperscarab"] = "Components", ["ironscarab"] = "Components", ["prismaticshadowhelm"] = "Armor", ["prismaticshadowbreastp"] = "Armor",
            ["prismaticshadowgirth"] = "Armor", ["prismaticshadowpauldro"] = "Armor", ["prismaticshadowbracers"] = "Armor", ["prismaticshadowgauntle"] = "Armor",
            ["prismaticshadowtassets"] = "Armor", ["prismaticshadowgreaves"] = "Armor", ["prismaticshadowsollere"] = "Armor", ["prismaticamulicoat"] = "Armor",
            ["pathwardenhelm"] = "Armor", ["pathwardengauntlets"] = "Armor", ["corruptednoblehelm"] = "Armor", ["corruptednoblecoat"] = "Armor",
            ["corruptednoblegauntlet"] = "Armor", ["corruptednobleleggings"] = "Armor", ["corruptednoblesolleret"] = "Armor", ["blackelementalmasterro"] = "Clothing",
            ["redelementalmasterrobe"] = "Clothing", ["tanrobeofthetundra"] = "Clothing", ["browngeliditerobe"] = "Clothing", ["wintersilvergeliditero"] = "Clothing",
            ["blackgeliditerobe"] = "Clothing", ["darkgreengeliditerobe"] = "Clothing", ["botchedgeliditerobe"] = "Clothing", ["aquabluerobeofthetundr"] = "Clothing",
            ["aquablueshirt"] = "Clothing", ["aquabluepants"] = "Clothing", ["bluepurpletunic"] = "Clothing", ["bluepurplepants"] = "Clothing",
            ["browntunic"] = "Clothing", ["brownpants"] = "Clothing", ["deepgreentunic"] = "Clothing", ["deepgreenpants"] = "Clothing",
            ["greyshirt"] = "Clothing", ["greypants"] = "Clothing", ["redtunic"] = "Clothing", ["maroonpants"] = "Clothing",
            ["club"] = "Maces", ["budiaq"] = "Spears", ["plainkatar"] = "Unarmed", ["acidkatar"] = "Unarmed",
            ["nekode2"] = "Unarmed", ["mattekarclaw"] = "Unarmed", ["rosequartzweddingring"] = "Jewelry", ["ringoflifemagicprotect"] = "Jewelry",
            ["tanadagatemedallion"] = "Jewelry", ["spiritedapathyguard"] = "Jewelry", ["spiritedbloodlustguard"] = "Jewelry", ["compass"] = "Jewelry",
            ["goggles"] = "Jewelry", ["pocketwatch"] = "Jewelry", ["puzzlebox"] = "Jewelry", ["top"] = "Jewelry",
            ["mechanicalscarab"] = "Jewelry", ["purifiedcrimsonscarab"] = "Jewelry",
        };

        public static string CategoryOf(StoreStyle style) => style != null && CategoryByKey.TryGetValue(style.Key, out var c) ? c : General;

        public static StoreStyle StyleOf(int? picked) => picked is int i && i >= 1 && i <= Styles.Count ? Styles[i - 1] : Styles[0];

        /// <summary>The category of a strongbox: its look's (a strongbox with no look - a free first one - is General).</summary>
        public static string CategoryOf(VaultPage page) => CategoryOf(StyleOf(page.GetProperty(PropertyInt.VaultPageStyle)));

        public static StoreStyle FindStyle(string key) =>
            Styles.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase) || s.Name.Equals(key, StringComparison.OrdinalIgnoreCase));

        /// <summary>The icon a strongbox wears: its look (bought with its Storage Pack), else the plain Storage Chest. (A look from the
        /// box's name was dropped 11-14: the look is what the player bought - "What they buy is what they get".)</summary>
        public static uint StyleIcon(int? picked, string label) => StyleOf(picked).Icon;

        public static uint StyleIcon(VaultPage page) =>
            StyleIcon(page.GetProperty(PropertyInt.VaultPageStyle), page.GetProperty(PropertyString.VaultPageLabel));

        /// <summary>/storage style 3 quiver | b1 gold | 3 auto. The strongbox is made if it does not exist yet (as /storage name).</summary>
        public static void StylePage(Player player, PageKind kind, int number, string key)
        {
            if (!CanUseVault(player, out var why))
            {
                Say(player, why);
                return;
            }
            if (CabinetHoldsBoxes(player.Account.AccountId, out var holder))
            {
                Say(player, $"Your strongboxes are in {holder}. Close it first.");
                return;
            }
            var max = kind == PageKind.Account ? ServerConfig.vault_max_pages.Value : ServerConfig.vault_max_attuned_pages.Value;
            if (number < 1 || number > max)
            {
                Say(player, kind == PageKind.Account ? $"You have strongboxes 1 to {max}." : $"You have Bound Strongboxes 1 to {max}.");
                return;
            }
            var auto = key.Equals("auto", StringComparison.OrdinalIgnoreCase);
            var style = auto ? null : FindStyle(key);
            if (!auto && style == null)
            {
                Say(player, $"There is no look called '{key}'. Say /storage style to see them.");
                return;
            }
            var accountId = player.Account.AccountId;
            LookupPage(player, kind, number, (pageId, biota) =>
            {
                if (player.Session == null)
                    return;
                var page = ResolvePage(player, kind, accountId, number, pageId, biota);
                if (page == null)
                    return;
                if (auto)
                    page.RemoveProperty(PropertyInt.VaultPageStyle);
                else
                    page.SetProperty(PropertyInt.VaultPageStyle, Styles.ToList().IndexOf(style) + 1);
                page.IconId = StyleIcon(page);   // an open strongbox shows it the next time it is opened
                page.SaveBiotaToDatabase();
                lock (Sync)
                    if (!IsOpenPageLocked(page))
                        ClosedAt[page.Biota.Id] = Time.GetUnixTime();   // a page loaded only for this leaves memory like a closed one
                var shown = auto ? "the plain Storage Chest (General)" : $"a {style.Name} ({CategoryOf(style)})";
                Say(player, $"{PageName(page)} now looks like {shown}. Open the Ledger again to see it.");
            });
        }

        /// <summary>/storage style with nothing after it: the looks there are.</summary>
        public static void ListStyles(Player player)
        {
            // one line per group - one line of all of them is too long for chat
            foreach (var group in Styles.GroupBy(s => s.Group))
                Say(player, $"{group.Key}: " + string.Join(", ", group.Select(s => s.Key)) + ".");
            Say(player, "Admin: /storage style <box> <look> (Bound: b1) gives a strongbox a look and its sort category; /storage style <box> auto = the plain chest (General).");
        }
    }
}
