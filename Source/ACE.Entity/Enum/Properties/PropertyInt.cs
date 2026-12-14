using System;
using System.Globalization;

namespace ACE.Entity.Enum.Properties
{
    public enum PropertyInt : ushort
    {
        // No properties are sent to the client unless they featured an attribute.
        // SendOnLogin gets sent to players in the PlayerDescription event
        // AssessmentProperty gets sent in successful appraisal

        Undef = 0,
        ItemType = 1,
        [AssessmentProperty]
        CreatureType = 2,
        PaletteTemplate = 3,
        ClothingPriority = 4,
        [AssessmentProperty]
        [SendOnLogin]
        EncumbranceVal = 5, // ENCUMB_VAL_INT,
        ItemsCapacity = 6,
        [SendOnLogin]
        ContainersCapacity = 7,
        Mass = 8,
        ValidLocations = 9, // LOCATIONS_INT,
        CurrentWieldedLocation = 10,
        MaxStackSize = 11,
        StackSize = 12,
        StackUnitEncumbrance = 13,
        StackUnitMass = 14,
        StackUnitValue = 15,
        ItemUseable = 16,
        [AssessmentProperty]
        RareId = 17,
        UiEffects = 18,
        [AssessmentProperty]
        Value = 19,
        [SendOnLogin]
        [Ephemeral]
        CoinValue = 20,
        TotalExperience = 21,
        AvailableCharacter = 22,
        TotalSkillCredits = 23,
        [SendOnLogin]
        AvailableSkillCredits = 24,
        [SendOnLogin]
        [AssessmentProperty]
        Level = 25,
        AccountRequirements = 26,
        ArmorType = 27,
        [AssessmentProperty]
        ArmorLevel = 28,
        AllegianceCpPool = 29,
        [SendOnLogin]
        [AssessmentProperty]
        AllegianceRank = 30,
        ChannelsAllowed = 31,
        ChannelsActive = 32,
        [AssessmentProperty]
        Bonded = 33,
        MonarchsRank = 34,
        [AssessmentProperty]
        AllegianceFollowers = 35,
        [AssessmentProperty]
        ResistMagic = 36,
        ResistItemAppraisal = 37,
        [AssessmentProperty]
        ResistLockpick = 38,
        DeprecatedResistRepair = 39,
        [SendOnLogin]
        CombatMode = 40,
        CurrentAttackHeight = 41,
        CombatCollisions = 42,
        [SendOnLogin]
        [AssessmentProperty]
        NumDeaths = 43,
        Damage = 44,
        [AssessmentProperty]
        DamageType = 45,
        DefaultCombatStyle = 46,
        [SendOnLogin]
        [AssessmentProperty]
        AttackType = 47,
        WeaponSkill = 48,
        WeaponTime = 49,
        AmmoType = 50,
        CombatUse = 51,
        ParentLocation = 52,
        /// <summary>
        /// TODO: Migrate inventory order away from this and instead use the new InventoryOrder property
        /// TODO: PlacementPosition is used (very sparingly) in cache.bin, so it has (or had) a meaning at one point before we hijacked it
        /// TODO: and used it for our own inventory order
        /// </summary>
        PlacementPosition = 53,
        WeaponEncumbrance = 54,
        WeaponMass = 55,
        ShieldValue = 56,
        ShieldEncumbrance = 57,
        MissileInventoryLocation = 58,
        FullDamageType = 59,
        WeaponRange = 60,
        AttackersSkill = 61,
        DefendersSkill = 62,
        AttackersSkillValue = 63,
        AttackersClass = 64,
        Placement = 65,
        CheckpointStatus = 66,
        Tolerance = 67,
        TargetingTactic = 68,
        CombatTactic = 69,
        HomesickTargetingTactic = 70,
        NumFollowFailures = 71,
        FriendType = 72,
        FoeType = 73,
        MerchandiseItemTypes = 74,
        MerchandiseMinValue = 75,
        MerchandiseMaxValue = 76,
        NumItemsSold = 77,
        NumItemsBought = 78,
        MoneyIncome = 79,
        MoneyOutflow = 80,
        [Ephemeral]
        MaxGeneratedObjects = 81,
        [Ephemeral]
        InitGeneratedObjects = 82,
        ActivationResponse = 83,
        OriginalValue = 84,
        NumMoveFailures = 85,
        [AssessmentProperty]
        MinLevel = 86,
        [AssessmentProperty]
        MaxLevel = 87,
        LockpickMod = 88,
        [AssessmentProperty]
        BoosterEnum = 89,
        [AssessmentProperty]
        BoostValue = 90,
        [AssessmentProperty]
        MaxStructure = 91,
        [AssessmentProperty]
        Structure = 92,
        PhysicsState = 93,
        TargetType = 94,
        RadarBlipColor = 95,
        EncumbranceCapacity = 96,
        LoginTimestamp = 97,
        [SendOnLogin]
        [AssessmentProperty]
        CreationTimestamp = 98,
        PkLevelModifier = 99,
        GeneratorType = 100,
        AiAllowedCombatStyle = 101,
        LogoffTimestamp = 102,
        GeneratorDestructionType = 103,
        ActivationCreateClass = 104,
        [AssessmentProperty]
        ItemWorkmanship = 105,
        [AssessmentProperty]
        ItemSpellcraft = 106,
        [AssessmentProperty]
        ItemCurMana = 107,
        [AssessmentProperty]
        ItemMaxMana = 108,
        [AssessmentProperty]
        ItemDifficulty = 109,
        [AssessmentProperty]
        ItemAllegianceRankLimit = 110,
        [AssessmentProperty]
        PortalBitmask = 111,
        AdvocateLevel = 112,
        [SendOnLogin]
        [AssessmentProperty]
        Gender = 113,
        [AssessmentProperty]
        Attuned = 114,
        [AssessmentProperty]
        ItemSkillLevelLimit = 115,
        GateLogic = 116,
        [AssessmentProperty]
        ItemManaCost = 117,
        Logoff = 118,
        Active = 119,
        AttackHeight = 120,
        NumAttackFailures = 121,
        AiCpThreshold = 122,
        AiAdvancementStrategy = 123,
        Version = 124,
        [SendOnLogin]
        [AssessmentProperty]
        Age = 125,
        VendorHappyMean = 126,
        VendorHappyVariance = 127,
        CloakStatus = 128,
        [SendOnLogin]
        VitaeCpPool = 129,
        NumServicesSold = 130,
        [AssessmentProperty]
        MaterialType = 131,
        [SendOnLogin]
        NumAllegianceBreaks = 132,
        [Ephemeral]
        ShowableOnRadar = 133,
        [SendOnLogin]
        [AssessmentProperty]
        PlayerKillerStatus = 134,
        VendorHappyMaxItems = 135,
        ScorePageNum = 136,
        ScoreConfigNum = 137,
        ScoreNumScores = 138,
        [SendOnLogin]
        DeathLevel = 139,
        AiOptions = 140,
        OpenToEveryone = 141,
        GeneratorTimeType = 142,
        GeneratorStartTime = 143,
        GeneratorEndTime = 144,
        GeneratorEndDestructionType = 145,
        XpOverride = 146,
        NumCrashAndTurns = 147,
        ComponentWarningThreshold = 148,
        HouseStatus = 149,
        HookPlacement = 150,
        HookType = 151,
        HookItemType = 152,
        AiPpThreshold = 153,
        GeneratorVersion = 154,
        HouseType = 155,
        PickupEmoteOffset = 156,
        WeenieIteration = 157,
        [AssessmentProperty]
        WieldRequirements = 158,
        [AssessmentProperty]
        WieldSkillType = 159,
        [AssessmentProperty]
        WieldDifficulty = 160,
        HouseMaxHooksUsable = 161,
        [Ephemeral]
        HouseCurrentHooksUsable = 162,
        AllegianceMinLevel = 163,
        AllegianceMaxLevel = 164,
        HouseRelinkHookCount = 165,
        [AssessmentProperty]
        SlayerCreatureType = 166,
        ConfirmationInProgress = 167,
        ConfirmationTypeInProgress = 168,
        TsysMutationData = 169,
        [AssessmentProperty]
        NumItemsInMaterial = 170,
        [AssessmentProperty]
        NumTimesTinkered = 171,
        [AssessmentProperty]
        AppraisalLongDescDecoration = 172,
        [AssessmentProperty]
        AppraisalLockpickSuccessPercent = 173,
        [AssessmentProperty]
        [Ephemeral]
        AppraisalPages = 174,
        [AssessmentProperty]
        [Ephemeral]
        AppraisalMaxPages = 175,
        [AssessmentProperty]
        AppraisalItemSkill = 176,
        [AssessmentProperty]
        GemCount = 177,
        [AssessmentProperty]
        GemType = 178,
        [AssessmentProperty]
        ImbuedEffect = 179,
        AttackersRawSkillValue = 180,
        [SendOnLogin]
        [AssessmentProperty]
        ChessRank = 181,
        ChessTotalGames = 182,
        ChessGamesWon = 183,
        ChessGamesLost = 184,
        TypeOfAlteration = 185,
        SkillToBeAltered = 186,
        SkillAlterationCount = 187,
        [SendOnLogin]
        [AssessmentProperty]
        HeritageGroup = 188,
        TransferFromAttribute = 189,
        TransferToAttribute = 190,
        AttributeTransferCount = 191,
        [SendOnLogin]
        [AssessmentProperty]
        FakeFishingSkill = 192,
        [AssessmentProperty]
        NumKeys = 193,
        DeathTimestamp = 194,
        PkTimestamp = 195,
        VictimTimestamp = 196,
        HookGroup = 197,
        AllegianceSwearTimestamp = 198,
        [SendOnLogin]
        HousePurchaseTimestamp = 199,
        RedirectableEquippedArmorCount = 200,
        MeleeDefenseImbuedEffectTypeCache = 201,
        MissileDefenseImbuedEffectTypeCache = 202,
        MagicDefenseImbuedEffectTypeCache = 203,
        [AssessmentProperty]
        ElementalDamageBonus = 204,
        ImbueAttempts = 205,
        ImbueSuccesses = 206,
        CreatureKills = 207,
        PlayerKillsPk = 208,
        PlayerKillsPkl = 209,
        RaresTierOne = 210,
        RaresTierTwo = 211,
        RaresTierThree = 212,
        RaresTierFour = 213,
        RaresTierFive = 214,
        AugmentationStat = 215,
        AugmentationFamilyStat = 216,
        AugmentationInnateFamily = 217,
        [SendOnLogin]
        AugmentationInnateStrength = 218,
        [SendOnLogin]
        AugmentationInnateEndurance = 219,
        [SendOnLogin]
        AugmentationInnateCoordination = 220,
        [SendOnLogin]
        AugmentationInnateQuickness = 221,
        [SendOnLogin]
        AugmentationInnateFocus = 222,
        [SendOnLogin]
        AugmentationInnateSelf = 223,
        [SendOnLogin]
        AugmentationSpecializeSalvaging = 224,
        [SendOnLogin]
        AugmentationSpecializeItemTinkering = 225,
        [SendOnLogin]
        AugmentationSpecializeArmorTinkering = 226,
        [SendOnLogin]
        AugmentationSpecializeMagicItemTinkering = 227,
        [SendOnLogin]
        AugmentationSpecializeWeaponTinkering = 228,
        [SendOnLogin]
        AugmentationExtraPackSlot = 229,
        [SendOnLogin]
        AugmentationIncreasedCarryingCapacity = 230,
        [SendOnLogin]
        AugmentationLessDeathItemLoss = 231,
        [SendOnLogin]
        AugmentationSpellsRemainPastDeath = 232,
        [SendOnLogin]
        AugmentationCriticalDefense = 233,
        [SendOnLogin]
        AugmentationBonusXp = 234,
        [SendOnLogin]
        AugmentationBonusSalvage = 235,
        [SendOnLogin]
        AugmentationBonusImbueChance = 236,
        [SendOnLogin]
        AugmentationFasterRegen = 237,
        [SendOnLogin]
        AugmentationIncreasedSpellDuration = 238,
        AugmentationResistanceFamily = 239,
        [SendOnLogin]
        AugmentationResistanceSlash = 240,
        [SendOnLogin]
        AugmentationResistancePierce = 241,
        [SendOnLogin]
        AugmentationResistanceBlunt = 242,
        [SendOnLogin]
        AugmentationResistanceAcid = 243,
        [SendOnLogin]
        AugmentationResistanceFire = 244,
        [SendOnLogin]
        AugmentationResistanceFrost = 245,
        [SendOnLogin]
        AugmentationResistanceLightning = 246,
        RaresTierOneLogin = 247,
        RaresTierTwoLogin = 248,
        RaresTierThreeLogin = 249,
        RaresTierFourLogin = 250,
        RaresTierFiveLogin = 251,
        RaresLoginTimestamp = 252,
        RaresTierSix = 253,
        RaresTierSeven = 254,
        RaresTierSixLogin = 255,
        RaresTierSevenLogin = 256,
        [AssessmentProperty]
        ItemAttributeLimit = 257,
        [AssessmentProperty]
        ItemAttributeLevelLimit = 258,
        [AssessmentProperty]
        ItemAttribute2ndLimit = 259,
        [AssessmentProperty]
        ItemAttribute2ndLevelLimit = 260,
        [AssessmentProperty]
        CharacterTitleId = 261,
        [AssessmentProperty]
        NumCharacterTitles = 262,
        [AssessmentProperty]
        ResistanceModifierType = 263,
        FreeTinkersBitfield = 264,
        [AssessmentProperty]
        EquipmentSetId = 265,
        PetClass = 266,
        [AssessmentProperty]
        Lifespan = 267,
        [AssessmentProperty]
        [Ephemeral]
        RemainingLifespan = 268,
        UseCreateQuantity = 269,
        [AssessmentProperty]
        WieldRequirements2 = 270,
        [AssessmentProperty]
        WieldSkillType2 = 271,
        [AssessmentProperty]
        WieldDifficulty2 = 272,
        [AssessmentProperty]
        WieldRequirements3 = 273,
        [AssessmentProperty]
        WieldSkillType3 = 274,
        [AssessmentProperty]
        WieldDifficulty3 = 275,
        [AssessmentProperty]
        WieldRequirements4 = 276,
        [AssessmentProperty]
        WieldSkillType4 = 277,
        [AssessmentProperty]
        WieldDifficulty4 = 278,
        [AssessmentProperty]
        Unique = 279,
        [AssessmentProperty]
        SharedCooldown = 280,
        [SendOnLogin]
        [AssessmentProperty]
        Faction1Bits = 281,
        Faction2Bits = 282,
        Faction3Bits = 283,
        Hatred1Bits = 284,
        Hatred2Bits = 285,
        Hatred3Bits = 286,
        [SendOnLogin]
        [AssessmentProperty]
        SocietyRankCelhan = 287,
        [SendOnLogin]
        [AssessmentProperty]
        SocietyRankEldweb = 288,
        [SendOnLogin]
        [AssessmentProperty]
        SocietyRankRadblo = 289,
        HearLocalSignals = 290,
        HearLocalSignalsRadius = 291,
        [AssessmentProperty]
        Cleaving = 292,
        AugmentationSpecializeGearcraft = 293,
        [SendOnLogin]
        AugmentationInfusedCreatureMagic = 294,
        [SendOnLogin]
        AugmentationInfusedItemMagic = 295,
        [SendOnLogin]
        AugmentationInfusedLifeMagic = 296,
        [SendOnLogin]
        AugmentationInfusedWarMagic = 297,
        [SendOnLogin]
        AugmentationCriticalExpertise = 298,
        [SendOnLogin]
        AugmentationCriticalPower = 299,
        [SendOnLogin]
        AugmentationSkilledMelee = 300,
        [SendOnLogin]
        AugmentationSkilledMissile = 301,
        [SendOnLogin]
        AugmentationSkilledMagic = 302,
        [AssessmentProperty]
        ImbuedEffect2 = 303,
        [AssessmentProperty]
        ImbuedEffect3 = 304,
        [AssessmentProperty]
        ImbuedEffect4 = 305,
        [AssessmentProperty]
        ImbuedEffect5 = 306,
        [SendOnLogin]
        [AssessmentProperty]
        DamageRating = 307,
        [SendOnLogin]
        [AssessmentProperty]
        DamageResistRating = 308,
        [SendOnLogin]
        AugmentationDamageBonus = 309,
        [SendOnLogin]
        AugmentationDamageReduction = 310,
        ImbueStackingBits = 311,
        [SendOnLogin]
        HealOverTime = 312,
        [SendOnLogin]
        [AssessmentProperty]
        CritRating = 313,
        [SendOnLogin]
        [AssessmentProperty]
        CritDamageRating = 314,
        [SendOnLogin]
        [AssessmentProperty]
        CritResistRating = 315,
        [SendOnLogin]
        [AssessmentProperty]
        CritDamageResistRating = 316,
        [SendOnLogin]
        HealingResistRating = 317,
        [SendOnLogin]
        DamageOverTime = 318,
        [AssessmentProperty]
        ItemMaxLevel = 319,
        [AssessmentProperty]
        ItemXpStyle = 320,
        EquipmentSetExtra = 321,
        [SendOnLogin]
        AetheriaBitfield = 322,
        [SendOnLogin]
        [AssessmentProperty]
        HealingBoostRating = 323,
        [AssessmentProperty]
        HeritageSpecificArmor = 324,
        AlternateRacialSkills = 325,
        [SendOnLogin]
        AugmentationJackOfAllTrades = 326,
        AugmentationResistanceNether = 327,
        [SendOnLogin]
        AugmentationInfusedVoidMagic = 328,
        [SendOnLogin]
        WeaknessRating = 329,
        [SendOnLogin]
        NetherOverTime = 330,
        [SendOnLogin]
        NetherResistRating = 331,
        LuminanceAward = 332,
        [SendOnLogin]
        LumAugDamageRating = 333,
        [SendOnLogin]
        LumAugDamageReductionRating = 334,
        [SendOnLogin]
        LumAugCritDamageRating = 335,
        [SendOnLogin]
        LumAugCritReductionRating = 336,
        [SendOnLogin]
        LumAugSurgeEffectRating = 337,
        [SendOnLogin]
        LumAugSurgeChanceRating = 338,
        [SendOnLogin]
        LumAugItemManaUsage = 339,
        [SendOnLogin]
        LumAugItemManaGain = 340,
        [SendOnLogin]
        LumAugVitality = 341,
        [SendOnLogin]
        LumAugHealingRating = 342,
        [SendOnLogin]
        LumAugSkilledCraft = 343,
        [SendOnLogin]
        LumAugSkilledSpec = 344,
        LumAugNoDestroyCraft = 345,
        RestrictInteraction = 346,
        [SendOnLogin]
        OlthoiLootTimestamp = 347,
        OlthoiLootStep = 348,
        UseCreatesContractId = 349,
        [SendOnLogin]
        [AssessmentProperty]
        DotResistRating = 350,
        [SendOnLogin]
        [AssessmentProperty]
        LifeResistRating = 351,
        [AssessmentProperty]
        CloakWeaveProc = 352,
        [AssessmentProperty]
        WeaponType = 353,
        [SendOnLogin]
        MeleeMastery = 354,
        [SendOnLogin]
        RangedMastery = 355,
        SneakAttackRating = 356,
        RecklessnessRating = 357,
        DeceptionRating = 358,
        CombatPetRange = 359,
        [SendOnLogin]
        WeaponAuraDamage = 360,
        [SendOnLogin]
        WeaponAuraSpeed = 361,
        [SendOnLogin]
        SummoningMastery = 362,
        HeartbeatLifespan = 363,
        UseLevelRequirement = 364,
        [SendOnLogin]
        LumAugAllSkills = 365,
        [AssessmentProperty]
        UseRequiresSkill = 366,
        [AssessmentProperty]
        UseRequiresSkillLevel = 367,
        [AssessmentProperty]
        UseRequiresSkillSpec = 368,
        [AssessmentProperty]
        UseRequiresLevel = 369,
        [SendOnLogin]
        [AssessmentProperty]
        GearDamage = 370,
        [SendOnLogin]
        [AssessmentProperty]
        GearDamageResist = 371,
        [SendOnLogin]
        [AssessmentProperty]
        GearCrit = 372,
        [SendOnLogin]
        [AssessmentProperty]
        GearCritResist = 373,
        [SendOnLogin]
        [AssessmentProperty]
        GearCritDamage = 374,
        [SendOnLogin]
        [AssessmentProperty]
        GearCritDamageResist = 375,
        [SendOnLogin]
        [AssessmentProperty]
        GearHealingBoost = 376,
        [SendOnLogin]
        [AssessmentProperty]
        GearNetherResist = 377,
        [SendOnLogin]
        [AssessmentProperty]
        GearLifeResist = 378,
        [SendOnLogin]
        [AssessmentProperty]
        GearMaxHealth = 379,
        Unknown380 = 380,
        [SendOnLogin]
        [AssessmentProperty]
        PKDamageRating = 381,
        [SendOnLogin]
        [AssessmentProperty]
        PKDamageResistRating = 382,
        [SendOnLogin]
        [AssessmentProperty]
        GearPKDamageRating = 383,
        [SendOnLogin]
        [AssessmentProperty]
        GearPKDamageResistRating = 384,
        Unknown385 = 385,
        /// <summary>
        /// Overpower chance % for endgame creatures.
        /// </summary>
        [SendOnLogin]
        [AssessmentProperty]
        Overpower = 386,
        [SendOnLogin]
        [AssessmentProperty]
        OverpowerResist = 387,
        // Client does not display accurately
        [SendOnLogin]
        [AssessmentProperty]
        GearOverpower = 388,
        // Client does not display accurately
        [SendOnLogin]
        [AssessmentProperty]
        GearOverpowerResist = 389,
        // Number of times a character has enlightened
        [SendOnLogin]
        [AssessmentProperty]
        Enlightenment = 390,

