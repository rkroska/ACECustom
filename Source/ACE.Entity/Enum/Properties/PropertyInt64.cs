namespace ACE.Entity.Enum.Properties
{
    // No properties are sent to the client unless they featured an attribute.
    // SendOnLogin gets sent to players in the PlayerDescription event
    // AssessmentProperty gets sent in successful appraisal
    public enum PropertyInt64 : ushort
    {
        Undef               = 0,
        [SendOnLogin]
        TotalExperience     = 1,
        [SendOnLogin]
        AvailableExperience = 2,
        [AssessmentProperty]
        AugmentationCost    = 3,
        [AssessmentProperty]
        ItemTotalXp         = 4,
        [AssessmentProperty]
        ItemBaseXp          = 5,
        [SendOnLogin]
        AvailableLuminance  = 6,
        [SendOnLogin]
        MaximumLuminance    = 7,
        InteractionReqs     = 8,

        /* custom */
        AllegianceXPCached    = 9000,
        AllegianceXPGenerated = 9001,
        AllegianceXPReceived  = 9002,
        VerifyXp              = 9003,

        // Every bank balance goes to the owner's client (owner 2026-11-22): in the login packet ([SendOnLogin]) and on each
        // change, batched with XP (Player_Xp.QueueBankUpdate) - a plugin reads them the way it reads XP and luminance.
        [SendOnLogin]
        BankedPyreals        = 9004,
        [SendOnLogin]
        BankedLuminance       = 9005,
        QuestCount            = 9006,
        // the seven augs the hunting rewards grow go to the owner's client (owner 2026-11-25: the Augmentations card); changes
        // are sent by AugPool.SendCount / SyncCounts
        [SendOnLogin]
        LumAugCreatureCount   = 9007,
        [SendOnLogin]
        LumAugItemCount       = 9008,
        [SendOnLogin]
        LumAugLifeCount       = 9009,
        [SendOnLogin]
        LumAugVoidCount       = 9010,
        [SendOnLogin]
        LumAugWarCount        = 9011,

        AllegianceLumCached   = 9012,
        AllegianceLumGenerated= 9013,
        AllegianceLumReceived = 9014,
        [SendOnLogin]
        BankedLegendaryKeys   = 9015,
        LumAugDurationCount   = 9016,
        LumAugSpecializeCount = 9017,
        LumAugSummonCount     = 9018,
        [SendOnLogin]
        BankedEnlightenedCoins = 9020,
        [SendOnLogin]
        BankedMythicalKeys     = 9021,
        [SendOnLogin]
        LumAugMeleeCount       = 9022,
        [SendOnLogin]
        LumAugMissileCount     = 9023,
        LumAugMeleeDefenseCount = 9024,
        LumAugMissileDefenseCount = 9025,
        LumAugMagicDefenseCount = 9026,
        [SendOnLogin]
        BankedWeaklyEnlightenedCoins = 9027,

        // 50000+ block (matches the PropertyInt/PropertyBool charm-system ids)
        /// <summary>RETIRED 2026-11-22 (Triune retire): was the Charm of the Triune Weave count (+1 Creature / Item / Life each).
        /// The login move (AugMove) adds it onto LumAugCreature / Item / Life and removes it; nothing grants it any more. A gate
        /// that still names it (old gear, quest checks, portals) reads the larger of "growth past T15" and the value the move
        /// took (Creature.GetInt64ForGate).</summary>
        TriuneWeaveCount       = 50000,
        // RETIRED 2026-11-22: the four school charm counters (War / Void / Melee / Missile). The login move adds each onto
        // its LumAug school and removes it. A gate naming one reads the larger of that school past 4,000 and the value the move
        // took (Creature.GetInt64ForGate).
        /// <summary>Charm of the Battlemage's Wrath (War).</summary>
        BattlemagesWrathCharmCount = 50001,
        /// <summary>Charm of the Nether Veil (Void).</summary>
        NetherVeilCharmCount    = 50002,
        /// <summary>Charm of Crashing Steel (Melee).</summary>
        CrashingSteelCharmCount = 50003,
        /// <summary>Charm of the True Shot (Missile).</summary>
        TrueShotCharmCount      = 50004,
        /// <summary>
        /// 64-bit flat kill XP (2026-09-27): XpOverride (PropertyInt 146) is int32 and tops out at 2,147,483,647,
        /// below a T11 boss's 5B. When set it wins over XpOverride; a Zone Control xp_kill still wins over both.
        /// 50600 is free in EVERY Property enum (50005 is PropertyInt.CharmLevel).
        /// </summary>
        XpOverride64           = 50600,
        /// <summary>
        /// Prestige Coin (19860000) bank balance (owner 2026-10-04): deposit / withdraw only - Bonded + Attuned, never transferable.
        /// 50601, free in EVERY Property enum - moved off 9028 before release (upstream ACE owns the 90xx range).
        /// </summary>
        [SendOnLogin]
        BankedPrestigeCoins    = 50601,
        /// <summary>
        /// Enlightenment Token (300000) bank balance (owner 2026-10-13): deposit / withdraw only, exactly like Prestige Coins -
        /// Bonded + Attuned, never transferable. 50602, free in EVERY Property enum.
        /// </summary>
        [SendOnLogin]
        BankedEnlightenmentTokens = 50602,
        /// <summary>
        /// Triune earning (owner 2026-11-01), on a CHARACTER: the start of the week its Triune kill count belongs to (Unix
        /// seconds of the last weekly reset). A kill in a newer week resets the count. 50650, free in EVERY Property enum.
        /// </summary>
        TriuneWeekStart        = 50650,
        /// <summary>
        /// Hunting rewards (2026-12-06), on a CHARACTER: the highest own tier reached this week, which this week's kill counts
        /// (PropertyFloat.TriuneWeekKills / TriuneWeekRollKills) belong to. A kill at a higher own tier (a gate passed, a zone tier
        /// switched on) starts the counts again at 0, so kills below it use up none of its weekly bands; a kill at a lower own
        /// tier runs on in the same counts. Server-only. 50695, free in EVERY Property enum.
        /// </summary>
        TriuneWeekTier         = 50695,
        // RETIRED 2026-11-22 (one stat, owner): the T11-T14 drip counters were never live (TEST only). Earned augs now go
        // straight onto LumAug*; the login move adds any held drip onto LumAug and removes these. 50660-50666, keep the ids.
        /// <summary>T11-T14 drip: Creature augs earned from kills.</summary>
        AugDripCreatureCount   = 50660,
        /// <summary>T11-T14 drip: Item augs earned from kills.</summary>
        AugDripItemCount       = 50661,
        /// <summary>T11-T14 drip: Life augs earned from kills.</summary>
        AugDripLifeCount       = 50662,
        /// <summary>T11-T14 drip: War augs from earned T11-T14 school gems.</summary>
        AugDripWarCount        = 50663,
        /// <summary>T11-T14 drip: Void augs from earned T11-T14 school gems.</summary>
        AugDripVoidCount       = 50664,
        /// <summary>T11-T14 drip: Melee augs from earned T11-T14 school gems.</summary>
        AugDripMeleeCount      = 50665,
        /// <summary>T11-T14 drip: Missile augs from earned T11-T14 school gems.</summary>
        AugDripMissileCount    = 50666,
        // Hunting rewards (owner 2026-11-22, Triune retire): T11-T25 own-tier kills earn rewards, each +1 to ONE of Creature /
        // Item / Life at random, from a budget of rolls per school per tier. PropertyInt64 50667-50677 (PropertyString 50667 is
        // the move record, a different table).
        // All of them are SENT to the owner's client (at login and whenever they change), so a plugin can draw the
        // "Hunting rewards" block live, the way it reads banked luminance - no command to poll.
        /// <summary>The tier the roll counts below belong to (the player's own tier when they last earned or logged in). 0 = none.</summary>
        [SendOnLogin]
        AugRollTier            = 50667,
        /// <summary>Rolls taken this tier that landed on (or were lost on) Creature.</summary>
        [SendOnLogin]
        AugRollsCreature       = 50668,
        /// <summary>Rolls taken this tier on Item.</summary>
        [SendOnLogin]
        AugRollsItem           = 50669,
        /// <summary>Rolls taken this tier on Life.</summary>
        [SendOnLogin]
        AugRollsLife           = 50670,
        /// <summary>Own-tier kills counted this week (a whole-number mirror of PropertyFloat.TriuneWeekKills). Read it as 0
        /// once the time in AugHuntWeekResetAt has passed - the count only starts again on the next kill.</summary>
        [SendOnLogin]
        AugHuntWeekKills       = 50671,
        /// <summary>When the week turns (Unix seconds, UTC).</summary>
        [SendOnLogin]
        AugHuntWeekResetAt     = 50672,
        /// <summary>Kills a week at the full pace (the first band ends here: 33,600 at the defaults).</summary>
        [SendOnLogin]
        AugHuntBand1Kills      = 50673,
        /// <summary>Kills a week after which Creature / Item / Life earn nothing (the second band ends here: 67,200 at the
        /// defaults). T15+ attack skills go on past it at AugHuntSchoolsPastBands (0 = they stop here too).</summary>
        [SendOnLogin]
        AugHuntBand2Kills      = 50674,
        /// <summary>Kills per reward in the first band, rounded (134 at T15). 0 = no rewards here right now. The kill roll (mode
        /// 3): its 1 in N; with Creature / Item / Life on a weekly pace of their own ('cilpace') the roll grows the attack skills
        /// only (0 once all of them are full) and their pace is AugHuntCilKillsPerReward1 / 2.</summary>
        [SendOnLogin]
        AugHuntKillsPerReward1 = 50675,
        /// <summary>Kills per reward in the second band, rounded (269 at T15). 0 = none. The kill roll: as AugHuntKillsPerReward1.</summary>
        [SendOnLogin]
        AugHuntKillsPerReward2 = 50676,
        /// <summary>Rolls each school has this tier (500 at the defaults). 0 = no rewards here right now (also the plain kill roll,
        /// which takes no rolls; with 'cilpace' Creature / Item / Life take rolls again).</summary>
        [SendOnLogin]
        AugHuntRollsPerSchool  = 50677,
        // T11-T14 aug pool (owner 2026-11-25): own-tier kills fill one value pool that grows all seven augs together, priced like
        // the luminance NPC (attack schools at half). T15+ keeps the random Creature / Item / Life rolls; the attack schools gain
        // +1 straight onto the aug at the gem pace. PropertyInt64 50678-50692, all a copy for the client (written + sent with the
        // hunting numbers above), so a plugin can draw the augmentation card live.
        /// <summary>How this tier earns: 0 = nothing here, 1 = the T11-T14 pool, 2 = T15+ rolls + school gains, 3 = the kill roll.</summary>
        [SendOnLogin]
        AugPoolMode            = 50678,
        /// <summary>Where Creature stops this tier (the next tier's Creature gate).</summary>
        [SendOnLogin]
        AugPoolTargetCreature  = 50679,
        /// <summary>Where Item and Life stop this tier.</summary>
        [SendOnLogin]
        AugPoolTargetItem      = 50680,
        /// <summary>Where each attack school stops this tier (T11-T14 = the Item / Life target; T15+ = the gem ceiling).</summary>
        [SendOnLogin]
        AugPoolTargetSchool    = 50681,
        /// <summary>T15+: the count an attack school needs before it gains here (4,000). 0 = no floor (the pool tiers).</summary>
        [SendOnLogin]
        AugPoolSchoolFloor     = 50682,
        /// <summary>Pool tiers: the luminance value still needed to fill all seven to this tier's targets (schools at half).</summary>
        [SendOnLogin]
        AugPoolNeed            = 50683,
        /// <summary>Pool tiers: luminance value one kill adds in the first weekly band (0 = none).</summary>
        [SendOnLogin]
        AugPoolValuePerKill1   = 50684,
        /// <summary>Pool tiers: luminance value one kill adds in the second weekly band (0 = none).</summary>
        [SendOnLogin]
        AugPoolValuePerKill2   = 50685,
        /// <summary>T15+: kills per +1 on one attack school in the first band, rounded (0 = none).</summary>
        [SendOnLogin]
        AugHuntKillsPerSchool1 = 50686,
        /// <summary>T15+: kills per +1 on one attack school in the second band, rounded (0 = none).</summary>
        [SendOnLogin]
        AugHuntKillsPerSchool2 = 50687,
        /// <summary>Where Creature started this tier (this tier's Creature gate) - the card's bar runs from here to the target.</summary>
        [SendOnLogin]
        AugPoolEntryCreature   = 50688,
        /// <summary>Where Item, Life and (pool tiers) the attack schools started this tier.</summary>
        [SendOnLogin]
        AugPoolEntryItem       = 50689,
        /// <summary>Pool tiers: the luminance value of the whole tier, entry to target (schools at half); 0 elsewhere.</summary>
        [SendOnLogin]
        AugPoolTierValue       = 50690,
        /// <summary>The kill roll (mode 3): the share of hits that go to the attack skills, per mille (800 = 80%, 'rollattack'); 0 elsewhere.</summary>
        [SendOnLogin]
        AugRollAttackPermille  = 50691,
        /// <summary>T15+ attack skills past both weekly bands (owner 2026-12-03: no hard stop for them, the slowdown stays): kills
        /// per +1 on one attack school there, rounded (the second band's pace); the kill roll (mode 3): its 1 in N for the rest of
        /// the week, where only a hit that picks an attack skill counts. 0 = none past the bands ('/zonecontrol triune skillstop
        /// on', no second-band pace, 'rollattack 0' under the kill roll, the tier done, or no skill can grow here).</summary>
        [SendOnLogin]
        AugHuntSchoolsPastBands = 50692,
        /// <summary>The T15+ kill roll (mode 3) with Creature / Item / Life on a weekly pace of their own (owner 2026-12-04,
        /// '/zonecontrol triune cilpace'): kills per Creature / Item / Life reward in the first band, rounded. The roll's odds
        /// (AugHuntKillsPerReward1 / 2) then grow the attack skills only. 0 = Creature / Item / Life ride the roll (or the tier
        /// is done).</summary>
        [SendOnLogin]
        AugHuntCilKillsPerReward1 = 50693,
        /// <summary>The same in the second band, rounded (0 = none there).</summary>
        [SendOnLogin]
        AugHuntCilKillsPerReward2 = 50694,
        // Levelled charm coin ledger (owner 2026-10-24): the PLAYER keeps the Prestige Coins put into each levelled charm
        // with Charm Infusion Gems; the level (1-100) is worked out from them by the charm's live price curve, so a retune
        // re-levels everyone without touching what they spent. The charm item only shows the level (PropertyInt.CharmLevel
        // is mirrored from this). Ids in this lane's 512xx block (until 2026-10-24 they held the level itself; charms were
        // never on the live server, so nothing is converted).
        /// <summary>Prestige Coins put into the Split Arrow charm (0 / unset = level 1).</summary>
        SplitArrowCharmCoins     = 51200,
        /// <summary>Prestige Coins put into the Chain charm.</summary>
        ChainCharmCoins          = 51201,
        /// <summary>Prestige Coins put into the Pandemic charm.</summary>
        PandemicCharmCoins       = 51202,
        /// <summary>Prestige Coins put into the Improved Cleave charm.</summary>
        ImprovedCleaveCharmCoins = 51203,
        /// <summary>Prestige Coins put into the Armor Breaker charm (dual wield, 2026-10-21).</summary>
        ArmorBreakerCharmCoins   = 51204,
        /// <summary>Prestige Coins put into the Shield Arc charm (shield, 2026-10-21).</summary>
        ShieldArcCharmCoins      = 51205,
        /// <summary>Prestige Coins put into the Bounty Hunters Charm (2026-12-13; 0 / unset = level 0, no discount).</summary>
        BountyHuntersCharmCoins = 51206,

        /// <summary>Blacksmithing: Unix time (seconds) until which PropertyInt.ForgeDyePreview is the colour drawn.</summary>
        ForgeDyePreviewUntil    = 52000,

        /// <summary>
        /// Server-only (no SendOnLogin): unassigned XP earned past the long.MaxValue cap of AvailableExperience, moved back
        /// into AvailableExperience as XP is spent (Player_Xp). 51300, free in EVERY Property enum.
        /// </summary>
        OverflowExperience      = 51300,

        /// <summary>
        /// Server-only (no SendOnLogin): QB Deeds - the character's QB (the account's quest-bonus
        /// count) as last read, saved at login and on every quest stamp. The Deeds level. 56000, free in EVERY Property enum,
        /// every branch and the shard DBs.
        /// </summary>
        DeedsQb          = 56000,

        /// <summary>
        /// Server-only: Personal Lifestone - unix time (seconds) when this character may use the item again.
        /// Real time, so the cooldown keeps running while logged out (a cooldown enchantment would only
        /// tick while online). 59100, free in EVERY Property enum, every branch and the DBs (2026-11-14).
        /// </summary>
        PersonalLifestoneNextUse = 59100,

        /// <summary>
        /// Server-only: Player market - id of the last market wallet deposit/withdraw this character's bank took part in.
        /// Saved together with the bank in the same character row, so after a crash the market can tell whether a
        /// deposit or withdrawal reached the database. 59600, free in EVERY Property enum and every branch (2026-12-08).
        /// </summary>
        MarketLastOpId = 59600,
        /// <summary>Account Vault (2026-10-28): on an ACCOUNT Vault Page, the account id that owns it. Server-only.</summary>
        VaultAccount     = 50700,

        // Pet Bonding System (Combat Pet Devices) — [AssessmentProperty] for identify + plugin PublicUpdateProperty*
        /// <summary>Current bond XP toward next level on a PetDevice.</summary>
        [AssessmentProperty]
        PetBondXp              = 9050,
        /// <summary>Total lifetime bond XP on a PetDevice.</summary>
        [AssessmentProperty]
        PetBondXpTotal         = 9051,
        /// <summary>Character ID the PetDevice is attuned/bonded to (stable DB character id).</summary>
        [AssessmentProperty]
        PetBondAttunedCharacterId = 9052,
    }
}
