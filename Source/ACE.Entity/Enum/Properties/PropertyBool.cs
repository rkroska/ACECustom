namespace ACE.Entity.Enum.Properties
{
    public enum PropertyBool : ushort
    {
        // No properties are sent to the client unless they featured an attribute.
        // SendOnLogin gets sent to players in the PlayerDescription event
        // AssessmentProperty gets sent in successful appraisal

        Undef = 0,
        [Ephemeral]
        Stuck                            = 1,
        [AssessmentProperty]
        [Ephemeral]
        Open                             = 2,
        [AssessmentProperty]
        Locked                           = 3,
        RotProof                         = 4,
        AllegianceUpdateRequest          = 5,
        AiUsesMana                       = 6,
        AiUseHumanMagicAnimations        = 7,
        AllowGive                        = 8,
        CurrentlyAttacking               = 9,
        AttackerAi                       = 10,
        IgnoreCollisions                 = 11,
        ReportCollisions                 = 12,
        Ethereal                         = 13,
        GravityStatus                    = 14,
        LightsStatus                     = 15,
        ScriptedCollision                = 16,
        Inelastic                        = 17,
        [Ephemeral]
        Visibility                       = 18,
        Attackable                       = 19,
        SafeSpellComponents              = 20,
        [SendOnLogin]
        AdvocateState                    = 21,
        Inscribable                      = 22,
        DestroyOnSell                    = 23,
        UiHidden                         = 24,
        IgnoreHouseBarriers              = 25,
        HiddenAdmin                      = 26,
        PkWounder                        = 27,
        PkKiller                         = 28,
        NoCorpse                         = 29,
        UnderLifestoneProtection         = 30,
        ItemManaUpdatePending            = 31,
        [Ephemeral]
        GeneratorStatus                  = 32,
        [Ephemeral]
        ResetMessagePending              = 33,
        DefaultOpen                      = 34,
        DefaultLocked                    = 35,
        DefaultOn                        = 36,
        OpenForBusiness                  = 37,
        IsFrozen                         = 38,
        DealMagicalItems                 = 39,
        LogoffImDead                     = 40,
        ReportCollisionsAsEnvironment    = 41,
        AllowEdgeSlide                   = 42,
        AdvocateQuest                    = 43,
        [Ephemeral][SendOnLogin]
        IsAdmin                          = 44,
        [Ephemeral][SendOnLogin]
        IsArch                           = 45,
        [Ephemeral][SendOnLogin]
        IsSentinel                       = 46,
        [SendOnLogin]
        IsAdvocate                       = 47,
        CurrentlyPoweringUp              = 48,
        [Ephemeral]
        GeneratorEnteredWorld            = 49,
        NeverFailCasting                 = 50,
        VendorService                    = 51,
        AiImmobile                       = 52,
        DamagedByCollisions              = 53,
        IsDynamic                        = 54,
        IsHot                            = 55,
        IsAffecting                      = 56,
        AffectsAis                       = 57,
        SpellQueueActive                 = 58,
        [Ephemeral]
        GeneratorDisabled                = 59,
        IsAcceptingTells                 = 60,
        LoggingChannel                   = 61,
        OpensAnyLock                     = 62,
        [AssessmentProperty]
        UnlimitedUse                     = 63,
        GeneratedTreasureItem            = 64,
        IgnoreMagicResist                = 65,
        IgnoreMagicArmor                 = 66,
        AiAllowTrade                     = 67,
        [SendOnLogin]
        SpellComponentsRequired          = 68,
        [AssessmentProperty]
        IsSellable                       = 69,
        IgnoreShieldsBySkill             = 70,
        NoDraw                           = 71,
        ActivationUntargeted             = 72,
        HouseHasGottenPriorityBootPos    = 73,
        [Ephemeral]
        GeneratorAutomaticDestruction    = 74,
        HouseHooksVisible                = 75,
        HouseRequiresMonarch             = 76,
        HouseHooksEnabled                = 77,
        HouseNotifiedHudOfHookCount      = 78,
        AiAcceptEverything               = 79,
        IgnorePortalRestrictions         = 80,
        RequiresBackpackSlot             = 81,
        DontTurnOrMoveWhenGiving         = 82,
        NpcLooksLikeObject               = 83,
        IgnoreCloIcons                   = 84,
        AppraisalHasAllowedWielder       = 85,
        ChestRegenOnClose                = 86,
        LogoffInMinigame                 = 87,
        PortalShowDestination            = 88,
        PortalIgnoresPkAttackTimer       = 89,
        NpcInteractsSilently             = 90,
        [AssessmentProperty]
        Retained                         = 91,
        IgnoreAuthor                     = 92,
        Limbo                            = 93,
        [AssessmentProperty]
        AppraisalHasAllowedActivator     = 94,
        ExistedBeforeAllegianceXpChanges = 95,
        IsDeaf                           = 96,
        [Ephemeral][SendOnLogin]
        IsPsr                            = 97,
        Invincible                       = 98,
        [AssessmentProperty]
        Ivoryable                        = 99,
        [AssessmentProperty]
        Dyable                           = 100,
        CanGenerateRare                  = 101,
        CorpseGeneratedRare              = 102,
        NonProjectileMagicImmune         = 103,
        [SendOnLogin]
        ActdReceivedItems                = 104,
        Unknown105                       = 105,
        [Ephemeral]
        FirstEnterWorldDone              = 106,
        RecallsDisabled                  = 107,
        [AssessmentProperty]
        RareUsesTimer                    = 108,
        ActdPreorderReceivedItems        = 109,
        [Ephemeral]
        Afk                              = 110,
        IsGagged                         = 111,
        ProcSpellSelfTargeted            = 112,
        IsAllegianceGagged               = 113,
        EquipmentSetTriggerPiece         = 114,
        Uninscribe                       = 115,
        WieldOnUse                       = 116,
        ChestClearedWhenClosed           = 117,
        NeverAttack                      = 118,
        SuppressGenerateEffect           = 119,
        TreasureCorpse                   = 120,
        EquipmentSetAddLevel             = 121,
        BarberActive                     = 122,
        TopLayerPriority                 = 123,
        [SendOnLogin]
        NoHeldItemShown                  = 124,
        [SendOnLogin]
        LoginAtLifestone                 = 125,
        OlthoiPk                         = 126,
        [SendOnLogin]
        Account15Days                    = 127,
        HadNoVitae                       = 128,
        NoOlthoiTalk                     = 129,
        [AssessmentProperty]
        AutowieldLeft                    = 130,
        IsMule                           = 131,
        RandomizeSpawnTime               = 132,

        /* custom */
        LinkedPortalOneSummon            = 9001,
        LinkedPortalTwoSummon            = 9002,
        HouseEvicted                     = 9003,
        UntrainedSkills                  = 9004,
        [Ephemeral]
        IsEnvoy                          = 9005,
        UnspecializedSkills              = 9006,
        FreeSkillResetRenewed            = 9007,
        FreeAttributeResetRenewed        = 9008,
        SkillTemplesTimerReset           = 9009,
        FreeMasteryResetRenewed          = 9010,
        ExcludeFromLeaderboards          = 9011,
        IsVPHardcore                     = 9012,
        DisableCreate                    = 9013,
        CanEnrage                        = 9014,
        CanGrapple                       = 9015,
        CanAOE                           = 9016,
        EnragedHotspot                   = 9017,
        [AssessmentProperty]
        SplitArrows                      = 9030,
        IsSplitArrow                     = 9031,
        LastHitWasSplitArrow             = 9032,
        IsSplitArrowKill                 = 9033,
        [AssessmentProperty]
        IsCharm                          = 9040,
        AllowFriendlyPlayerDamage       = 9043,
        BreakPeaceOnHostileAction       = 9044,
        /// <summary>
        /// If TRUE on a weapon, allows multi-strike hits to each roll a proc with decay
        /// </summary>
        WeaponAllowMultiStrikeProcs      = 9035,
        /// <summary>
        /// If TRUE on a weapon, its cast-on-strike can proc on cleaved targets
        /// </summary>
        WeaponProcOnCleaveTargets        = 9036,

        // Monster Capture System - POC
        IsCaptureCrystal                 = 9037,
        IsCapturedAppearance             = 9038,
        /// <summary>
        /// PURPOSE:
        /// This property is designed for scenarios where precise damage control is needed.
        /// This is useful for retail quests such as Gerraine or capturing monsters below 20% health
        /// 
        /// WHAT IT DOES:
        /// - Only works for melee attacks
        /// - When enabled, this weapon is unaffected by damage calculations, modifiers, crits, and buffs
        /// - The damage range is fixed to the visible damage on the item
        /// - For example, a weapon with damage range 1-500 will always deal between 1-500 
        ///     damage, regardless of player stats, buffs, or target defenses.
        /// 
        /// WHEN TO USE:
        /// - On weapons specifically designed for monster capture/retail quests. Use sparingly.
        /// </summary>
        [AssessmentProperty]
        UseDamageCap                      = 9039,

        // Resonance Lens System (Second-Chance Shiny Capture)
        /// <summary>
        /// If TRUE, this lens is a Resonance Lens that grants a second-chance capture attempt
        /// after a failed shiny capture. Only usable once per failed shiny encounter.
        /// </summary>
        IsResonanceLens                   = 9041,

        /// <summary>
        /// If TRUE, this lens is Asheron's Lens which guarantees 100% capture success.
        /// Single-use, extremely rare item obtained by exchanging 5000 Flawed Siphon Lenses.
        /// </summary>
        IsGuaranteedCaptureLens           = 9042,
        /// <summary>If TRUE, item has unlimited uses and will never be consumed.</summary>
        [AssessmentProperty]
        InfiniteCharges                   = 9045,
        /// <summary>
        /// If TRUE, this world object suppresses configured spell schools even when not awake/aggro.
        /// </summary>
        IsPassiveSpellSuppressor          = 9046,

        /// <summary>Combat pet essence: bond attunement enabled for this device.</summary>
        [AssessmentProperty]
        PetBondAttuned                   = 9047,
        /// <summary>Combat pet uses captured creature weapon appearance/skin.</summary>
        CombatPetCaptureSkinWeapon       = 9048,
        /// <summary>While active (Summon Essence Refill charm WCID 78780030), opt-in for per-charge pyreal refill on summon. See docs/ADMIN_PET_SUMMON_CHARMS.md.</summary>
        PetDevicePyrealAutoRefillEnrolled = 9049,
        /// <summary>
        /// Player preference: show a chat notification when a kill drop awards Savage Echo.
        /// Default OFF — players opt in via @echo-notify. Prevents spam during long hunts.
        /// </summary>
        ShowPetEchoDrops                  = 9050,

        /// <summary>Combat pet essence: has been neutered/spayed to prevent breeding (server/custom).</summary>
        [AssessmentProperty]
        PetNeutered                       = 9051,

        // -- ILT Ability Charm System (50000-50099) ---------------------------------
        /// <summary>On an ability charm item: marks it as an ability-granting charm.</summary>
        IsAbilityCharm   = 50000,
        /// <summary>On an ability charm item: true when the charm has been activated/consumed.</summary>
        IsCharmActivated = 50001,
        /// <summary>On an ability charm item: true for limited trial charms that expire.</summary>
        IsTestCharm      = 50002,

        // -- ILT Ability Flags - players (50010+) ------------------------------------
        /// <summary>Player has the Mana Barrier ability active (absorbs damage using mana).</summary>
        HasManaBarrier   = 50010,

        /// <summary>ILT Skill #2: Melee attacks cost stamina for bonus damage.</summary>
        HasHeavySwing = 50011,

        /// <summary>ILT Skill #3: Missile/bow attacks cost stamina for bonus damage.</summary>
        HasHeavyDraw = 50012,

        /// <summary>ILT Skill #4: Magic attacks cost mana for bonus damage.</summary>
        HasFocusedCasting = 50013,
        HasChaining       = 50014,
        HasRepeater       = 50015,
        HasBloodLetting   = 50017,

        /// <summary>ILT Skill #16: Spells are cast without consuming components while charm is in inventory.</summary>
        HasInfiniteCasting = 50028,

        /// <summary>ILT Player Pref: Show [Overkill] suffix on kill/death messages. Default ON.</summary>
        ShowOverkill = 50029,

        /// <summary>Player has Asheron's Favor active — permanently maintains Asheron's Lesser Benediction (+Health) and Blackmoor's Favor (+Natural Armor).</summary>
        HasAsheronsFavor = 50030,

        /// <summary>ILT Skill #18: Imbue success chance is increased while charm is in inventory.</summary>
        HasArtisanCharm  = 50031,

        /// <summary>ILT Skill #19: Tectonic Rifts I/II are redirected to Rocky Shrapnel while charm is active (requires Rocky Shrapnel learned).</summary>
        HasShrapnelCharm = 50032,

        /// <summary>ILT Skill #20: Tectonic Rifts I is redirected to Ring of Unspeakable Agony while charm is active (requires Agony learned). Rocky Shrapnel takes priority if both charms are active.</summary>
        HasAgonyCharm    = 50033,

        /// <summary>ILT Player Pref: Use classic physics-collision ring spell behavior (can multi-hit through positioning). Default OFF = new guaranteed AOE system.</summary>
        ClassicRingAoe   = 50034,

        /// <summary>Player has Penta Cast active — Streak, Arc, and Bolt spells hit up to 5 distinct targets in alternating proximity order.</summary>
        HasPentaCast     = 50035,

        /// <summary>ILT Skill #21: When an arrow hits an enemy, casts a damage-type-matched ring spell centered on the target.</summary>
        HasExplosiveArrowCharm = 50036,

        /// <summary>ILT Skill #22: Melee attacks scan target resistances, override damage to weakest element, and dynamically match weapon rends.</summary>
        HasPrismaticStrike = 50037,

        /// <summary>While active (Universal Summoning Mastery charm WCID 78780031), bypass PetDevice vs player PropertyInt 362 check. Does not change player mastery 362. See docs/ADMIN_PET_SUMMON_CHARMS.md.</summary>
        HasUniversalSummoningMastery = 50038,

        /// <summary>Player has the Fork Charm active — Streak, Arc, and Bolt projectiles fork to nearby enemies on hit.</summary>
        HasForkCharm = 50039,

        /// <summary>Player is in unkillable developer mode.</summary>
        IsUnkillable = 50041,

        /// <summary>Player has adminvision toggled on and it persists across sessions.</summary>
        PersistentAdminvision = 50042,

        /// <summary>If TRUE on a monster, it can receive the "Empowered" prefix when near an IsEmpowerSource creature.</summary>
        CanBeEmpowered = 50043,

        /// <summary>If TRUE on a monster, it grants the "Empowered" prefix to nearby CanBeEmpowered creatures within 20m.</summary>
        IsEmpowerSource = 50044,

        /// <summary>Runtime state set by the aura system while a CanBeEmpowered monster is near its boss.
        /// Damage bonuses key off this, never off the display name (retail mobs are legitimately named "Empowered ...").</summary>
        IsEmpowered = 50045,

        /// <summary>TEST HOOK: if TRUE, the v11+ endgame combat systems (percent-HP floor, vuln compression,
        /// damage-taken mitigation, per-tier scaling, attack-skill floor) treat this creature as endgame even
        /// when spawned at a non-endgame variation (0). Lets a test dummy be spawned in a NORMAL landblock —
        /// where /createinst /removeinst /reload-landblock work reliably — instead of the fragile variation layer.
        /// Variation simulated = PropertyInt.EndgameForcedVariation (unset, or below 11, resolves to v11).
        /// Never set on real mobs; rift creatures have it stripped at spawn (RiftScaling).</summary>
        ForceEndgameSystems = 50046,

        /// <summary>ZONE SCALER opt-out: if TRUE on a monster, the Zone Scaler leaves it untouched (keeps its
        /// weenie stats/loot) even inside a scaled zone/landblock. Set on event NPCs, vendors, quest mobs, or any
        /// creature that must not be auto-scaled. Default (unset) = the mob IS scaled by any matching zone profile.</summary>
        ExemptFromZoneScaling = 50047,

        /// <summary>ZONE CONTROL rank flags (owner block, 2026-08-21): authored in ace_world on the Tou Tou
        /// mobs (ZcRankFlags_2026-08-21.sql). Boss / leader multiply the per-kill slot-special odds
        /// (special_boss_mult / special_leader_mult); minion is the explicit baseline marker.</summary>
        IsZcBoss = 50048,
        IsZcLeader = 50049,
        IsZcMinion = 50050,

        /// <summary>ZONE CONTROL opt-out for the pct-HP-damage slot special (key 44): TRUE = this creature
        /// takes no flat pct-of-max-HP add. Only mobs carrying a zone profile are eligible in the first
        /// place; this bool exempts a zone boss from it.</summary>
        ZcPctHpImmune = 50051,

        /// <summary>FORGE-ONLY "slayer of all creatures" (owner 2026-09-01): TRUE = the weapon's SlayerDamageBonus
        /// applies against EVERY target regardless of CreatureType (WorldObject_Weapon.GetWeaponCreatureSlayerModifier;
        /// still subject to the weapon zone lock). Set only by /wsforge (cards:premade, or slayertype=all) on test
        /// weapons; the drop path (ZoneLootMutator.TrySpecialRolls) attunes to the killed monster's kind and must
        /// never set this. Appraisal reads "All Creatures Slayer".</summary>
        SlayerAllCreatures = 50052,

        /// <summary>Combat pet device is designated as a Stud (10 daily breeding charges).</summary>
        [AssessmentProperty]
        PetIsMaleOverride = 50053,

        /// <summary>Bred combat pet essence that has not yet reached adulthood (server/custom).</summary>
        [AssessmentProperty]
        PetIsJuvenile = 50054,

        /// <summary>Chromatic Catalyst is active on this pet device, ensuring high-saturation/vibrant palette mutations on next breed.</summary>
        [AssessmentProperty]
        PetChromaticCatalystActive = 50055,

        /// <summary>The mating guardian bound to this pet device has been weakened by an Offering of Subjugation (server/custom).</summary>
        [AssessmentProperty]
        PetGuardianWeakened = 50056,

        /// <summary>
        /// Only combat pets can damage this creature: players, other monsters and everything else do nothing (server/custom).
        /// Set on a generator, it is copied to everything the generator spawns, so nested generators pass it down too.
        /// </summary>
        OnlyCombatPetsCanDamage = 50057,

        /// <summary>Zone Control (owner 2026-10-03): this creature takes NO damage from Rocky Shrapnel (6152) or Ring of
        /// Unspeakable Agony (2673) - the two fast-casting bludgeon rings the Shrapnel / Agony charms give players. Works on
        /// any monster anywhere (it is checked on the target itself); the zone stat immune_shrapnel_agony does the same per
        /// zone / tier / rank / wcid. Server-only. 50058 is taken on test/integration (IsTestFiller).</summary>
        ZcImmuneShrapnelAgony = 50059,

        /// <summary>
        /// Set on a generator: every creature it spawns gets NoCorpse, so it leaves no corpse when it dies (server/custom).
        /// Nested generators inherit it and pass it down to their own spawns. The spawned creatures carry the flag too,
        /// and drop nothing when they die: no death treasure, no create list items, no wielded items.
        /// </summary>
        GeneratorNoCorpse = 50060,

        /// <summary>Player has the Universal Quiver charm active (WCID 78780032): with the ammo slot empty, a bow, crossbow or
        /// atlatl fires the matching Infinite Deadly Prismatic ammo. See Player_UniversalQuiver.cs.</summary>
        HasUniversalQuiverCharm = 50061,

        /// <summary>Zone Control (owner 2026-10-13): a player's Destructive Curse does NOT cut the damage this creature deals
        /// (it still takes the Curse's own damage). The zone stat immune_curse_cut does the same per zone / tier / rank /
        /// wcid. Server-only. Numbered in this lane's own 512xx block, away from the ids other branches add.</summary>
        ZcImmuneCurseCut = 51200,

        /// <summary>On a player (owner 2026-10-13): the Split Arrow charm is active - a T11+ launcher fires extra arrows as
        /// if it carried Split Arrows (the higher of the charm's and the launcher's own numbers). Server-only.</summary>
        HasSplitArrowCharm = 51201,
        /// <summary>On a player (owner 2026-10-13): the Chain charm is active - a hand-cast war arc / bolt / streak jumps
        /// on from monster to monster. Server-only.</summary>
        HasChainCharm = 51202,
        /// <summary>On a player (owner 2026-10-13): the Pandemic charm is active - a ticking void DoT spreads to nearby
        /// monsters. Server-only.</summary>
        HasPandemicCharm = 51203,
        /// <summary>On a player (owner 2026-10-13): the Improved Cleave charm is active - melee cleave reaches further,
        /// all around, and at least the charm's number of extra targets. Server-only.</summary>
        HasImprovedCleaveCharm = 51204,
        /// <summary>On a player (owner 2026-10-21): the Armor Breaker charm is active - a dual wielder's hit ignores a share
        /// of the armor a monster has left after the weapon's own Armor Rend. Server-only. (51205 / 51206 are the Zone
        /// Control immunities below, so the new charms take 51207+.)</summary>
        HasArmorBreakerCharm = 51207,
        /// <summary>On a player (owner 2026-10-21): the Shield Arc charm is active - the shield guards a wider arc against
        /// monster attacks. Server-only.</summary>
        HasShieldArcCharm = 51208,
        /// <summary>On a player (owner 2026-12-13): the Bounty Hunters Charm is active - every item bounty started while it
        /// is on asks for fewer kills, by the charm's level (CharmSettingsManager.BountyHunters). Server-only.</summary>
        HasBountyHuntersCharm = 51209,
        /// <summary>Zone Control: the Pandemic charm never spreads a DoT ONTO this creature (a cast on it still lands).
        /// The zone stat immune_pandemic does the same per zone / tier / rank / wcid. Server-only.</summary>
        ZcImmunePandemic = 51205,
        /// <summary>Zone Control: the Chain charm never jumps ONTO this creature (a cast at it still hits). The zone stat
        /// immune_chain does the same per zone / tier / rank / wcid. Server-only.</summary>
        ZcImmuneChain = 51206,

        // Blacksmithing properties live at 52000+ in every property type (renumbered 2026-10-05: the first numbers,
        // taken next to the newest ones in use, collided with properties added on master the same week).
        /// <summary>Blacksmithing: on an NPC, makes it a forge smith. A weapon handed to it is never taken; the smith notes
        /// it as the main weapon, and the next one handed over is offered as a forge (ForgeService.HandleGive).</summary>
        ForgeSmith = 52000,

        /// <summary>Blacksmithing: on a world object, marks a grindstone. A weapon can only be honed near one.</summary>
        ForgeGrindstone = 52001,

        /// <summary>Blacksmithing: on a world object, marks a dye vat. A weapon can only be dyed near one.</summary>
        ForgeDyeVat = 52002,

        /// <summary>Blacksmithing: on a weapon whose binding was bought off. It trades freely until it is next wielded, which
        /// makes it Attuned and Bonded again and clears this.</summary>
        ForgeRebindOnWield = 52003,

        /// <summary>Room Assign, Zone Share (owner 2026-09-23): on a room-source WEENIE (the one carrying RoomAssignRooms), everyone
        /// standing in that dungeon shares kill XP, kill luminance and kill-task credit as if they were all in one fellowship.
        /// Server-only - not an assessment property. Numbered beside the other Room Assign properties (50500-50502).</summary>
        RoomAssignZoneShare = 50503,

        /// <summary>Auto fellowship (owner 2026-11-05): on a PLAYER, /autofellow off - they do not join the fellowship of an
        /// Auto Fellow area they walk into (ZoneFellowshipManager). Absent / false = on, the default. Server-only.</summary>
        AutoFellowOff = 50504,

        /// <summary>Salvage Bags (2026-10-02, code name Gear Essences): a Bag of Madness was used on this item; no bag works
        /// on it again. Server-only - not an assessment property.</summary>
        GearEssenceTainted = 51000,
        /// <summary>Salvage Bags: a bag has changed this item. The appraisal keeps the Modifiers block (and the Tainted line)
        /// on a piece a bag emptied. Server-only - not an assessment property.</summary>
        GearEssenceWorked = 51001,

        /// <summary>Dressing Room (2026-10-05): on an NPC WEENIE, marks a dressing room attendant. Using it offers to lock
        /// the pieces the player is wearing in as their look. Server-only - not an assessment property.</summary>
        DressingRoomAttendant = 53000,
        /// <summary>Dressing Room: on a CHARACTER, the player chose to show their real gear (/look hide). The saved look is
        /// kept. Server-only - not an assessment property.</summary>
        DressingRoomHidden = 53001,
        /// <summary>QB Deeds (2026-10-22): on a CHARACTER, the player turned the Deeds bonuses OFF (/deeds off). Missing = ON,
        /// so a character that never used the command has them. 56001, free in EVERY Property enum, every branch and the DBs.
        /// Server-only - not an assessment property.</summary>
        DeedsOff = 56001,

        /// <summary>Paragon Collector (2026-10-29): on an NPC, makes it a Paragon collector. A finished Paragon armor piece or
        /// weapon, or a finished Illuminated clothing / jewelry piece or Quiddity trinket, handed to it is offered for luminance
        /// in a Yes/No popup and destroyed on Yes (ParagonCollectorService.HandleGive). 56100, free in EVERY Property enum.
        /// Server-only - not an assessment property.</summary>
        ParagonCollector = 56100,

        // 51102 RareSunforger DELETED 2026-12-17 (owner): the Sunforger NPC never reached production. Leave the number unused.

        /// <summary>Bank lock (2026-11-20): on a CHARACTER, staff locked the bank (/banklock). No banked currency changes - nothing
        /// in, nothing out, by any path - and the bank reads as empty to the game until /bankunlock (BankLock.cs). 56300, free
        /// in EVERY Property enum. Server-only - not an assessment property.</summary>
        BankLocked = 56300,

        /// <summary>Market Broker (2026-12-10): on an NPC, a whole item handed to it goes into the giver's account market stash
        /// (MarketService.Stash), from where it is listed in chat or on the website. 56400, free in EVERY Property enum.
        /// Server-only - not an assessment property.</summary>
        MarketBroker = 56400,

        /// <summary>T11+ Slash Rending (2026-10-28): on a melee weapon whose Slashing/Piercing damage type was rewritten to
        /// Slashing only (ZoneSlashRendDamageType.Normalize). Tells a converted weapon from one that was always Slashing, so
        /// only converted weapons play slashes in place of thrusts. 59000, free in EVERY Property enum on master and the
        /// deeds branch, and outside the loot property block (58000-58999). Server-only - not an assessment property.</summary>
        ZcSlashPierceToSlash = 59000,

        /// <summary>Account Vault (2026-10-28): on an NPC WEENIE, marks a Vault Butler. Using it opens the storage plugin's
        /// window, or tells where the storage slot is. Server-only - not an assessment property.</summary>
        VaultButler = 50703,

        /// <summary>Account Vault (2026-10-28): on a strongbox, its name (PropertyString.VaultPageLabel) was given by /storage sort, not
        /// by the player - the next sort may change it. A strongbox the player named is left out of the sort. Server-only.</summary>
        VaultPageAutoLabel = 50705,

        /// <summary>Account Vault (2026-11-14): on a Storage Pack WEENIE, the pack adds a Personal Strongbox (this character's, attuned items)
        /// instead of an account strongbox. Server-only.</summary>
        VaultPackBound = 50708,

        // -- ILT Player UI Preferences -> see PropertyInt.DamageNumberFormat (50101) --
    }
}