        /* Custom Properties */
        PCAPRecordedAutonomousMovement = 8007,
        PCAPRecordedMaxVelocityEstimated = 8030,
        PCAPRecordedPlacement = 8041,
        PCAPRecordedAppraisalPages = 8042,
        PCAPRecordedAppraisalMaxPages = 8043,

        // TotalLogins                           = 9001,
        // DeletionTimestamp                     = 9002,
        // CharacterOptions1                     = 9003,
        // CharacterOptions2                     = 9004,
        // LootTier                              = 9005,
        // GeneratorProbability                  = 9006,
        // WeenieType                            = 9007
        CurrentLoyaltyAtLastLogoff = 9008,
        CurrentLeadershipAtLastLogoff = 9009,
        AllegianceOfficerRank = 9010,
        HouseRentTimestamp = 9011,
        Hairstyle = 9012,
        [Ephemeral]
        VisualClothingPriority = 9013,
        SquelchGlobal = 9014,
        InventoryOrder = 9015,

        BankAccountNumber                       = 9016,
        LumAugmentMeleeRange                    = 9017,
        LumAugmentPowerBarSpeed                 = 9018,
        PortalReqType                           = 9019,
        PortalReqValue                          = 9020,
        PortalReqMaxValue                       = 9021,
        PortalReqType2                          = 9022,
        PortalReqValue2                         = 9023,
        PortalReqMaxValue2                      = 9024,
        EnrageFogColor                          = 9025,
        EnrageSound                             = 9026,
        EnrageVisualEffect                      = 9027,
        [AssessmentProperty]
        SplitArrowCount                         = 9031,

