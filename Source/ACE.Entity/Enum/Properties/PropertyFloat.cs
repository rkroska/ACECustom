namespace ACE.Entity.Enum.Properties
{
    public enum PropertyFloat : ushort
    {
        // No properties are sent to the client unless they featured an attribute.
        // SendOnLogin gets sent to players in the PlayerDescription event
        // AssessmentProperty gets sent in successful appraisal

        Undef = 0,
        HeartbeatInterval = 1,
        [Ephemeral]
        HeartbeatTimestamp = 2,
        HealthRate = 3,
        StaminaRate = 4,
        [AssessmentProperty]
        ManaRate = 5,
        HealthUponResurrection = 6,
        StaminaUponResurrection = 7,
        ManaUponResurrection = 8,
        StartTime = 9,
        StopTime = 10,
        ResetInterval = 11,
        Shade = 12,
        ArmorModVsSlash = 13,
        ArmorModVsPierce = 14,
        ArmorModVsBludgeon = 15,
        ArmorModVsCold = 16,
        ArmorModVsFire = 17,
        ArmorModVsAcid = 18,
        ArmorModVsElectric = 19,
        CombatSpeed = 20,
        WeaponLength = 21,
        DamageVariance = 22,
        CurrentPowerMod = 23,
        AccuracyMod = 24,
        StrengthMod = 25,
        MaximumVelocity = 26,
        RotationSpeed = 27,
        MotionTimestamp = 28,
        [AssessmentProperty]
        WeaponDefense = 29,
        WimpyLevel = 30,
        VisualAwarenessRange = 31,
        AuralAwarenessRange = 32,
        PerceptionLevel = 33,
        PowerupTime = 34,
        MaxChargeDistance = 35,
        ChargeSpeed = 36,
        BuyPrice = 37,
        SellPrice = 38,
        DefaultScale = 39,
        LockpickMod = 40,
        RegenerationInterval = 41,
        RegenerationTimestamp = 42,
        GeneratorRadius = 43,
        TimeToRot = 44,
        DeathTimestamp = 45,
        PkTimestamp = 46,
        VictimTimestamp = 47,
        LoginTimestamp = 48,
        CreationTimestamp = 49,
        MinimumTimeSincePk = 50,
        DeprecatedHousekeepingPriority = 51,
        AbuseLoggingTimestamp = 52,
        [Ephemeral]
        LastPortalTeleportTimestamp = 53,
        UseRadius = 54,
        HomeRadius = 55,
        ReleasedTimestamp = 56,
        MinHomeRadius = 57,
        Facing = 58,
        [Ephemeral]
        ResetTimestamp = 59,
        LogoffTimestamp = 60,
        EconRecoveryInterval = 61,
        WeaponOffense = 62,
        [AssessmentProperty]
        DamageMod = 63,
        ResistSlash = 64,
        ResistPierce = 65,
        ResistBludgeon = 66,
        ResistFire = 67,
        ResistCold = 68,
        ResistAcid = 69,
        ResistElectric = 70,
        ResistHealthBoost = 71,
        ResistStaminaDrain = 72,
        ResistStaminaBoost = 73,
        ResistManaDrain = 74,
        ResistManaBoost = 75,
        Translucency = 76,
        PhysicsScriptIntensity = 77,
        Friction = 78,
        Elasticity = 79,
        AiUseMagicDelay = 80,
        ItemMinSpellcraftMod = 81,
        ItemMaxSpellcraftMod = 82,
        ItemRankProbability = 83,
        Shade2 = 84,
        Shade3 = 85,
        Shade4 = 86,
        [AssessmentProperty]
        ItemEfficiency = 87,
        ItemManaUpdateTimestamp = 88,
        SpellGestureSpeedMod = 89,
        SpellStanceSpeedMod = 90,
        AllegianceAppraisalTimestamp = 91,
        PowerLevel = 92,
        AccuracyLevel = 93,
        AttackAngle = 94,
        AttackTimestamp = 95,
        CheckpointTimestamp = 96,
        SoldTimestamp = 97,
        UseTimestamp = 98,
        [Ephemeral]
        UseLockTimestamp = 99,
        [AssessmentProperty]
        HealkitMod = 100,
        FrozenTimestamp = 101,
        HealthRateMod = 102,
        AllegianceSwearTimestamp = 103,
        ObviousRadarRange = 104,
        HotspotCycleTime = 105,
        HotspotCycleTimeVariance = 106,
        SpamTimestamp = 107,
        SpamRate = 108,
        BondWieldedTreasure = 109,
        BulkMod = 110,
        SizeMod = 111,
        GagTimestamp = 112,
        GeneratorUpdateTimestamp = 113,
        DeathSpamTimestamp = 114,
        DeathSpamRate = 115,
        WildAttackProbability = 116,
        FocusedProbability = 117,
        CrashAndTurnProbability = 118,
        CrashAndTurnRadius = 119,
        CrashAndTurnBias = 120,
        GeneratorInitialDelay = 121,
        AiAcquireHealth = 122,
        AiAcquireStamina = 123,
        AiAcquireMana = 124,
        /// <summary>
        /// this had a default of "1" - leaving comment to investigate potential options for defaulting these things (125)
        /// </summary>
        [SendOnLogin]
        ResistHealthDrain = 125,
        LifestoneProtectionTimestamp = 126,
        AiCounteractEnchantment = 127,
        AiDispelEnchantment = 128,
        TradeTimestamp = 129,
        AiTargetedDetectionRadius = 130,
        EmotePriority = 131,
        [Ephemeral]
        LastTeleportStartTimestamp = 132,
        EventSpamTimestamp = 133,
        EventSpamRate = 134,
        InventoryOffset = 135,
        [AssessmentProperty]
        CriticalMultiplier = 136,
        [AssessmentProperty]
        ManaStoneDestroyChance = 137,
        SlayerDamageBonus = 138,
        AllegianceInfoSpamTimestamp = 139,
        AllegianceInfoSpamRate = 140,
        NextSpellcastTimestamp = 141,
        [Ephemeral]
        AppraisalRequestedTimestamp = 142,
        AppraisalHeartbeatDueTimestamp = 143,
        [AssessmentProperty]
        ManaConversionMod = 144,
        LastPkAttackTimestamp = 145,
        FellowshipUpdateTimestamp = 146,
        [AssessmentProperty]
        CriticalFrequency = 147,
        LimboStartTimestamp = 148,
        [AssessmentProperty]
        WeaponMissileDefense = 149,
        [AssessmentProperty]
        WeaponMagicDefense = 150,
        IgnoreShield = 151,
        [AssessmentProperty]
        ElementalDamageMod = 152,
        StartMissileAttackTimestamp = 153,
        LastRareUsedTimestamp = 154,
        [AssessmentProperty]
        IgnoreArmor = 155,
        ProcSpellRate = 156,
        [AssessmentProperty]
        ResistanceModifier = 157,
        AllegianceGagTimestamp = 158,
        [AssessmentProperty]
        AbsorbMagicDamage = 159,
        CachedMaxAbsorbMagicDamage = 160,
        GagDuration = 161,
        AllegianceGagDuration = 162,
        [SendOnLogin]
        GlobalXpMod = 163,
        HealingModifier = 164,
        ArmorModVsNether = 165,
        ResistNether = 166,
        [AssessmentProperty]
        CooldownDuration = 167,
        [SendOnLogin]
        WeaponAuraOffense = 168,
        [SendOnLogin]
        WeaponAuraDefense = 169,
        [SendOnLogin]
        WeaponAuraElemental = 170,
        [SendOnLogin]
        WeaponAuraManaConv = 171,

        /* Custom Properties */
        PCAPRecordedWorkmanship = 8004,
        PCAPRecordedVelocityX = 8010,
        PCAPRecordedVelocityY = 8011,
        PCAPRecordedVelocityZ = 8012,
        PCAPRecordedAccelerationX = 8013,
        PCAPRecordedAccelerationY = 8014,
        PCAPRecordedAccelerationZ = 8015,
        PCAPRecordeOmegaX = 8016,
        PCAPRecordeOmegaY = 8017,
        PCAPRecordeOmegaZ = 8018,
        PreviousLevelCost = 9000,
        TotalExperienceDouble = 9001,
        SpentExperienceStrength = 9002,
        SpentExperienceEndurance = 9003,
        SpentExperienceCoordination = 9004,
        SpentExperienceQuickness = 9005,
        SpentExperienceFocus = 9006,
        SpentExperienceSelf = 9007,
        SpentExperienceHealth = 9008,
        SpentExperienceStamina = 9009,
        SpentExperienceMana = 9010,
        EnrageDamageMultiplier = 9011,
        EnrageDamageReduction = 9012,
        EnrageThreshold = 9013,
        [AssessmentProperty]
        SplitArrowRange = 9032,
        [AssessmentProperty]
        SplitArrowDamageMultiplier = 9033,
        /// <summary>
        /// Geometric decay r for multi-strike proc chance per hit (default 0.5)
        /// </summary>
        WeaponMultiStrikeDecay = 9035,
        /// <summary>
        /// Geometric decay r for cleave proc chance per hit (default 0.5)
        /// Applied per strike on cleaved targets, independent of multi-strike decay
        /// </summary>
        WeaponCleaveStrikeDecay = 9036,
        MaxRandomSpawnTime = 9034,
        /// <summary>
        /// The following LifeAug settings allow overriding the aug curve on a character-by-character basis
        /// </summary>
        LifeAugTuningConstantOverride = 9037,
        LifeAugProtMaxBonusOverride = 9038,
        LifeAugNewCurveAmount = 9039,

        // Monster Capture System - POC
        CapturedShade = 9040,
        CapturedScale = 9041,
        VisualOverrideShade = 9042,
        VisualOverrideScale = 9043,
        CaptureDifficulty = 9044,
        /// <summary>
        /// Multiplier applied to the fixed damage roll when UseDamageCap (PropertyBool 9039) is active on the same item.
        /// Has no effect unless UseDamageCap is also true. Defaults to 1.0 if not set, zero, negative, NaN, or Infinity.
        /// </summary>
        [AssessmentProperty]
        DamageCapMultiplier = 9045,
        /// <summary>
        /// Optional radius for spell suppression zones. When <= 0 or unset, creatures fall back to VisualAwarenessRange.
        /// </summary>
        SpellSuppressionRadius = 9046,
        /// <summary>
        /// Monster capture: ObjScale normalized to ~1.5m physical height for combat pet summons (parallel to CapturedScale at ~0.75m).
        /// </summary>
        CapturedScaleCombatPet = 9047,
        /// <summary>
        /// Multiplier applied to the effective radius of player ring AOE spells (SpreadAngle == 360).
        /// Used by ring-specific charms to increase coverage. Defaults to 1.0 if not set.
        /// </summary>
        AoeRangeMultiplier = 9048,
        /// <summary>
        /// v11+ percent-HP floor: per-weenie override for the floor fraction P (fraction of player max HP).
        /// When set, skips the tier/boss calculation and uses this value directly.
        /// </summary>
        PercentHpDamageOverride = 9049,
        /// <summary>
        /// v11+ percent-HP floor: per-weenie override for the life-aug reduction cap (default from zc_pcthp_reduction_cap).
        /// </summary>
        PercentHpReductionCapOverride = 9050,
        /// <summary>
        /// v11+ percent-HP floor: per-weenie override for the reduction curve constant r (default from zc_pcthp_reduction_r).
        /// </summary>
        PercentHpReductionROverride = 9051,
        /// <summary>
        /// v11+ vuln compression: per-weenie override for the vuln effectiveness (default from zc_vuln_effectiveness).
        /// Fraction of the vuln BONUS that lands against this monster. 1.0 = uncompressed (vanilla vulns), 0.0 = vulns do nothing.
        /// Not read for a T11+ debuff-compressed monster (Creature.ZcDebuffCompressed): its vuln runs through the debuff bonus.
        /// </summary>
        VulnEffectivenessOverride = 9052,
        /// <summary>
        /// v11+ vuln compression: per-weenie override for the max total vuln multiplier cap (default from zc_vuln_cap).
        /// Set high (e.g. 999) together with VulnEffectivenessOverride = 1.0 to exempt this monster entirely.
        /// Not read for a T11+ debuff-compressed monster (Creature.ZcDebuffCompressed): its vuln runs through the debuff bonus.
        /// </summary>
        VulnCapOverride = 9053,
        /// <summary>
        /// v11+ mob damage-taken mitigation: per-weenie override for the incoming-damage multiplier (default from zc_mob_dmg_taken_mult).
        /// Lower = the monster takes less damage (tankier). 1.0 = takes full damage (exempt). Multiplied by the boss factor if IsEmpowerSource.
        /// </summary>
        MobDmgTakenOverride = 9054,

        /// <summary>ELEMENTAL WEAKNESS: per-monster damage multiplier applied when an incoming hit's damage type is in
        /// PropertyInt.ElementalWeaknessMask. e.g. 3.0 = the mob takes 3x damage from its weak element(s). Unset =
        /// the elemental_weakness_default_factor server knob. Applied after mitigation, so it's a relative reward for
        /// using the right element even against heavily-mitigated endgame mobs.</summary>
        ElementalWeaknessFactor = 9055,

        /// <summary>
        /// Next allowed breeding/mating timestamp (Unix time) for a pet device.
        /// </summary>
        [AssessmentProperty]
        PetNextBreedingTime = 9056,

        /// <summary>
        /// Unix timestamp of the last Stud breeding-charge refill. Charges are topped back up to
        /// pet_breeding_male_max_charges once pet_breeding_male_charge_reset_hours has elapsed.
        /// </summary>
        [AssessmentProperty]
        PetMaleChargesRefreshTime = 9057,

        /// <summary>
        /// Mutation chance bonus granted by Courtship Incense applied to a pet device for its next breed.
        /// </summary>
        [AssessmentProperty]
        PetIncenseBonus = 9058,

        /// <summary>
        /// Maturity kill credit multiplier granted by Nurturing Draughts (e.g. 2.0 = double XP per kill).
        /// </summary>
        [AssessmentProperty]
        PetMaturityXpMultiplier = 9059,

        /// <summary>
        /// Showcase NPCs: every this many seconds the creature re-rolls a vibrant mutation colour and
        /// redraws, while a player is nearby. Live only - the colour is never saved. Unset = off.
        /// </summary>
        ShowcaseColourCycleSeconds = 9060,

        /// <summary>
        /// Generators: the chance (0.01 = 1%) that each creature this generator spawns gets a random vivid
        /// mutation colour. Copied to spawned generators, so nested generators pass it down. Unset = off.
        /// </summary>
        SpawnColourMutationChance = 9061,

        /// <summary>
        /// Combat pet essence: the translucency its pet summons with (0 = solid .. 0.5), set a tenth at a time by
        /// the Solidifying and Fading Tinctures. Replaces the summon template's own value (Maiden and K'nath
        /// templates are 0.5). Unset = the template's value.
        /// </summary>
        PetTranslucency = 9062,

        /// <summary>Per-weenie cooldown, in seconds, between activations of a PressurePlate. The plate ignores any
        /// activation within this window of its OWN last use - per OBJECT, not per player - so in a crowd only the
        /// first player through is caught. UNSET falls back to the 2 s retail default, leaving every existing plate
        /// unchanged; an explicit 0 means no gate at all. Lower it on custom plates that need to catch a group.
        /// Owner range 50000+ (moved off 9056 - that is ZoneLootMutator Rend Power, and upstream now uses it too).</summary>
        PressurePlateCooldown = 50502,

        /// <summary>
        /// Enlarging / Shrinking Stones: how big an item held in the hands is drawn, as a multiple of its own
        /// DefaultScale (0.7 .. 1.4 in tenths). Applied only where the scale is sent to clients
        /// (WorldObject.ShownObjScale); DefaultScale itself is never changed. Unset = normal size.
        /// </summary>
        ItemSizeLevel = 54000,

        /// <summary>
        /// Arrow Enlarging / Shrinking Stones (2026-11-11): on the Universal Quiver Charm or a bow / crossbow / atlatl, how
        /// big its Quiver-look arrows are drawn (0.5 .. 2.0 in tenths). The launcher itself is not resized. Unset = 1.0.
        /// See ACE.Server/Entity/QuiverLook.cs.
        /// </summary>
        QuiverArrowSizeLevel = 54001,

        /// <summary>
        /// Spell Armor Rend, the caster weapon card (2026-10-12): the fraction (0..1) of a monster's Spell Armor LEVEL
        /// that this wand's spells ignore - effective level = level x (1 - value). Read by
        /// Creature.GetZcSpellArmorMod; the float being present IS the card (no imbue bit). Server-only. Unset = no card.
        /// </summary>
        ZcSpellArmorRend = 51200,

        /// <summary>Server-only: UTC timestamp (Unix epoch seconds) until this character is jailed.</summary>
        JailedUntil = 55000,

        /// <summary>Tier rewards (owner 2026-10-24), on a CHARACTER: the part of a Prestige Coin earned from T11+ zone kills that
        /// has not yet made a whole coin (0 .. 1). Whole coins go straight to BankedPrestigeCoins. Server-only.</summary>
        PrestigeCoinFraction = 57000,

        /// <summary>RETIRED 2026-11-17 (Prestige Coin falloff, first version): the rolling-pace count, in seconds. No longer
        /// read; TierRewards removes it from a character at their next coin kill. Kept so the id is never reused.</summary>
        PrestigeCoinPaceDebt = 57001,

        /// <summary>RETIRED 2026-11-17: when <see cref="PrestigeCoinPaceDebt"/> was written. No longer read; removed with it.
        /// Kept so the id is never reused.</summary>
        PrestigeCoinPaceDebtTime = 57002,

        /// <summary>Prestige Coin kill cap (2026-11-17), on a CHARACTER: how much of the full-rate start (zc_kill_cap_start) their
        /// current coin hour has used, as a share - 1 = the whole start, 1.2 = the start and 20 pct of it more. Kills are full-value
        /// kills (a below-tier kill counts as its tier-dip credit; a kill in a zone with its own start counts 1 / its stretch).
        /// A share, not kills, so a mid-hour change of zc_kill_cap_start keeps what each kill used. Read with
        /// <see cref="PrestigeCoinHourStart"/>. Server-only. See TierRewardScale.FalloffCountFromSaved.</summary>
        PrestigeCoinHourShare = 57003,

        /// <summary>Prestige Coin falloff (2026-11-17), on a CHARACTER: when their current coin hour started (Unix epoch seconds).
        /// The first coin kill 60 minutes or more after it starts a new hour. Server-only. See TierRewardScale.FalloffHour.</summary>
        PrestigeCoinHourStart = 57004,

        /// <summary>RETIRED 2026-11-22 (Triune retire): the part of a Triune Weave point not yet whole. Earning no longer reads or
        /// writes it (rewards carry their part in AugDripFraction); the login move (AugMove) adds it into AugDripFraction and
        /// removes it. Server-only.</summary>
        TriuneFraction = 57010,

        /// <summary>Hunting rewards (Triune earning until 2026-11-22): own-tier kills counted this week (the week in
        /// PropertyInt64.TriuneWeekStart). Server-only; the client gets a whole-number copy in PropertyInt64.AugHuntWeekKills.</summary>
        TriuneWeekKills = 57011,

        /// <summary>T11-T14 kill roll (2026-11-29): own-tier kills this week at a tier with no weekly bands (the week in
        /// PropertyInt64.TriuneWeekStart). They stay out of TriuneWeekKills, so a player who moves up mid-week starts the T15+
        /// bands whole; the client's kill count and pace read these instead. Server-only.</summary>
        TriuneWeekRollKills = 57012,

        /// <summary>Hunting rewards (owner 2026-11-08 for T11-T14, T11-T25 since 2026-11-22), on a CHARACTER: the part of the
        /// next reward (+1 to one of Creature / Item / Life) earned from own-tier kills that is not yet whole (0 .. 1). Server-only.</summary>
        AugDripFraction = 57020,

        /// <summary>T11-T14 aug pool (owner 2026-11-25), on a CHARACTER: the luminance value each counter holds toward its next
        /// +1 (never banked past the tier's target; cleared when the own tier changes). Server-only. 57021-57028 (Summon since
        /// 2026-12-03).</summary>
        AugPoolCarryCreature = 57021,
        AugPoolCarryItem = 57022,
        AugPoolCarryLife = 57023,
        AugPoolCarryWar = 57024,
        AugPoolCarryVoid = 57025,
        AugPoolCarryMelee = 57026,
        AugPoolCarryMissile = 57027,
        AugPoolCarrySummon = 57028,

        // REFLECTION BOSS ids: 59200+ (moved 2026-11-10 from 58000-58001 here and 58000-58004 in PropertyInt, which sit in
        // the Zone loot property block 58000-58999, ZoneLootProps). Weenies set ReflectionLives / Wcid / DamageRatingStep /
        // Pick (int), HealthStep / RewardStep (float) and NameFormat (string) under these ids; the old 580xx rows do nothing now.

        /// <summary>Reflection boss (2026-11-04): extra health per life, as a fraction of the weenie's own health. 0.5 makes
        /// life 1 x1.5, life 2 x2, life 3 x2.5. Unset = 0, no change.</summary>
        ReflectionHealthStep = 59200,

        /// <summary>Reflection boss: extra XP and luminance per life, as a fraction of the weenie's own reward, the same
        /// linear way as ReflectionHealthStep. Unset = 0, no change.</summary>
        ReflectionRewardStep = 59201,
    }
}
