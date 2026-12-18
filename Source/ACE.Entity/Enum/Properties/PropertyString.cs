namespace ACE.Entity.Enum.Properties
{
    // No properties are sent to the client unless they featured an attribute.
    // SendOnLogin gets sent to players in the PlayerDescription event
    // AssessmentProperty gets sent in successful appraisal
    public enum PropertyString : ushort
    {
        Undef                           = 0,
        [SendOnLogin]
        Name                            = 1,
        /// <summary>
        /// default "Adventurer"
        /// </summary>
        Title                           = 2,
        Sex                             = 3,
        HeritageGroup                   = 4,
        [SendOnLogin]
        [AssessmentProperty]
        Template                        = 5,
        AttackersName                   = 6,
        [AssessmentProperty]
        Inscription                     = 7,
        [AssessmentProperty]
        ScribeName                      = 8,
        VendorsName                     = 9,
        [AssessmentProperty]
        Fellowship                      = 10,
        MonarchsName                    = 11,
        LockCode                        = 12,
        KeyCode                         = 13,
        [AssessmentProperty]
        Use                             = 14,
        [AssessmentProperty]
        ShortDesc                       = 15,
        [AssessmentProperty]
        LongDesc                        = 16,
        ActivationTalk                  = 17,
        UseMessage                      = 18,
        ItemHeritageGroupRestriction    = 19,
        PluralName                      = 20,

        [AssessmentProperty]
        MonarchsTitle                   = 21,
        ActivationFailure               = 22,
        [AssessmentProperty]
        ScribeAccount                   = 23,
        TownName                        = 24,
        [AssessmentProperty]
        CraftsmanName                   = 25,
        UsePkServerError                = 26,
        ScoreCachedText                 = 27,
        ScoreDefaultEntryFormat         = 28,
        ScoreFirstEntryFormat           = 29,
        ScoreLastEntryFormat            = 30,
        ScoreOnlyEntryFormat            = 31,
        ScoreNoEntry                    = 32,
        Quest                           = 33,
        GeneratorEvent                  = 34,
        PatronsTitle                    = 35,
        HouseOwnerName                  = 36,
        QuestRestriction                = 37,
        [AssessmentProperty]
        AppraisalPortalDestination      = 38,
        [AssessmentProperty]
        TinkerName                      = 39,
        [AssessmentProperty]
        ImbuerName                      = 40,
        HouseOwnerAccount               = 41,
        DisplayName                     = 42,
        [AssessmentProperty]
        DateOfBirth                     = 43,
        ThirdPartyApi                   = 44,
        KillQuest                       = 45,
        [Ephemeral]
        Afk                             = 46,
        [AssessmentProperty]
        AllegianceName                  = 47,
        AugmentationAddQuest            = 48,
        KillQuest2                      = 49,
        KillQuest3                      = 50,
        UseSendsSignal                  = 51,

        [AssessmentProperty]
        GearPlatingName                 = 52,

        PCAPRecordedCurrentMotionState  = 8006,
        PCAPRecordedServerName          = 8031,
        PCAPRecordedCharacterName       = 8032,

        AllegianceMotd = 9001,
        AllegianceMotdSetBy = 9002,
        AllegianceSpeakerTitle = 9003,
        AllegianceSeneschalTitle = 9004,
        AllegianceCastellanTitle = 9005,
        GodState = 9006,
        TinkerLog = 9007,

        // Monster Capture System - POC
        CapturedCreatures = 9008,
        CapturedCreatureName = 9009,
        CapturedItems = 9010,
        CapturedObjDescAnimParts = 9011,   // Serialized AnimPartChanges
        CapturedObjDescPalettes = 9012,    // Serialized SubPalettes
        CapturedObjDescTextures = 9013,    // Serialized TextureChanges
        FriendTypeString = 9014,
        FoeTypeString = 9015,
        FriendlyQuestString = 9016,
        /// <summary>
        /// Optional custom message sent when a cast is blocked by nearby spell suppression.
        /// Supports {school} and {source} placeholders.
        /// </summary>
        SpellSuppressionMessage = 9017,

        /// <summary>
        /// A pet name the owner requested with @pet-name and staff approved. Authoritative: the summon path
        /// uses it verbatim and never strips or rebuilds it, so a legitimate possessive in the player's own
        /// name survives ("Bob's Burgers" summons as "Owner's Bob's Burgers"). Absent on every device that
        /// has not been renamed, in which case the capture-derived name and its owner-prefix cleanup apply.
        /// </summary>
        PetCustomName = 9018,

        /// <summary>Zone Control live stat resolution (2026-08-22): the GRADE record of every ZC line on the
        /// piece - "key:grade;key:grade;..." with grade 0-1000 (where in the band it rolled); legacy c1..c4
        /// entries are the retired core four, still resolved on their own window so an old piece keeps its value. The retail Gear* / AL / 502xx props are a CACHE resolved from this against the live ladder.
        /// See ZoneStatResolver.</summary>
        // Renamed from ZcLines 2026-08-24: the in-game appraisal calls this exact record "Cantrips:"
        // (AppraiseInfo.ModifierSectionHeader), so "lines" was internal vocabulary. The ID is what
        // persists - 50100 is unchanged, so the 19 already-stamped items are untouched.
        ZcModifiers = 50100,

        /// <summary>Zone Control (2026-10-05): what TINKERING added on top of the record, for the props a Tier 11+ piece
        /// re-stamps from its record (ArmorLevel, the Gear* / 502xx line ints) - "propId:delta;propId:delta". The resolver
        /// adds it back, so a Steel tinker shows in the appraisal and survives a re-stamp. Server-only. See ZoneStatResolver.</summary>
        ZcTinkerBonus = 50101,

        // Blacksmithing properties live at 52000+ in every property type (renumbered 2026-10-05: the first numbers,
        // taken next to the newest ones in use, collided with properties added on master the same week).
        /// <summary>Blacksmithing hone levels: "line:levels:delta;..." (ForgeMath.ForgeLine number, level count, and the exact
        /// amount those levels added to the stat, invariant culture). The delta is stored rather than recomputed so a later
        /// change to the per-level step can never mis-read an already honed weapon.</summary>
        ForgeHoneLevels = 52000,

        /// <summary>Room Assign (RoomAssignManager): every one-player room, on one line -
        /// "room|0xCELL [x y z] qw qx qy qz|0xCELL,0xCELL;room|...". On a Portal or PressurePlate WEENIE it makes that
        /// weenie a room source. Server-only - not an assessment property, so it is never sent to a player.
        /// Owner range 50000+ (moved off 9018 - upstream took that id for PetCustomName).</summary>
        RoomAssignRooms = 50500,

        /// <summary>Bounty (owner 2026-09-23), on a room-source WEENIE: the dungeon's rewards -
        /// "on;#nextId;wcid|amount|kills|minutes|id;..." (on = 1/0). Server-only. See BountyConfig.Format.
        /// Renamed from RoomAssignKillReward 2026-09-26 - the ID is what persists, so stored rows are unaffected.</summary>
        RoomAssignBounty = 50504,

        /// <summary>Bounty, on a CHARACTER: kills counted and the last award, per area and reward - "area#rId|kills|lastUnix;..."
        /// (area = "zone:name", "dungeon:WCIDvVARIATION" or "zonewide", rId = the reward's permanent ID). Kept on the
        /// character so a relog or a restart can neither reset the cooldown nor lose progress. Server-only.
        /// Renamed from KillRewardProgress 2026-09-26 - the ID is what persists.</summary>
        BountyProgress = 50505,

        /// <summary>Bounty, on a CHARACTER: rewards earned while the pack was full - "wcid:amount;..." - handed over as soon as
        /// there is room (checked on the player heartbeat). Never dropped. Server-only.
        /// Renamed from KillRewardOwed 2026-09-26 - the ID is what persists.</summary>
        BountyOwed = 50506,

        /// <summary>Dressing Room (2026-10-05), on a CHARACTER: the locked-in look, as JSON - the appearance of each
        /// sacrificed piece (clothing table, colour, layering) and how many times each wear slot has been locked, which
        /// sets the next fee. Drawn in place of the real gear by Creature.CalculateObjDesc. Server-only - not an assessment
        /// property, so it is never sent to a player. See DressingRoomLook.</summary>
        DressingRoomLook = 53000,

        /// <summary>Tier rewards (owner 2026-10-24), on a CHARACTER: the decimal part of kill-task progress earned from T11+ Zone
        /// Control kills, per quest - "questname|base|fraction;..." (base = the quest's NumTimesCompleted when the fraction was
        /// saved; a fraction whose base no longer matches is stale and ignored). Cleared whenever the quest restarts. Server-only.</summary>
        KillTaskFractions = 57000,

        /// <summary>Item rename (owner 2026-10-30), on a WEAPON: the name it had before its first staff-approved @item-name
        /// rename. Set once and never overwritten, so a second rename still remembers the true original. Its presence also
        /// marks the name as player-chosen, so nothing rewrites it (an element change keeps it). Shown in the appraisal.</summary>
        OriginalItemName = 60000,

        // REFLECTION BOSS ids: 59200+ (moved 2026-11-10 from 58000-58001 here and 58000-58004 in PropertyInt, which sit in
        // the Zone loot property block 58000-58999, ZoneLootProps). Weenies set ReflectionLives / Wcid / DamageRatingStep /
        // Pick (int), HealthStep / RewardStep (float) and NameFormat (string) under these ids; the old 580xx rows do nothing now.

        /// <summary>Reflection boss (2026-11-04): the player GUIDs already copied by this chain of lives, comma-separated
        /// hex. Set at runtime and carried from life to life, so no player is copied twice.</summary>
        ReflectionCopied = 59200,

        /// <summary>Reflection boss, on a MONSTER weenie: the respawn's name, with %s for the player's name. Unset =
        /// "%s's Reflection".</summary>
        ReflectionNameFormat = 59201,

        /// <summary>Item bounties (2026-11-10), on the CHARACTER: the bounties going, slots #1-#4, up to #10 as the ledger grows (keys "1".."10"; R1, R2, B1,
        /// B2 before the 2026-11-12 Bounty Ledger rework, still read as #1-#4), one entry per filled slot (ItemBounties.cs owns
        /// the format). 57700, free in EVERY Property enum.</summary>
        ItemBountySlots = 57700,

        /// <summary>Item bounties, on a bounty ITEM (Species): the target's display name in the plural, e.g. "Banderlings".
        /// Unset = the CreatureType's name plus "s". 57701, free in EVERY Property enum.</summary>
        ItemBountyTargetName = 57701,

        /// <summary>Item bounties, on the CHARACTER: what the Bounty Tracker UB script draws - every slot with its progress,
        /// reward name and icon ids (ItemBounties.BuildDisplay owns the format). Sent to the owner's client whenever it
        /// changes and at login, so the window updates without a single chat line; /bounty stays the text view. 57702.</summary>
        [SendOnLogin]
        ItemBountyDisplay = 57702,

        /// <summary>Item bounties, on a bounty ITEM (owner 2026-11-10): a REGION below T11 instead of a tier - "vod" (Valley of
        /// Death) or "t10" (Thaelaryn Island), the keys of ZoneControlManager.BountyRegions. Only kills there count (any layer
        /// below T11, every kill in full), it drops only there, and ItemBountyTier is ignored. Unset = a T11+ tier bounty. 57703.</summary>
        [AssessmentProperty]
        ItemBountyRegion = 57703,

        /// <summary>Item bounties, on a MYSTERY bounty weenie (ItemBountyMystery flag 2; owner 2026-11-10): the NAME of the Zone
        /// Control reward table its reward is rolled from when the bounty is done, e.g. "mystery" ("mystery.t15" / "mystery.vod"
        /// override it at that place). The rewards and weights live in Zone Control (/zonecontrol bountytable), never on the
        /// weenie, so the admins can change them live for every mystery bounty already out there. 57704.</summary>
        ItemBountyRewardTable = 57704,

        /// <summary>Personal Lifestone (2026-11-14), server-only: the exact spot a personal stone set this character's death
        /// point to ("CELL x y z variation"). The death point counts as personal only while it still matches.</summary>
        PersonalLifestoneAttuneSpot = 59100,
        /// <summary>Personal Lifestone (2026-11-14), server-only: the spot a personal stone set this character's Lifestone Tie to.</summary>
        PersonalLifestoneTieSpot = 59101,
        /// <summary>Triune retire (owner 2026-11-22), on a CHARACTER: what the one-time login move added onto the augmentation
        /// counts and which old counters it removed (AugMove owns the format). Its presence = moved; gates that still name a
        /// retired counter read its old value. Server-only. 50667 (PropertyString ids are their own table: PropertyInt64 50667 = AugRollTier is a different property).</summary>
        TriuneMoveRecord = 50667,

        /// <summary>Quest-gated objects (2026-11-25), on a WORLD OBJECT: a quest name. The object is sent only to players who
        /// hold that stamp with its timer still running (a quest with min_Delta 0: who hold the stamp at all); nobody else's
        /// client gets it, so it doesn't draw for them and their client doesn't collide with it. The server-side object is
        /// unchanged: it still blocks server-driven movement (creatures, pets) unless the weenie is ethereal, and its
        /// broadcasts still go out. Admin vision sees it always. Player_Tracking owns the rule; a quest
        /// stamp or erase, and the player heartbeat (timers running out), show or hide it. 59300, free in EVERY Property enum.</summary>
        VisibleWithQuest = 59300,

        /// <summary>Community goals (2026-11-29), on an NPC: the id of the community goal it serves (CommunityGoalManager). Items
        /// handed to it go to that goal (every item of a stack counted) instead of its Give emotes, and using it shows the
        /// goal's progress before its Use emotes run. Server-only. 59400, free in EVERY Property enum.</summary>
        CommunityGoalId = 59400,

        /// <summary>Augmentation gems (PR #662), on a CHARACTER: earned gems the server holds for this character because they
        /// could not be handed over - it was offline when they came (a delayed hand-off, or a kill credit that ran after its
        /// logout), its pack was full with nowhere to drop them, or the gem could not be made. Given at its next login
        /// (AugGems.PayOwedSoon). "wcid:tier:count" entries joined by ';' - AugGems owns the format (ParseOwed / OwedText).
        /// Server-only. 59500, free in EVERY Property enum.</summary>
        AugGemsOwed = 59500,

        /// <summary>Account Vault (2026-10-28): on a storage page, the name its owner gave it (/storage name 3 Bows). Server-only.</summary>
        VaultPageLabel = 50704,

        /// <summary>Account Vault (2026-12-13): on a strongbox, what /storage sort puts in it, in the player's words (/storage rule 3 t16 bows;
        /// VaultManager.SortRules owns the words). Server-only. 50714, free in EVERY Property enum.</summary>
        VaultPageRule = 50714,
    }
}