        // Monster Capture System - POC
        CaptureCreatureType                     = 9032,
        CapturedCreatureWCID                    = 9033,
        CapturedPaletteTemplate                 = 9034,
        VisualOverridePaletteTemplate           = 9035,
        CrystalTier                             = 9036, // 1=Flawed, 2=Pristine, 3=Perfect
        CapturedCreatureType                    = 9037, // Species of captured creature
        
        // Shiny Mobs System
        CreatureVariant                         = 9038, // Shiny variant on live creature
        CapturedCreatureVariant                 = 9039, // Shiny status copied to essence

        [SendOnLogin]
        [AssessmentProperty]
        PrestigeLevel = 9043, // distinct from FailedShinyCaptureWCID (9041)

        /// <summary>Server-only: lifetime times this character was sent to jail (admin /jail or failed focus check).</summary>
        TimesJailed = 9044,
        /// <summary>Server-only: times this character passed a focus/UCM check (world or admin-initiated).</summary>
        TimesUcmCheckPassed = 9045,

        // Portal
        PortalUseCount                          = 9040, // Number of times a portal may be used before destroying itself

        // Resonance Lens System (Second-Chance Shiny Capture)
        /// <summary>
        /// The WCID of the creature that the player failed to capture with a shiny variant.
        /// Used to validate Resonance Lens second-chance attempts.
        /// </summary>
        [Ephemeral]
        FailedShinyCaptureWCID                  = 9041,

        /// <summary>
        /// The Guid.Full of the specific creature instance the player failed to capture.
        /// Stored as int but represents a uint. Used to ensure Resonance Lens can only
        /// target the exact creature that escaped.
        /// </summary>
        [Ephemeral]
        FailedShinyCaptureGuid                  = 9042,

        /// <summary>
        /// Custom targeting behavior flags (<see cref="ACE.Entity.Enum.CustomTargetingBehavior"/>).
        /// </summary>
        TargetingFlags                          = 9046,
        /// <summary>
        /// Bitmask of magic schools this creature suppresses for nearby players (see SpellSuppressionSchools).
        /// </summary>
        SpellSuppressionSchools                 = 9047,

        /// <summary>Pet bond level stored on combat pet summoning essence (server/custom).</summary>
        [AssessmentProperty]
        PetBondLevel                            = 9053,
        /// <summary>DamageType copied from capture source for combat pet appearance/rules.</summary>
        CapturedSourceDamageType                = 9054,
        /// <summary>
        /// Minimum <see cref="PropertyInt64.LumAugSummonCount"/> (9018) required to use this combat pet essence.
        /// Set on tier 250/300 devices; unset or 0 skips the check (e.g. stock 200-tier essences).
        /// </summary>
        PetDeviceMinLumAugSummonCount           = 9055,

        /// <summary>Stored potency levels bought with Essence Residue on this combat essence (server/custom).</summary>
        [AssessmentProperty]
        PetPotencyStored                        = 9056,

        /// <summary>Daily breeding charges remaining on Stud pet device (default 10).</summary>
        [AssessmentProperty]
        PetMaleBreedingCharges                         = 9057,

        /// <summary>Bonus health vitality rating on combat pet device (server/custom).</summary>
        [AssessmentProperty]
        Vitality                                = 9058,

        // Legacy ids 9057 / 9058 - checked 2026-09-21, no remap migration needed:
        //  * EssenceSalvageYield was 9057 on master but is set on no world weenie (0 weenie_properties_int
        //    rows), so nothing moves to 9076. Every shard row at 9057 is a pet device holding 8-10, which is
        //    PetMaleBreedingCharges: remapping 9057 -> 9076 would wipe breeding charges.
        //  * PetMutationCount sat at 9058 only in branch builds ef2fbdc66..f4ec7c96b; master never used
        //    9058. Rows left there are dev-shard data, read only as the last-resort Vitality fallback after
        //    PetMutVitalityCount / PetMutVitality (present on every such device), and PetMutationCount
        //    itself is read only by [PetTrace]. A production shard cannot hold either.

        /// <summary>
        /// Optional per-creature override for Essence Resonator salvage yield.
        /// Set this on a creature weenie to make salvaging essences from that creature
        /// award a fixed amount of Savage Echo (before shiny multiplier) instead of the
        /// default formula. 0 or absent = use formula.
        /// </summary>
        EssenceSalvageYield                     = 9076, // was 9057, which collided with PetMaleBreedingCharges

        /// <summary>Number of genetic mutations this combat pet has accumulated via breeding (server/custom).</summary>
        [AssessmentProperty]
        PetMutationCount                        = 9075, // was 9058, which collided with Vitality

        PetMutDamageRating                      = 9068, // was 9060, which collided with WeaponAugScaleQuality
        PetMutDamageResistRating                = 9069, // was 9061, which collided with WeaponAugScaleTier
        PetMutCritRating                        = 9062,
        PetMutCritDamageRating                  = 9063,
        PetMutCritResistRating                  = 9064,
        PetMutCritDamageResistRating            = 9065,
        PetMutVitality                          = 9066,
        PetMutPotency                           = 9067,

        // Sent on identify like PetMutationCount, PetMaleBreedingCharges and PetMaturityKills beside them:
        // the total alone cannot say WHICH lines a pet mutated, and a plugin should not have to scrape the
        // appraisal text for the breakdown.
        [AssessmentProperty]
        PetMutDamageCount                       = 9070,
        [AssessmentProperty]
        PetMutDamageResistCount                 = 9071,
        [AssessmentProperty]
        PetMutCritCount                         = 9072,
        [AssessmentProperty]
        PetMutVitalityCount                     = 9073,
        [AssessmentProperty]
        PetMutPotencyCount                      = 9074,

        /// <summary>Kills credited toward a bred pet's maturity (server/custom). Present only on essences born from a breed.</summary>
        [AssessmentProperty]
        PetMaturityKills                        = 9077,

        /// <summary>Which stat was mutated on this pet's most recent breed (server/custom). 1=DamageRating, 2=DamageResistRating, 3=CritRating, 4=Vitality, 5=Potency.</summary>
        [AssessmentProperty]
        PetLastMutatedStat                      = 9078,

        /// <summary>
        /// On a PLAYER: how many committed breeds this character has taken part in, counted for both
        /// owners at the moment the breed goes through (admin-forced breeds are not counted). It lives on
        /// the character, so it survives the pets themselves being traded away or destroyed, and the
        /// "Litters bred" leaderboard sums it across an account's characters (server/custom).
        /// </summary>
        PetLittersBred                          = 9079,

        // -- Weapon aug-scaling (T11 weapon relevance; server/custom) ----------------
        /// <summary>On a T11+ weapon: the quality percentile roll (0-1000). The server-wide
        /// weaponscaling_data config maps quality -> the k coefficient at swing time, so config
        /// edits re-price every stamped weapon live. Absent = the weapon has no scaling term.</summary>
        // [AssessmentProperty] (owner 2026-09-29): sent in appraisal so VTank loot rules can test it numerically
        [AssessmentProperty]
        WeaponAugScaleQuality                   = 9060,
        /// <summary>On a T11+ weapon: the loot tier it was stamped at. Selects the tier row
        /// (scaling cap / min-wield augs) in the weaponscaling_data config.</summary>
        // [AssessmentProperty] (owner 2026-09-29): sent in appraisal so VTank loot rules can test it numerically
        [AssessmentProperty]
        WeaponAugScaleTier                      = 9061,

        /// <summary>
        /// The best completion time (in seconds) for the jailbreak escape time trial.
        /// </summary>
        [SendOnLogin]
        [AssessmentProperty]
        JailbreakBestTime                       = 55000,

        /// <summary>
        /// The absolute Unix timestamp (in seconds since epoch) when the item expires.
        /// </summary>
        ItemExpirationTimestamp                 = 50060,

        // -- ILT Ability Charm System (50000-50099) ---------------------------------
        /// <summary>On an IsAbilityCharm item: integer key into CharmAbilityRegistry (1-50).</summary>
        CharmGrantsAbility = 50000,

        /// <summary>On a charm item: the tier/level of the charm (1, 2, 3).</summary>
        CharmLevel = 50005,

        /// <summary>On a charm item: the maximum tier available for this ability (e.g. 3 for a 3-tier charm).</summary>
        CharmMaxLevel = 50006,

        /// <summary>On a player: the level of the currently active charm.</summary>
        ActiveCharmLevel = 50016,

        /// <summary>On a Charm Infusion Gem (owner 2026-10-24): the Prestige Coins ONE gem puts into a levelled charm when
        /// it is used on it. 51210, free in EVERY Property enum.</summary>
        CharmInfusionCoins = 51210,

        // -- ILT Player UI Preferences (50101+) --------------------------------------
        /// <summary>
        /// Player's damage number display mode.
        /// 0 = Default (vanilla, no formatting)
        /// 1 = Commas (1,247)
        /// 2 = Short (1.2K / 2.2M / 1.5B / 3.2T / 1Q)
        /// </summary>
        DamageNumberFormat = 50101,

        /// <summary>
        /// Player's DoT spell lines (/ilt dotlines, 2026-11-02): seconds between the per-spell void DoT damage lines.
        /// Absent / 0 = off, 1-10 = on at that interval.
        /// </summary>
        DotLineSeconds = 50160,

        /// <summary>
        /// Group ID for the Empowered aura system. A creature with IsEmpowerSource only
        /// empowers nearby creatures with CanBeEmpowered if they share the same EmpowerGroup value.
        /// Example: Pirates = 1, Golems = 2, Gromnies = 3, etc.
        /// </summary>
        EmpowerGroup = 50102,

        /// <summary>
        /// If set on a generator, its total spawn count (InitCreate/MaxCreate) is overridden at
        /// StartGenerator to: VariationScaledSpawnBase + floor((landblock variation - VariationScaledSpawnBaseline)
        /// / VariationScaledSpawnStep), never dropping below the base. Used by Zone Control camp generators.
        /// </summary>
        VariationScaledSpawnBase = 50103,

        /// <summary>
        /// The landblock variation at which a VariationScaledSpawnBase generator spawns exactly its
        /// base count. Defaults to 11 (T11 Tou Tou) when not set.
        /// </summary>
        VariationScaledSpawnBaseline = 50104,

        /// <summary>
        /// Owner 2026-10-03: how many tiers per extra spawn for a VariationScaledSpawnBase generator. Total =
        /// base + floor((variation - baseline) / step), never below base. Unset = 1 (one extra per tier, as before).
        /// The Tou Tou packs use base 4, baseline 10, step 5: T11-14 = 4, T15-19 = 5, T20-24 = 6, T25 = 7.
        /// 50105-50108 are taken on other branches (50109-50110 are defined below).
        /// </summary>
        VariationScaledSpawnStep = 50111,

        /// <summary>TEST HOOK (pairs with PropertyBool.ForceEndgameSystems): the ENDGAME CONTENT variation this
        /// creature should SIMULATE when force-enabled at a non-endgame variation. Drives percent-HP growth and
        /// the v11 combat gates. Unset — or any value below 11 — resolves to v11, i.e. the dummy behaves exactly
        /// like a real Tide mob (see VariationManager.EndgameMinVariation). Never set on real mobs.</summary>
        EndgameForcedVariation = 50105,

        /// <summary>ELEMENTAL WEAKNESS: a bitmask of ACE.Entity.Enum.DamageType flags the monster takes EXTRA damage
        /// from. When an incoming hit's damage type intersects this mask, its post-mitigation resistance mod is
        /// multiplied by the weakness factor (PropertyFloat.ElementalWeaknessFactor, else the
        /// elemental_weakness_default_factor knob). 0/unset = no weakness. Lets us make different mobs weak to
        /// different elements (e.g. Cold=0x8, Fire=0x10, Cold+Fire=0x18, Nether=0x400).</summary>
        ElementalWeaknessMask = 50106,

        /// <summary>OFFENSE DAMAGE TYPE: a bitmask of ACE.Entity.Enum.DamageType flags a monster's natural/melee/missile
        /// attacks should deal, OVERRIDING its body-part/weapon damage type. When set, each hit picks a random flag
        /// from this mask (e.g. Cold 0x8, Fire 0x10, Cold+Fire 0x18 = randomly one per hit). 0/unset = normal weapon/
        /// body-part type. Does NOT change magic-school (War/Void) spells — those come from the mob's spellbook.</summary>
        OutgoingDamageTypeOverride = 50107,

        /// <summary>BOSS GROUP: set on a GENERATOR weenie to join it to a named boss group. All generators
        /// sharing this id (placed on any number of landblocks) keep exactly ONE spawn alive between them:
        /// when it dies, one respawn delay (the profile's Delay) passes, then ONE randomly-chosen generator
        /// of the group (among loaded landblocks) spawns the next one. Coordinated by BossGroupManager.
        /// A boss-group generator should have MaxCreate 1 and boss-only entries — escorts belong on the
        /// boss creature's own generator table, not on the group gen.</summary>
        BossGroupId = 50108,

        /// <summary>Zone Control live stat resolution (2026-08-22): the loot TIER a ZC-lined piece was
        /// stamped at. Picks the ladder row (per-variation Default bands / core anchors) that resolves
        /// its grades. Outside the 50200-50399 cantrip block on purpose - that block is summed on equip.</summary>
        // [AssessmentProperty] (owner 2026-09-29): sent in appraisal so VTank loot rules can test it numerically
        [AssessmentProperty]
        ZcTier = 50109,
        /// <summary>The per-tier ladder version this piece's retail props were last resolved against
        /// (ZoneControlManager.GetLadderVersion). A mismatch on equip re-resolves + re-stamps.</summary>
        ZcResolvedVersion = 50110,

        /// <summary>Portal gates 3-5 (owner 2026-10-02: "bump up to 5 gates"). Same meaning as PortalReqType /
        /// PortalReqValue / PortalReqMaxValue (9019-9021) and the *2 set (9022-9024); every set gate must pass.</summary>
        PortalReqType3 = 50112,
        PortalReqValue3 = 50113,
        PortalReqMaxValue3 = 50114,
        PortalReqType4 = 50115,
        PortalReqValue4 = 50116,
        PortalReqMaxValue4 = 50117,
        PortalReqType5 = 50118,
        PortalReqValue5 = 50119,
        PortalReqMaxValue5 = 50120,
        /// <summary>Server-only (owner 2026-11-19): 1 after the character used a Level Retention Stone. Its next enlightenment
        /// keeps the level (up to enl_keeps_level_up_to) instead of returning it to 1, and removes the mark. Skills still reset.
        /// 50605, free in EVERY Property enum.</summary>
        LevelRetentionPending = 50605,
        /// <summary>School gems past the cap (owner 2026-11-01): the tier an earned school gem dropped in. Its ceiling is
        /// TriuneEarning.GemCeiling(tier). 50651, free in EVERY Property enum.</summary>
        EarnedGemTier = 50651,
        /// <summary>Server-only (owner 2026-11-21): the skill credits a character has from Skill Credit Gems. Enlightenment
        /// adds them back when it rebuilds the skill credit pool, so they are the character's for good.
        /// 50606, free in EVERY Property enum.</summary>
        SkillCreditsFromGems = 50606,

        /// <summary>Gear Essences (2026-10-02): the key a Bag of Locking locked on this item - a ZcModifiers record key
        /// (negative = a weapon card) or a weapon trait's key (-20..-27, never in the record). Other essences skip it.
        /// Server-only - not an assessment property.</summary>
        GearEssenceLockedKey = 51000,
        /// <summary>Gear Essences: on a Bag of Vengeance, the CreatureType of the monster that dropped it -
        /// the Slayer type it gives. Server-only - not an assessment property.</summary>
        GearEssenceHuntCreatureType = 51001,
        /// <summary>Salvage Bags, weapon crafting v2 (owner 2026-11-28): the traits a bag put on this weapon, as
        /// (int)WeaponTraitFlags - the new fillers (Scholar, Fortunate, Chronicler) and the banes (Impoverished, Unlucky,
        /// Feeble, Vulnerable). Never on a drop. Server-only - the appraisal text names them.</summary>
        ZcWeaponTraits = 51002,
        /// <summary>Salvage Bags, weapon crafting v2: the kills a weapon with the Chronicler trait has made while wielded.
        /// Kept when the trait is removed (it only counts again once the trait is back). Server-only.</summary>
        ZcWeaponKills = 51003,

        /// <summary>T11+ RARES (owner 2026-10-08): which rare this item is, as (int)ZoneRareTier - 1 Pristine, 2 Ascendant.
        /// Absent = an ordinary drop. Outside the 50200-50399 cantrip block on purpose - that block is summed on equip.</summary>
        // [AssessmentProperty], like ZcTier: sent in appraisal so a loot rule can test for a rare numerically
        [AssessmentProperty]
        ZcRare = 51100,

        /// <summary>T11+ RARES, Ascendant (owner 2026-10-09): the tier the item DROPPED in, whose wield requirements it carries
        /// instead of its own (higher) tier's - ZoneRare.GateTier. Absent on every other item. Its real tier stays in ZcTier /
        /// WeaponAugScaleTier. Outside the 50200-50399 cantrip block on purpose - that block is summed on equip.</summary>
        // [AssessmentProperty], like ZcTier and ZcRare: sent in appraisal so a loot rule can read the drop tier
        [AssessmentProperty]
        ZcRareGateTier = 51101,

        /// <summary>T11+ RARES, bags on rares (owner 2026-12-11): how many salvage bags have been used on this rare. A rare
        /// takes at most rare_bag_max_uses (default 2), and only the bags that swap properties (GearEssences). Absent = none.</summary>
        // [AssessmentProperty]: sent in appraisal so a loot rule can see how many bag uses a rare has left
        [AssessmentProperty]
        ZcRareBagUses = 51102,

        /// <summary>T11+ RARES, exchange (owner 2026-12-11): on a commission item, the slot it makes (ZoneRareExchange.CommissionSlot).
        /// Set by the world SQL, never on gear. Server-only.</summary>
        ZcRareCommissionSlot = 51103,

        /// <summary>T11+ RARES, exchange: on a commission item, the rare it makes, as (int)ZoneRareTier (1 Pristine, 2 Ascendant).
        /// Deliberately not ZcRare, so a commission is never read as a rare itself. Server-only.</summary>
        ZcRareCommissionTier = 51104,

        // Blacksmithing properties live at 52000+ in every property type (renumbered 2026-10-05: the first numbers,
        // taken next to the newest ones in use, collided with properties added on master the same week).
        /// <summary>Blacksmithing dye (2026-09-28 prototype): a full 0x04 DAT palette id painted over a weapon
        /// at render time (WorldObject.CalculateObjDesc). Kept apart from PaletteTemplate so the retail colour
        /// option, its icon and every existing reader stay untouched; removing this restores the retail look.</summary>
        ForgeDyePalette = 52000,

        /// <summary>Blacksmithing: how many forges went into this weapon (the higher input's count + 1).</summary>
        ForgeCount = 52001,

        /// <summary>Blacksmithing: consecutive failed hone attempts; each adds to the next attempt's chance, reset on success.</summary>
        ForgeHoneMisfortune = 52002,

        /// <summary>Blacksmithing: a dye being tried on (a 0x04 palette id). It is drawn instead of ForgeDyePalette until
        /// PropertyInt64.ForgeDyePreviewUntil passes; "keep" copies it to ForgeDyePalette. Expiring by time means a logout or
        /// crash during a preview can never leave a free colour behind.</summary>
        ForgeDyePreview = 52003,

        /// <summary>Blacksmithing: on an item, the kind of forge tool it is (ForgeService.ForgeTool: 1 hone stone, 2 dye,
        /// 3 flux, 4 unbinding oil). Using such an item on a weapon goes to ForgeService, not to a recipe.</summary>
        ForgeTool = 52004,

        /// <summary>Blacksmithing: what the tool is for. Hone stone: the ForgeMath.ForgeLine number it hones. Dye: the colour
        /// family (ForgeDyes.Family; 0 = any).</summary>
        ForgeToolArg = 52005,

        // REFLECTION BOSS ids: 59200+ (moved 2026-11-10 from 58000-58004, which sit in the Zone loot property block 58000-58999,
        // ZoneLootProps). Weenies set ReflectionLives / Wcid / DamageRatingStep / Pick (int), HealthStep / RewardStep (float)
        // and NameFormat (string) under these ids; the old 580xx rows do nothing now.

        /// <summary>Reflection boss (2026-11-04), on a MONSTER weenie: how many times it comes back after dying, each time
        /// wearing the look of a player who damaged it, as "&lt;Player&gt;'s Reflection". 0 or unset = an ordinary monster.
        /// See Creature.TrySpawnReflection.</summary>
        ReflectionLives = 59200,

        /// <summary>Reflection boss: which life this spawn is (1 = the first Reflection). Set at runtime on the respawn, so a
        /// weenie never carries it; it scales health, damage rating and rewards linearly.</summary>
        ReflectionLife = 59201,

        /// <summary>Reflection boss: the weenie spawned for each Reflection life (its own lines, combat and rewards). Unset or
        /// 0 = the same weenie that died. The lives and step settings are always read from the boss that died first.</summary>
        ReflectionWcid = 59202,

        /// <summary>Reflection boss: damage rating added per life (life 3 with a step of 10 = +30).</summary>
        ReflectionDamageRatingStep = 59203,

        /// <summary>Reflection boss: who each life copies. 0 or unset = the top damager not yet copied; 1 = a random player
        /// who damaged it and isn't copied yet; 2 = a random player in sight not yet copied, damage or not. Every rule falls
        /// back to a random player in sight not yet copied, then to any player in sight.</summary>
        ReflectionPick = 59204,

        // Item bounties (2026-11-10, ItemBounties.cs): the terms a bounty item carries. 57700-57711, free in EVERY Property
        // enum on every branch, and outside Zone Control's loot property block (58000-58999, ZoneLootProps). The player-facing
        // terms carry [AssessmentProperty], so a loot rule or plugin can read a bounty without parsing its name; the
        // weenie-only tuning values (57706-57710) do not - a mystery bounty's kill range must never reach appraisal.

        /// <summary>Item bounty: the tier (Zone Control variation, 11-25) whose kills - and every higher tier's - count. Unset on the weenie = the
        /// bounty takes the tier of the kill it drops from (or the one /bounty make gives it). Ignored for a region bounty
        /// (PropertyString.ItemBountyRegion).</summary>
        [AssessmentProperty]
        ItemBountyTier = 57700,

        /// <summary>Item bounty: what counts. 1 = any kill (Sweep), 2 = one creature type (Species, ItemBountyTarget).</summary>
        [AssessmentProperty]
        ItemBountyKind = 57701,

        /// <summary>Item bounty, Species only: the CreatureType whose kills count.</summary>
        [AssessmentProperty]
        ItemBountyTarget = 57702,

        /// <summary>Item bounty: kills needed - fixed on the weenie, or rolled onto the item from ItemBountyKillsMin / Max when
        /// it is made. A mystery kill count (ItemBountyMystery flag 1) is not on the item at all: it is rolled when the bounty
        /// is applied.</summary>
        [AssessmentProperty]
        ItemBountyKills = 57703,

        /// <summary>Item bounty: the reward's WCID, delivered to the pack on completion (held if the pack is full). Not used
        /// by a mystery reward (ItemBountyMystery flag 2), which is rolled from PropertyString.ItemBountyRewardTable.</summary>
        [AssessmentProperty]
        ItemBountyRewardWcid = 57704,

        /// <summary>Item bounty: how many of the reward. Unset = 1.</summary>
        [AssessmentProperty]
        ItemBountyRewardAmount = 57705,

        /// <summary>Item bounty, on the WEENIE: the lowest kill count a new bounty can roll (owner 2026-11-10: bounties are
        /// named for their reward and the task varies - some easy, some to trade away). Rolled once when the item is made
        /// into ItemBountyKills (ItemBounties.OnNewItem) - unless ItemBountyMystery flag 1, then rolled when the bounty is
        /// applied, from the weenie's band as it is then. 57706.</summary>
        ItemBountyKillsMin = 57706,

        /// <summary>Item bounty, on the WEENIE: the highest kill count a new bounty can roll (rolled when ItemBountyKillsMin
        /// is). 57707.</summary>
        ItemBountyKillsMax = 57707,

        /// <summary>Item bounty, on the WEENIE: how likely this bounty is, among the bounties that can drop there, when a
        /// kill's bounty roll hits - a T11+ zone's bounty_odds (ItemBounties.TryRollDrop) or a region's itemodds
        /// (/zonecontrol regionbounty, ItemBounties.TryRollRegionDrop). Relative: 50 is five times as common as 10.
        /// Unset or 0 = never drops from monsters (quest / NPC only) unless /zonecontrol bountyweight overrides it; that live
        /// override replaces this value either way. 57708.</summary>
        ItemBountyDropWeight = 57708,

        /// <summary>Item bounty, on the WEENIE: the lowest tier this bounty drops in. A bounty with no ItemBountyTier takes the
        /// tier of the kill it dropped from; one with ItemBountyTier drops only in that tier. Unset = 11. 57709.</summary>
        ItemBountyDropTierMin = 57709,

        /// <summary>Item bounty, on the WEENIE: the highest tier this bounty drops in. Unset = 25. 57710.</summary>
        ItemBountyDropTierMax = 57710,

        /// <summary>Item bounty (owner 2026-11-10, MYSTERY bounties): flags. 1 = the kill count is hidden - rolled from the
        /// weenie's current ItemBountyKillsMin / Max only when the bounty is applied, and shown from then on. 2 = the reward is
        /// hidden - rolled only when the bounty is done, from the Zone Control reward table PropertyString.ItemBountyRewardTable
        /// names. The place (tier or region) is never hidden. Unset / 0 = nothing hidden. 57711.</summary>
        [AssessmentProperty]
        ItemBountyMystery = 57711,

        /// <summary>Item bounties, on the CHARACTER (Bounty Ledger growth, owner 2026-12-04): how many bounty slots the
        /// character's ledger has grown on top of item_bounty_max_active - one at each step of item_bounty_ledger_growth.
        /// Never taken away. Unset = 0. 57712, free in EVERY Property enum.</summary>
        ItemBountyExtraSlots = 57712,

        /// <summary>Item bounties, on the CHARACTER: bounties completed toward the ledger's next slot. Starts again at 0 each
        /// time the ledger grows ("not cumulative": the next step counts from there). Unset = 0. 57713, free in EVERY
        /// Property enum.</summary>
        ItemBountyGrowthProgress = 57713,

        /// <summary>Item bounties, on the CHARACTER (owner 2026-12-04): where the character stands in the Bounty Ledger's
        /// growth quests with the Projection of Silas (ItemBounties.LedgerQuest): unset / 0 = not met yet (the next completed
        /// bounty brings him), 1 = he has come with the quest for the next slot, 2 = the quest is on (completed bounties count,
        /// ItemBountyGrowthProgress), 3 = the step is done and he has come with the slot, 4 = every slot grown. 57714, free
        /// in EVERY Property enum.</summary>
        ItemBountyLedgerQuest = 57714,

        /// <summary>Account Vault (2026-10-28): on a Vault Page, its page number (counted per account, and per character
        /// for attuned pages). Server-only - not an assessment property. 50700-50703 free in every enum, branch and DB.</summary>
        VaultPageNumber = 50702,

        /// <summary>Account Vault (2026-11-14): on a Vault Page, the look its owner picked (/storage style; VaultManager.Styles index + 1).
        /// Missing = picked from its name. Server-only.</summary>
        VaultPageStyle = 50706,

        /// <summary>Account Vault (2026-11-14): on a Storage Pack WEENIE, the look the strongbox it adds wears (VaultManager.Styles index + 1).
        /// Using the pack adds a strongbox (VaultManager.UsePack). Server-only.</summary>
        VaultPackStyle = 50707,
        /// <summary>Account Vault (2026-11-15): a strongbox's place in its player's list, set by dragging it in the storage plugin
        /// (VaultManager.SaveOrder). None = after the placed ones, by number. Server-only.</summary>
        VaultPageOrder = 50709,
        /// <summary>Account Vault (2026-12-13): on the account's first strongbox, the order /storage sort gives (VaultManager.TierOrder; none = by kind).
        /// Server-only. 50715, free in EVERY Property enum.</summary>
        VaultSortOrder = 50715,
        /// <summary>Item bounties, on the CHARACTER (owner 2026-12-05): the version of the login fold that has run for this
        /// character (ItemBounties.FoldVersion). Below it - unset - the bounties the character carries with the same terms are
        /// folded into stacks at its next login, once (ItemBounties.FoldAtLoad). 57715, free in EVERY Property enum.</summary>
        ItemBountyStacksFolded = 57715,
    }

    public static class PropertyIntExtensions
    {
        public static string? GetValueEnumName(this PropertyInt property, int value)
        {
            switch (property)
            {
                case PropertyInt.ActivationResponse:
                    return System.Enum.GetName(typeof(ActivationResponse), value);
                case PropertyInt.AetheriaBitfield:
                    return System.Enum.GetName(typeof(AetheriaBitfield), value);
                case PropertyInt.AttackHeight:
                    return System.Enum.GetName(typeof(AttackHeight), value);
                case PropertyInt.AttackType:
                    return System.Enum.GetName(typeof(AttackType), value);
                case PropertyInt.Attuned:
                    return System.Enum.GetName(typeof(AttunedStatus), value);
                case PropertyInt.AmmoType:
                    return System.Enum.GetName(typeof(AmmoType), value);
                case PropertyInt.Bonded:
                    return System.Enum.GetName(typeof(BondedStatus), value);
                case PropertyInt.ChannelsActive:
                case PropertyInt.ChannelsAllowed:
                    return System.Enum.GetName(typeof(Channel), value);
                case PropertyInt.CombatMode:
                    return System.Enum.GetName(typeof(CombatMode), value);
                case PropertyInt.DefaultCombatStyle:
                case PropertyInt.AiAllowedCombatStyle:
                    return System.Enum.GetName(typeof(CombatStyle), value);
                case PropertyInt.CombatUse:
                    return System.Enum.GetName(typeof(CombatUse), value);
                case PropertyInt.ClothingPriority:
                    return System.Enum.GetName(typeof(CoverageMask), value);
                case PropertyInt.CreatureType:
                case PropertyInt.SlayerCreatureType:
                case PropertyInt.FoeType:
                case PropertyInt.FriendType:
                    return System.Enum.GetName(typeof(CreatureType), value);
                case PropertyInt.DamageType:
                case PropertyInt.ResistanceModifierType:
                case PropertyInt.CapturedSourceDamageType:
                    return System.Enum.GetName(typeof(DamageType), value);
                case PropertyInt.CurrentWieldedLocation:
                case PropertyInt.ValidLocations:
                    return System.Enum.GetName(typeof(EquipMask), value);
                case PropertyInt.EquipmentSetId:
                    return System.Enum.GetName(typeof(EquipmentSet), value);
                case PropertyInt.Gender:
                    return System.Enum.GetName(typeof(Gender), value);
                case PropertyInt.GeneratorDestructionType:
                case PropertyInt.GeneratorEndDestructionType:
                    return System.Enum.GetName(typeof(GeneratorDestruct), value);
                case PropertyInt.GeneratorTimeType:
                    return System.Enum.GetName(typeof(GeneratorTimeType), value);
                case PropertyInt.GeneratorType:
                    return System.Enum.GetName(typeof(GeneratorType), value);
                case PropertyInt.HeritageGroup:
                case PropertyInt.HeritageSpecificArmor:
                    return System.Enum.GetName(typeof(HeritageGroup), value);
                case PropertyInt.HookType:
                    return System.Enum.GetName(typeof(HookType), value);
                case PropertyInt.HouseType:
                    return System.Enum.GetName(typeof(HouseType), value);
                case PropertyInt.ImbuedEffect:
                case PropertyInt.ImbuedEffect2:
                case PropertyInt.ImbuedEffect3:
                case PropertyInt.ImbuedEffect4:
                case PropertyInt.ImbuedEffect5:
                    return System.Enum.GetName(typeof(ImbuedEffectType), value);
                case PropertyInt.HookItemType:
                case PropertyInt.ItemType:
                case PropertyInt.MerchandiseItemTypes:
                case PropertyInt.TargetType:
                    return System.Enum.GetName(typeof(ItemType), value);
                case PropertyInt.ItemXpStyle:
                    return System.Enum.GetName(typeof(ItemXpStyle), value);
                case PropertyInt.MaterialType:
                    return System.Enum.GetName(typeof(MaterialType), value);
                case PropertyInt.PaletteTemplate:
                    return System.Enum.GetName(typeof(PaletteTemplate), value);
                case PropertyInt.PhysicsState:
                    return System.Enum.GetName(typeof(PhysicsState), value);
                case PropertyInt.HookPlacement:
                case PropertyInt.Placement:
                case PropertyInt.PCAPRecordedPlacement:
                    return System.Enum.GetName(typeof(Placement), value);
                case PropertyInt.PortalBitmask:
                    return System.Enum.GetName(typeof(PortalBitmask), value);
                case PropertyInt.PlayerKillerStatus:
                    return System.Enum.GetName(typeof(PlayerKillerStatus), value);
                case PropertyInt.BoosterEnum:
                    return System.Enum.GetName(typeof(PropertyAttribute2nd), value);
                case PropertyInt.ShowableOnRadar:
                    return System.Enum.GetName(typeof(RadarBehavior), value);
                case PropertyInt.RadarBlipColor:
                    return System.Enum.GetName(typeof(RadarColor), value);
                case PropertyInt.WeaponSkill:
                case PropertyInt.WieldSkillType:
                case PropertyInt.WieldSkillType2:
                case PropertyInt.WieldSkillType3:
                case PropertyInt.WieldSkillType4:
                case PropertyInt.AppraisalItemSkill:
                    return System.Enum.GetName(typeof(Skill), value);
                case PropertyInt.AccountRequirements:
                    return System.Enum.GetName(typeof(SubscriptionStatus), value);
                case PropertyInt.SummoningMastery:
                    return System.Enum.GetName(typeof(SummoningMastery), value);
                case PropertyInt.UiEffects:
                    return System.Enum.GetName(typeof(UiEffects), value);
                case PropertyInt.ItemUseable:
                    return System.Enum.GetName(typeof(Usable), value);
                case PropertyInt.WeaponType:
                    return System.Enum.GetName(typeof(WeaponType), value);
                case PropertyInt.WieldRequirements:
                case PropertyInt.WieldRequirements2:
                case PropertyInt.WieldRequirements3:
                case PropertyInt.WieldRequirements4:
                    return System.Enum.GetName(typeof(WieldRequirement), value);

                case PropertyInt.GeneratorStartTime:
                case PropertyInt.GeneratorEndTime:
                case PropertyInt.ItemExpirationTimestamp:
                    return DateTimeOffset.FromUnixTimeSeconds(value).DateTime.ToString(CultureInfo.InvariantCulture);

                case PropertyInt.ArmorType:
                    return System.Enum.GetName(typeof(ArmorType), value);
                case PropertyInt.ParentLocation:
                    return System.Enum.GetName(typeof(ParentLocation), value);
                case PropertyInt.PlacementPosition:
                    return System.Enum.GetName(typeof(Placement), value);
                case PropertyInt.HouseStatus:
                    return System.Enum.GetName(typeof(HouseStatus), value);

                case PropertyInt.UseCreatesContractId:
                    return System.Enum.GetName(typeof(ContractId), value);

                case PropertyInt.Faction1Bits:
                case PropertyInt.Faction2Bits:
                case PropertyInt.Faction3Bits:
                case PropertyInt.Hatred1Bits:
                case PropertyInt.Hatred2Bits:
                case PropertyInt.Hatred3Bits:
                    return System.Enum.GetName(typeof(FactionBits), value);

                case PropertyInt.UseRequiresSkill:
                case PropertyInt.UseRequiresSkillSpec:
                case PropertyInt.SkillToBeAltered:
                    return System.Enum.GetName(typeof(Skill), value);

                case PropertyInt.SpellSuppressionSchools:
                    return System.Enum.GetName(typeof(SpellSuppressionSchools), value);

                case PropertyInt.HookGroup:
                    return System.Enum.GetName(typeof(HookGroupType), value);

                case PropertyInt.TargetingFlags:
                    return ((ACE.Entity.Enum.CustomTargetingBehavior)value).ToString();

                //case PropertyInt.TypeOfAlteration:
                //    return System.Enum.GetName(typeof(SkillAlterationType), value);
            }

            return null;
        }
    }
}


