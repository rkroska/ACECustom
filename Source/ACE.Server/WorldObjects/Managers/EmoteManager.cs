using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

using ACE.Common;
using ACE.Common.Extensions;
using ACE.Database;
using ACE.Database.Models.Auth;
using ACE.DatLoader;
using ACE.Entity;
using ACE.Entity.Adapter;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Factories.Enum;
using ACE.Server.Managers;
using ACE.Server.Managers.TieredDungeons;
using ACE.Server.Network;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects.Entity;
using log4net;
using Position = ACE.Entity.Position;
using Spell = ACE.Server.Entity.Spell;

namespace ACE.Server.WorldObjects.Managers
{
    public class EmoteManager
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        // In-memory cache for server-first quest tracking to prevent race conditions
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ServerFirstQuestCache = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        private static readonly object ServerQuestLock = new object();

        public WorldObject WorldObject => _proxy ?? _worldObject;

        private readonly WorldObject _worldObject;
        private WorldObject _proxy;

        /// <summary>
        /// Returns TRUE if this WorldObject is currently busy processing other emotes. Going idle with no emotes left in
        /// flight (Nested 0) also ends the InqAccountQuest claims this object took (AccountQuestLimits.Claim): its emotes,
        /// reward and stamp included, are done. OnDeath and OnPortal clear IsBusy while emotes may still be in flight, so
        /// the claims stay until those have finished.
        /// </summary>
        public bool IsBusy
        {
            get => isBusy;
            set
            {
                isBusy = value;

                if (!value && Nested == 0)
                    ReleaseHeldAccountClaims();
            }
        }

        private bool isBusy;

        /// <summary>ILT: who the emotes in flight are for (0 = nobody, an idle motion): <see cref="TellIfBusy"/>.</summary>
        private uint busyWith;

        /// <summary>ILT: the kind of set and the quest or phrase those emotes started from: <see cref="TellIfBusy"/>, <see cref="TellIfAnswerLost"/>.</summary>
        private (EmoteCategory? category, string phrase) busyFrom;

        /// <summary>ILT: InqAccountQuest claims this object holds until its emotes have finished (created on first use).</summary>
        private List<AccountQuestLimits.Claim> heldAccountClaims;

        /// <summary>ILT: true while this object holds InqAccountQuest claims for the emotes it has in flight.</summary>
        private bool HoldsAccountClaims => heldAccountClaims != null && heldAccountClaims.Count > 0;

        /// <summary>ILT: ends the InqAccountQuest claims this object holds: the emotes that took them are over.</summary>
        private void ReleaseHeldAccountClaims()
        {
            if (!HoldsAccountClaims)
                return;

            foreach (var claim in heldAccountClaims)
                AccountQuestLimits.Release(claim);

            heldAccountClaims.Clear();
        }

        /// <summary>
        /// ILT: the InqAccountQuest claims of the emote chain whose step is running right now (null if it has none). An
        /// InqAccountQuest step adds its claim here, and the sets the step defers (EnqueueNestedSet) carry it on, so each
        /// chain acts only on its own claims: another emote set on the object (a ReceiveDamage, say) has none.
        /// </summary>
        private List<AccountQuestLimits.Claim> executingClaims;

        /// <summary>
        /// ILT: before each step of a chain holding InqAccountQuest claims. False when the chain must stop: a claim was
        /// taken over (its object left the world before the chain acted), or the chain's target has left the world to log
        /// out (Player.HasLeftWorldToLogOut, a normal logout or a forced logoff), so a stamp would no longer be saved
        /// (AccountQuestLimits.Abandon: released if the chain never acted, otherwise closed). Otherwise the claims can't be
        /// taken over from then on (AccountQuestLimits.TryAct), so what the step queues (a Give, a CastSpell) is covered too.
        /// </summary>
        private bool TryActOnChainClaims(List<AccountQuestLimits.Claim> chainClaims, WorldObject targetObject)
        {
            if (chainClaims == null || chainClaims.Count == 0)
                return true;

            if (targetObject is Player target && target.HasLeftWorldToLogOut)
            {
                AccountQuestLimits.Abandon(chainClaims);
                heldAccountClaims?.RemoveAll(chainClaims.Contains);
                return false;
            }

            return AccountQuestLimits.TryAct(chainClaims);
        }

        /// <summary>
        /// ILT: where this object's emotes stand, for a claim to follow (AccountQuestLimits.Claim.Chain), through a weak
        /// reference, so a claim left behind doesn't keep a destroyed object alive.
        /// </summary>
        private Func<AccountQuestLimits.ChainState> NewClaimChain()
        {
            var self = new WeakReference<EmoteManager>(this);
            return () => self.TryGetTarget(out var manager) ? manager.AccountClaimChain() : AccountQuestLimits.ChainState.Gone;
        }

        /// <summary>ILT: where this object's emotes stand, for the InqAccountQuest claims it takes (AccountQuestLimits.Claim).</summary>
        private AccountQuestLimits.ChainState AccountClaimChain()
        {
            if (Nested == 0)
                return AccountQuestLimits.ChainState.Finished;

            return WorldObject.IsDestroyed ? AccountQuestLimits.ChainState.Gone : AccountQuestLimits.ChainState.Running;
        }

        public int Nested { get; set; }

        /// <summary>
        /// When set to true, the current emote chain will abort before firing the next action.
        /// Used by GiveFromEmote/TryCreateForGive to halt the chain if an item cannot be delivered,
        /// preventing StampQuest from firing after a failed Give.
        /// </summary>
        public bool AbortEmoteChain { get; set; } = false;

        public bool Debug = false;
        private readonly HashSet<string> _singleLocalBroadcastsSent = new HashSet<string>();

        /// <summary>
        /// Last health percent observed by WoundedTaunt phase tracking. Used to edge-trigger
        /// health-banded phase emotes (EmoteCategory.WoundedTaunt) so that every band CROSSED
        /// by a damage event fires — including bands skipped by a large/overkill hit and the
        /// final band on a lethal blow. Seeded to full health; reset upward on heals so bands
        /// can re-arm if a boss is healed back above a threshold. See <see cref="TriggerWoundedTaunt"/>.
        /// </summary>
        private double _lastWoundedTauntHealthPercent = 1.0;

        public EmoteManager(WorldObject worldObject)
        {
            _worldObject = worldObject;
        }

        /// <summary>
        /// Augmentation gems snapshot Use-emotes onto item biota when spawned; world DB changes don't reach existing stacks.
        /// For luminance cost, read the live weenie row (GetWeenie) so <c>weenie_properties_emote_action.amount/percent</c> edits apply.
        /// If we cannot match a template action, we fall back to the biota snapshot (looks like "DB changes do nothing").
        /// Template matching requires the same emote <c>Type</c> as the runtime biota action (e.g. <see cref="EmoteType.PromptAddAugment"/> / 123).
        /// </summary>

        /// <summary>Verbose PromptAddAugment economy tracing (console + log file). Toggle: /modifybool prompt_add_augment_economy_console_debug true</summary>
        private static void AugmentEconomyTrace(string line)
        {
            if (!ServerConfig.prompt_add_augment_economy_console_debug.Value)
                return;
            var text = $"[AugmentEconomy] {line}";
            Console.WriteLine(text);
            log.Debug(text);
        }

        private static void DumpWeenieEmotesForAugmentEconomy(WorldObject augmentGem, Weenie weenie, PropertiesEmoteAction emoteFromBiota, string biotaMsg)
        {
            try
            {
                var wcfg = Common.ConfigManager.Config?.MySql?.World;
                AugmentEconomyTrace($"world DB (from config): host={wcfg?.Host} port={wcfg?.Port} database={wcfg?.Database}");
            }
            catch
            {
                AugmentEconomyTrace("world DB config: (unavailable)");
            }

            AugmentEconomyTrace($"cached template weenie: ClassId={weenie.WeenieClassId} ClassName={weenie.ClassName} WeenieType={weenie.WeenieType} | item wcid={augmentGem.WeenieClassId} (should match ClassId)");
            AugmentEconomyTrace($"runtime biota emote: Type={emoteFromBiota.Type} ({(EmoteType)emoteFromBiota.Type}) Message(len={emoteFromBiota.Message?.Length ?? 0})='{emoteFromBiota.Message}' Amount={emoteFromBiota.Amount} Percent={emoteFromBiota.Percent} DbRecordId={emoteFromBiota.DatabaseRecordId}");
            AugmentEconomyTrace($"compare key: biotaMsg(trimmed)='{biotaMsg}'");

            if (weenie.PropertiesEmote == null || weenie.PropertiesEmote.Count == 0)
            {
                AugmentEconomyTrace("weenie.PropertiesEmote: empty or null");
                return;
            }

            var setIdx = 0;
            foreach (var emoteSet in weenie.PropertiesEmote)
            {
                var ac = emoteSet.PropertiesEmoteAction?.Count ?? 0;
                AugmentEconomyTrace($"emoteSet[{setIdx}] category={(uint)emoteSet.Category} ({emoteSet.Category}) probability={emoteSet.Probability} quest='{emoteSet.Quest}' vendorType={emoteSet.VendorType} style={emoteSet.Style} actions={ac}");

                if (emoteSet.PropertiesEmoteAction == null)
                {
                    setIdx++;
                    continue;
                }

                var ai = 0;
                foreach (var a in emoteSet.PropertiesEmoteAction)
                {
                    var tmplMsg = a.Message?.Trim();
                    var typeCompat = a.Type == emoteFromBiota.Type;
                    var msgCompat = string.Equals(tmplMsg, biotaMsg, StringComparison.OrdinalIgnoreCase);
                    var candidate = typeCompat && msgCompat && emoteSet.Category == EmoteCategory.Use;
                    var msgDetail = msgCompat
                        ? "msg OK"
                        : $"msg MISMATCH template(len={tmplMsg?.Length ?? 0})='{tmplMsg}' vs runtime(len={biotaMsg?.Length ?? 0})='{biotaMsg}'";

                    AugmentEconomyTrace($"  action[{ai}] type={a.Type} ({(EmoteType)a.Type}) delay={a.Delay} extent={a.Extent} amount={a.Amount} percent={a.Percent} templateMsg='{a.Message}'");
                    AugmentEconomyTrace($"           typeCompat={typeCompat} msgCompat={msgCompat} ({msgDetail}) useCategory={(emoteSet.Category == EmoteCategory.Use)} => candidate={candidate}");

                    ai++;
                }

                setIdx++;
            }
        }

        /// <summary>
        /// Hard caps on purchasable luminance augmentations, per school. Specialize's 266 is exact:
        /// specializing every skill that counts toward the 70-credit limit costs 336 credits for all
        /// heritages (portal.dat SkillTable, incl. the universal Arcane Lore 6->2 adjustment) - 70 base.
        /// </summary>
        private static readonly Dictionary<string, long> AugmentationCaps = new Dictionary<string, long>
        {
            { "Creature", 6000 },
            { "Item", 4000 },
            { "Life", 4000 },
            { "War", 4000 },
            { "Void", 4000 },
            { "Melee", 4000 },
            { "Missile", 4000 },
            { "Duration", 4000 },
            { "Summon", 4000 },
            { "Specialize", 266 },
        };

        /// <summary>
        /// The four attack school gem emote prefixes (War / Void / Melee / Missile). Since 2026-11-22 (Triune retire) only an
        /// EARNED +1 gem does anything (AugGems.TryUse); the school charms are keepsakes and nothing reads them here.
        /// </summary>
        private static readonly HashSet<string> SchoolGemPrefixes = new HashSet<string> { "Wrath", "Nether", "Steel", "TrueShot" };

        /// <summary>What a retired gem (Triune, an unstamped attack school gem) says when used (owner 2026-11-22). It stays put.</summary>
        private const string RetiredGemLine = "This gem is no longer used. Its power now lives in your augmentations.";

        /// <summary>
        /// Checked both when the gem is used and again inside the confirmation callback (before any
        /// luminance is spent), because the count can change between prompt and confirm. Refuses a buy past the cap, and
        /// (owner 2026-12-05) a buy of an aug the player still carries earned gems for: the gems go first.
        /// </summary>
        private static bool CheckAugmentationCap(Player player, string school, long currentCount, int augCount)
        {
            var cap = AugmentationCaps[school];
            // one stat (owner 2026-11-22): the count already holds everything earned from kills and gems, so luminance buys
            // stop at the cap however the count got there - and nothing ever lowers a count above it
            if (currentCount + augCount > cap)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You cannot use this gem: adding {augCount} would take you past the {school} augmentation cap of {cap:N0}. You currently have {currentCount:N0}.", ChatMessageType.Broadcast));
                return false;
            }

            // earned gems first: the T11-T14 pool valued each carried gem at the slot it fills as if used, so a buy made under them
            // would push them up into dearer slots (AugGems.UseGemsFirstLine)
            var gemsFirst = ACE.Server.Managers.ZoneControl.AugGems.UseGemsFirstLine(player, school);
            if (gemsFirst != null)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat(gemsFirst, ChatMessageType.Broadcast));
                return false;
            }

            return true;
        }

        /// <summary>
        /// True for the unassigned XP balance and its overflow bank (Player_Xp): an emote that changes either must leave the
        /// balance topped up from the bank.
        /// </summary>
        /// <param name="property">The Int64 property an emote changed</param>
        private static bool IsXpBalanceProperty(PropertyInt64 property) =>
            property == PropertyInt64.AvailableExperience || property == PropertyInt64.OverflowExperience;

        private static void GetPromptAddAugmentEconomy(WorldObject augmentGem, PropertiesEmoteAction emoteFromBiota, out double baseCost, out double percentIncrease)
        {
            baseCost = emoteFromBiota.Amount.HasValue ? emoteFromBiota.Amount.Value : 0;
            percentIncrease = emoteFromBiota.Percent ?? 0;

            if (augmentGem == null)
            {
                AugmentEconomyTrace("augmentGem is null; using biota defaults.");
                return;
            }

            var biotaMsg = emoteFromBiota.Message?.Trim();

            if (ServerConfig.prompt_add_augment_economy_console_debug.Value)
            {
                AugmentEconomyTrace("======== GetPromptAddAugmentEconomy START ========");
                AugmentEconomyTrace($"{DateTime.UtcNow:O} UTC | object Guid={augmentGem.Guid} wcid={augmentGem.WeenieClassId} name={augmentGem.Name ?? "?"} stacksize={augmentGem.StackSize}");
                AugmentEconomyTrace($"biota snapshot (inputs): amount={baseCost} percent={percentIncrease} emoteType={emoteFromBiota.Type} msg='{biotaMsg}'");
            }

            // GetWeenie reloads from MySQL and refreshes the entity cache (GetCachedWeenie alone can be stale).
            try
            {
                DatabaseManager.World.GetWeenie(augmentGem.WeenieClassId);
            }
            catch (Exception ex)
            {
                var msg = $"GetPromptAddAugmentEconomy: GetWeenie failed for wcid={augmentGem.WeenieClassId}: {ex.Message}";
                log.Warn(msg, ex);
                AugmentEconomyTrace(msg);
            }
            var weenie = DatabaseManager.World.GetCachedWeenie(augmentGem.WeenieClassId);
            AugmentEconomyTrace($"after GetWeenie: weenie null={weenie == null} weenieType={weenie?.WeenieType} emoteSetCount={(weenie?.PropertiesEmote?.Count ?? 0)}");

            if (weenie?.PropertiesEmote == null)
            {
                log.Debug($"GetPromptAddAugmentEconomy: weenie {augmentGem.WeenieClassId} has no PropertiesEmote; using biota amount {baseCost}, percent {percentIncrease}.");
                AugmentEconomyTrace($"FALLBACK no PropertiesEmote on weenie -> using biota amount={baseCost} percent={percentIncrease}");
                AugmentEconomyTrace("======== GetPromptAddAugmentEconomy END (no template emotes) ========");
                return;
            }

            if (ServerConfig.prompt_add_augment_economy_console_debug.Value)
                DumpWeenieEmotesForAugmentEconomy(augmentGem, weenie, emoteFromBiota, biotaMsg);

            // Collect every Use + type/msg match. Multiple rows are possible (duplicate emote sets); we take the
            // template with the highest base amount so an old 500k/0.25 row cannot shadow 1M/0.65 from a second set.
            var templateMatches = new List<PropertiesEmoteAction>();
            foreach (var emoteSet in weenie.PropertiesEmote)
            {
                if (emoteSet.Category != EmoteCategory.Use)
                    continue;
                if (emoteSet.PropertiesEmoteAction == null)
                    continue;

                foreach (var a in emoteSet.PropertiesEmoteAction)
                {
                    if (a.Type != emoteFromBiota.Type)
                        continue;
                    if (!string.Equals(a.Message?.Trim(), biotaMsg, StringComparison.OrdinalIgnoreCase))
                        continue;
                    templateMatches.Add(a);
                }
            }

            if (templateMatches.Count > 0)
            {
                AugmentEconomyTrace($"match phase: {templateMatches.Count} template row(s) matched (Use + same emote type + message). Sorting by Amount desc, then Percent desc.");

                for (var i = 0; i < templateMatches.Count; i++)
                {
                    var m = templateMatches[i];
                    AugmentEconomyTrace($"  match[{i}] amount={m.Amount} percent={m.Percent} type={m.Type} msg='{m.Message?.Trim()}'");
                }

                var best = templateMatches
                    .OrderByDescending(a => a.Amount ?? int.MinValue)
                    .ThenByDescending(a => a.Percent ?? double.MinValue)
                    .First();

                if (best.Amount.HasValue)
                    baseCost = best.Amount.Value;
                if (best.Percent.HasValue)
                    percentIncrease = best.Percent.Value;

                AugmentEconomyTrace($"SELECTED best: amount={baseCost} percent={percentIncrease} type={best.Type} ({(EmoteType)best.Type}) msg='{best.Message?.Trim()}'");

                if (templateMatches.Count > 1)
                    AugmentEconomyTrace($"NOTE: {templateMatches.Count} duplicate matching rows in world DB — highest amount wins. Consider deleting stale emote sets.");

                AugmentEconomyTrace($"======== GetPromptAddAugmentEconomy END (template ok) ========");
                return;
            }

            log.Debug($"GetPromptAddAugmentEconomy: no Use emote action matched WCID {augmentGem.WeenieClassId} (msg '{biotaMsg}', type {emoteFromBiota.Type}); using biota amount {baseCost}, percent {percentIncrease}.");

            AugmentEconomyTrace("match phase: ZERO template rows matched Use + same emote type + message — falling back to biota snapshot values.");
            if (ServerConfig.prompt_add_augment_economy_console_debug.Value)
            {
                var rows = new List<string>();
                foreach (var emoteSet in weenie.PropertiesEmote)
                {
                    if (emoteSet.Category != EmoteCategory.Use || emoteSet.PropertiesEmoteAction == null)
                        continue;
                    foreach (var a in emoteSet.PropertiesEmoteAction)
                    {
                        if ((EmoteType)a.Type != EmoteType.PromptAddAugment)
                            continue;
                        rows.Add($"type={a.Type} msg='{a.Message?.Trim()}' amt={a.Amount} pct={a.Percent}");
                    }
                }

                AugmentEconomyTrace($"FALLBACK wcid={augmentGem.WeenieClassId} using biota amount={baseCost} pct={percentIncrease}; runtime msg='{biotaMsg}' type={emoteFromBiota.Type}");
                AugmentEconomyTrace($"Weenie Use-category PromptAddAugment (type 123) rows only: {(rows.Count == 0 ? "(none)" : string.Join(" | ", rows))}");
            }

            AugmentEconomyTrace("======== GetPromptAddAugmentEconomy END (fallback biota) ========");
        }

        /// <summary>
        /// Executes an emote
        /// </summary>
        /// <param name="emoteSet">The parent set of this emote</param>
        /// <param name="emote">The emote to execute</param>
        /// <param name="targetObject">A target object, usually player</param>
        /// <param name="actionChain">Only used for passing to further sets</param>
        public float ExecuteEmote(PropertiesEmote emoteSet, PropertiesEmoteAction emote, WorldObject targetObject = null)
        {
            // pyreal ledger: items given or taken and bank stats changed by this emote are labeled with the emoter
            using var ledgerScope = PyrealLedger.BeginFor(PyrealLedger.SrcEmote, WorldObject);

            // Tiered dungeons: an object acting inside a tier copy reads and writes that tier's own quest flags and
            // events ("Name~v11"). Derived from THIS object's location on every action (delayed actions re-enter
            // here), and cleared again for an object outside a tier copy. No effect on retail objects.
            using var tierScope = TieredDungeonRegistry.EnterScope(WorldObject);

            var player = targetObject as Player;
            var creature = WorldObject as Creature;
            var targetCreature = targetObject as Creature;

            var delay = 0.0f;
            var emoteType = (EmoteType)emote.Type;

            //if (Debug)
            //Console.WriteLine($"{WorldObject.Name}.ExecuteEmote({emoteType})");

            var text = emote.Message;

            switch ((EmoteType)emote.Type)
            {
                case EmoteType.Act:
                    // short for 'acting' text
                    var message = Replace(text, WorldObject, targetObject, emoteSet.Quest);
                    WorldObject.EnqueueBroadcast(new GameMessageSystemChat(message, ChatMessageType.Broadcast), 30.0f);
                    break;

                case EmoteType.Activate:

                    if (WorldObject.ActivationTarget > 0)
                    {
                        // ActOnUse delay?
                        var activationTarget = WorldObject.CurrentLandblock?.GetObject(WorldObject.ActivationTarget);
                        activationTarget?.OnActivate(WorldObject);
                    }
                    else if (WorldObject.GeneratorId.HasValue && WorldObject.GeneratorId > 0) // Fallback to linked generator
                    {
                        var linkedGenerator = WorldObject.CurrentLandblock?.GetObject(WorldObject.GeneratorId ?? 0);
                        linkedGenerator?.OnActivate(WorldObject);
                    }
                    break;

                case EmoteType.AddCharacterTitle:

                    // emoteAction.Stat == null for all EmoteType.AddCharacterTitle entries in current db?
                    if (player != null && emote.Amount != 0)
                        player.AddTitle((CharacterTitle)emote.Amount);
                    break;

                case EmoteType.AddContract:

                    // Contracts werent in emote table for 16py, guessing that Stat was used to hold id for contract.
                    if (player != null && emote.Stat.HasValue && emote.Stat.Value > 0)
                        player.ContractManager.Add(emote.Stat.Value);
                    break;

                case EmoteType.AdminSpam:

                    text = Replace(emote.Message, WorldObject, targetObject, emoteSet.Quest);

                    PlayerManager.BroadcastToChannelFromEmote(Channel.Admin, text);
                    break;

                case EmoteType.AwardLevelProportionalSkillXP:

                    var min = emote.Min64 ?? emote.Min ?? 0;
                    var max = emote.Max64 ?? emote.Max ?? 0;

                    if (player != null)
                        player.GrantLevelProportionalSkillXP((Skill)emote.Stat, emote.Percent ?? 0, min, max);
                    break;

                case EmoteType.AwardLevelProportionalXP:

                    min = emote.Min64 ?? emote.Min ?? 0;
                    max = emote.Max64 ?? emote.Max ?? 0;

                    if (player != null)
                        player.GrantLevelProportionalXp(emote.Percent ?? 0, min, max);
                    break;

                case EmoteType.AwardLuminance:

                    if (player != null)
                    {
                        var lumAmount = emote.Amount64 ?? emote.HeroXP64 ?? 0;
                        // bonus engine (quest_lum): only from a non-attackable NPC that is not a converter (BonusQuestRules)
                        if (lumAmount > 0 && ACE.Server.Managers.Bonuses.BonusQuestRules.Applies(WorldObject, player))
                            lumAmount = ACE.Server.Managers.Bonuses.BonusEngine.ApplyLum(ACE.Server.Managers.Bonuses.BonusReward.QuestLum, 99, lumAmount, player.Account?.AccountId ?? 0);
                        player.EarnLuminance(lumAmount, XpType.Quest, ShareType.None);
                    }

                    break;

                case EmoteType.AwardNoShareXP:

                    if (player != null)
                        player.EarnXP(emote.Amount64 ?? emote.Amount ?? 0, XpType.Quest, ShareType.None);

                    break;

                case EmoteType.AwardSkillPoints:

                    if (player != null)
                        player.AwardSkillPoints((Skill)emote.Stat, (uint)emote.Amount);
                    break;

                case EmoteType.AwardSkillXP:

                    if (player != null)
                    {
                        if (delay < 1) delay += 1; // because of how AwardSkillXP grants and then raises the skill, ensure delay is at least 1 to allow for processing correctly
                        player.AwardSkillXP((Skill)emote.Stat, (uint)emote.Amount, true);
                    }
                    break;

                case EmoteType.AwardTrainingCredits:

                    if (player != null)
                        player.AddSkillCredits(emote.Amount ?? 0);
                    break;

                case EmoteType.AwardXP:

                    if (player != null)
                    {
                        var amt = emote.Amount64 ?? emote.Amount ?? 0;
                        if (amt > 0)
                        {
                            player.EarnXP(amt, XpType.Quest, ShareType.All);
                        }
                        else if (amt < 0)
                        {
                            player.SpendXP((ulong)-amt);
                        }
                    }
                    break;

                case EmoteType.BLog:

                    text = Replace(emote.Message, WorldObject, targetObject, emoteSet.Quest);

                    log.Info($"0x{WorldObject.Guid}:{WorldObject.Name}({WorldObject.WeenieClassId}).EmoteManager.BLog - {text}");
                    break;

                case EmoteType.CastSpell:

                    if (WorldObject != null)
                    {
                        var spell = new Spell((uint)emote.SpellId);
                        if (spell.NotFound)
                        {
                            log.Error($"{WorldObject.Name} ({WorldObject.Guid}) EmoteManager.CastSpell - unknown spell {emote.SpellId}");
                            break;
                        }
                        if (creature == null)
                        {
                            log.Error($"{WorldObject.Name} ({WorldObject.Guid}) EmoteManager.CastSpell - creature is null");
                            break;
                        }

                        creature.CheckForHumanPreCast(spell);

                        var spellTarget = GetSpellTarget(spell, targetObject);

                        var preCastTime = creature.PreCastMotion(spellTarget);

                        delay = preCastTime + creature.GetPostCastTime(spell);

                        var castChain = new ActionChain();
                        castChain.AddDelaySeconds(preCastTime);
                        castChain.AddAction(creature, ActionType.EmoteManager_CastSpell, () =>
                        {
                            creature.TryCastSpell_WithRedirects(spell, spellTarget, creature);
                            creature.PostCastMotion();
                        });
                        castChain.EnqueueChain();
                    }
                    break;

                case EmoteType.CastSpellInstant:

                    if (WorldObject != null)
                    {
                        var spell = new Spell((uint)emote.SpellId);

                        if (!spell.NotFound)
                        {
                            var spellTarget = GetSpellTarget(spell, targetObject);

                            WorldObject.TryCastSpell_WithRedirects(spell, spellTarget, WorldObject);
                        }
                    }
                    break;

                case EmoteType.CloseMe:

                    // animation delay?
                    if (WorldObject is Container container)
                        container.Close(null);
                    else if (WorldObject is Door closeDoor)
                        closeDoor.Close();

                    break;

                case EmoteType.CreateTreasure:

                    if (player != null)
                    {
                        var treasureTier = emote.WealthRating ?? 1;

                        var treasureType = (TreasureItemCategory?)emote.TreasureType ?? TreasureItemCategory.Undef;

                        var treasureClass = (TreasureItemType_Orig?)emote.TreasureClass ?? TreasureItemType_Orig.Undef;

                        // Create a dummy treasure profile for passing emote values
                        var profile = new Database.Models.World.TreasureDeath
                        {
                            Tier = treasureTier,
                            //TreasureType = (uint)treasureType,
                            LootQualityMod = 0,
                            ItemChance = 100,
                            ItemMinAmount = 1,
                            ItemMaxAmount = 1,
                            //ItemTreasureTypeSelectionChances = (int)treasureClass,
                            MagicItemChance = 100,
                            MagicItemMinAmount = 1,
                            MagicItemMaxAmount = 1,
                            //MagicItemTreasureTypeSelectionChances = (int)treasureClass,
                            MundaneItemChance = 100,
                            MundaneItemMinAmount = 1,
                            MundaneItemMaxAmount = 1,
                            //MundaneItemTypeSelectionChances = (int)treasureClass,
                            UnknownChances = 21
                        };

                        var treasure = LootGenerationFactory.CreateRandomLootObjects_New(profile, treasureType, treasureClass);
                        if (treasure != null)
                        {
                            player.TryCreateForGive(WorldObject, treasure);
                        }
                    }
                    break;

                /* decrements a PropertyInt stat by some amount */
                case EmoteType.DecrementIntStat:

                    // only used by 1 emote in 16PY - check for lower bounds?
                    if (targetObject != null && emote.Stat != null)
                    {
                        var intProperty = (PropertyInt)emote.Stat;
                        var current = targetObject.GetProperty(intProperty) ?? 0;
                        current -= emote.Amount ?? 1;
                        targetObject.SetProperty(intProperty, current);

                        if (player != null)
                            player.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(player, intProperty, current));
                    }
                    break;

                /* decrements a PropertyInt64 stat by some amount */
                case EmoteType.DecrementInt64Stat:

                    // only used by 1 emote in 16PY - check for lower bounds?
                    if (targetObject != null && emote.Stat != null)
                    {
                        var int64Property = (PropertyInt64)emote.Stat;
                        var current = targetObject.GetProperty(int64Property) ?? 0;
                        current -= emote.Amount64 ?? 1;
                        targetObject.SetProperty(int64Property, current);

                        // what was stored: a locked bank (/banklock) refuses the write, and the client must not show it as made
                        if (player != null)
                            player.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, int64Property, targetObject.GetProperty(int64Property) ?? 0));

                        // a lower unassigned XP balance: top it up from its overflow bank (Player_Xp)
                        if (targetObject is Player bankTarget && IsXpBalanceProperty(int64Property))
                            bankTarget.RefillAvailableXpFromOverflow();
                    }
                    break;

                case EmoteType.DecrementMyQuest:
                case EmoteType.DecrementQuest:

                    var questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                        questTarget.QuestManager.Decrement(emote.Message, emote.Amount ?? 1);

                    break;

                case EmoteType.DeleteSelf:

                    if (player != null)
                    {
                        var wo = player.FindObject(WorldObject.Guid.Full, Player.SearchLocations.Everywhere, out _, out Container rootOwner, out bool wasEquipped);

                        WorldObject.DeleteObject(rootOwner);
                    }
                    else
                        WorldObject.DeleteObject();

                    break;

                case EmoteType.DirectBroadcast:

                    text = Replace(emote.Message, WorldObject, targetObject, emoteSet.Quest);

                    if (player != null)
                        player.Session.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));

                    break;

                case EmoteType.DropFellow:
                    if (player != null)
                    {
                        var fellowship = player.Fellowship;

                        if (fellowship != null)
                        {
                            fellowship.QuitFellowship(player, false);
                        }
                    }
                    break;

                case EmoteType.Enlightenment:

                    if (player != null)
                    {
                        Enlightenment.HandleEnlightenment(player);
                    }

                    break;

                case EmoteType.EraseMyQuest:
                case EmoteType.EraseQuest:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                        questTarget.QuestManager.Erase(emote.Message);

                    break;

                case EmoteType.FellowBroadcast:

                    if (player != null)
                    {
                        var fellowship = player.Fellowship;

                        if (fellowship != null)
                        {
                            text = Replace(emote.Message, WorldObject, player, emoteSet.Quest);

                            fellowship.BroadcastToFellow(text);
                        }
                    }
                    break;

                case EmoteType.Generate:

                    if (WorldObject.IsGenerator)
                        WorldObject.Generator_Generate();
                    break;

                case EmoteType.Give:

                    bool success = false;

                    var stackSize = emote.StackSize ?? 1;

                    if (player != null && emote.WeenieClassId != null)
                    {
                        stackSize = RewardGiveAmount(emote.WeenieClassId.Value, stackSize, null, null, false); // coin_reward_mult

                        // ── Look-ahead batch pre-check ───────────────────────────────────────────
                        // DoEnqueue processes all emotes synchronously when delay == 0, meaning
                        // StampQuest (and subsequent Gives) are scheduled BEFORE any ActionChain
                        // has fired. Checking only the current Give item is not enough for
                        // multi-Give emote sets — we must check the player can receive the ENTIRE
                        // bundle before scheduling anything. Scanning from the current emote's
                        // index forward captures all remaining Gives without touching earlier
                        // Gives that already fired in previous interactions.
                        var currentEmoteIdx = emoteSet.PropertiesEmoteAction.IndexOf(emote);
                        var batchItems = BuildRewardBatch(player, emoteSet, currentEmoteIdx, owner: WorldObject);

                        if (batchItems.PlayerExceedsLimits)
                        {
                            var slotsNeeded = batchItems.RequiredAdditionalSlots;
                            if (batchItems.PlayerExceedsAvailableBurden)
                                player.Session.Network.EnqueueSend(new GameMessageSystemChat(
                                    $"{WorldObject.Name} has rewards for you, but you are too encumbered to carry them! Drop some items and try again.",
                                    ChatMessageType.Broadcast));
                            else
                                player.Session.Network.EnqueueSend(new GameMessageSystemChat(
                                    $"{WorldObject.Name} has rewards for you, but you need {slotsNeeded} more free inventory slot(s). Free up some space and try again.",
                                    ChatMessageType.Broadcast));

                            AbortEmoteChain = true;
                            break;
                        }
                        // ────────────────────────────────────────────────────────────────────────


                        var giveAmount = stackSize > 0 ? stackSize : 1;
                        // bonus engine (quest_coins / quest_enl): applied only now, after the pack check passed (which counted
                        // the multiplied stack's upper bound), so a refused hand-in never counts toward the account's bonus cap
                        if (stackSize > 0)
                            giveAmount = QuestBonusGive(emote.WeenieClassId.Value, giveAmount, WorldObject, player);
                        var motionChain = new ActionChain();

                        if (!WorldObject.DontTurnOrMoveWhenGiving && creature != null && targetCreature != null)
                        {
                            delay = creature.Rotate(targetCreature);
                            motionChain.AddDelaySeconds(delay);
                        }
                        motionChain.AddAction(WorldObject, ActionType.EmoteManager_Give, () => player.GiveFromEmote(WorldObject, emote.WeenieClassId ?? 0, giveAmount, emote.Palette ?? 0, emote.Shade ?? 0));
                        motionChain.EnqueueChain();
                    }

                    break;

                /* redirects to the GotoSet category for this action */
                case EmoteType.Goto:

                    // TODO: revisit if nested chains need to back-propagate timers
                    var gotoSet = GetEmoteSet(EmoteCategory.GotoSet, emote.Message);
                    if (gotoSet != null)
                        EnqueueNestedSet(gotoSet, targetObject);
                    break;

                /* increments a PropertyInt stat by some amount */
                case EmoteType.IncrementIntStat:

                    if (targetObject != null && emote.Stat != null)
                    {
                        var intProperty = (PropertyInt)emote.Stat;
                        var current = targetObject.GetProperty(intProperty) ?? 0;
                        current += emote.Amount ?? 1;
                        targetObject.SetProperty(intProperty, current);

                        if (player != null)
                            player.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(player, intProperty, current));
                    }
                    break;

                /* increments a PropertyInt64 stat by some amount */
                case EmoteType.IncrementInt64Stat:

                    if (targetObject != null && emote.Stat != null)
                    {
                        var int64Property = (PropertyInt64)emote.Stat;

                        // unassigned XP goes through the cap and its overflow bank (Player_Xp), never a raw add that wraps
                        if (int64Property == PropertyInt64.AvailableExperience && targetObject is Player xpTarget && (emote.Amount64 ?? 1) > 0)
                        {
                            xpTarget.RefundXP(emote.Amount64 ?? 1);
                            break;
                        }

                        var current = targetObject.GetProperty(int64Property) ?? 0;
                        var increment = emote.Amount64 ?? 1;
                        // bonus engine (quest_lum / quest_coins / quest_enl on the bank stats), same NPC rule as the Give path
                        if (increment > 0 && targetObject is Player statTarget)
                            increment = QuestBonusStat((long)int64Property, increment, WorldObject, statTarget);
                        current += increment;
                        targetObject.SetProperty(int64Property, current);

                        // what was stored: a locked bank (/banklock) refuses the write, and the client must not show it as made
                        if (player != null)
                            player.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, int64Property, targetObject.GetProperty(int64Property) ?? 0));

                        if (targetObject is Player bankTarget && IsXpBalanceProperty(int64Property))
                            bankTarget.RefillAvailableXpFromOverflow();
                    }
                    break;

                /* increments self's PropertyInt stat by some amount */
                case EmoteType.IncrementMyIntStat:

                    if (WorldObject != null && emote.Stat != null)
                    {
                        var intProperty = (PropertyInt)emote.Stat;
                        var current = WorldObject.GetProperty(intProperty) ?? 0;
                        current += emote.Amount ?? 1;
                        WorldObject.SetProperty(intProperty, current);

                        // Only send update if the creature executing this IS a player
                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(selfPlayer, intProperty, current));
                    }
                    break;

                /* decrements self's PropertyInt stat by some amount */
                case EmoteType.DecrementMyIntStat:

                    if (WorldObject != null && emote.Stat != null)
                    {
                        var intProperty = (PropertyInt)emote.Stat;
                        var current = WorldObject.GetProperty(intProperty) ?? 0;
                        current -= emote.Amount ?? 1;
                        WorldObject.SetProperty(intProperty, current);

                        // Only send update if the creature executing this IS a player
                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(selfPlayer, intProperty, current));
                    }
                    break;

                /* increments self's PropertyInt64 stat by some amount */
                case EmoteType.IncrementMyInt64Stat:

                    if (WorldObject != null && emote.Stat != null)
                    {
                        var int64Property = (PropertyInt64)emote.Stat;
                        var current = WorldObject.GetProperty(int64Property) ?? 0;
                        current += emote.Amount64 ?? 1;
                        WorldObject.SetProperty(int64Property, current);

                        // Only send update if the creature executing this IS a player
                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(selfPlayer, int64Property, current));
                    }
                    break;

                /* decrements self's PropertyInt64 stat by some amount */
                case EmoteType.DecrementMyInt64Stat:

                    if (WorldObject != null && emote.Stat != null)
                    {
                        var int64Property = (PropertyInt64)emote.Stat;
                        var current = WorldObject.GetProperty(int64Property) ?? 0;
                        current -= emote.Amount64 ?? 1;
                        WorldObject.SetProperty(int64Property, current);

                        // Only send update if the creature executing this IS a player
                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(selfPlayer, int64Property, current));
                    }
                    break;

                /* sets self's PropertyString stat to a specific value */
                case EmoteType.SetMyStringStat:

                    if (WorldObject != null && emote.Stat != null && emote.TestString != null)
                    {
                        var stringProperty = (PropertyString)emote.Stat;
                        var newStringValue = emote.TestString;

                        WorldObject.SetProperty(stringProperty, newStringValue);

                        if (WorldObject is Player selfStringPlayer)
                            selfStringPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyString(selfStringPlayer, stringProperty, newStringValue));
                    }
                    break;



                /* sets self's PropertyFloat stat to a specific amount */
                case EmoteType.SetMyFloatStat:

                    if (WorldObject != null && emote.Stat != null && emote.Percent.HasValue)
                    {
                        var floatProperty = (PropertyFloat)emote.Stat;
                        var newValue = emote.Percent.Value;                        
                        if (WorldObject is Player pUpdater)
                        {
                            pUpdater.UpdateProperty(pUpdater, floatProperty, newValue);
                            pUpdater.EnqueueBroadcast(false, new GameMessagePublicUpdatePropertyFloat(pUpdater, floatProperty, Convert.ToDouble(newValue)));
                        }
                        else
                        {
                            // fallback for monsters/items executing emotes that don't have UpdateProperty available in the same way
                            WorldObject.SetProperty(floatProperty, newValue);
                            WorldObject.EnqueueBroadcast(false, new GameMessagePublicUpdatePropertyFloat(WorldObject, floatProperty, Convert.ToDouble(newValue)));
                        }
                    }
                    break;

                /* sets self's PropertyBool stat to a specific amount */
                case EmoteType.SetMyBoolStat:

                    if (WorldObject != null && emote.Stat != null)
                    {
                        var boolProperty = (PropertyBool)emote.Stat;
                        var newValue = (emote.Amount ?? 0) != 0;
                        
                        WorldObject.SetProperty(boolProperty, newValue);

                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyBool(selfPlayer, boolProperty, newValue));
                    }
                    break;

                /* sets self's PropertyInt stat to a specific amount */
                case EmoteType.SetMyIntStat:

                    if (WorldObject != null && emote.Stat != null && emote.Amount.HasValue)
                    {
                        var intProperty = (PropertyInt)emote.Stat;
                        var newValue = emote.Amount.Value;

                        WorldObject.SetProperty(intProperty, newValue);

                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(selfPlayer, intProperty, newValue));
                    }
                    break;

                /* sets self's PropertyInt64 stat to a specific amount */
                case EmoteType.SetMyInt64Stat:

                    if (WorldObject != null && emote.Stat != null && emote.Amount64.HasValue)
                    {
                        var int64Property = (PropertyInt64)emote.Stat;
                        var newValue = emote.Amount64.Value;

                        WorldObject.SetProperty(int64Property, newValue);

                        if (WorldObject is Player selfPlayer)
                            selfPlayer.Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(selfPlayer, int64Property, newValue));
                    }
                    break;

                /* inq questbonus amount */
                case EmoteType.QuestCompletionCount:

                    if (targetObject != null)
                    {
                        var QB = targetObject.GetProperty((PropertyInt64)emote.Stat);

                        if (QB == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            QB ??= 0;
                            success = QB != null && QB >= (emote.Min64 ?? long.MinValue) && QB <= (emote.Max64 ?? long.MaxValue);
                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.IncrementMyQuest:
                case EmoteType.IncrementQuest:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        // community goals: only a count that really went up counts (max solves stop it)
                        var solvesBefore = questTarget is Player ? questTarget.QuestManager.GetCurrentSolves(emote.Message) : 0;
                        questTarget.QuestManager.Increment(emote.Message, emote.Amount ?? 1);
                        if (questTarget is Player incrementedPlayer)
                            ACE.Server.Managers.CommunityGoals.CommunityGoalManager.OnQuestStamped(incrementedPlayer, emote.Message,
                                incrementedPlayer.QuestManager.GetCurrentSolves(emote.Message) - solvesBefore);
                    }

                    break;

                case EmoteType.InflictVitaePenalty:
                    if (player != null)
                        player.InflictVitaePenalty(emote.Amount ?? 5);
                    break;

                case EmoteType.InqAttributeStat:

                    if (targetCreature != null)
                    {
                        var attr = targetCreature.Attributes[(PropertyAttribute)emote.Stat];

                        if (attr == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = attr != null && attr.Current >= (emote.Min ?? int.MinValue) && attr.Current <= (emote.Max ?? int.MaxValue);

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqBoolStat:

                    if (targetObject != null)
                    {
                        var stat = targetObject.GetProperty((PropertyBool)emote.Stat);

                        if (stat == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = stat ?? false;

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqContractsFull:

                    ExecuteEmoteSet(player != null && player.ContractManager.IsFull ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                    break;

                case EmoteType.InqEvent:

                    var started = EventManager.IsEventStarted(emote.Message, WorldObject, targetObject);
                    ExecuteEmoteSet(started ? EmoteCategory.EventSuccess : EmoteCategory.EventFailure, emote.Message, targetObject, true);
                    break;

                case EmoteType.InqFellowNum:

                    // unused in PY16 - ensure # of fellows between min-max?
                    var result = EmoteCategory.TestNoFellow;

                    if (player?.Fellowship != null)
                    {
                        var fellows = player.Fellowship.GetFellowshipMembers();

                        if (fellows.Count < (emote.Min ?? int.MinValue) || fellows.Count > (emote.Max ?? int.MaxValue))
                            result = EmoteCategory.NumFellowsFailure;
                        else
                            result = EmoteCategory.NumFellowsSuccess;
                    }
                    ExecuteEmoteSet(result, emote.Message, targetObject, true);
                    break;

                case EmoteType.InqFellowQuest:

                    if (player != null)
                    {
                        // an area fellowship (Auto Fellow) holds no fellowship quest stamps (owner 2026-11-06): as if in none
                        if (player.Fellowship != null && player.Fellowship.ZoneKey == null)
                        {
                            var hasQuest = player.Fellowship.QuestManager.HasQuest(emote.Message);
                            var canSolve = player.Fellowship.QuestManager.CanSolve(emote.Message);

                            // verify: QuestSuccess = player has quest, and their last completed time + quest minDelta <= currentTime
                            success = hasQuest && !canSolve;

                            ExecuteEmoteSet(success ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                        }
                        else
                            ExecuteEmoteSet(EmoteCategory.QuestNoFellow, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.InqFloatStat:

                    if (targetObject != null)
                    {
                        var stat = targetObject.GetProperty((PropertyFloat)emote.Stat);

                        if (stat == null && HasValidTestNoQuality(emote.Message))
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        else
                        {
                            stat ??= 0.0f;
                            success = stat >= (emote.MinDbl ?? double.MinValue) && stat <= (emote.MaxDbl ?? double.MaxValue);
                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqInt64Stat:

                    if (targetObject != null)
                    {
                        // a retired counter (Triune Weave, a school charm) on a creature reads what replaced it (GetInt64ForGate)
                        var stat = targetObject is Creature gateCreature
                            ? gateCreature.GetInt64ForGate((PropertyInt64)emote.Stat)
                            : targetObject.GetProperty((PropertyInt64)emote.Stat);

                        // bank lock (/banklock): a locked bank reads as empty, so an NPC never takes payment it can't collect
                        if (targetObject is Player inqBankPlayer && BankLock.IsBankProperty((PropertyInt64)emote.Stat) && inqBankPlayer.IsBankLocked)
                            stat = 0;

                        if (stat == null && HasValidTestNoQuality(emote.Message))
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        else
                        {
                            stat ??= 0;
                            if (emote.Stat == 6) { stat += player.BankedLuminance; } //DB magic number for available luminance
                            success = stat >= (emote.Min64 ?? long.MinValue) && stat <= (emote.Max64 ?? long.MaxValue);
                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqIntStat:

                    if (targetObject != null)
                    {
                        var stat = targetObject.GetProperty((PropertyInt)emote.Stat);

                        if (stat == null && HasValidTestNoQuality(emote.Message))
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        else
                        {
                            stat ??= 0;
                            if (emote.Max == 999) //DB magic number
                            {
                                emote.Max = int.MaxValue;
                            }
                            success = stat >= (emote.Min ?? int.MinValue) && stat <= (emote.Max ?? int.MaxValue);
                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqNumCharacterTitles:

                    //if (player != null)
                    //InqCategory(player.NumCharacterTitles != 0 ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote);
                    break;

                case EmoteType.InqOwnsItems:

                    if (player != null)
                    {
                        var numRequired = emote.StackSize ?? 1;

                        var items = player.GetInventoryItemsOfWCID(emote.WeenieClassId ?? 0);
                        items.AddRange(player.GetEquippedObjectsOfWCID(emote.WeenieClassId ?? 0));
                        var numItems = items.Sum(i => i.StackSize ?? 1);

                        success = numItems >= numRequired;

                        ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.InqPackSpace:

                    if (player != null)
                    {
                        var numRequired = emote.Amount ?? 1;

                        success = false;
                        if (numRequired > 10000) // Since emote was not in 16py and we have just the two fields to go on, I will assume you could "mask" the value to pick between free Item Capacity space or free Container Capacity space
                        {
                            var freeSpace = player.GetFreeContainerSlots();

                            success = freeSpace >= (numRequired - 10000);
                        }
                        else
                        {
                            var freeSpace = player.GetFreeInventorySlots(false); // assuming this was only for main pack. makes things easier at this point.

                            success = freeSpace >= numRequired;
                        }

                        ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.InqMyQuest:
                case EmoteType.InqQuest:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        var hasQuest = questTarget.QuestManager.HasQuest(emote.Message);
                        var canSolve = questTarget.QuestManager.CanSolve(emote.Message);

                        //  verify: QuestSuccess = player has quest, but their quest timer is currently still on cooldown
                        success = hasQuest && !canSolve;

                        ExecuteEmoteSet(success ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }

                    break;

                case EmoteType.InqAccountQuest:

                    // ILT custom: InqQuest counted across every character on the player's account, so any content gated on
                    // InqQuest can be account-locked by switching that step to this one (docs/ACCOUNT_LOCKED_CONTENT_GUIDE.md).
                    // QuestSuccess = a character on the account has the quest and the account can't solve it yet
                    // (max solves reached across the account, or the newest completion's timer still running), or another
                    // use on the account holds the quest's gate. Letting the character through takes the account's claim on
                    // the gate, held until this object's emotes have all finished, so it covers the reward and the stamp.
                    if (player != null)
                    {
                        // the claim holds while this object still has emotes in flight (Nested, which OnDeath and OnPortal
                        // leave alone when they clear IsBusy) and is still in the world (AccountClaimChain). It refers to
                        // this object weakly, so a claim left behind doesn't keep a destroyed object alive (one that is
                        // gone reads as Gone).
                        var accountQuestDone = AccountQuestLimits.HasQuestAndCannotSolve(player, emote.Message, NewClaimChain(), out var accountClaim);

                        if (accountClaim != null)
                        {
                            (heldAccountClaims ??= new List<AccountQuestLimits.Claim>()).Add(accountClaim);

                            // the outcome set and what it goes on to run are this claim's chain
                            (executingClaims ??= new List<AccountQuestLimits.Claim>()).Add(accountClaim);
                        }

                        // runs on the next tick, as for InqQuest; with a claim held, this object stays busy until then
                        // (EnqueueNestedSet)
                        ExecuteEmoteSet(accountQuestDone ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }

                    break;

                case EmoteType.InqIPQuest:

                    // ILT custom: "at most Amount per IP address" over the quest's MinDelta window (AccountQuestLimits, IP
                    // section). Claims work as for InqAccountQuest. Give it its own @comment so its sets don't clash with an
                    // InqAccountQuest on the same quest.
                    if (player != null)
                    {
                        var ipDone = AccountQuestLimits.IpHasQuestAndCannotSolve(player, emote.Message, emote.Amount ?? 2, NewClaimChain(), out var ipClaim);

                        if (ipClaim != null)
                        {
                            (heldAccountClaims ??= new List<AccountQuestLimits.Claim>()).Add(ipClaim);
                            (executingClaims ??= new List<AccountQuestLimits.Claim>()).Add(ipClaim);
                        }

                        ExecuteEmoteSet(ipDone ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }

                    break;

                case EmoteType.InqMyQuestBitsOff:
                case EmoteType.InqQuestBitsOff:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        var hasNoQuestBits = questTarget.QuestManager.HasNoQuestBits(emote.Message, emote.Amount ?? 0);

                        ExecuteEmoteSet(hasNoQuestBits ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }

                    break;

                case EmoteType.InqMyQuestBitsOn:
                case EmoteType.InqQuestBitsOn:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        var hasQuestBits = questTarget.QuestManager.HasQuestBits(emote.Message, emote.Amount ?? 0);

                        ExecuteEmoteSet(hasQuestBits ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }

                    break;

                case EmoteType.InqMyQuestSolves:
                case EmoteType.InqQuestSolves:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        var questSolves = questTarget.QuestManager.HasQuestSolves(emote.Message, emote.Min, emote.Max);

                        ExecuteEmoteSet(questSolves ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.InqServerQuestSolves:

                    log.Debug($"EmoteManager.Execute - InqServerQuestSolves called for quest: {emote.Message}");

                    // Check if anyone on the server has completed this quest
                    // Use in-memory cache + lock to ensure true atomicity and prevent race conditions
                    if (!string.IsNullOrEmpty(emote.Message))
                    {
                        bool isServerFirst = false;

                        lock (ServerQuestLock)
                        {
                            // First check in-memory cache - instant and thread-safe
                            if (ServerFirstQuestCache.ContainsKey(emote.Message))
                            {
                                // Quest already claimed by someone
                                isServerFirst = false;
                                log.Debug($"EmoteManager.Execute - InqServerQuestSolves: quest={emote.Message} found in cache (already claimed)");
                            }
                            else
                            {
                                // Not in cache, check database
                                var serverCompletions = ShardDatabase.GetServerQuestCompletions(emote.Message);

                                log.Debug($"EmoteManager.Execute - InqServerQuestSolves: quest={emote.Message}, DB completions={serverCompletions}");

                                if (serverCompletions == 0)
                                {
                                    // Server first! Mark it in cache immediately to block other players
                                    ServerFirstQuestCache.TryAdd(emote.Message, true);
                                    isServerFirst = true;

                                    // Increment the quest
                                    questTarget = GetQuestTarget(EmoteType.InqQuest, targetCreature, creature);
                                    if (questTarget != null)
                                    {
                                        questTarget.QuestManager.Increment(emote.Message);
                                        // Save to database (may be async, but cache protects us)
                                        if (questTarget is Player questPlayer)
                                            questPlayer.SaveBiotaToDatabase();
                                    }
                                }
                                else
                                {
                                    // Someone already completed it before server restart/cache clear
                                    ServerFirstQuestCache.TryAdd(emote.Message, true);
                                    isServerFirst = false;
                                }
                            }
                        }

                        // Execute QuestSuccess if server first, QuestFailure if not
                        ExecuteEmoteSet(isServerFirst ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.InqRawAttributeStat:

                    if (targetCreature != null)
                    {
                        var attr = targetCreature.Attributes[(PropertyAttribute)emote.Stat];

                        if (attr == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = attr != null && attr.Base >= (emote.Min ?? int.MinValue) && attr.Base <= (emote.Max ?? int.MaxValue);

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqRawSecondaryAttributeStat:

                    if (targetCreature != null)
                    {
                        var vital = targetCreature.Vitals[(PropertyAttribute2nd)emote.Stat];

                        if (vital == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = vital != null && vital.Base >= (emote.Min ?? int.MinValue) && vital.Base <= (emote.Max ?? int.MaxValue);

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqRawSkillStat:

                    if (targetCreature != null)
                    {
                        var skill = targetCreature.GetCreatureSkill((Skill)emote.Stat);

                        if (skill == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = skill != null && skill.Base >= (emote.Min ?? int.MinValue) && skill.Base <= (emote.Max ?? int.MaxValue);

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqSecondaryAttributeStat:

                    if (targetCreature != null)
                    {
                        var vital = targetCreature.Vitals[(PropertyAttribute2nd)emote.Stat];

                        if (vital == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = vital != null && vital.Current >= (emote.Min ?? int.MinValue) && vital.Current <= (emote.Max ?? int.MaxValue);

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqSkillSpecialized:

                    if (targetCreature != null)
                    {
                        var skill = targetCreature.GetCreatureSkill((Skill)emote.Stat);

                        if (skill == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = skill != null && skill.AdvancementClass == SkillAdvancementClass.Specialized;

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqSkillStat:

                    if (targetCreature != null)
                    {
                        var skill = targetCreature.GetCreatureSkill((Skill)emote.Stat);

                        if (skill == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = skill != null && skill.Current >= (emote.Min ?? int.MinValue) && skill.Current <= (emote.Max ?? int.MaxValue);

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqSkillTrained:

                    if (targetCreature != null)
                    {
                        var skill = targetCreature.GetCreatureSkill((Skill)emote.Stat);

                        if (skill == null && HasValidTestNoQuality(emote.Message))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        }
                        else
                        {
                            success = skill != null && skill.AdvancementClass >= SkillAdvancementClass.Trained;

                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqStringStat:

                    if (targetObject != null)
                    {
                        var stringStat = targetObject.GetProperty((PropertyString)emote.Stat);

                        if (stringStat == null && HasValidTestNoQuality(emote.Message))
                            ExecuteEmoteSet(EmoteCategory.TestNoQuality, emote.Message, targetObject, true);
                        else
                        {
                            success = stringStat != null && stringStat.Equals(emote.TestString);
                            ExecuteEmoteSet(success ? EmoteCategory.TestSuccess : EmoteCategory.TestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.InqYesNo:

                    if (player != null)
                    {
                        // ILT: the answer runs as a new emote set. A chain holding InqAccountQuest claims hands them to it,
                        // and they stay held while the question is open (at most the confirmation's timeout), so the account's
                        // gate stays closed until the answer has run (ExecuteAnswerSet). A copy: the answer carries on the
                        // claims the chain holds as it asks
                        var answerClaims = executingClaims != null && executingClaims.Count > 0 ? new List<AccountQuestLimits.Claim>(executingClaims) : null;

                        if (!player.ConfirmationManager.EnqueueSend(new Confirmation_YesNo(WorldObject.Guid, player.Guid, emote.Message) { ChainClaims = answerClaims }, Replace(emote.TestString, WorldObject, targetObject, emoteSet.Quest)))
                        {
                            ExecuteEmoteSet(EmoteCategory.TestFailure, emote.Message, player);
                        }
                        else if (answerClaims != null)
                        {
                            // a few seconds past the timeout, for the abort that ends an unanswered question to run
                            AccountQuestLimits.AwaitAnswer(answerClaims, TimeSpan.FromSeconds(ConfirmationManager.DefaultTimeoutSeconds + 5));
                        }
                    }
                    break;

                case EmoteType.Invalid:
                    break;

                case EmoteType.KillSelf:

                    if (creature != null)
                        creature.Smite(creature);
                    break;

                case EmoteType.LocalBroadcast:

                    message = Replace(emote.Message, WorldObject, targetObject, emoteSet.Quest);
                    WorldObject.EnqueueBroadcast(new GameMessageSystemChat(message, ChatMessageType.Broadcast));
                    break;

                case EmoteType.SingleLocalBroadcast:

                    if (TryMarkSingleLocalBroadcastSent(emoteSet, emote))
                    {
                        message = Replace(emote.Message, WorldObject, targetObject, emoteSet.Quest);
                        WorldObject.EnqueueBroadcast(new GameMessageSystemChat(message, ChatMessageType.Broadcast));
                    }
                    break;

                case EmoteType.LocalSignal:

                    if (WorldObject != null)
                    {
                        if (WorldObject.CurrentLandblock != null)
                            WorldObject.CurrentLandblock.EmitSignal(WorldObject, emote.Message);

                        // tiered dungeons: a tier copy's room coordinator announcing its last wave credits the room
                        TieredDungeonRuns.OnLocalSignal(WorldObject, emote.Message);
                    }
                    break;

                case EmoteType.AwardTieredDungeonPay:

                    // tiered dungeons: the tier Arbitrator's reward. Does nothing outside a tier copy.
                    if (player != null)
                        TieredDungeonRuns.Pay(WorldObject, player);
                    break;

                case EmoteType.LockFellow:

                    if (player != null && player.Fellowship != null)
                        player.HandleActionFellowshipChangeLock(true, emoteSet.Quest);

                    break;

                /* plays an animation on the target object (usually the player) */
                case EmoteType.ForceMotion:

                    var motionCommand = MotionCommandHelper.GetMotion(emote.Motion.Value);
                    var motion = new Motion(targetObject, motionCommand, emote.Extent);
                    targetObject.EnqueueBroadcastMotion(motion);
                    break;

                /* plays an animation on the source object */
                case EmoteType.Motion:

                    var debugMotion = false;

                    if (emote.Motion == null)
                        break;

                    if (Debug)
                        Console.Write($".{(MotionCommand)emote.Motion}");

                    // If the landblock is dormant, there are no players in range
                    if (WorldObject.CurrentLandblock?.IsDormant ?? false)
                        break;

                    // are there players within emote range?
                    if (!WorldObject.PlayersInRange(ClientMaxAnimRange))
                        break;

                    if (WorldObject.PhysicsObj != null && WorldObject.PhysicsObj.IsMovingTo())
                        break;

                    if (WorldObject == null || WorldObject.CurrentMotionState == null) break;

                    // TODO: REFACTOR ME
                    if (emoteSet.Category != EmoteCategory.Vendor && emoteSet.Style.HasValue)
                    {
                        if (!emoteSet.Substyle.HasValue)
                        {
                            log.Warn($"{WorldObject.Name} has an invalid motion emote with a missing Substyle value");
                            break;
                        }

                        var startingMotion = new Motion(emoteSet.Style.Value, emoteSet.Substyle.Value);
                        motion = new Motion(emoteSet.Style.Value, emote.Motion.Value, emote.Extent);

                        if (WorldObject.CurrentMotionState.Stance != startingMotion.Stance)
                        {
                            if (WorldObject.CurrentMotionState.Stance == MotionStance.Invalid)
                            {
                                if (debugMotion)
                                    Console.WriteLine($"{WorldObject.Name} running starting motion {emoteSet.Style.Value}, {emoteSet.Substyle.Value}");

                                delay = WorldObject.ExecuteMotion(startingMotion);
                            }
                        }
                        else
                        {
                            if (WorldObject.CurrentMotionState.MotionState.ForwardCommand == startingMotion.MotionState.ForwardCommand
                                    && startingMotion.Stance == MotionStance.NonCombat)     // enforce non-combat here?
                            {
                                if (WorldObject.MotionTableId == 0)
                                    break;

                                if (debugMotion)
                                    Console.WriteLine($"{WorldObject.Name} running motion {(MotionStance)emoteSet.Style}, {(MotionCommand)emote.Motion}");

                                float? maxRange = ClientMaxAnimRange;
                                if (MotionQueue.Contains((MotionCommand)emote.Motion))
                                    maxRange = null;

                                var motionTable = DatManager.PortalDat.ReadFromDat<DatLoader.FileTypes.MotionTable>(WorldObject.MotionTableId);
                                var animLength = motionTable.GetAnimationLength(WorldObject.CurrentMotionState.Stance, (MotionCommand)emote.Motion, MotionCommand.Ready);

                                delay = WorldObject.ExecuteMotion(motion, true, maxRange);

                                var motionChain = new ActionChain();
                                motionChain.AddDelaySeconds(animLength);
                                motionChain.AddAction(WorldObject, ActionType.EmoteManager_ExecuteMotion, () =>
                                {
                                    // FIXME: better cycle handling
                                    var cmd = WorldObject.CurrentMotionState.MotionState.ForwardCommand;
                                    if (cmd != MotionCommand.Dead && cmd != MotionCommand.Sleeping && cmd != MotionCommand.Sitting && !cmd.ToString().EndsWith("State"))
                                    {
                                        if (debugMotion)
                                            Console.WriteLine($"{WorldObject.Name} running starting motion again {(MotionStance)emoteSet.Style}, {(MotionCommand)emoteSet.Substyle}");

                                        WorldObject.ExecuteMotion(startingMotion);
                                    }
                                });
                                motionChain.EnqueueChain();

                                if (debugMotion)
                                    Console.WriteLine($"{WorldObject.Name} appending time to existing chain: " + animLength);
                            }
                        }
                    }
                    else
                    {
                        if (WorldObject.MotionTableId == 0)
                            break;

                        // vendor / other motions
                        var startingMotion = new Motion(MotionStance.NonCombat, MotionCommand.Ready);
                        var motionTable = DatManager.PortalDat.ReadFromDat<DatLoader.FileTypes.MotionTable>(WorldObject.MotionTableId);
                        var animLength = motionTable.GetAnimationLength(WorldObject.CurrentMotionState.Stance, (MotionCommand)emote.Motion, MotionCommand.Ready);

                        motion = new Motion(MotionStance.NonCombat, (MotionCommand)emote.Motion, emote.Extent);

                        if (debugMotion)
                            Console.WriteLine($"{WorldObject.Name} running motion (block 2) {MotionStance.NonCombat}, {(MotionCommand)(emote.Motion ?? 0)}");

                        delay = WorldObject.ExecuteMotion(motion);

                        var motionChain = new ActionChain();
                        motionChain.AddDelaySeconds(animLength);
                        motionChain.AddAction(WorldObject, ActionType.EmoteManager_ExecuteMotion, () => WorldObject.ExecuteMotion(startingMotion, false));

                        motionChain.EnqueueChain();
                    }

                    break;

                /* move to position relative to home */
                case EmoteType.Move:

                    if (creature != null)
                    {
                        // If the landblock is dormant, there are no players in range
                        if (WorldObject.CurrentLandblock?.IsDormant ?? false)
                            break;

                        // are there players within emote range?
                        if (!WorldObject.PlayersInRange(ClientMaxAnimRange))
                            break;

                        var newPos = new Position(creature.Home);
                        newPos.Pos += new Vector3(emote.OriginX ?? 0, emote.OriginY ?? 0, emote.OriginZ ?? 0);      // uses relative position

                        // ensure valid quaternion - all 0s for example can lock up physics engine
                        if (emote.AnglesX != null && emote.AnglesY != null && emote.AnglesZ != null && emote.AnglesW != null &&
                           (emote.AnglesX != 0 || emote.AnglesY != 0 || emote.AnglesZ != 0 || emote.AnglesW != 0))
                        {
                            // also relative, or absolute?
                            newPos.Rotation *= new Quaternion(emote.AnglesX.Value, emote.AnglesY.Value, emote.AnglesZ.Value, emote.AnglesW.Value);
                        }

                        if (Debug)
                            Console.WriteLine(newPos);

                        // get new cell
                        newPos.LandblockId = new LandblockId(PositionExtensions.GetCell(newPos));

                        // TODO: handle delay for this?
                        creature.MoveTo(newPos, creature.GetRunRate(), true, null, emote.Extent);
                    }
                    break;

                case EmoteType.MoveHome:

                    // TODO: call MoveToManager on server, handle delay for this?
                    if (creature != null && creature.Home != null)
                    {
                        // are we already at home origin?
                        if (creature.Location.Pos.Equals(creature.Home.Pos))
                        {
                            // just turnto if required?
                            if (Debug)
                                Console.Write($" - already at home origin, checking rotation");

                            if (!creature.Location.Rotation.Equals(creature.Home.Rotation))
                            {
                                if (Debug)
                                    Console.Write($" - turning to");
                                delay = creature.TurnTo(creature.Home);
                            }
                            else if (Debug)
                                Console.Write($" - already at home rotation, doing nothing");
                        }
                        else
                        {
                            if (Debug)
                                Console.Write($" - {creature.Home}");

                            // how to get delay with this, callback required?
                            creature.MoveTo(creature.Home, creature.GetRunRate(), true, null, emote.Extent);
                        }
                    }
                    break;

                case EmoteType.MoveToPos:

                    if (creature != null)
                    {
                        var currentPos = creature.Location;

                        var newPos = new Position();
                        newPos.LandblockId = new LandblockId(emote.ObjCellId ?? currentPos.LandblockId.Raw);

                        newPos.Pos = new Vector3(emote.OriginX ?? currentPos.Pos.X, emote.OriginY ?? currentPos.Pos.Y, emote.OriginZ ?? currentPos.Pos.Z);

                        if (emote.AnglesX == null || emote.AnglesY == null || emote.AnglesZ == null || emote.AnglesW == null)
                            newPos.Rotation = new Quaternion(currentPos.Rotation.X, currentPos.Rotation.Y, currentPos.Rotation.Z, currentPos.Rotation.W);
                        else
                            newPos.Rotation = new Quaternion(emote.AnglesX ?? 0, emote.AnglesY ?? 0, emote.AnglesZ ?? 0, emote.AnglesW ?? 1);

                        //if (emote.ObjCellId != null)
                        //newPos.LandblockId = new LandblockId(emote.ObjCellId.Value);

                        newPos.LandblockId = new LandblockId(PositionExtensions.GetCell(newPos));

                        // TODO: handle delay for this?
                        creature.MoveTo(newPos, creature.GetRunRate(), true, null, emote.Extent);
                    }
                    break;

                case EmoteType.OpenMe:

                    if (WorldObject is Container openContainer)
                        openContainer.Open(null);
                    else if (WorldObject is Door openDoor)
                        openDoor.Open();

                    break;

                case EmoteType.PetCastSpellOnOwner:

                    if (creature is Pet passivePet && passivePet.P_PetOwner != null)
                    {
                        var spell = new Spell((uint)emote.SpellId);
                        passivePet.TryCastSpell(spell, passivePet.P_PetOwner);
                    }
                    break;

                case EmoteType.PhysScript:

                    WorldObject.PlayParticleEffect((PlayScript)emote.PScript, WorldObject.Guid, emote.Extent);
                    break;

                case EmoteType.PopUp:

                    if (player != null)
                        player.Session.Network.EnqueueSend(new GameEventPopupString(player.Session, emote.Message));
                    break;

                case EmoteType.RemoveContract:

                    if (player != null && emote.Stat.HasValue && emote.Stat.Value > 0)
                        player.HandleActionAbandonContract((uint)emote.Stat);
                    break;

                case EmoteType.RemoveVitaePenalty:

                    if (player != null)
                        player.EnchantmentManager.RemoveVitae();

                    break;

                case EmoteType.ResetHomePosition:

                    if (WorldObject.Location != null)
                        WorldObject.Home = new Position(WorldObject.Location);
                    break;

                case EmoteType.Say:

                    if (Debug)
                        Console.Write($" - {emote.Message}");

                    message = Replace(emote.Message, WorldObject, targetObject, emoteSet.Quest);

                    var name = WorldObject.CreatureType == CreatureType.Olthoi ? WorldObject.Name + "&" : WorldObject.Name;

                    if (emote.Extent > 0)
                        WorldObject.EnqueueBroadcast(new GameMessageHearRangedSpeech(message, name, WorldObject.Guid.Full, emote.Extent, ChatMessageType.Emote), WorldObject.LocalBroadcastRange);
                    else
                        WorldObject.EnqueueBroadcast(new GameMessageHearSpeech(message, name, WorldObject.Guid.Full, ChatMessageType.Emote), WorldObject.LocalBroadcastRange);
                    break;

                case EmoteType.SetAltRacialSkills:
                    break;

                case EmoteType.SetBoolStat:

                    if (player != null)
                    {
                        player.UpdateProperty(player, (PropertyBool)emote.Stat, emote.Amount == 0 ? false : true);
                        player.EnqueueBroadcast(false, new GameMessagePublicUpdatePropertyBool(player, (PropertyBool)emote.Stat, emote.Amount == 0 ? false : true));
                    }
                    break;

                case EmoteType.SetEyePalette:
                    //if (creature != null)
                    //    creature.EyesPaletteDID = (uint)emote.Display;
                    break;

                case EmoteType.SetEyeTexture:
                    //if (creature != null)
                    //    creature.EyesTextureDID = (uint)emote.Display;
                    break;

                case EmoteType.SetFloatStat:

                    if (player != null)
                    {
                        player.UpdateProperty(player, (PropertyFloat)emote.Stat, emote.Percent);
                        player.EnqueueBroadcast(false, new GameMessagePublicUpdatePropertyFloat(player, (PropertyFloat)emote.Stat, Convert.ToDouble(emote.Percent)));
                    }
                    break;

                case EmoteType.SetHeadObject:
                    //if (creature != null)
                    //    creature.HeadObjectDID = (uint)emote.Display;
                    break;

                case EmoteType.SetHeadPalette:
                    break;

                case EmoteType.SetInt64Stat:

                    if (player != null)
                    {
                        player.UpdateProperty(player, (PropertyInt64)emote.Stat, emote.Amount64);
                        player.EnqueueBroadcast(false, new GameMessagePublicUpdatePropertyInt64(player, (PropertyInt64)emote.Stat, Convert.ToInt64(emote.Amount64)));

                        // a set unassigned XP balance: top it up from its overflow bank (Player_Xp)
                        if (IsXpBalanceProperty((PropertyInt64)emote.Stat))
                            player.RefillAvailableXpFromOverflow();
                    }
                    break;

                case EmoteType.SetIntStat:

                    if (player != null)
                    {
                        player.UpdateProperty(player, (PropertyInt)emote.Stat, emote.Amount);
                        player.EnqueueBroadcast(false, new GameMessagePublicUpdatePropertyInt(player, (PropertyInt)emote.Stat, Convert.ToInt32(emote.Amount)));
                    }
                    break;

                case EmoteType.SetMouthPalette:
                    break;

                case EmoteType.SetMouthTexture:
                    //if (creature != null)
                    //    creature.MouthTextureDID = (uint)emote.Display;
                    break;

                case EmoteType.SetNosePalette:
                    break;

                case EmoteType.SetNoseTexture:
                    //if (creature != null)
                    //    creature.NoseTextureDID = (uint)emote.Display;
                    break;

                case EmoteType.SetMyQuestBitsOff:
                case EmoteType.SetQuestBitsOff:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null && emote.Message != null && emote.Amount != null)
                        questTarget.QuestManager.SetQuestBits(emote.Message, (int)emote.Amount, false);

                    break;

                case EmoteType.SetMyQuestBitsOn:
                case EmoteType.SetQuestBitsOn:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null && emote.Message != null && emote.Amount != null)
                        questTarget.QuestManager.SetQuestBits(emote.Message, (int)emote.Amount);

                    break;

                case EmoteType.SetMyQuestCompletions:
                case EmoteType.SetQuestCompletions:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null && emote.Amount != null)
                        questTarget.QuestManager.SetQuestCompletions(emote.Message, (int)emote.Amount);

                    break;

                case EmoteType.SetSanctuaryPosition:

                    if (player != null)
                        // variant review 2026-09-12 (item 11): a bind authored inside a variation must recall to that layer, not the base copy
                        // Review 2026-09-13: the emitter can be an inventory item with no Location - resolve its effective layer
                        // (wielder / container chain), then fall back to the player's.
                        player.SetPosition(PositionType.Sanctuary, new Position(emote.ObjCellId.Value, emote.OriginX.Value, emote.OriginY.Value, emote.OriginZ.Value, emote.AnglesX.Value, emote.AnglesY.Value, emote.AnglesZ.Value, emote.AnglesW.Value, false, VariationManager.GetEffectiveVariationForVisibility(WorldObject) ?? player.Location?.Variation));
                    break;

                case EmoteType.Sound:

                    WorldObject.EnqueueBroadcast(new GameMessageSound(WorldObject.Guid, (Sound)emote.Sound, 1.0f));
                    break;

                case EmoteType.SpendLuminance:

                    if (player != null)
                        if (!player.SpendLuminance(emote.Amount64 ?? emote.HeroXP64 ?? 0))
                        {
                            WorldObject.EnqueueBroadcast(new GameMessageHearSpeech("You do not have enough luminance to do that.", "System", WorldObject.Guid.Full, ChatMessageType.System));
                        }
                    break;

                case EmoteType.StampFellowQuest:

                    if (player != null)
                    {
                        if (player.Fellowship != null && player.Fellowship.ZoneKey == null)   // never on an area fellowship (owner 2026-11-06)
                        {
                            var questName = emote.Message;

                            player.Fellowship.QuestManager.Stamp(emote.Message);
                        }
                    }
                    break;

                case EmoteType.StampMyQuest:
                case EmoteType.StampQuest:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        var questName = emote.Message;

                        if (questName.EndsWith("@#kt", StringComparison.Ordinal))
                            log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: EmoteType.StampQuest({questName}) is a depreciated kill task method.");


                        // community goals: only a count that really went up counts (max solves stop it); StampMyQuest
                        // stamps the NPC itself, never a player, so it never counts
                        var stampSolvesBefore = questTarget is Player ? questTarget.QuestManager.GetCurrentSolves(emote.Message) : 0;
                        questTarget.QuestManager.Stamp(emote.Message);
                        if (questTarget is Player stampedPlayer)
                            ACE.Server.Managers.CommunityGoals.CommunityGoalManager.OnQuestStamped(stampedPlayer, emote.Message,
                                stampedPlayer.QuestManager.GetCurrentSolves(emote.Message) - stampSolvesBefore);
                    }
                    break;

                case EmoteType.GrantRandomQuestStamp:

                    log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: EmoteType.GrantRandomQuestStamp triggered. Player: {(player != null ? player.Name : "null")}");
                    
                    if (player != null)
                    {
                        try
                        {
                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: GrantRandomQuestStamp emote triggered for player {player.Name}.");
                            
                            // Parse the list of available quest stamps from emote.Message
                            // Format: "stamp1,stamp2,..." or "REFUND:itemid|stamp1,stamp2,..."
                            if (string.IsNullOrWhiteSpace(emote.Message))
                            {
                                log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: EmoteType.GrantRandomQuestStamp has no quest stamps specified in Message.");
                                break;
                            }

                            // Parse optional refund item ID from Message field
                            uint? refundItemId = null;
                            string stampList = emote.Message;

                            // Optional "TAKE:<wcid>[:<amount>]|" prefix. When present this action
                            // consumes the turn-in itself, immediately before granting, so the two
                            // cannot be separated. Without it the old shape still works: a separate
                            // TakeItems action earlier in the chain, with the gap that implies.
                            uint takeWcid = 0;
                            var takeAmount = 1;

                            // Trim first: a single leading space would fail the StartsWith, leave takeWcid
                            // at 0, and hand out a free grant with no take and no warning - the one way
                            // left to fail OPEN.
                            stampList = stampList.TrimStart();

                            if (stampList.StartsWith("TAKE:", StringComparison.OrdinalIgnoreCase))
                            {
                                var takeParts = stampList.Split('|', 2);
                                if (takeParts.Length == 2)
                                {
                                    var spec = takeParts[0].Substring(5).Trim().Split(':');

                                    if (spec.Length > 2)
                                    {
                                        // Ignoring a third segment would silently accept TAKE:x:5:9 and
                                        // charge 5 - the same quiet mis-charge the wcid and amount checks
                                        // refuse. Fail closed here too.
                                        log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: TAKE takes at most wcid:amount, got '{takeParts[0]}' - refusing the turn-in. Fix the emote message.");
                                        break;
                                    }

                                    if (uint.TryParse(spec[0], out var parsedTakeWcid) && parsedTakeWcid > 0)
                                    {
                                        takeWcid = parsedTakeWcid;

                                        if (spec.Length > 1)
                                        {
                                            if (!int.TryParse(spec[1], out var parsedAmount) || parsedAmount <= 0)
                                            {
                                                // The amount governs payment as much as the wcid does.
                                                // Falling back to 1 on a typo undercharges silently, forever.
                                                log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: invalid TAKE amount '{spec[1]}' - refusing the turn-in. Fix the emote message.");
                                                break;
                                            }

                                            takeAmount = parsedAmount;
                                        }

                                        // trim here too: " REFUND:..." would slip past the leftover
                                        // guard below and end up stamped as a quest name.
                                        stampList = takeParts[1].TrimStart();
                                    }
                                    else
                                    {
                                        // Falling through would leave takeWcid 0, so the NPC would grant
                                        // for free and could stamp the junk prefix as a quest name. A
                                        // prefix that governs payment must fail closed.
                                        log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: invalid TAKE wcid '{takeParts[0]}' - refusing the turn-in. Fix the emote message.");
                                        break;
                                    }
                                }
                                else
                                {
                                    log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: invalid TAKE format, expected 'TAKE:wcid|...' - refusing the turn-in. Fix the emote message.");
                                    break;
                                }
                            }
                            
                            if (stampList.StartsWith("REFUND:", StringComparison.OrdinalIgnoreCase))
                            {
                                var parts = stampList.Split('|', 2); // Limit to 2 parts to handle stamps with pipes
                                if (parts.Length == 2)
                                {
                                    var refundPart = parts[0].Substring(7).Trim(); // Remove "REFUND:" prefix
                                    if (!string.IsNullOrWhiteSpace(refundPart) && uint.TryParse(refundPart, out uint parsedRefundId) && parsedRefundId > 0)
                                    {
                                        refundItemId = parsedRefundId;
                                        stampList = parts[1].TrimStart();
                                        log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Found refund item ID: {refundItemId}");
                                    }
                                    else
                                    {
                                        log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Invalid refund item ID format: {refundPart}");
                                    }
                                    
                                    // Validate that stamp list is not empty after parsing
                                    if (string.IsNullOrWhiteSpace(stampList))
                                    {
                                        log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: REFUND format found but stamp list is empty.");
                                    }
                                }
                                else
                                {
                                    log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Invalid REFUND format. Expected 'REFUND:itemid|stamps'");
                                }
                            }

                            // Only one prefix of each kind is consumed, so anything left over means the
                            // message is malformed and its junk would be treated as a quest name.
                            if (stampList.StartsWith("TAKE:", StringComparison.OrdinalIgnoreCase)
                                || stampList.StartsWith("REFUND:", StringComparison.OrdinalIgnoreCase))
                            {
                                log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: stamp list still begins with a prefix ('{stampList.Split(',')[0]}') - refusing the turn-in. Fix the emote message.");
                                break;
                            }

                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Parsing quest stamps from Message: {stampList}");

                            // Parse and deduplicate stamps (case-insensitive)
                            var parsedStamps = SplitQuestStamps(stampList);

                            // ILT: a quest marked [NoQB] earns no quest bonus, so it can never be "granted" - the player
                            // would be charged for nothing and the stamp would stay on offer. Leave it out, before payment.
                            var availableStamps = WithoutQbExempt(parsedStamps, QuestManager.IsQbExempt);
                            if (availableStamps.Count < parsedStamps.Count)
                                log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: GrantRandomQuestStamp lists quests marked [NoQB], which are skipped: {string.Join(", ", parsedStamps.Except(availableStamps))}");

                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Found {availableStamps.Count} available quest stamps: {string.Join(", ", availableStamps)}");

                            // Only an empty list exits here. A list that is empty only because every stamp is [NoQB] goes on
                            // to the "nothing eligible" handling below, which refunds an old-style turn-in (REFUND:) that
                            // an earlier TakeItems already consumed, and leaves a TAKE: turn-in untaken.
                            if (parsedStamps.Count == 0)
                            {
                                log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: EmoteType.GrantRandomQuestStamp has no valid quest stamps after parsing.");
                                break;
                            }

                            // Get only the stamps from our available list that the player already has
                            // This is much more efficient than loading all player stamps
                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Checking player's existing quest stamps...");
                            
                            var playerExistingStamps = GetPlayerQuestStamps(player, availableStamps);

                            if (playerExistingStamps == null)
                            {
                                // The account lookup failed. Treating that as "holds nothing" would make
                                // every stamp eligible and charge the player for one they already have.
                                log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: could not read {player.Name}'s account stamps - refusing the turn-in rather than charging blind.");
                                if (player.Session?.Network != null)
                                {
                                    player.Session.Network.EnqueueSend(new GameMessageSystemChat("Something went wrong. Nothing was taken - please try again.", ChatMessageType.Broadcast));
                                }
                                break;
                            }
                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Player has {playerExistingStamps.Count} existing stamps from available list: {string.Join(", ", playerExistingStamps)}");

                            // Filter out stamps the player already has
                            var eligibleStamps = availableStamps
                                .Except(playerExistingStamps, StringComparer.OrdinalIgnoreCase)
                                .ToList();

                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: {eligibleStamps.Count} eligible stamps after filtering: {string.Join(", ", eligibleStamps)}");

                            if (eligibleStamps.Count == 0)
                            {
                                // Player already has all available stamps
                                log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Player already has all available stamps.");
                                if (player.Session?.Network != null)
                                {
                                    player.Session.Network.EnqueueSend(new GameMessageSystemChat("You already have all available quest stamps from this source.", ChatMessageType.Broadcast));
                                }
                                
                                // With TAKE the turn-in has not been consumed yet, so the player still
                                // has it and there is nothing to create, fit or destroy.
                                if (takeWcid != 0)
                                {
                                    log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: nothing to grant, so {takeWcid} was not taken from {player.Name}.");
                                    break;
                                }

                                // Optional: Refund item if specified in Message field (format: "REFUND:itemid|stamps")
                                if (refundItemId.HasValue && refundItemId.Value > 0)
                                {
                                    log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Attempting to refund token {refundItemId.Value} to player.");
                                    var refundItem = WorldObjectFactory.CreateNewWorldObject(refundItemId.Value);
                                    if (refundItem != null)
                                    {
                                        if (player.TryCreateInInventoryWithNetworking(refundItem))
                                        {
                                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Successfully refunded token {refundItemId.Value} to player.");
                                            if (player.Session?.Network != null)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Your token has been returned to you.", ChatMessageType.Broadcast));
                                            }
                                        }
                                        else
                                        {
                                            // Only reachable for an NPC still on the old shape (no TAKE prefix), and
                                            // then only if the capacity reservation in BuildRewardBatch failed to stop
                                            // the chain. A TAKE NPC never gets here: with nothing to grant it returns
                                            // above without taking anything. Loud, because someone is owed an item.
                                            log.Error($"[REFUND LOST] 0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: refund token {refundItemId.Value} could not be given to {player.Name} (0x{player.Guid}) - the capacity gate should have prevented this turn-in. MANUAL RESTORE NEEDED.");
                                            refundItem.Destroy();
                                            if (player.Session?.Network != null)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Warning: Could not return your token (inventory full?). Contact an admin.", ChatMessageType.Broadcast));
                                            }
                                        }
                                    }
                                    else
                                    {
                                        log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Failed to create refund item {refundItemId.Value} - item does not exist.");
                                        if (player.Session?.Network != null)
                                        {
                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat("Warning: Could not return your token (invalid item). Contact an admin.", ChatMessageType.Broadcast));
                                        }
                                    }
                                }
                                break;
                            }

                            // Randomly select one from the remaining available stamps
                            // ThreadSafeRandom.Next is inclusive on both ends, so we need Count - 1 for the max
                            // When Count == 1, this evaluates to Next(0, 0) which correctly returns 0
                            var randomIndex = eligibleStamps.Count == 1 ? 0 : ThreadSafeRandom.Next(0, eligibleStamps.Count - 1);
                            var selectedQuestStamp = eligibleStamps[randomIndex];

                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Selected quest stamp: {selectedQuestStamp} (index {randomIndex})");

                            // Take the turn-in here, immediately before the grant, so nothing can run
                            // between them. A separate TakeItems action earlier in the chain leaves a
                            // window where the NPC can be destroyed and the item is lost for nothing.
                            //
                            // 🔴 Every refusal below is a plain `break`, which ends this ACTION, not the
                            // chain - later actions still run. That is safe only because nothing follows
                            // a TAKE 136 except the gate StampQuest. Put a Give or an Award after one and
                            // a refused player collects it without paying.
                            if (takeWcid != 0 && player.IsMule)
                            {
                                // EnsureAccountQuestStamp and UpdatePlayerQuestCompletions both refuse to
                                // credit a mule, so taking the turn-in would destroy it for nothing, every
                                // time, with no message. Refuse before charging.
                                log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: {player.Name} is a mule - nothing taken, nothing granted.");
                                if (player.Session?.Network != null)
                                {
                                    player.Session.Network.EnqueueSend(new GameMessageSystemChat("This character cannot earn quest bonus.", ChatMessageType.Broadcast));
                                }

                                break;
                            }

                            if (takeWcid != 0)
                            {
                                // TryConsumeFromInventoryWithNetworking returns TRUE when the player has
                                // none of the wcid - the loop simply never runs - so possession has to be
                                // checked first. Same shape as the stock TakeItems handler, equipped
                                // fallback included, so converted NPCs keep accepting a wielded turn-in.
                                // Note: the two sources are checked independently, so a turn-in split
                                // across pack and equipment (3 carried, 2 worn, amount 5) is refused even
                                // though the player holds enough. Only reachable via the :amount grammar;
                                // every NPC shipped here takes 1.
                                var taken = (player.GetNumInventoryItemsOfWCID(takeWcid) >= takeAmount
                                             && player.TryConsumeFromInventoryWithNetworking(takeWcid, takeAmount))
                                            || (player.GetNumEquippedObjectsOfWCID(takeWcid) >= takeAmount
                                                && player.TryConsumeFromEquippedObjectsWithNetworking(takeWcid, takeAmount));

                                if (!taken)
                                {
                                    log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: {player.Name} does not have {takeAmount}x {takeWcid} - nothing taken, nothing granted.");
                                    if (player.Session?.Network != null)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat("You do not have what that requires.", ChatMessageType.Broadcast));
                                    }

                                    // Deliberately NOT AbortEmoteChain: that flag leaks to a sibling
                                    // nested chain when Nested > 0 (see DoEnqueue's scan-ahead). The
                                    // cost of a plain break is the gate cooldown on a turn-in that did
                                    // nothing, which is the smaller harm.
                                    break;
                                }

                                log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: took {takeAmount}x {takeWcid} from {player.Name}.");
                            }

                            // Grant the selected stamp
                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Granting quest stamp: {selectedQuestStamp}");
                            var characterSolves = player.QuestManager.Stamp(selectedQuestStamp);

                            // Stamp() only writes the account-level quest bonus when the CHARACTER's solve
                            // count lands on exactly 1. Eligibility above is read from the ACCOUNT table, so
                            // a quest this character solved long ago - with no account row - is offered,
                            // charged for, bumped 1 -> 2, and awards nothing at all. It then stays eligible
                            // and eats the next turn-in too. The stamp is what was paid for, so make sure
                            // the account row exists either way.
                            if (QuestManager.EnsureAccountQuestStamp(player, selectedQuestStamp, out var creditFailed))
                            {
                                log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: wrote the missing account row for {selectedQuestStamp} ({player.Name} had solved it on this character already).");
                                player.SendMessage($"You've stamped {selectedQuestStamp}!", ChatMessageType.Advancement);
                            }
                            else if (creditFailed)
                            {
                                // Payment already happened, so this is the one case where the player is out
                                // of pocket with nothing recorded. Hand a TAKE turn-in back: with no account
                                // row the stamp stays eligible, so a later turn-in can still earn it. An NPC
                                // on the old shape took its payment in an earlier action this one cannot see,
                                // so there is nothing to return here and it stays a manual restore.
                                var returned = takeWcid != 0 ? ReturnQuestStampTake(player, takeWcid, takeAmount) : 0;

                                if (takeWcid != 0 && returned == takeAmount)
                                {
                                    log.Error($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: could not record the credit for {selectedQuestStamp} for {player.Name} - returned {returned}x {takeWcid}.");
                                    if (player.Session?.Network != null)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your stamp could not be recorded, so your turn-in was returned. Please try again later.", ChatMessageType.Broadcast));
                                    }
                                }
                                else
                                {
                                    log.Error($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: took payment from {player.Name} (0x{player.Guid}) for {selectedQuestStamp} but could not record the credit, and returned {returned} of {takeAmount}x {takeWcid}. MANUAL RESTORE NEEDED.");
                                    if (player.Session?.Network != null)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your stamp could not be recorded. Please contact an admin.", ChatMessageType.Broadcast));
                                    }
                                }
                            }
                            else if (characterSolves != 1)
                            {
                                // Stamp() did not credit the account (this was a re-solve) and the row was
                                // already there, so the player just paid for something they had. Say so
                                // rather than letting it look like a successful turn-in.
                                log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: {player.Name} paid for {selectedQuestStamp} but the account already held it.");
                                if (player.Session?.Network != null)
                                {
                                    player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You already had {selectedQuestStamp} on this account.", ChatMessageType.Broadcast));
                                }
                            }

                            log.Debug($"0x{WorldObject.Guid}:{WorldObject.Name}.EmoteManager.ExecuteEmote: Successfully granted quest stamp: {selectedQuestStamp}");
                        }
                        catch (Exception ex)
                        {
                            log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: EmoteType.GrantRandomQuestStamp encountered an error: {ex.Message}", ex);
                        }
                    }
                    else
                    {
                        log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: EmoteType.GrantRandomQuestStamp called but player is null.");
                    }
                    break;

                case EmoteType.RegisterPetSkin:
                    // Pet Registry - register captured essence to player's account
                    // In emote context: player is the target, WorldObject is the NPC
                    // The essence WCID is stored in emote.WeenieClassId
                    if (player != null)
                    {
                        // Find the captured essence
                        // Priority: Use LastGivenItem since Give emotes remove item from inventory
                        WorldObject essence = null;
                        
                        // 1. Use the directly given item (HIGHEST PRIORITY - works with Give emotes)
                        if (player.LastGivenItem != null && MonsterCapture.IsCapturedAppearance(player.LastGivenItem))
                        {
                            essence = player.LastGivenItem;
                        }
                        // 2. Fallback: Check LastGivenItemGuid in inventory (for Refuse emotes)
                        else if (player.LastGivenItemGuid != ObjectGuid.Invalid)
                        {
                            var givenItem = player.GetInventoryItem(player.LastGivenItemGuid);
                            
                            if (givenItem != null && MonsterCapture.IsCapturedAppearance(givenItem))
                            {
                                essence = givenItem;
                            }
                        }
                        // 3. WCID Fallback: Try to find by emote's WCID
                        else if (emote.WeenieClassId.HasValue && emote.WeenieClassId.Value > 0)
                        {
                            essence = player.FindObject(
                                player.GetInventoryItemsOfWCID((uint)emote.WeenieClassId.Value).FirstOrDefault()?.Guid.Full ?? 0,
                                Player.SearchLocations.MyInventory,
                                out _, out _, out _);
                        }
                        
                        // Clear ephemeral context after use
                        player.LastGivenItemGuid = ObjectGuid.Invalid;
                        player.LastGivenItem = null;
                        
                        if (essence != null)
                        {
                            // Create hollow essence BEFORE registering (in case registration already exists)
                            // This ensures the player always gets a hollow essence back
                            var hollowEssence = MonsterCapture.CreateHollowEssence(essence);
                            
                            // Register the essence (awards QB if not already registered)
                            PetRegistryManager.RegisterEssence(player, essence);
                            
                            // Give the hollow essence back to the player
                            if (hollowEssence != null)
                            {
                                if (!player.TryCreateInInventoryWithNetworking(hollowEssence))
                                {
                                    // If inventory is full, drop it on the ground near the player
                                    hollowEssence.Location = player.Location.InFrontOf(2f);
                                    hollowEssence.Location.LandblockId = new LandblockId(hollowEssence.Location.GetCell());
                                    hollowEssence.EnterWorld();
                                    player.SendMessage("Your inventory is full. The hollow essence was placed on the ground.");
                                }
                                else
                                {
                                    player.SendMessage($"Prof. Ruggan returns a Hollow {essence.GetProperty(PropertyString.CapturedCreatureName)} Essence to you.");
                                }
                            }
                            else
                            {
                                // Hollow essence creation failed - this shouldn't happen but log it
                                player.SendMessage("Failed to create hollow essence. Please contact an administrator.");
                                log.Error($"[MonsterCapture] Failed to create hollow essence for {player.Name} - essence was registered but hollow not returned");
                            }
                        }
                        else
                        {
                            player.SendMessage("You need to show me a captured essence to register.");
                        }
                    }
                    break;

                case EmoteType.InqPetRegistryCount:
                    // Pet Registry - check if player's pet registry count is within min/max range
                    // Uses emote.Min and emote.Max for range, emote.Message for quest name
                    // Branches to QuestSuccess if count is in range, QuestFailure otherwise
                    if (player != null)
                    {
                        var petCount = PetRegistryManager.GetPetRegistryCount(player.Account.AccountId);
                        var minCount = emote.Min ?? int.MinValue;
                        var maxCount = emote.Max ?? int.MaxValue;
                        
                        var inRange = petCount >= minCount && petCount <= maxCount;
                        
                        log.Debug($"[InqPetRegistryCount] Player {player.Name}: count={petCount}, min={minCount}, max={maxCount}, inRange={inRange}");
                        
                        ExecuteEmoteSet(inRange ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.InqPetRegistryCreatureType:
                    // Pet Registry - check if player has ANY pet of a specific creature type
                    // Uses emote.Stat field for CreatureType (Drudge=2, Banderling=6, etc.)
                    // Branches to QuestSuccess if has type, QuestFailure if first of type
                    if (player != null)
                    {
                        var creatureType = emote.Stat;
                        if (creatureType.HasValue)
                        {
                            var hasType = PetRegistryManager.HasCreatureType(player.Account.AccountId, (uint)creatureType.Value);
                            
                            log.Debug($"[InqPetRegistryCreatureType] Player {player.Name}: creatureType={creatureType}, hasType={hasType}");
                            
                            ExecuteEmoteSet(hasType ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                        }
                    }
                    break;

                case EmoteType.JailPlayer:
                    if (player != null)
                    {
                        if (emote.Amount == 1)
                            player.SendToJail();
                        else if (emote.Amount == 2)
                            player.SendToJail(countsTowardTotal: false);   // a quest's jail: same sentence, no TimesJailed or jail_fresh_meat
                        else if (emote.Amount == 0)
                            player.ReleaseFromJail();
                        else
                            log.Debug($"[JailPlayer] Unexpected emote.Amount value of {emote.Amount}");
                    }
                    break;

                case EmoteType.StartBarber:

                    if (player != null)
                        player.StartBarber();
                    break;

                case EmoteType.StartEvent:

                    EventManager.StartEvent(emote.Message, WorldObject, targetObject);
                    break;

                case EmoteType.StopEvent:

                    EventManager.StopEvent(emote.Message, WorldObject, targetObject);
                    break;

                case EmoteType.TakeItems:

                    if (player != null)
                    {
                        var weenieItemToTake = emote.WeenieClassId ?? 0;
                        var amountToTake = emote.StackSize ?? 1;

                        if (weenieItemToTake == 0)
                        {
                            log.Warn($"EmoteManager.Execute: 0x{WorldObject.Guid} {WorldObject.Name} ({WorldObject.WeenieClassId}) EmoteType.TakeItems has invalid emote.WeenieClassId: {weenieItemToTake}");
                            break;
                        }

                        if (amountToTake < -1 || amountToTake == 0)
                        {
                            log.Warn($"EmoteManager.Execute: 0x{WorldObject.Guid} {WorldObject.Name} ({WorldObject.WeenieClassId}) EmoteType.TakeItems has invalid emote.StackSize: {amountToTake}");
                            break;
                        }

                        if ((player.GetNumInventoryItemsOfWCID(weenieItemToTake) > 0 && player.TryConsumeFromInventoryWithNetworking(weenieItemToTake, amountToTake == -1 ? int.MaxValue : amountToTake))
                            || (player.GetNumEquippedObjectsOfWCID(weenieItemToTake) > 0 && player.TryConsumeFromEquippedObjectsWithNetworking(weenieItemToTake, amountToTake == -1 ? int.MaxValue : amountToTake)))
                        {
                            var itemTaken = DatabaseManager.World.GetCachedWeenie(weenieItemToTake);
                            if (itemTaken != null)
                            {
                                var amount = amountToTake == -1 ? "all" : amountToTake.ToString();

                                var msg = $"You hand over {amount} of your {itemTaken.GetPluralName()}.";

                                player.Session.Network.EnqueueSend(new GameMessageSystemChat(msg, ChatMessageType.Broadcast));
                            }
                        }
                    }
                    break;

                case EmoteType.TeachSpell:

                    if (player != null)
                        player.LearnSpellWithNetworking((uint)emote.SpellId, false);
                    break;

                case EmoteType.TeleportSelf:

                    //if (WorldObject is Player)
                    //(WorldObject as Player).Teleport(emote.Position);
                    break;

                case EmoteType.TeleportTarget:

                    if (player != null)
                    {
                        if (emote.ObjCellId.HasValue && emote.OriginX.HasValue && emote.OriginY.HasValue && emote.OriginZ.HasValue && emote.AnglesX.HasValue && emote.AnglesY.HasValue && emote.AnglesZ.HasValue && emote.AnglesW.HasValue)
                        {
                            if (emote.ObjCellId.Value > 0)
                            {
                                var variation = emote.Stat;
                                var destination = new Position(emote.ObjCellId.Value, emote.OriginX.Value, emote.OriginY.Value, emote.OriginZ.Value, emote.AnglesX.Value, emote.AnglesY.Value, emote.AnglesZ.Value, emote.AnglesW.Value, false, variation);

                                // tiered dungeons: a teleport inside a tier copy stays in that tier; refused when that tier's
                                // copy has been closed meanwhile (its lobby falls back to the retail lobby, so this is rare)
                                if (TieredDungeonRegistry.KeepTier(player.Location, destination))
                                {
                                    WorldObject.AdjustDungeon(destination);
                                    WorldManager.ThreadSafeTeleport(player, destination);
                                }
                                else
                                    player.Session.Network.EnqueueSend(new GameMessageSystemChat("This arena is closed at the moment.", ChatMessageType.Broadcast));
                            }
                            else // position is relative to WorldObject's current location
                            {
                                var relativeDestination = new Position(WorldObject.Location);
                                relativeDestination.Pos += new Vector3(emote.OriginX.Value, emote.OriginY.Value, emote.OriginZ.Value);
                                relativeDestination.Rotation = new Quaternion(emote.AnglesX.Value, emote.AnglesY.Value, emote.AnglesZ.Value, emote.AnglesW.Value);
                                relativeDestination.LandblockId = new LandblockId(relativeDestination.GetCell());

                                WorldObject.AdjustDungeon(relativeDestination);
                                WorldManager.ThreadSafeTeleport(player, relativeDestination);
                            }
                        }
                    }
                    break;

                case EmoteType.Tell:

                    if (player != null)
                    {
                        message = Replace(emote.Message, WorldObject, player, emoteSet.Quest);
                        player.Session.Network.EnqueueSend(new GameEventTell(WorldObject, message, player, ChatMessageType.Tell));
                    }
                    break;

                case EmoteType.TellQuestStampsLeft:

                    // ILT custom: adding this step is what lets players ask an NPC how many of its stamps they still lack. A
                    // mule can't earn stamps, so it isn't told it has any left.
                    if (player != null && !player.IsMule)
                    {
                        message = QuestStampsLeftText(player, emote.Message, emote.TestString);

                        if (message != null)
                        {
                            message = Replace(message, WorldObject, player, emoteSet.Quest);
                            player.Session.Network.EnqueueSend(new GameEventTell(WorldObject, message, player, ChatMessageType.Tell));
                        }
                    }
                    break;

                case EmoteType.TellFellow:

                    if (player != null)
                    {
                        var fellowship = player.Fellowship;
                        if (fellowship != null)
                        {
                            text = Replace(emote.Message, WorldObject, player, emoteSet.Quest);

                            fellowship.TellFellow(WorldObject, text);
                        }
                    }
                    break;

                case EmoteType.TextDirect:

                    if (player != null)
                    {
                        message = Replace(emote.Message, WorldObject, player, emoteSet.Quest);
                        player.Session.Network.EnqueueSend(new GameMessageSystemChat(message, ChatMessageType.Broadcast));
                    }
                    break;

                case EmoteType.Turn:

                    if (creature != null)
                    {
                        // turn to heading
                        var rotation = new Quaternion(emote.AnglesX ?? 0, emote.AnglesY ?? 0, emote.AnglesZ ?? 0, emote.AnglesW ?? 1);
                        var newPos = new Position(creature.Location);
                        newPos.Rotation = rotation;

                        var rotateTime = creature.TurnTo(newPos);
                        delay = rotateTime;
                    }
                    break;

                case EmoteType.TurnToTarget:

                    if (creature != null && targetCreature != null)
                        delay = creature.Rotate(targetCreature);

                    break;

                case EmoteType.UntrainSkill:

                    if (player != null)
                        player.ResetSkill((Skill)emote.Stat);
                    break;

                case EmoteType.UpdateFellowQuest:

                    if (player != null)
                    {
                        if (player.Fellowship != null && player.Fellowship.ZoneKey == null)   // never on an area fellowship (owner 2026-11-06)
                        {
                            var questName = emote.Message;

                            var hasQuest = player.Fellowship.QuestManager.HasQuest(questName);

                            if (!hasQuest)
                            {
                                // add new quest
                                player.Fellowship.QuestManager.Update(questName);
                                hasQuest = player.Fellowship.QuestManager.HasQuest(questName);
                                ExecuteEmoteSet(hasQuest ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                            }
                            else
                            {
                                // update existing quest
                                var canSolve = player.Fellowship.QuestManager.CanSolve(questName);
                                if (canSolve)
                                    player.Fellowship.QuestManager.Stamp(questName);
                                ExecuteEmoteSet(canSolve ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                            }
                        }
                        else
                            ExecuteEmoteSet(EmoteCategory.QuestNoFellow, emote.Message, targetObject, true);
                    }
                    break;

                case EmoteType.UpdateMyQuest:
                case EmoteType.UpdateQuest:

                    questTarget = GetQuestTarget((EmoteType)emote.Type, targetCreature, creature);

                    if (questTarget != null)
                    {
                        var questName = emote.Message;

                        var hasQuest = questTarget.QuestManager.HasQuest(questName);

                        if (!hasQuest)
                        {
                            // add new quest
                            questTarget.QuestManager.Update(questName);
                            hasQuest = questTarget.QuestManager.HasQuest(questName);
                            ExecuteEmoteSet(hasQuest ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                        }
                        else
                        {
                            // update existing quest
                            var canSolve = questTarget.QuestManager.CanSolve(questName);
                            if (canSolve)
                                questTarget.QuestManager.Stamp(questName);
                            ExecuteEmoteSet(canSolve ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, emote.Message, targetObject, true);
                        }
                    }

                    break;

                case EmoteType.WorldBroadcast:

                    message = Replace(text, WorldObject, targetObject, emoteSet.Quest);

                    PlayerManager.BroadcastToAll(new GameMessageSystemChat(message, ChatMessageType.WorldBroadcast));

                    if (ACE.Server.Managers.ServerConfig.discord_broadcast_level.Value >= (long)ACE.Common.DiscordLogLevel.Info)
                    _ = DiscordChatManager.SendDiscordMessage("BROADCAST", message, ConfigManager.Config.Chat.GeneralChannelId);

                    PlayerManager.LogBroadcastChat(Channel.AllBroadcast, WorldObject, message);

                    break;
                case EmoteType.StartDynamicQuest:
                    if (player != null)
                    {
                        if (QuestManager.IsDynamicQuestEligible(player))
                        {
                            player.QuestManager.ComputeDynamicQuest("Dynamic_1", player.Session, false);
                        }
                        else
                        {
                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"The Town Crier looks at you, exhausted, clearly nursing a writers cramp. Perhaps you should come back tomorrow...", ChatMessageType.Tell));
                        }

                    }

                    break;
                case EmoteType.StartDynamicBounty:
                    if (player != null)
                    {

                    }
                    break;
                case EmoteType.PromptAddAugment:
                    if (player != null)
                    {
                        switch (emote.Message)
                        {
                            case "Creature":
                            case "Creature10":
                            case "Creature50":
                            case "Creature100":
                                {
                                    long creatureAugs = player.LuminanceAugmentCreatureCount ?? 0;

                                    // Determine the number of augmentations based on emote.Message
                                    int augCount = emote.Message == "Creature" ? 1 :
                                                   emote.Message == "Creature10" ? 10 :
                                                   emote.Message == "Creature50" ? 50 :
                                                   emote.Message == "Creature100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Creature", creatureAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = creatureAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 5250)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 5250
                                        }
                                        else if (currentAugCount >= 4750)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 4750
                                        }
                                        else if (currentAugCount >= 4000)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 4000
                                        }
                                        else if (currentAugCount >= 2750)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 2750
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance to proceed
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on creatureAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentCreatureCount ?? 0) != creatureAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations or the gem's price changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "Creature", player.LuminanceAugmentCreatureCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct augmentation item based on the number of augmentations
                                            int itemId = augCount == 1 ? 300005 :
                                                         augCount == 10 ? 81000125 :
                                                         augCount == 50 ? 81000135 :
                                                         augCount == 100 ? 81000145 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentCreatureCount = (player.LuminanceAugmentCreatureCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Creature casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your Creature spell effects. Are you sure?");
                                    }
                                }
                                break;
                            case "Item":
                            case "Item10":
                            case "Item50":
                            case "Item100":
                                {
                                    long itemAugs = player.LuminanceAugmentItemCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Item" ? 1 :
                                                   emote.Message == "Item10" ? 10 :
                                                   emote.Message == "Item50" ? 50 :
                                                   emote.Message == "Item100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Item", itemAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = itemAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3500)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3500
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2000)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2000
                                        }
                                        else if (currentAugCount >= 1250)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1250
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on itemAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentItemCount ?? 0) != itemAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations or the gem's price changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "Item", player.LuminanceAugmentItemCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 300006 :
                                                         augCount == 10 ? 81000126 :
                                                         augCount == 50 ? 81000136 :
                                                         augCount == 100 ? 81000146 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentItemCount = (player.LuminanceAugmentItemCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Item casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your Item spell effects. Are you sure?");
                                    }
                                }
                                break;

                            case "Life":
                            case "Life10":
                            case "Life50":
                            case "Life100":
                                {
                                    long lifeAugs = player.LuminanceAugmentLifeCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Life" ? 1 :
                                                   emote.Message == "Life10" ? 10 :
                                                   emote.Message == "Life50" ? 50 :
                                                   emote.Message == "Life100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Life", lifeAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = lifeAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3750)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3750
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2000)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2000
                                        }
                                        else if (currentAugCount >= 1000)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1000
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on lifeAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentLifeCount ?? 0) != lifeAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations or the gem's price changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "Life", player.LuminanceAugmentLifeCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 300007 :
                                                         augCount == 10 ? 81000127 :
                                                         augCount == 50 ? 81000137 :
                                                         augCount == 100 ? 81000147 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentLifeCount = (player.LuminanceAugmentLifeCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Life casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your Life spell effects. Are you sure?");
                                    }
                                }
                                break;

                            case "War":
                            case "War10":
                            case "War50":
                            case "War100":
                                {
                                    long warAugs = player.LuminanceAugmentWarCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "War" ? 1 :
                                                   emote.Message == "War10" ? 10 :
                                                   emote.Message == "War50" ? 50 :
                                                   emote.Message == "War100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "War", warAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = warAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3750)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3750
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2500)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2500
                                        }
                                        else if (currentAugCount >= 1750)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1750
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on warAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentWarCount ?? 0) != warAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "War", player.LuminanceAugmentWarCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 300008 :
                                                         augCount == 10 ? 81000128 :
                                                         augCount == 50 ? 81000138 :
                                                         augCount == 100 ? 81000148 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentWarCount = (player.LuminanceAugmentWarCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your War casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your War spell effects. Are you sure?");
                                    }
                                }
                                break;
                            case "Void":
                            case "Void10":
                            case "Void50":
                            case "Void100":
                                {
                                    long voidAugs = player.LuminanceAugmentVoidCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Void" ? 1 :
                                                   emote.Message == "Void10" ? 10 :
                                                   emote.Message == "Void50" ? 50 :
                                                   emote.Message == "Void100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Void", voidAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = voidAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3750)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3750
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2500)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2500
                                        }
                                        else if (currentAugCount >= 1750)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1750
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on voidAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentVoidCount ?? 0) != voidAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "Void", player.LuminanceAugmentVoidCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 300009 :
                                                         augCount == 10 ? 81000129 :
                                                         augCount == 50 ? 81000139 :
                                                         augCount == 100 ? 81000149 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentVoidCount = (player.LuminanceAugmentVoidCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Void casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your Void spell effects. Are you sure?");
                                    }
                                }
                                break;
                            case "Melee":
                            case "Melee10":
                            case "Melee50":
                            case "Melee100":
                                {
                                    long meleeAugs = player.LuminanceAugmentMeleeCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Melee" ? 1 :
                                                   emote.Message == "Melee10" ? 10 :
                                                   emote.Message == "Melee50" ? 50 :
                                                   emote.Message == "Melee100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Melee", meleeAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = meleeAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3750)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3750
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2500)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2500
                                        }
                                        else if (currentAugCount >= 1750)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1750
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on meleeAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentMeleeCount ?? 0) != meleeAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "Melee", player.LuminanceAugmentMeleeCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 2003002 :
                                                         augCount == 10 ? 81000133 :
                                                         augCount == 50 ? 81000143 :
                                                         augCount == 100 ? 81000153 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentMeleeCount = (player.LuminanceAugmentMeleeCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Melee casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your Melee spell effects. Are you sure?");
                                    }
                                }
                                break;
                            case "Missile":
                            case "Missile10":
                            case "Missile50":
                            case "Missile100":
                                {
                                    long missileAugs = player.LuminanceAugmentMissileCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Missile" ? 1 :
                                                   emote.Message == "Missile10" ? 10 :
                                                   emote.Message == "Missile50" ? 50 :
                                                   emote.Message == "Missile100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Missile", missileAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // priced from the count itself (the T11-T14 price floor is gone since the aug pool, owner 2026-11-25)
                                    long priceFrom = missileAugs;
                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = priceFrom + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3750)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3750
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2500)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2500
                                        }
                                        else if (currentAugCount >= 1750)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1750
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            // the price above was worked out on missileAugs: a reward or school gem that landed while the box was open changes it
                                            if ((player.LuminanceAugmentMissileCount ?? 0) != missileAugs)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("Your augmentations changed while this was open - use the gem again for the new price.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!CheckAugmentationCap(player, "Missile", player.LuminanceAugmentMissileCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 2003003 :
                                                         augCount == 10 ? 81000134 :
                                                         augCount == 50 ? 81000144 :
                                                         augCount == 100 ? 81000154 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentMissileCount = (player.LuminanceAugmentMissileCount ?? 0) + augCount; // fresh read: rewards / school gems can land while the box is open
                                            ACE.Server.Managers.ZoneControl.AugGems.NoteHeldSoon(player);   // off-thread pay reads see the new count (CodeRabbit #665)

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Missile casting abilities by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your Missile spell effects. Are you sure?");
                                    }
                                }
                                break;
                            case "Duration":
                            case "Duration10":
                            case "Duration50":
                            case "Duration100":
                                {
                                    long durationAugs = player.LuminanceAugmentSpellDurationCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Duration" ? 1 :
                                                   emote.Message == "Duration10" ? 10 :
                                                   emote.Message == "Duration50" ? 50 :
                                                   emote.Message == "Duration100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Duration", durationAugs, augCount))
                                        break;

                                    // Calculate total duration increase (e.g., 5% per augmentation)
                                    double durationIncreasePercent = augCount * 5.0;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = durationAugs + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3000)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2500)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 2500
                                        }
                                        else if (currentAugCount >= 2000)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2000
                                        }
                                        else if (currentAugCount >= 1000)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1000
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            if (!CheckAugmentationCap(player, "Duration", player.LuminanceAugmentSpellDurationCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 300016 :
                                                         augCount == 10 ? 81000130 :
                                                         augCount == 50 ? 81000140 :
                                                         augCount == 100 ? 81000150 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentSpellDurationCount = durationAugs + augCount;

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your spell Duration by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {durationIncreasePercent}% to the duration of all of your spell effects. Are you sure?");
                                    }
                                }
                                break;
                            case "Specialize":
                            case "Specialize10":
                            case "Specialize50":
                            case "Specialize100":
                                {
                                    long specAugs = player.LuminanceAugmentSpecializeCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Specialize" ? 1 :
                                                   emote.Message == "Specialize10" ? 10 :
                                                   emote.Message == "Specialize50" ? 50 :
                                                   emote.Message == "Specialize100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Specialize", specAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = specAugs + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Apply cost multiplier based on augmentation threshold at THIS point
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 2750)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 2750
                                        }
                                        else if (currentAugCount >= 2250)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 2250
                                        }
                                        else if (currentAugCount >= 2000)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2000
                                        }
                                        else if (currentAugCount >= 1750)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1750
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            if (!CheckAugmentationCap(player, "Specialize", player.LuminanceAugmentSpecializeCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 300021 :
                                                         augCount == 10 ? 81000131 :
                                                         augCount == 50 ? 81000141 :
                                                         augCount == 100 ? 81000151 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentSpecializeCount = specAugs + augCount;

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your Max Specialized Skill Credits by {augCount}.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} points to your max specialized skill credits. Are you sure?");
                                    }
                                }
                                break;
                            case "Summon":
                            case "Summon10":
                            case "Summon50":
                            case "Summon100":
                                {
                                    long summonAugs = player.LuminanceAugmentSummonCount ?? 0;

                                    // Define how many augmentations will be applied
                                    int augCount = emote.Message == "Summon" ? 1 :
                                                   emote.Message == "Summon10" ? 10 :
                                                   emote.Message == "Summon50" ? 50 :
                                                   emote.Message == "Summon100" ? 100 : 0;

                                    if (!CheckAugmentationCap(player, "Summon", summonAugs, augCount))
                                        break;

                                    // Base cost per augmentation (prefers live cached weenie over biota snapshot)
                                    GetPromptAddAugmentEconomy(WorldObject, emote, out double baseCost, out double percentIncrease);
                                    double totalCost = 0;

                                    // Calculate cumulative cost with per-augmentation multipliers
                                    for (int i = 0; i < augCount; i++)
                                    {
                                        long currentAugCount = summonAugs + i;
                                        double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));

                                        // Same tier breakpoints as Item (not Creature): 1250 / 2000 / 3000 / 3500 → 4x / 8x / 16x / 24x
                                        double multiplier = 1.0;
                                        if (currentAugCount >= 3500)
                                        {
                                            multiplier = 24; // Apply 24x multiplier for augments >= 3500
                                        }
                                        else if (currentAugCount >= 3000)
                                        {
                                            multiplier = 16; // Apply 16x multiplier for augments >= 3000
                                        }
                                        else if (currentAugCount >= 2000)
                                        {
                                            multiplier = 8; // Apply 8x multiplier for augments >= 2000
                                        }
                                        else if (currentAugCount >= 1250)
                                        {
                                            multiplier = 4; // Apply 4x multiplier for augments >= 1250
                                        }

                                        totalCost += augCost * multiplier;
                                    }

                                    // Check if the player has enough Luminance
                                    if (player.BankedLuminance < totalCost)
                                    {
                                        player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                    }
                                    else
                                    {
                                        player.ConfirmationManager.EnqueueSend(new Confirmation_Custom(player.Guid, (bool response, bool _) =>
                                        {
                                            if (!response) return;
                                            if (!CheckAugmentationCap(player, "Summon", player.LuminanceAugmentSummonCount ?? 0, augCount))
                                                return;
                                            if (player.BankedLuminance < totalCost)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You do not have enough luminance to use this gem. This will require {totalCost:N0} luminance.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            // Consume the correct item based on augCount
                                            int itemId = augCount == 1 ? 2003001 :
                                                         augCount == 10 ? 81000132 :
                                                         augCount == 50 ? 81000142 :
                                                         augCount == 100 ? 81000152 : 0;
                                            // the gem must still be in the pack (the box does not hold it, and the consume below says true when nothing is there)
                                            if (itemId != 0 && player.GetNumInventoryItemsOfWCID((uint)itemId) < 1)
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem is no longer in your pack.", ChatMessageType.Broadcast));
                                                return;
                                            }
                                            if (!player.SpendLuminance((long)totalCost))
                                            {
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Failed to spend the necessary luminance. Please try again.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            if (itemId != 0 && !player.TryConsumeFromInventoryWithNetworking((uint)itemId, 1))
                                            {
                                                log.Error($"[AugGem] {player.Name}: spent {totalCost:N0} luminance but the gem {itemId} could not be consumed - no augmentations given");
                                                player.Session.Network.EnqueueSend(new GameMessageSystemChat("The gem could not be used. Please tell staff.", ChatMessageType.Broadcast));
                                                return;
                                            }

                                            // Apply the augmentations
                                            player.LuminanceAugmentSummonCount = summonAugs + augCount;

                                            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You have successfully increased your summons attributes and skills by {augCount} point(s) each.", ChatMessageType.Broadcast));
                                        }), $"You are about to spend {totalCost:N0} luminance to add {augCount} point(s) to all of your summons attributes and skills. Are you sure?");
                                    }
                                }
                                break;
                            case "Triune":
                            case "Triune10":
                            case "Triune50":
                            case "Triune100":
                                // RETIRED 2026-11-22 (Triune retire): the Triune Weave lives in Creature / Item / Life now. The gem
                                // does nothing and is kept - never consumed, never deleted.
                                player.Session.Network.EnqueueSend(new GameMessageSystemChat(RetiredGemLine, ChatMessageType.Broadcast));
                                break;
                            case "Wrath":
                            case "Wrath10":
                            case "Wrath50":
                            case "Wrath100":
                            case "Nether":
                            case "Nether10":
                            case "Nether50":
                            case "Nether100":
                            case "Steel":
                            case "Steel10":
                            case "Steel50":
                            case "Steel100":
                            case "TrueShot":
                            case "TrueShot10":
                            case "TrueShot50":
                            case "TrueShot100":
                                {
                                    var moteMessage = emote.Message;
                                    int augCount = moteMessage.EndsWith("100") ? 100 :
                                                   moteMessage.EndsWith("50") ? 50 :
                                                   moteMessage.EndsWith("10") ? 10 : 1;
                                    var prefix = augCount == 1 ? moteMessage : moteMessage.Substring(0, moteMessage.Length - (augCount == 100 ? 3 : 2));

                                    if (!SchoolGemPrefixes.Contains(prefix))
                                        break;

                                    // An EARNED +1 gem (owner 2026-11-01) is AugGems' (2026-12-04: a Yes / No first, then +1 straight
                                    // onto the school's augmentations); Gem.RunsUseEmote keeps a normal use from getting here. Every other
                                    // gem of these schools (unstamped, the 10 / 50 / 100 packs) is RETIRED 2026-11-22: it does nothing and
                                    // is kept - never consumed, never deleted.
                                    if (augCount == 1 && ACE.Server.Managers.ZoneControl.AugGems.TryUse(player, WorldObject))
                                        break;

                                    player.Session.Network.EnqueueSend(new GameMessageSystemChat(RetiredGemLine, ChatMessageType.Broadcast));
                                }
                                break;
                            default:
                                break;

                        }
                    }
                    break;
                case EmoteType.SetAttributeStat:
                    if (player != null && emote.Amount != null)
                    {
                        switch (emote.Stat)
                        {
                            case 1:
                                player.Strength.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)emote.Amount));
                                player.Session.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Strength));
                                break;
                            case 2:
                                player.Endurance.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)emote.Amount));
                                player.Session.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Endurance));
                                break;
                            case 3:
                                player.Quickness.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)emote.Amount));
                                player.Session.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Quickness));
                                break;
                            case 4:
                                player.Coordination.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)emote.Amount));
                                player.Session.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Coordination));
                                break;
                            case 5:
                                player.Focus.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)emote.Amount));
                                player.Session.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Focus));
                                break;
                            case 6:
                                player.Self.Ranks = Player.CalcAttributeRank(Player.GetXPCostByRank((uint)emote.Amount));
                                player.Session.Network.EnqueueSend(new GameMessagePrivateUpdateAttribute(player, player.Self));
                                break;
                            default:
                                break;
                        }


                    }
                    break;
                case EmoteType.SetSecondaryAttributeStat:
                    if (player != null)
                    {

                    }
                    break;
                case EmoteType.GrantAttributeStat:
                    if (player != null && emote.Stat != null)
                    {
                        var amount = emote.Amount.HasValue && emote.Amount.Value > 0 ? (uint)emote.Amount.Value : 1u;
                        if (!Enum.IsDefined(typeof(PropertyAttribute), (ushort)emote.Stat.Value))
                        {
                            log.Warn($"GrantAttributeStat: Unknown attribute id {emote.Stat.Value} for {WorldObject?.Name ?? "unknown"}.");
                            break;
                        }

                        var attribute = (PropertyAttribute)emote.Stat.Value;
                        var grantSucceeded = player.GrantFreeAttributeRanks(attribute, amount);
                        var targetName = attribute.GetDescription();

                        if (grantSucceeded)
                            player.Session?.Network?.EnqueueSend(new GameMessageSystemChat($"Your base {targetName} has been increased by {amount}.", ChatMessageType.Advancement));
                        else
                            player.Session?.Network?.EnqueueSend(new GameMessageSystemChat($"Unable to increase {targetName}.", ChatMessageType.System));
                    }
                    break;
                case EmoteType.GrantVitalStat:
                    if (player != null && emote.Stat != null)
                    {
                        var amount = emote.Amount.HasValue && emote.Amount.Value > 0 ? (uint)emote.Amount.Value : 1u;
                        if (!Enum.IsDefined(typeof(PropertyAttribute2nd), (ushort)emote.Stat.Value))
                        {
                            log.Warn($"GrantVitalStat: Unknown vital id {emote.Stat.Value} for {WorldObject?.Name ?? "unknown"}.");
                            break;
                        }

                        var vital = (PropertyAttribute2nd)emote.Stat.Value;
                        if (vital != PropertyAttribute2nd.MaxHealth && vital != PropertyAttribute2nd.MaxStamina && vital != PropertyAttribute2nd.MaxMana)
                        {
                            log.Warn($"GrantVitalStat: Vital {vital} is not supported for innate grants.");
                            break;
                        }

                        var grantSucceeded = player.GrantFreeVitalRanks(vital, amount);
                        var targetName = vital.GetDescription();

                        if (grantSucceeded)
                            player.Session?.Network?.EnqueueSend(new GameMessageSystemChat($"Your base {targetName} has been increased by {amount}.", ChatMessageType.Advancement));
                        else
                            player.Session?.Network?.EnqueueSend(new GameMessageSystemChat($"Unable to increase {targetName}.", ChatMessageType.System));
                    }
                    break;
                case EmoteType.SetEnvironment:
                    if (WorldObject == null || WorldObject.CurrentLandblock == null)
                    {
                        break;
                    }
                    else
                    {
                        EnvironChangeType changeType = EnvironChangeType.Clear;
                        switch (emote.Amount)
                        {
                            case 0:
                                changeType = EnvironChangeType.Clear;
                                break;
                            case 1:
                                changeType = EnvironChangeType.RedFog;
                                break;
                            case 2:
                                changeType = EnvironChangeType.BlueFog;
                                break;
                            case 3:
                                changeType = EnvironChangeType.WhiteFog;
                                break;
                            case 4:
                                changeType = EnvironChangeType.GreenFog;
                                break;
                            case 5:
                                changeType = EnvironChangeType.BlackFog;
                                break;
                            case 6:
                                changeType = EnvironChangeType.BlackFog2;
                                break;
                            case 101:
                                changeType = EnvironChangeType.RoarSound;
                                break;
                            case 102:
                                changeType = EnvironChangeType.BellSound;
                                break;
                            case 103:
                                changeType = EnvironChangeType.Chant1Sound;
                                break;
                            case 104:
                                changeType = EnvironChangeType.Chant2Sound;
                                break;
                            case 105:
                                changeType = EnvironChangeType.DarkWhispers1Sound;
                                break;
                            case 106:
                                changeType = EnvironChangeType.DarkWhispers2Sound;
                                break;
                            case 107:
                                changeType = EnvironChangeType.DarkLaughSound;
                                break;
                            case 108:
                                changeType = EnvironChangeType.DarkWindSound;
                                break;
                            case 109:
                                changeType = EnvironChangeType.DarkSpeechSound;
                                break;
                            case 110:
                                changeType = EnvironChangeType.DrumsSound;
                                break;
                            case 111:
                                changeType = EnvironChangeType.GhostSpeakSound;
                                break;
                            case 112:
                                changeType = EnvironChangeType.BreathingSound;
                                break;
                            case 113:
                                changeType = EnvironChangeType.HowlSound;
                                break;
                            case 114:
                                changeType = EnvironChangeType.LostSoulsSound;
                                break;
                            case 117:
                                changeType = EnvironChangeType.SquealSound;
                                break;
                            case 118:
                                changeType = EnvironChangeType.Thunder1Sound;
                                break;
                            case 119:
                                changeType = EnvironChangeType.Thunder2Sound;
                                break;
                            case 120:
                                changeType = EnvironChangeType.Thunder3Sound;
                                break;
                            case 121:
                                changeType = EnvironChangeType.Thunder4Sound;
                                break;
                            case 122:
                                changeType = EnvironChangeType.Thunder5Sound;
                                break;
                            case 123:
                                changeType = EnvironChangeType.Thunder6Sound;
                                break;


                        }
                        WorldObject.CurrentLandblock.SendEnvironChange(changeType);
                    }
                    break;
                default:
                    log.Debug($"EmoteManager.Execute - Encountered Unhandled EmoteType {(EmoteType)emote.Type} for {WorldObject.Name} ({WorldObject.WeenieClassId})");
                    break;
            }

            return delay;
        }

        /// <summary>
        /// Selects an emote set based on category, and optional: quest, vendor, rng
        /// </summary>
        public PropertiesEmote GetEmoteSet(EmoteCategory category, string questName = null, VendorType? vendorType = null, uint? wcid = null, bool useRNG = true, DamageType damageType = DamageType.Undef)
        {
            //if (Debug) Console.WriteLine($"{WorldObject.Name}.EmoteManager.GetEmoteSet({category}, {questName}, {vendorType}, {wcid}, {useRNG})");

            if (_worldObject.Biota.PropertiesEmote == null)
                return null;

            // always pull emoteSet from _worldObject
            var emoteSet = _worldObject.Biota.PropertiesEmote.Where(e => e.Category == category);

            if (category == EmoteCategory.Refuse && questName != null)
            {
                emoteSet = emoteSet.Where(e => e.Quest != null && e.Quest.Equals(questName, StringComparison.OrdinalIgnoreCase));
                if (!emoteSet.Any() && _worldObject.Biota.DynamicEmoteList != null) //pre-refresh dynamic quests
                {
                    emoteSet = _worldObject.Biota.DynamicEmoteList.Where(e => e.Quest == questName);
                }
            }

            // optional criteria
            if ((category == EmoteCategory.HearChat || category == EmoteCategory.ReceiveTalkDirect) && questName != null)
                emoteSet = emoteSet.Where(e => e.Quest != null && e.Quest.Equals(questName, StringComparison.OrdinalIgnoreCase) || e.Quest == null);
            else if (questName != null)
                emoteSet = emoteSet.Where(e => e.Quest != null && e.Quest.Equals(questName, StringComparison.OrdinalIgnoreCase));
            if (vendorType != null)
                emoteSet = emoteSet.Where(e => e.VendorType != null && e.VendorType.Value == vendorType);
            if (wcid != null)
                emoteSet = emoteSet.Where(e => e.WeenieClassId == wcid.Value);

            if (category == EmoteCategory.HeartBeat)
            {
                WorldObject.GetCurrentMotionState(out MotionStance currentStance, out MotionCommand currentMotion);

                emoteSet = emoteSet.Where(e => e.Style == null || e.Style == currentStance);
                emoteSet = emoteSet.Where(e => e.Substyle == null || e.Substyle == currentMotion);
            }

            if (category == EmoteCategory.WoundedTaunt)
            {
                if (_worldObject is Creature creature)
                    emoteSet = emoteSet.Where(e => creature.Health.Percent >= e.MinHealth && creature.Health.Percent <= e.MaxHealth);
            }

            if (category == EmoteCategory.ReceiveDamage && damageType != DamageType.Undef)
            {
                emoteSet = emoteSet.Where(e => e.DamageType == null || (e.DamageType & damageType) != 0);
            }

            if (useRNG)
            {
                var rng = ThreadSafeRandom.Next(0.0f, 1.0f);
                emoteSet = emoteSet.Where(e => e.Probability > rng).OrderBy(e => e.Probability);
                //emoteSet = emoteSet.Where(e => e.Probability >= rng);
            }

            return emoteSet.FirstOrDefault();
        }

        /// <summary>
        /// Convenience wrapper between GetEmoteSet and ExecututeEmoteSet
        /// </summary>
        public void ExecuteEmoteSet(EmoteCategory category, string quest = null, WorldObject targetObject = null, bool nested = false, DamageType damageType = DamageType.Undef)
        {
            var emoteSet = GetEmoteSet(category, quest, damageType: damageType);

            if (emoteSet == null) return;

            if (nested)
            {
                EnqueueNestedSet(emoteSet, targetObject);
            }
            else
            {
                try
                {
                    ExecuteEmoteSet(emoteSet, targetObject, false, phrase: quest);
                }
                catch (StackOverflowException)
                {
                    log.Error($"Stack Overflow while ExecuteEmoteSet - Weenie: {WorldObject.WeenieClassId}, {category}, {quest}");
                    return;
                }
            }
        }

        /// <summary>
        /// Runs a nested set on the next tick: a branch's QuestSuccess or QuestFailure (and the like), or a Goto. ILT: the
        /// set carries on the InqAccountQuest claims of the chain that defers it, and while there are any, this object also
        /// stays busy until the set has started (Nested is held), so the claims last through every branch of the chain.
        /// Otherwise Nested can reach 0 in between (the branching set ends first) and end them before the reward and the
        /// stamp.
        /// </summary>
        private void EnqueueNestedSet(PropertiesEmote emoteSet, WorldObject targetObject)
        {
            var chainClaims = executingClaims;
            var holdForClaims = chainClaims != null && chainClaims.Count > 0;
            var from = busyFrom;

            // held until the set has started (it counts itself in Nested while it runs)
            if (holdForClaims)
                Nested++;

            var actionChain = new ActionChain();
            actionChain.AddAction(WorldObject, ActionType.EmoteManager_DoEnqueue, () =>
            {
                // another player's short talk may have run in between (one still running keeps its own)
                if (Nested == 0)
                    busyFrom = from;

                ExecuteEmoteSet(emoteSet, targetObject, true, chainClaims);

                if (holdForClaims)
                {
                    Nested--;

                    if (Nested == 0)
                        IsBusy = false;
                }
            });
            actionChain.EnqueueChain();
        }

        /// <summary>
        /// ILT: runs the set for the answer to a yes/no question (Confirmation_YesNo) as part of the chain that asked, with that
        /// chain's InqAccountQuest claims, which stayed held while the question was open (InqYesNo). As for any answer, an
        /// object busy with other emotes, or with no set for it, doesn't take it; the claims then end as they would have with
        /// no question (AccountQuestLimits.AnswerNotTaken). Nor does an answer that comes after the question has closed
        /// (AccountQuestLimits.TryTakeAnswer). Once taken, the claims follow this object's emotes, even if another object
        /// asked (a hook's item swapped meanwhile), but only once that object's asking emotes are over: until then they keep
        /// the claims, and an answer run elsewhere isn't taken.
        /// </summary>
        public void ExecuteAnswerSet(EmoteCategory category, string quest, Player player, List<AccountQuestLimits.Claim> chainClaims)
        {
            var emoteSet = GetEmoteSet(category, quest);

            if (emoteSet == null || IsBusy)
            {
                AccountQuestLimits.AnswerNotTaken(chainClaims);
                return;
            }

            // claims still listed from emotes that are over go first, as at the start of any chain
            if (Nested == 0)
                ReleaseHeldAccountClaims();

            // this object's own asking emotes, still in flight (OnPortal or OnDeath cleared IsBusy), already hold them
            var heldHere = HoldsAccountClaims && chainClaims.TrueForAll(heldAccountClaims.Contains);

            // from here this object's emotes are in flight, so the claims hold from the moment the answer takes them on
            Nested++;

            if (!AccountQuestLimits.TryTakeAnswer(chainClaims, NewClaimChain(), heldHere))
            {
                Nested--;
                return;
            }

            heldAccountClaims ??= new List<AccountQuestLimits.Claim>();
            foreach (var claim in chainClaims)
            {
                if (!heldAccountClaims.Contains(claim))
                    heldAccountClaims.Add(claim);
            }

            busyWith = player.Guid.Full;
            busyFrom = (category, quest);
            Enqueue(emoteSet, player, chainClaims: chainClaims);
        }

        /// <summary>
        /// Executes a set of emotes to run with delays
        /// </summary>
        /// <param name="emoteSet">A list of emotes to execute</param>
        /// <param name="targetObject">An optional target, usually player</param>
        /// <param name="actionChain">For adding delays between emotes</param>
        /// <param name="chainClaims">ILT: the InqAccountQuest claims of the chain this set belongs to (EnqueueNestedSet).</param>
        /// <param name="phrase">ILT: what the player said, which a set for any text doesn't tell (its Quest is null).</param>
        public bool ExecuteEmoteSet(PropertiesEmote emoteSet, WorldObject targetObject = null, bool nested = false, List<AccountQuestLimits.Claim> chainClaims = null, string phrase = null)
        {
            //if (Debug) Console.WriteLine($"{WorldObject.Name}.EmoteManager.ExecuteEmoteSet({emoteSet}, {targetObject}, {nested})");

            // detect busy state
            // TODO: maybe eventually we should consider having categories that can be queued?
            // there are some categories that shouldn't be queued, like heartbeats...
            if (IsBusy && !nested) return false;

            // ILT: with nothing in flight, any InqAccountQuest claims still listed belong to emotes that are over
            if (Nested == 0)
                ReleaseHeldAccountClaims();

            // a branch for someone else = two talks overlap (a click got in between two steps): nobody's own talk then.
            // No set starts nothing: a vendor without a heartbeat set gets here for every customer
            if (emoteSet != null)
            {
                var with = targetObject?.Guid.Full ?? 0;
                busyWith = !nested || Nested == 0 || busyWith == with ? with : 0;
                if (!nested)
                    busyFrom = (emoteSet.Category, phrase ?? emoteSet.Quest);
            }

            // start action chain
            Nested++;
            Enqueue(emoteSet, targetObject, chainClaims: chainClaims);

            return true;
        }

        /// <summary>
        /// ILT: an object talks to one player at a time, and a click while it is busy starts nothing (ExecuteEmoteSet). Tells
        /// the player so, where the click could have earned something (<see cref="HandsOutRewards"/>). A player clicking again
        /// during the talk their own click started is told nothing. Nor is anyone who can't have clicked: portals, pressure plates
        /// and hotspots are walked into, and a hidden object is only set off by another one.
        /// </summary>
        private void TellIfBusy(EmoteCategory category, Creature activator)
        {
            if (!IsBusy || activator is not Player player)
                return;

            // their own talk after handing in an item, a password or an answer is another matter: this click was for the next step
            if (busyWith == player.Guid.Full && busyFrom.category is EmoteCategory.Use or EmoteCategory.Activation)
                return;

            if (WorldObject is Portal or PressurePlate or Hotspot || WorldObject.Visibility)
                return;

            // a shop still opens and a lifestone still binds: only the talk was missed
            if (HasSet(_worldObject.Biota.PropertiesEmote, category, null))
                SendBusyLine(player, WorldObject is Vendor or Lifestone
                    ? "was busy just now, so you may have missed a quest step or reward. Click again in a moment."
                    : BusyLine);
        }

        /// <summary>
        /// ILT: the same for what a player answers to a yes/no question, tells the object or says near it. The player's own talk
        /// counts too: an NPC that asks for a password is often still talking when it is given, and the answer is lost. Not so
        /// when the player repeats what the object is answering already (an answer is never a repeat: its question is gone).
        /// </summary>
        public void TellIfAnswerLost(EmoteCategory category, string quest, Player player)
        {
            if (!IsBusy || string.IsNullOrEmpty(quest))
                return;

            if (category is EmoteCategory.ReceiveTalkDirect or EmoteCategory.HearChat && busyWith == player.Guid.Full
                && busyFrom.category == category && quest.Equals(busyFrom.phrase, StringComparison.OrdinalIgnoreCase))
                return;

            if (HasSet(_worldObject.Biota.PropertiesEmote, category, quest))
                SendBusyLine(player, BusyLine);
        }

        private const string BusyLine = "is busy right now. Try again in a moment.";

        private void SendBusyLine(Player player, string line)
        {
            if (HandsOutRewards(_worldObject.Biota.PropertiesEmote))
                player.Session?.Network.EnqueueSend(new GameMessageSystemChat($"{WorldObject.Name} {line}", ChatMessageType.Broadcast));
        }

        /// <summary>
        /// ILT: a set of this category, for this quest or phrase if one is given. A tell also reaches a set that takes any text.
        /// Speech doesn't count there: everybody talking near such an object would be told that it is busy. Nor does a No whose
        /// own set is only a farewell: nothing was lost.
        /// </summary>
        internal static bool HasSet(IEnumerable<PropertiesEmote> sets, EmoteCategory category, string quest)
            => sets != null && sets.Any(s => s.Category == category && (quest == null || string.Equals(s.Quest, quest, StringComparison.OrdinalIgnoreCase)
                || category == EmoteCategory.ReceiveTalkDirect && s.Quest == null) && (category != EmoteCategory.TestFailure || !OnlyTalks(s)));

        private static bool OnlyTalks(PropertiesEmote set)
            => set.PropertiesEmoteAction.All(a => (EmoteType)a.Type is EmoteType.Tell or EmoteType.Say or EmoteType.TextDirect
                or EmoteType.DirectBroadcast or EmoteType.LocalBroadcast or EmoteType.WorldBroadcast or EmoteType.Act
                or EmoteType.Motion or EmoteType.ForceMotion or EmoteType.Turn or EmoteType.TurnToTarget or EmoteType.Sound or EmoteType.PhysScript);

        /// <summary>
        /// ILT: true when any of these sets has a step that gives a player something: a reward (BankLock.IsOtherReward),
        /// luminance, a quest or bounty to do, a quest stamp or timer, or vitae back. False for objects that only chat, such as a plain shopkeeper.
        /// </summary>
        internal static bool HandsOutRewards(IEnumerable<PropertiesEmote> sets)
            => sets != null && sets.Any(s => s.PropertiesEmoteAction.Any(a => BankLock.IsOtherReward(a)
                || (EmoteType)a.Type is EmoteType.AwardLuminance or EmoteType.Enlightenment or EmoteType.AwardTieredDungeonPay
                    or EmoteType.StartDynamicQuest or EmoteType.StartDynamicBounty
                    or EmoteType.StampQuest or EmoteType.UpdateQuest or EmoteType.IncrementQuest
                    or EmoteType.StampFellowQuest or EmoteType.UpdateFellowQuest
                    or EmoteType.SetQuestCompletions or EmoteType.SetQuestBitsOn
                    or EmoteType.EraseQuest or EmoteType.RemoveVitaePenalty));

        public void Enqueue(PropertiesEmote emoteSet, WorldObject targetObject, int emoteIdx = 0, float delay = 0.0f, List<AccountQuestLimits.Claim> chainClaims = null)
        {
            //if (Debug) Console.WriteLine($"{WorldObject.Name}.EmoteManager.Enqueue({emoteSet}, {targetObject}, {emoteIdx}, {delay})");

            if (emoteSet == null || emoteIdx >= emoteSet.PropertiesEmoteAction.Count)
            {
                Nested--;
                return;
            }
            if (Nested > 100)
            {
                log.Error($"[EMOTE] {WorldObject.Name}.EmoteManager.Enqueue(): Nested > 100 possible Infinite loop detected and aborted on 0x{WorldObject.Guid}:{WorldObject.WeenieClassId}");
                
                Nested--;

                if (Nested == 0)
                    IsBusy = false;

                return;
            }

            IsBusy = true;

            var emote = emoteSet.PropertiesEmoteAction.ElementAt(emoteIdx);

            if (Nested > 75 && !string.IsNullOrEmpty(emoteSet.Quest) && emoteSet.Quest == emote.Message && EmoteIsBranchingType(emote))
            {
                var emoteStack = $"{emoteSet.Category}: {emoteSet.Quest}\n";
                foreach (var e in emoteSet.PropertiesEmoteAction)
                    emoteStack += $"       - {(EmoteType)emote.Type}{(string.IsNullOrEmpty(emote.Message) ? "" : $": {emote.Message}")}\n";

                log.Error($"[EMOTE] {WorldObject.Name}.EmoteManager.Enqueue(): Nested > 75, possible Infinite loop detected and aborted on 0x{WorldObject.Guid}:{WorldObject.WeenieClassId}\n-> {emoteStack}");

                Nested--;

                if (Nested == 0)
                    IsBusy = false;

                return;
            }



            if (delay + emote.Delay > 0)
            {
                var actionChain = new ActionChain();

                if (Debug)
                    actionChain.AddAction(WorldObject, ActionType.EmoteManager_DebugDelay, () => Console.Write($"{emote.Delay} - "));

                // delay = post-delay from actual time of previous emote
                // emote.Delay = pre-delay for current emote
                actionChain.AddDelaySeconds(delay + emote.Delay);

                actionChain.AddAction(WorldObject, ActionType.EmoteManager_DoEnqueue, () => DoEnqueue(emoteSet, targetObject, emoteIdx, emote, chainClaims));
                actionChain.EnqueueChain();
            }
            else
            {
                DoEnqueue(emoteSet, targetObject, emoteIdx, emote, chainClaims);
            }
        }

        /// <summary>
        /// This should only be called by Enqueue
        /// </summary>
        private void DoEnqueue(PropertiesEmote emoteSet, WorldObject targetObject, int emoteIdx, PropertiesEmoteAction emote, List<AccountQuestLimits.Claim> chainClaims = null)
        {
            // ILT: a chain whose InqAccountQuest claim was taken over, or whose target left the world to log out, stops
            // here, even for a step queued before then; otherwise its claims can't be taken over from here on
            // (TryActOnChainClaims)
            if (!TryActOnChainClaims(chainClaims, targetObject))
            {
                Nested--;
                if (Nested == 0)
                    IsBusy = false;
                return;
            }

            // If a previous emote in this chain (e.g. a failed Give) requested an abort,
            // stop here before firing this action. This prevents StampQuest from running
            // after a Give that failed due to full inventory or over-burden.
            if (AbortEmoteChain)
            {
                AbortEmoteChain = false;
                Nested--;
                if (Nested == 0)
                    IsBusy = false;
                return;
            }

            // Bank lock (/banklock): a step on a banked currency would be refused by the locked bank (BankLock.cs) while the
            // chain ran on - a reward handed over with its price never taken, or an item taken for a credit never made. A set
            // continued in (Goto, an Inq test) is queued and runs after the steps that follow, so the sets this one can still
            // reach count too: a set that can reach such a step stops here, before its next step, for a locked player, and the
            // stop is logged for staff (BankLock.NoteStoppedSet). Like the scan-ahead below, it returns without the shared
            // AbortEmoteChain flag, which would leak to a sibling nested chain.
            // (The sets are the emote owner's, _worldObject, where GetEmoteSet finds every continuation - not a proxy's.)
            if (targetObject is Player bankLockedPlayer && bankLockedPlayer.IsBankLocked && BankLock.ReachesBankStep(emoteSet, emoteIdx, _worldObject.Biota.PropertiesEmote))
            {
                bankLockedPlayer.Session?.Network.EnqueueSend(new GameMessageSystemChat($"Your bank is locked, so {WorldObject.Name} can't do that.", ChatMessageType.Broadcast));
                BankLock.NoteStoppedSet(bankLockedPlayer, _worldObject, emoteSet, emoteIdx);
                Nested--;
                if (Nested == 0)
                    IsBusy = false;
                return;
            }

            if (Debug)
                Console.Write($"{(EmoteType)emote.Type}");

            // ── Pre-emote scan-ahead for upcoming Gives ──────────────────────────────
            // When this emote is NOT itself a Give (e.g. Tell, AwardXP, AwardLuminance),
            // scan forward for any upcoming Give emotes in this emote set. If the player
            // can't receive the full bundle (full inventory OR cumulative burden would
            // push them over the limit), abort the entire chain NOW — before any XP,
            // Luminance, or Tell fires. The Give case handles this same check internally
            // for chains where the first emote IS a Give; this block covers chains where
            // non-Give rewards precede the Give emotes.
            if ((EmoteType)emote.Type != EmoteType.Give)
            {
                var preCheckPlayer = targetObject as Player;
                if (preCheckPlayer != null)
                {
                    var batchItems = BuildRewardBatch(preCheckPlayer, emoteSet, emoteIdx, owner: WorldObject);

                    // If no upcoming Gives, the batch has no requirements and PlayerExceedsLimits is false.
                    if (batchItems.PlayerExceedsLimits)
                    {
                        var slotsNeeded = batchItems.RequiredAdditionalSlots;
                        if (batchItems.PlayerExceedsAvailableBurden)
                            preCheckPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat(
                                $"{WorldObject.Name} has rewards for you, but you are too encumbered to carry them! Drop some items and try again.",
                                ChatMessageType.Broadcast));
                        else
                            preCheckPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat(
                                $"{WorldObject.Name} has rewards for you, but you need {slotsNeeded} more free inventory slot(s). Free up some space and try again.",
                                ChatMessageType.Broadcast));

                        // No AbortEmoteChain flag here: we return without enqueueing the next action,
                        // so this chain stops on its own. Setting the shared flag would leak to a
                        // sibling nested chain (the guard at the top of DoEnqueue) when Nested > 0.
                        Nested--;
                        if (Nested == 0)
                            IsBusy = false;
                        return;
                    }
                }
            }
            // ────────────────────────────────────────────────────────────────────────

            // ILT: the claims of this chain, for an InqAccountQuest step and the sets this step defers (executingClaims)
            var previousClaims = executingClaims;
            executingClaims = chainClaims;

            float nextDelay;
            try
            {
                nextDelay = ExecuteEmote(emoteSet, emote, targetObject);
            }
            finally
            {
                // an InqAccountQuest step can start this chain's claims: the rest of this set goes on with them too
                chainClaims = executingClaims;
                executingClaims = previousClaims;
            }


            if (Debug)
                Console.WriteLine($" - {nextDelay}");

            if (emoteIdx < emoteSet.PropertiesEmoteAction.Count - 1)
                Enqueue(emoteSet, targetObject, emoteIdx + 1, nextDelay, chainClaims);
            else
            {
                if (nextDelay > 0)
                {
                    var delayChain = new ActionChain();
                    delayChain.AddDelaySeconds(nextDelay);
                    delayChain.AddAction(WorldObject, ActionType.EmoteManager_ReduceNested, () =>
                    {
                        AbortEmoteChain = false; // safety reset on delayed chain completion
                        Nested--;

                        if (Nested == 0)
                            IsBusy = false;
                    });
                    delayChain.EnqueueChain();
                }
                else
                {
                    AbortEmoteChain = false; // safety reset on natural chain completion
                    Nested--;

                    if (Nested == 0)
                        IsBusy = false;
                }
            }
        }

        internal static bool EmoteIsBranchingType(PropertiesEmoteAction emote)
        {
            if (emote == null)
                return false;

            var emoteType = (EmoteType)emote.Type;

            switch (emoteType)
            {
                case EmoteType.UpdateQuest:
                case EmoteType.InqQuest:
                case EmoteType.InqAccountQuest:
                case EmoteType.InqIPQuest:
                case EmoteType.InqQuestSolves:
                case EmoteType.InqServerQuestSolves:
                case EmoteType.InqBoolStat:
                case EmoteType.InqIntStat:
                case EmoteType.InqFloatStat:
                case EmoteType.InqStringStat:
                case EmoteType.InqAttributeStat:
                case EmoteType.InqRawAttributeStat:
                case EmoteType.InqSecondaryAttributeStat:
                case EmoteType.InqRawSecondaryAttributeStat:
                case EmoteType.InqSkillStat:
                case EmoteType.InqRawSkillStat:
                case EmoteType.InqSkillTrained:
                case EmoteType.InqSkillSpecialized:
                case EmoteType.InqEvent:
                case EmoteType.InqFellowQuest:
                case EmoteType.InqFellowNum:
                case EmoteType.UpdateFellowQuest:
                case EmoteType.Goto:
                case EmoteType.InqNumCharacterTitles:
                case EmoteType.InqYesNo:
                case EmoteType.InqOwnsItems:
                case EmoteType.UpdateMyQuest:
                case EmoteType.InqMyQuest:
                case EmoteType.InqMyQuestSolves:
                case EmoteType.InqPackSpace:
                case EmoteType.InqQuestBitsOn:
                case EmoteType.InqQuestBitsOff:
                case EmoteType.InqMyQuestBitsOn:
                case EmoteType.InqMyQuestBitsOff:
                case EmoteType.InqInt64Stat:
                case EmoteType.InqContractsFull:
                    return true;
                default:
                    return false;
            }
        }

        public bool HasValidTestNoQuality(string testName) => GetEmoteSet(EmoteCategory.TestNoQuality, testName) != null;

        /// <summary>
        /// The maximum animation range of the client
        /// Motions broadcast outside of this range will be automatically queued by client
        /// </summary>
        public static float ClientMaxAnimRange = 96.0f;     // verify: same indoors?

        /// <summary>
        /// The client automatically queues animations that are broadcast outside of 96.0f range
        /// Normally we exclude these emotes from being broadcast outside this range,
        /// but for certain emotes (like monsters going to sleep) we want to always broadcast / enqueue
        /// </summary>
        public static HashSet<MotionCommand> MotionQueue = new HashSet<MotionCommand>()
        {
            MotionCommand.Sleeping
        };

        public void DoVendorEmote(VendorType vendorType, WorldObject target)
        {
            var vendorSet = GetEmoteSet(EmoteCategory.Vendor, null, vendorType);
            var heartbeatSet = GetEmoteSet(EmoteCategory.Vendor, null, VendorType.Heartbeat);

            ExecuteEmoteSet(vendorSet, target);
            ExecuteEmoteSet(heartbeatSet, target, true);
        }

        public IEnumerable<PropertiesEmote> Emotes(EmoteCategory emoteCategory)
        {
            return _worldObject.Biota.PropertiesEmote.Where(x => x.Category == emoteCategory);
        }

        /// <summary>
        /// ILT: %aqt. While another use's reward is on its way (its claim holds the gate, no stamp yet), "a moment"; when a
        /// chain that acted can't finish and the gate stays closed until a restart, says so; otherwise the account's time
        /// until it can solve the quest again, as %tqt shows a character's.
        /// </summary>
        private static string AccountTimeText(AccountQuestLimits.AccountStatus status) => status.Hold switch
        {
            AccountQuestLimits.GateHold.InProgress => "a moment",
            AccountQuestLimits.GateHold.ClosedUntilRestart => "a while (after the next server restart)",
            _ => status.NextSolveTime.GetFriendlyString(),
        };

        /// <summary>ILT: a GrantRandomQuestStamp list without the quests marked [NoQB] (they can't be granted QB).</summary>
        internal static List<string> WithoutQbExempt(IEnumerable<string> stamps, Func<string, bool> isQbExempt)
            => stamps.Where(q => !isQbExempt(q)).ToList();

        /// <summary>ILT: the quest names in a GrantRandomQuestStamp list (after its prefixes), each once.</summary>
        internal static List<string> SplitQuestStamps(string stampList)
            => stampList.Split(',')
                .Select(q => q.Trim())
                .Where(q => !string.IsNullOrWhiteSpace(q))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>
        /// ILT: the quest names a GrantRandomQuestStamp message offers, without its "TAKE:...|" and "REFUND:...|" prefixes. Empty
        /// for a message with no usable list. Only for telling the player a count: the handler checks the prefixes itself.
        /// </summary>
        internal static List<string> GetOfferedQuestStamps(string message)
        {
            var stampList = message?.TrimStart() ?? "";

            foreach (var prefix in new[] { "TAKE:", "REFUND:" })
            {
                if (!stampList.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var parts = stampList.Split('|', 2);
                if (parts.Length != 2)
                    return new List<string>();

                stampList = parts[1].TrimStart();
            }

            // the handler refuses a list that still begins with a prefix
            if (stampList.StartsWith("TAKE:", StringComparison.OrdinalIgnoreCase) || stampList.StartsWith("REFUND:", StringComparison.OrdinalIgnoreCase))
                return new List<string>();

            return SplitQuestStamps(stampList);
        }

        /// <summary>
        /// ILT: picks the object's own line (its none-left line once nothing is left, when it has one) and fills in %qsl (stamps
        /// left) and %qsm (stamps in all). All the wording is content: each NPC speaks in its own voice.
        /// </summary>
        internal static string FormatQuestStampsLeft(string text, string noneLeftText, int left, int total)
            => (left == 0 && !string.IsNullOrWhiteSpace(noneLeftText) ? noneLeftText : text)
                .Replace("%qsl", left.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("%qsm", total.ToString("N0", CultureInfo.InvariantCulture));

        /// <summary>
        /// ILT: the TellQuestStampsLeft text for this player, counted the way GrantRandomQuestStamp picks: by account, without
        /// [NoQB] quests. Null when this object offers no stamps or the account's stamps can't be read - say nothing over a
        /// wrong count. Read from the account's cached quests, so clicking an NPC over and over never queries the database.
        /// </summary>
        private string QuestStampsLeftText(Player player, string text, string noneLeftText)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var offered = WorldObject.Biota.PropertiesEmote?
                .SelectMany(e => e.PropertiesEmoteAction)
                .Where(a => (EmoteType)a.Type == EmoteType.GrantRandomQuestStamp)
                .SelectMany(a => GetOfferedQuestStamps(a.Message))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            var stamps = offered == null ? null : WithoutQbExempt(offered, QuestManager.IsQbExempt);

            if (stamps == null || stamps.Count == 0)
            {
                log.Warn($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: TellQuestStampsLeft on an object with no GrantRandomQuestStamp list.");
                return null;
            }

            HashSet<string> owned;

            try
            {
                owned = player.Account?.GetCompletedQuestNames();
            }
            catch (Exception ex)
            {
                log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.ExecuteEmote: TellQuestStampsLeft could not read {player.Name}'s account stamps: {ex.Message}", ex);
                return null;
            }

            if (owned == null)
                return null;

            return FormatQuestStampsLeft(text, noneLeftText, stamps.Count(q => !owned.Contains(q)), stamps.Count);
        }

        /// <summary>ILT: %iqt wording, as AccountTimeText words %aqt: a held gate says so instead of a time.</summary>
        internal static string IpTimeText(AccountQuestLimits.IpStatus status) => status.Hold switch
        {
            AccountQuestLimits.GateHold.InProgress => "a moment",
            AccountQuestLimits.GateHold.ClosedUntilRestart => "a while (after the next server restart)",
            _ => status.NextSolveTime.GetFriendlyString(),
        };

        /// <summary>
        /// ILT: the limit of this object's InqIPQuest step for a quest (its Amount, default 2), so %iqt in that step's sets
        /// is worked out against the same limit as the gate. Matched on the full quest string ("Quest@ip") first, then on
        /// the quest name.
        /// </summary>
        private int IpGateLimit(string quest)
        {
            var actions = _worldObject.Biota.PropertiesEmote?
                .SelectMany(e => e.PropertiesEmoteAction ?? Enumerable.Empty<PropertiesEmoteAction>())
                .Where(a => (EmoteType)a.Type == EmoteType.InqIPQuest && a.Message != null)
                .ToList();

            if (actions == null || actions.Count == 0)
                return 2;

            var name = QuestManager.GetQuestName(quest);
            var gate = actions.FirstOrDefault(a => a.Message.Equals(quest, StringComparison.OrdinalIgnoreCase))
                ?? actions.FirstOrDefault(a => QuestManager.GetQuestName(a.Message).Equals(name, StringComparison.OrdinalIgnoreCase));

            return gate?.Amount ?? 2;
        }

        public string Replace(string message, WorldObject source, WorldObject target, string quest)
        {
            var result = message;

            if (result == null)
            {
                log.Warn($"[EMOTE] {WorldObject.Name}.EmoteManager.Replace(message, {source.Name}:0x{source.Guid}:{source.WeenieClassId}, {target.Name}:0x{target.Guid}:{target.WeenieClassId}, {quest}): message was null!");
                return "";
            }

            var sourceName = source != null ? source.Name : "";
            var targetName = target != null ? target.Name : "";

            result = result.Replace("%n", sourceName);
            result = result.Replace("%mn", sourceName);
            result = result.Replace("%s", targetName);
            result = result.Replace("%tn", targetName);

            var sourceLevel = source != null ? $"{source.Level ?? 0}" : "";
            var targetLevel = target != null ? $"{target.Level ?? 0}" : "";
            result = result.Replace("%ml", sourceLevel);
            result = result.Replace("%tl", targetLevel);

            //var sourceTemplate = source != null ? source.GetProperty(PropertyString.Title) : "";
            //var targetTemplate = source != null ? target.GetProperty(PropertyString.Title) : "";
            var sourceTemplate = source != null ? source.GetProperty(PropertyString.Template) : "";
            var targetTemplate = target != null ? target.GetProperty(PropertyString.Template) : "";
            result = result.Replace("%mt", sourceTemplate);
            result = result.Replace("%tt", targetTemplate);

            var sourceHeritage = source != null ? source.HeritageGroupName : "";
            var targetHeritage = target != null ? target.HeritageGroupName : "";
            result = result.Replace("%mh", sourceHeritage);
            result = result.Replace("%th", targetHeritage);

            //result = result.Replace("%mf", $"{source.GetProperty(PropertyString.Fellowship)}");
            //result = result.Replace("%tf", $"{target.GetProperty(PropertyString.Fellowship)}");

            //result = result.Replace("%l", $"{???}"); // level?
            //result = result.Replace("%pk", $"{???}"); // pk status?
            //result = result.Replace("%a", $"{???}"); // allegiance?
            //result = result.Replace("%p", $"{???}"); // patron?

            // Find quest in standard or LSD custom usage for %tqt and %CDtime
            var embeddedQuestName = result.Contains('@') ? message.Split("@")[0] : null;
            var questName = !string.IsNullOrWhiteSpace(embeddedQuestName) ? embeddedQuestName : quest;

            // LSD custom tqt usage
            result = result.Replace($"{questName}@%tqt", "You may complete this quest again in %tqt.", StringComparison.OrdinalIgnoreCase);

            // LSD custom CDtime variable
            if (result.Contains("%CDtime"))
                result = result.Replace($"{questName}@", "", StringComparison.OrdinalIgnoreCase);

            // ILT: each quest lookup below runs only when the text uses its token, so a Tell that doesn't (one with only
            // %aqt, say) reads no quest data, and a world database outage can't break it
            if (target is Player targetPlayer)
            {
                if (result.Contains("%tqt"))
                    result = result.Replace("%tqt", !string.IsNullOrWhiteSpace(quest) ? targetPlayer.QuestManager.GetNextSolveTime(questName).GetFriendlyString() : "");

                if (result.Contains("%CDtime"))
                    result = result.Replace("%CDtime", !string.IsNullOrWhiteSpace(quest) ? targetPlayer.QuestManager.GetNextSolveTime(questName).GetFriendlyString() : "");

                result = result.Replace("%tf", $"{(targetPlayer.Fellowship != null ? targetPlayer.Fellowship.FellowshipName : "")}");

                if (result.Contains("%fqt"))
                    result = result.Replace("%fqt", !string.IsNullOrWhiteSpace(quest) && targetPlayer.Fellowship != null && targetPlayer.Fellowship.ZoneKey == null ? targetPlayer.Fellowship.QuestManager.GetNextSolveTime(questName).GetFriendlyString() : "");

                if (result.Contains("%tqm"))
                    result = result.Replace("%tqm", !string.IsNullOrWhiteSpace(quest) ? QuestManager.GetMaxSolves(questName).ToString() : "");

                if (result.Contains("%tqc"))
                    result = result.Replace("%tqc", !string.IsNullOrWhiteSpace(quest) ? targetPlayer.QuestManager.GetCurrentSolves(questName).ToString() : "");

                // ILT custom: %tqt and %tqc for the whole account (InqAccountQuest content). Only read when the text uses them.
                // When a claim holds the gate before any stamp, %aqt says so instead of "negative time" (AccountTimeText).
                if (result.Contains("%aqt") || result.Contains("%aqc"))
                {
                    var account = !string.IsNullOrWhiteSpace(quest) ? AccountQuestLimits.GetStatus(targetPlayer, questName) : null;

                    result = result.Replace("%aqt", account.HasValue ? AccountTimeText(account.Value) : "");

                    result = result.Replace("%aqc", account.HasValue ? account.Value.Completions.ToString() : "");
                }

                // ILT custom: the IP group's window for InqIPQuest content, at the limit of this NPC's InqIPQuest step
                if (result.Contains("%iqt") || result.Contains("%iqc"))
                {
                    var ip = !string.IsNullOrWhiteSpace(quest) ? AccountQuestLimits.GetIpStatus(targetPlayer, questName, IpGateLimit(quest)) : null;

                    result = result.Replace("%iqt", ip.HasValue ? IpTimeText(ip.Value) : "");

                    result = result.Replace("%iqc", ip.HasValue ? ip.Value.InWindow.ToString() : "");
                }
            }

            if (source is Creature sourceCreature)
            {
                if (result.Contains("%mqt"))
                    result = result.Replace("%mqt", !string.IsNullOrWhiteSpace(quest) ? sourceCreature.QuestManager.GetNextSolveTime(questName).GetFriendlyString() : "");

                if (result.Contains("%mxqt"))
                    result = result.Replace("%mxqt", !string.IsNullOrWhiteSpace(quest) ? sourceCreature.QuestManager.GetNextSolveTime(questName).GetFriendlyLongString() : "");

                //result = result.Replace("%CDtime", !string.IsNullOrWhiteSpace(quest) ? sourceCreature.QuestManager.GetNextSolveTime(questName).GetFriendlyString() : "");

                if (result.Contains("%mqc"))
                    result = result.Replace("%mqc", !string.IsNullOrWhiteSpace(quest) ? sourceCreature.QuestManager.GetCurrentSolves(questName).ToString() : "");
            }

            return result;
        }

        /// <summary>
        /// Returns the creature target for quest emotes
        /// </summary>
        public static Creature GetQuestTarget(EmoteType emote, Creature target, Creature self)
        {
            switch (emote)
            {
                // MyQuest always targets self
                case EmoteType.DecrementMyQuest:
                case EmoteType.EraseMyQuest:
                case EmoteType.IncrementMyQuest:
                case EmoteType.InqMyQuest:
                case EmoteType.InqMyQuestBitsOff:
                case EmoteType.InqMyQuestBitsOn:
                case EmoteType.InqMyQuestSolves:
                case EmoteType.SetMyQuestBitsOff:
                case EmoteType.SetMyQuestBitsOn:
                case EmoteType.SetMyQuestCompletions:
                case EmoteType.StampMyQuest:
                case EmoteType.UpdateMyQuest:

                    return self;

                default:

                    return target ?? self;
            }
        }

        private WorldObject GetSpellTarget(Spell spell, WorldObject target)
        {
            var targetSelf = spell.Flags.HasFlag(SpellFlags.SelfTargeted);
            var untargeted = spell.NonComponentTargetType == ItemType.None;

            var spellTarget = target;
            if (untargeted)
                spellTarget = null;
            else if (targetSelf)
                spellTarget = WorldObject;

            return spellTarget;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void HeartBeat()
        {
            // player didn't do idle emotes in retail?
            if (WorldObject is Player)
                return;

            if (WorldObject is Creature creature && creature.IsAwake)
                return;

            ExecuteEmoteSet(EmoteCategory.HeartBeat);
        }

        public void OnUse(Creature activator)
        {
            // community goal NPC: the goal's progress first, then its own Use emotes (flavour)
            if (activator is Player goalViewer && ACE.Server.Managers.CommunityGoals.CommunityGoalManager.GoalIdFor(WorldObject) != null)
                ACE.Server.Managers.CommunityGoals.CommunityGoalManager.ShowProgress(goalViewer, WorldObject);

            TellIfBusy(EmoteCategory.Use, activator);

            ExecuteEmoteSet(EmoteCategory.Use, null, activator);
        }

        public void OnPortal(Creature activator)
        {
            IsBusy = false;

            ExecuteEmoteSet(EmoteCategory.Portal, null, activator);
        }

        public void OnActivation(Creature activator)
        {
            TellIfBusy(EmoteCategory.Activation, activator);

            ExecuteEmoteSet(EmoteCategory.Activation, null, activator);
        }

        public void OnGeneration()
        {
            ExecuteEmoteSet(EmoteCategory.Generation, null, null);
        }

        public void OnWield(Creature wielder)
        {
            ExecuteEmoteSet(EmoteCategory.Wield, null, wielder);
        }

        public void OnUnwield(Creature wielder)
        {
            ExecuteEmoteSet(EmoteCategory.UnWield, null, wielder);
        }

        public void OnPickup(Creature initiator)
        {
            ExecuteEmoteSet(EmoteCategory.PickUp, null, initiator);
        }

        public void OnDrop(Creature dropper)
        {
            ExecuteEmoteSet(EmoteCategory.Drop, null, dropper);
        }

        /// <summary>
        /// Called when an idle mob becomes alerted by a player
        /// and initially wakes up
        /// </summary>
        public void OnWakeUp(Creature target)
        {
            ResetSingleLocalBroadcasts();
            ExecuteEmoteSet(EmoteCategory.Scream, null, target);
        }

        /// <summary>
        /// Called when a monster switches targets
        /// </summary>
        public void OnNewEnemy(WorldObject newEnemy)
        {
            ExecuteEmoteSet(EmoteCategory.NewEnemy, null, newEnemy);
        }

        /// <summary>
        /// Called when a monster completes an attack
        /// </summary>
        public void OnAttack(WorldObject target)
        {
            ExecuteEmoteSet(EmoteCategory.Taunt, null, target);
        }

        /// <summary>
        /// Called when this creature takes damage from an attacker.
        /// Triggers WoundedTaunt concurrently with ReceiveDamage emotes selected by
        /// <see cref="SelectReceiveDamageEmotes"/>. ReceiveDamage uses nested: true so it
        /// runs even when WoundedTaunt has set IsBusy = true.
        /// </summary>
        /// <remarks>
        /// Both emote sets execute simultaneously. Content creators should avoid designing
        /// emotes that conflict (duplicate quest stamps, animation collisions, concurrent
        /// give/take). ActionChains serialize execution within each individual emote set.
        /// </remarks>
        public void OnDamage(Creature attacker, DamageType damageType = DamageType.Undef)
        {
            // WoundedTaunt drives health-banded phase transitions. Fire every band crossed by
            // this hit (including on a lethal blow), not just the band current health lands in.
            TriggerWoundedTaunt(attacker);

            if (_worldObject.Biota.PropertiesEmote == null)
                return;

            var receiveDamageEmotes = _worldObject.Biota.PropertiesEmote
                .Where(e => e.Category == EmoteCategory.ReceiveDamage)
                .ToList();

            foreach (var emoteSet in SelectReceiveDamageEmotes(receiveDamageEmotes, damageType, () => ThreadSafeRandom.Next(0.0f, 1.0f)))
                ExecuteEmoteSet(emoteSet, attacker, nested: true);
        }

        /// <summary>
        /// Fires all WoundedTaunt (health-banded phase) emote sets whose upper bound was crossed
        /// downward by the most recent damage. Edge-triggered against <see cref="_lastWoundedTauntHealthPercent"/>
        /// so each band fires once per crossing, ordered highest-band-first to preserve phase
        /// sequencing (e.g. StartEvent phase1 before StopEvent phase1 in phase2). Fires regardless
        /// of whether the creature survived the hit, so a one-shot still runs the final phase and
        /// the quest event chain can complete. Does not alter the death outcome.
        /// </summary>
        private void TriggerWoundedTaunt(WorldObject attacker)
        {
            if (!(_worldObject is Creature creature))
                return;

            var prev = _lastWoundedTauntHealthPercent;
            var curr = creature.Health.Percent; // post-damage; may be 0 on a lethal hit

            _lastWoundedTauntHealthPercent = curr;

            // Health didn't drop (heal, regen, no-op), or nothing to evaluate: bands simply re-arm.
            if (curr >= prev || _worldObject.Biota.PropertiesEmote == null)
                return;

            var bands = SelectWoundedTauntBands(
                _worldObject.Biota.PropertiesEmote, prev, curr, () => ThreadSafeRandom.Next(0.0f, 1.0f));

            // Bands are returned highest-first and executed in that order. Each set runs as its own
            // nested chain; ordering holds as long as phase-transition actions use delay 0 (true for
            // all known WoundedTaunt phase scripts, e.g. Aerbax). If a band ever needs delayed
            // StartEvent/StopEvent actions across multiple crossed bands, this would need to become a
            // single ordered continuation instead of independent chains.
            foreach (var band in bands)
                ExecuteEmoteSet(band, attacker, nested: true);
        }

        /// <summary>
        /// Keeps the WoundedTaunt phase tracker fresh when the creature's health RISES (heal/regen).
        /// Damage-driven lowering is handled in <see cref="TriggerWoundedTaunt"/>; without this, a boss
        /// healed above a band and then re-damaged through it would not re-fire that band, because the
        /// tracker would still hold the lower pre-heal value. Invoked from the UpdateVital chokepoint.
        /// </summary>
        public void OnHealthRaised()
        {
            if (_worldObject is Creature creature && creature.Health.Percent > _lastWoundedTauntHealthPercent)
                _lastWoundedTauntHealthPercent = creature.Health.Percent;
        }

        /// <summary>
        /// Selects which WoundedTaunt (health-banded phase) emote sets should fire for a health drop
        /// from <paramref name="prevPercent"/> to <paramref name="currPercent"/>. A band is "crossed"
        /// when health goes from above its MaxHealth to at/below it; every crossed band is returned,
        /// ordered highest-band-first so phase sequencing is preserved on large/overkill hits. MinHealth
        /// is intentionally ignored so a lethal hit (curr == 0) still triggers low bands. Each crossed
        /// band rolls its Probability via <paramref name="rng"/>. Pure/deterministic for unit testing.
        /// </summary>
        public static List<PropertiesEmote> SelectWoundedTauntBands(
            IEnumerable<PropertiesEmote> emotes, double prevPercent, double currPercent, Func<double> rng)
        {
            var results = new List<PropertiesEmote>();

            if (emotes == null || currPercent >= prevPercent)
                return results;

            var crossed = emotes
                .Where(e => e.Category == EmoteCategory.WoundedTaunt
                            && e.MaxHealth.HasValue
                            && prevPercent > e.MaxHealth.Value
                            && currPercent <= e.MaxHealth.Value)
                .OrderByDescending(e => e.MaxHealth.Value);

            foreach (var band in crossed)
                if (band.Probability > rng())
                    results.Add(band);

            return results;
        }

        /// <summary>
        /// The amount an emote Give hands out: coin_reward_mult on Enlightened / Weakly Enlightened Coins, then (when an owner is
        /// given and <paramref name="preview"/>) the upper bound of a live quest bonus, for the pack / burden pre-check.
        /// </summary>
        public static int RewardGiveAmount(uint wcid, int stackSize, WorldObject owner, Player player, bool preview)
        {
            var amount = stackSize;
            if (amount > 0 && (wcid == 300004 || wcid == 300003)) // coin WCIDs
            {
                var coinMult = ServerConfig.coin_reward_mult.Value;
                if (double.IsNaN(coinMult) || double.IsInfinity(coinMult))
                    coinMult = 0;
                coinMult = Math.Max(0, coinMult);
                amount = (int)(amount * coinMult);
            }
            if (amount > 0 && owner != null && player != null)
            {
                var reward = QuestRewardFor(wcid);
                if (reward.HasValue && ACE.Server.Managers.Bonuses.BonusQuestRules.Applies(owner, player))
                {
                    var mult = ACE.Server.Managers.Bonuses.BonusEngine.Mult(reward.Value);
                    if (mult > 1.0)
                        amount = preview
                            ? (int)Math.Min(int.MaxValue, Math.Ceiling(amount * mult))
                            : (int)Math.Clamp(ACE.Server.Managers.Bonuses.BonusEngine.Apply(reward.Value, 99, amount, player.Account?.AccountId ?? 0), amount, int.MaxValue);
                }
            }
            return amount;
        }

        private static ACE.Server.Managers.Bonuses.BonusReward? QuestRewardFor(uint wcid) => wcid switch
        {
            300003 or 300004 => ACE.Server.Managers.Bonuses.BonusReward.QuestCoins,
            300000 => ACE.Server.Managers.Bonuses.BonusReward.QuestEnl,
            _ => null,
        };

        /// <summary>A quest Give after a live quest bonus (counted toward the account's bonus); unchanged for any other item.</summary>
        private static int QuestBonusGive(uint wcid, int amount, WorldObject owner, Player player)
        {
            var reward = QuestRewardFor(wcid);
            if (!reward.HasValue || amount <= 0 || !ACE.Server.Managers.Bonuses.BonusQuestRules.Applies(owner, player))
                return amount;
            return (int)Math.Clamp(ACE.Server.Managers.Bonuses.BonusEngine.Apply(reward.Value, 99, amount, player.Account?.AccountId ?? 0), amount, int.MaxValue);
        }

        /// <summary>A quest IncrementInt64Stat on a bank stat (luminance 9005, coins 9020 / 9027, Enlightenment Tokens 50602) after a
        /// live quest bonus; any other stat unchanged.</summary>
        private static long QuestBonusStat(long stat, long amount, WorldObject owner, Player player)
        {
            ACE.Server.Managers.Bonuses.BonusReward? reward = stat switch
            {
                9005 => ACE.Server.Managers.Bonuses.BonusReward.QuestLum,
                9020 or 9027 => ACE.Server.Managers.Bonuses.BonusReward.QuestCoins,
                50602 => ACE.Server.Managers.Bonuses.BonusReward.QuestEnl,
                _ => null,
            };
            if (!reward.HasValue || amount <= 0 || !ACE.Server.Managers.Bonuses.BonusQuestRules.Applies(owner, player))
                return amount;
            return reward.Value == ACE.Server.Managers.Bonuses.BonusReward.QuestLum
                ? ACE.Server.Managers.Bonuses.BonusEngine.ApplyLum(reward.Value, 99, amount, player.Account?.AccountId ?? 0)
                : ACE.Server.Managers.Bonuses.BonusEngine.Apply(reward.Value, 99, amount, player.Account?.AccountId ?? 0);
        }

        /// <summary>
        /// Builds an <see cref="ItemsToReceive"/> batch describing the reward items an emote set would
        /// hand out: every Give action (with the coin-reward multiplier applied to pyreal/lucent rewards),
        /// minus any TakeItems actions which free space. Scans from <paramref name="startIndex"/> forward.
        /// Shared by the give-to-NPC pre-removal gate and the in-chain reward prechecks so a turn-in item
        /// is never consumed when the player cannot actually carry the rewards.
        /// </summary>
        public static ItemsToReceive BuildRewardBatch(Player player, PropertiesEmote emoteSet, int startIndex,
            uint turnInWcid = 0, int turnInAmount = 0, WorldObject owner = null)
        {
            var batch = new ItemsToReceive(player);

            // Credit the turn-in first: in execution it is removed before any reward is handed out,
            // freeing its slot/burden. Applying it up front keeps the running-capacity early-out below
            // accurate — otherwise a give could trip the limit before the freed slot is accounted for.
            if (turnInWcid != 0 && turnInAmount > 0)
                batch.Remove(turnInWcid, turnInAmount);

            if (emoteSet?.PropertiesEmoteAction == null)
                return batch;

            for (var i = startIndex; i < emoteSet.PropertiesEmoteAction.Count; i++)
            {
                var action = emoteSet.PropertiesEmoteAction[i];

                // GrantRandomQuestStamp hands the turn-in item back when it has no stamp left to give.
                // That refund is created inline rather than as a Give action, and its wcid lives in
                // Message, so it has to be counted here or the batch never knows a slot is needed.
                if ((EmoteType)action.Type == EmoteType.GrantRandomQuestStamp)
                {
                    // A TAKE-style action never creates an item: if it has nothing to grant it simply
                    // does not take the turn-in. Only the older refund shape needs a slot reserved.
                    if (!HasQuestStampTake(action.Message)
                        && TryGetQuestStampRefundWcid(action.Message, out var refundWcid)
                        && !batch.Add(refundWcid, 1))
                        return batch;

                    continue;
                }

                if (action.WeenieClassId == null)
                    continue;

                switch ((EmoteType)action.Type)
                {
                    case EmoteType.Give:
                        // the same amount the Give will hand out, incl. an upper bound of a live quest bonus (Fable review:
                        // the pack check must see the multiplied stack, or a full pack aborts after the stamp)
                        var amount = RewardGiveAmount(action.WeenieClassId ?? 0, action.StackSize ?? 1, owner, player, true);
                        // Gives are scheduled in data order before any later TakeItems run, so a
                        // running batch that exceeds here must fail now — a later Remove must not
                        // mask an earlier over-capacity Give.
                        // Player.GiveFromEmote tops up carried stacks first, except for a tinted reward
                        var intoCarriedStacks = (action.Palette ?? 0) <= 0 && (action.Shade ?? 0) <= 0;
                        if (!batch.Add(action.WeenieClassId.Value, amount > 0 ? amount : 1, intoCarriedStacks))
                            return batch;
                        break;

                    case EmoteType.TakeItems:
                        var takeAmount = action.StackSize ?? 1;

                        // -1 is "take all": TakeItems removes every stack (EmoteType.TakeItems maps it
                        // to int.MaxValue), so it frees at least as many slots as Remove() credits and
                        // there is nothing to correct. Correcting it anyway demanded a slot the turn-in
                        // was about to free, which refused society turn-ins on a nearly full pack.
                        var takeAll = takeAmount == -1;
                        if (takeAmount <= 0)
                            takeAmount = 1;

                        batch.Remove(action.WeenieClassId.Value, takeAmount);

                        if (takeAll)
                            break;

                        // Remove() bills a freed slot per ceil(amount / maxStackSize), which assumes whole
                        // stacks are leaving. Taking 1 off a stack of 5,000 frees nothing - the stack just
                        // shrinks - and that phantom slot is enough to cancel out a refund the player has
                        // no room for. Hand the over-credit back.
                        CorrectFreedSlots(player, batch, action.WeenieClassId.Value, takeAmount);
                        break;
                }
            }

            return batch;
        }

        /// <summary>
        /// Hands a TAKE turn-in back after the account credit could not be recorded.
        /// Returns how many were returned, so the caller can tell a full refund from a partial one.
        /// </summary>
        private static int ReturnQuestStampTake(Player player, uint takeWcid, int takeAmount)
        {
            var returned = 0;

            while (returned < takeAmount)
            {
                var item = WorldObjectFactory.CreateNewWorldObject(takeWcid);
                if (item == null)
                    break;

                var stackSize = 1;
                if (item is Stackable)
                {
                    // a stackable authored with MaxStackSize 0 would give a zero-size stack that never advances the count
                    stackSize = Math.Min(takeAmount - returned, Math.Max(1, (int)(item.MaxStackSize ?? 1)));
                    item.SetStackSize(stackSize);
                }

                // Can still fail: a wielded turn-in frees no pack slot when it is consumed.
                if (!player.TryCreateInInventoryWithNetworking(item))
                {
                    item.Destroy();
                    break;
                }

                returned += stackSize;
            }

            return returned;
        }

        /// <summary>True when the action consumes the turn-in itself, so no refund item is ever created.</summary>
        private static bool HasQuestStampTake(string message) =>
            !string.IsNullOrWhiteSpace(message) && message.TrimStart().StartsWith("TAKE:", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Reads the refund wcid out of a GrantRandomQuestStamp message
        /// ("REFUND:&lt;wcid&gt;|stamp1,stamp2,..."), matching the parse in that handler.
        /// </summary>
        private static bool TryGetQuestStampRefundWcid(string message, out uint refundWcid)
        {
            refundWcid = 0;

            if (string.IsNullOrWhiteSpace(message))
                return false;

            // Trim the same way the handler does, or this disagrees with it about whether a
            // refund exists - and a refund it cannot see is a refund whose slot is not reserved.
            message = message.TrimStart();

            // skip a leading TAKE: section so the refund wcid is still found behind it
            if (HasQuestStampTake(message))
            {
                var split = message.Split('|', 2);
                if (split.Length != 2)
                    return false;

                message = split[1].TrimStart();
            }

            if (!message.StartsWith("REFUND:", StringComparison.OrdinalIgnoreCase))
                return false;

            var parts = message.Split('|', 2);
            if (parts.Length != 2)
                return false;

            var refundPart = parts[0].Substring(7).Trim();

            return !string.IsNullOrWhiteSpace(refundPart) && uint.TryParse(refundPart, out refundWcid) && refundWcid > 0;
        }

        /// <summary>
        /// Adds back the slots Remove() credited but the removal will not actually free, by looking at
        /// the stacks the player is really holding. Removing part of a stack frees no slot at all.
        /// </summary>
        private static void CorrectFreedSlots(Player player, ItemsToReceive batch, uint weenieClassId, int amount)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(weenieClassId);

            // Remove() credits nothing for a vendor service, so there is nothing to correct -
            // without this we would add a requirement that was never billed.
            if (weenie == null || weenie.IsVendorService())
                return;

            int credited, freed;

            if (!weenie.IsStackable())
            {
                credited = amount;
                freed = Math.Min(amount, player.GetInventoryItemsOfWCID(weenieClassId).Count);
            }
            else
            {
                var maxStack = Math.Max(1, weenie.GetMaxStackSize());
                credited = amount / maxStack + (amount % maxStack > 0 ? 1 : 0);

                var remaining = amount;
                freed = 0;

                // Same order the consumer walks them in - GetInventoryItemsOfWCID is sorted by
                // PlacementPosition - so the estimate matches what removal will actually free.
                foreach (var stack in player.GetInventoryItemsOfWCID(weenieClassId))
                {
                    if (remaining <= 0)
                        break;

                    var size = stack.StackSize ?? 1;

                    if (remaining >= size)
                    {
                        freed++;            // the whole stack goes, so its slot comes free
                        remaining -= size;
                    }
                    else
                    {
                        remaining = 0;      // partial stack: smaller, but still one slot
                    }
                }
            }

            var overCredit = credited - freed;
            if (overCredit <= 0)
                return;

            if (weenie.RequiresBackpackSlotOrIsContainer())
                batch.RequiredContainerSlots += overCredit;
            else
                batch.RequiredInventorySlots += overCredit;
        }

        /// <summary>
        /// Selects which ReceiveDamage emote sets should fire for a given incoming damage type.
        /// Each distinct non-null DamageType group that bitmask-matches the incoming damage contributes at most one
        /// winner via the provided RNG. The null-DamageType fallback fires only when no typed group matched at all â€”
        /// not when a matching group's probability roll was skipped.
        /// </summary>
        /// <param name="receiveDamageEmotes">All emote rows with category ReceiveDamage.</param>
        /// <param name="damageType">The incoming damage type.</param>
        /// <param name="rng">Returns a double in [0, 1) for each probability roll; injected for testability.</param>
        /// <returns>The emote sets to execute, in selection order.</returns>
        public static List<PropertiesEmote> SelectReceiveDamageEmotes(
            IList<PropertiesEmote> receiveDamageEmotes,
            DamageType damageType,
            Func<double> rng)
        {
            var results = new List<PropertiesEmote>();

            var typedRows = receiveDamageEmotes.Where(e => e.DamageType != null).ToList();
            var fallbackEmotes = receiveDamageEmotes.Where(e => e.DamageType == null).ToList();

            var anyTypedMaskMatchesIncoming = damageType != DamageType.Undef
                && typedRows.Exists(e => (e.DamageType!.Value & damageType) != 0);

            foreach (var group in typedRows.GroupBy(e => e.DamageType))
            {
                var groupDamageType = group.Key!.Value;
                if (damageType != DamageType.Undef && (groupDamageType & damageType) != 0)
                {
                    var roll = rng();
                    var emoteSet = group
                        .Where(e => e.Probability > roll)
                        .OrderBy(e => e.Probability)
                        .FirstOrDefault();

                    if (emoteSet != null)
                        results.Add(emoteSet);
                }
            }

            if (!anyTypedMaskMatchesIncoming && fallbackEmotes.Count > 0)
            {
                var roll = rng();
                var emoteSet = fallbackEmotes
                    .Where(e => e.Probability > roll)
                    .OrderBy(e => e.Probability)
                    .FirstOrDefault();

                if (emoteSet != null)
                    results.Add(emoteSet);
            }

            return results;
        }

        /// <summary>
        /// Called when this creature receives a critical hit from an attacker
        /// </summary>
        public void OnReceiveCritical(Creature attacker)
        {
            ExecuteEmoteSet(EmoteCategory.ReceiveCritical, null, attacker);
        }

        /// <summary>
        /// Called when this creature resists a spell from an attacker
        /// </summary>
        public void OnResistSpell(Creature attacker)
        {
            ExecuteEmoteSet(EmoteCategory.ResistSpell, null, attacker);
        }

        public void OnDeath(DamageHistoryInfo lastDamagerInfo)
        {
            IsBusy = false;

            var lastDamager = lastDamagerInfo?.TryGetPetOwnerOrAttacker();

            ExecuteEmoteSet(EmoteCategory.Death, null, lastDamager);
        }

        /// <summary>
        /// Called when a monster kills a player
        /// </summary>
        public void OnKill(Player player)
        {
            ExecuteEmoteSet(EmoteCategory.KillTaunt, null, player);
        }

        /// <summary>
        /// Called when player interacts with item that has a Quest string
        /// </summary>
        public void OnQuest(Creature initiator)
        {
            // tiered dungeons: a portal inside a tier copy stamps the tier's own flag (see ExecuteEmote)
            using var tierScope = TieredDungeonRegistry.EnterScope(WorldObject);

            var questName = WorldObject.Quest;

            var hasQuest = initiator.QuestManager.HasQuest(questName);

            if (!hasQuest)
            {
                // add new quest
                initiator.QuestManager.Update(questName);
                hasQuest = initiator.QuestManager.HasQuest(questName);
                ExecuteEmoteSet(hasQuest ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, questName, initiator);
            }
            else
            {
                // update existing quest
                var canSolve = initiator.QuestManager.CanSolve(questName);
                if (canSolve)
                    initiator.QuestManager.Stamp(questName);
                ExecuteEmoteSet(canSolve ? EmoteCategory.QuestSuccess : EmoteCategory.QuestFailure, questName, initiator);
            }
        }

        /// <summary>
        /// Called when this NPC receives a direct text message from a player
        /// </summary>
        public void OnTalkDirect(Player player, string message)
        {
            TellIfAnswerLost(EmoteCategory.ReceiveTalkDirect, message, player);

            ExecuteEmoteSet(EmoteCategory.ReceiveTalkDirect, message, player);
        }

        /// <summary>
        /// Called when this NPC receives a local signal from a player
        /// </summary>
        public void OnLocalSignal(WorldObject emitter, string message)
        {
            ExecuteEmoteSet(EmoteCategory.ReceiveLocalSignal, message, emitter);
        }

        /// <summary>
        /// Called when monster exceeds the maximum distance from home position
        /// </summary>
        public void OnHomeSick(WorldObject attackTarget)
        {
            ExecuteEmoteSet(EmoteCategory.Homesick, null, attackTarget);
        }

        public void ResetSingleLocalBroadcasts()
        {
            _singleLocalBroadcastsSent.Clear();
        }

        private bool TryMarkSingleLocalBroadcastSent(PropertiesEmote emoteSet, PropertiesEmoteAction emote)
        {
            // Use per-instance references to avoid collisions from reused DatabaseRecordId values
            // in dynamic emotes (action ids commonly start at 1 for each dynamic emote set).
            var key = $"instance:{RuntimeHelpers.GetHashCode(emoteSet)}:{RuntimeHelpers.GetHashCode(emote)}";
            return _singleLocalBroadcastsSent.Add(key);
        }

        /// <summary>
        /// Called when this NPC hears local chat from a player
        /// </summary>
        public void OnHearChat(Player player, string message)
        {
            // a hidden listener must not give itself away
            if (IsBusy && !WorldObject.Visibility && player.CanSeeQuestGated(WorldObject))
                TellIfAnswerLost(EmoteCategory.HearChat, message, player);

            ExecuteEmoteSet(EmoteCategory.HearChat, message, player);
        }

        /// <summary>
        /// Called when this NPC receives a quest stamp
        /// </summary>
        public void OnReceiveStamp(string questName)
        {
            //ExecuteEmoteSet(EmoteCategory.ReceiveStamp, questName, WorldObject);
        }

        //public bool HasAntennas => WorldObject.Biota.BiotaPropertiesEmote.Count(x => x.Category == (int)EmoteCategory.ReceiveLocalSignal) > 0;

        /// <summary>
        /// Call this function when WorldObject is being used via a proxy object, e.g.: Hooker on a Hook
        /// </summary>
        public void SetProxy(WorldObject worldObject)
        {
            _proxy = worldObject;
        }

        /// <summary>
        /// Called when this object is removed from the proxy object (Hooker is picked up from Hook)
        /// </summary>
        public void ClearProxy()
        {
            _proxy = null;
        }


        /// <summary>
        /// Dynamically add an emote to the given worldObject for the purposes of responding to dynamic quests
        /// </summary>
        /// <param name="emote">The eMote to add</param>
        /// <returns></returns>
        public bool AddEmote(PropertiesEmote emote)
        {
            if (emote == null)
            {
                return false;
            }
            if (_worldObject.Biota.PropertiesEmote == null)
            {
                _worldObject.Biota.PropertiesEmote = new List<PropertiesEmote>();
            }
            _worldObject.Biota.PropertiesEmote.Add(emote); //preserved on refresh
            if (_worldObject.Biota.DynamicEmoteList == null)
            {
                _worldObject.Biota.DynamicEmoteList = new List<PropertiesEmote>();
            }
            _worldObject.Biota.DynamicEmoteList.Add(emote); //temporary pre-refresh list

            return true;
        }


        /// <summary>
        /// Dynamicall add an emote to the given worldObject for the purposes of responding to dynamic quests
        /// </summary>
        /// <param name="emote">World Database Emote</param>
        /// <returns></returns>
        public bool AddEmote(Database.Models.World.WeeniePropertiesEmote emote)
        {
            //map the database emote to the biota object emote
            PropertiesEmote newEmote = new()
            {
                DatabaseRecordId = 1,
                Quest = emote.Quest,
                MaxHealth = emote.MaxHealth,
                MinHealth = emote.MinHealth,
                Style = (MotionStance?)emote.Style,
                Category = (EmoteCategory)emote.Category,
                VendorType = (VendorType?)emote.VendorType,
                Substyle = (MotionCommand?)emote.Substyle,
                Object = Database.Adapter.WeenieConverter.ConvertToEntityWeenie(emote.Object),
                Probability = emote.Probability,
                WeenieClassId = emote.WeenieClassId,
                DamageType = (DamageType?)emote.DamageType,
                PropertiesEmoteAction = [] // Will fill below
            };

            List<Database.Models.World.WeeniePropertiesEmoteAction> actions = [.. emote.WeeniePropertiesEmoteAction];
            uint i = 0;
            foreach (var action in actions)
            {
                ++i;
                newEmote.PropertiesEmoteAction.Add(new PropertiesEmoteAction()
                {
                    DatabaseRecordId = (uint)i,
                    Amount = action.Amount,
                    Amount64 = action.Amount64,
                    AnglesW = action.AnglesW,
                    AnglesX = action.AnglesX,
                    AnglesY = action.AnglesY,
                    AnglesZ = action.AnglesZ,
                    Delay = action.Delay,
                    DestinationType = action.DestinationType,
                    Display = action.Display,
                    Extent = action.Extent,
                    HeroXP64 = action.HeroXP64,
                    Max = action.Max,
                    Max64 = action.Max64,
                    Min = action.Min,
                    MaxDbl = action.MaxDbl,
                    Message = action.Message,
                    Min64 = action.Min64,
                    MinDbl = action.MinDbl,
                    Motion = (MotionCommand?)action.Motion,
                    ObjCellId = action.ObjCellId,
                    OriginX = action.OriginX,
                    OriginY = action.OriginY,
                    OriginZ = action.OriginZ,
                    Palette = action.Palette,
                    Percent = action.Percent,
                    PScript = (PlayScript?)action.PScript,
                    Shade = action.Shade,
                    Sound = (Sound?)action.Sound,
                    SpellId = action.SpellId,
                    StackSize = action.StackSize,
                    Stat = action.Stat,
                    TestString = action.TestString,
                    TreasureClass = action.TreasureClass,
                    TryToBond = action.TryToBond,
                    Type = action.Type,
                    WealthRating = action.WealthRating,
                    WeenieClassId = action.WeenieClassId,
                });

            }

            return AddEmote(newEmote);
        }

        /// <summary>
        /// Gets a HashSet of quest stamp names from the provided list that the player already has (NumTimesCompleted >= 1)
        /// This only queries for the specific stamps we care about, rather than all player stamps, for better performance.
        /// </summary>
        /// <param name="player">The player to query quest stamps for</param>
        /// <param name="stampsToCheck">The list of quest stamp names to check against</param>
        /// <returns>HashSet of quest names from stampsToCheck that the player already has as stamps</returns>
        private HashSet<string> GetPlayerQuestStamps(Player player, List<string> stampsToCheck)
        {
            var existingStamps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (player?.Account == null || stampsToCheck == null || stampsToCheck.Count == 0)
                return existingStamps;

            try
            {
                using (var context = new AuthDbContext())
                {
                    // Only query for the specific stamps we're interested in, not all player stamps
                    // This is much more efficient when players have thousands of stamps
                    var playerStamps = context.AccountQuest
                        .Where(x => x.AccountId == player.Account.AccountId 
                                 && x.NumTimesCompleted >= 1
                                 && x.Quest != null
                                 && stampsToCheck.Contains(x.Quest))
                        .Select(x => x.Quest)
                        .ToList();

                    foreach (var stamp in playerStamps)
                    {
                        if (!string.IsNullOrWhiteSpace(stamp))
                        {
                            existingStamps.Add(stamp);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // null, not an empty set: an empty set reads as "holds none of them", which would make
                // every stamp eligible and charge the player for one they already own.
                log.Error($"0x{WorldObject.Guid}:{WorldObject.Name} ({WorldObject.WeenieClassId}).EmoteManager.GetPlayerQuestStamps: Error querying player quest stamps for account {player.Account?.AccountId}: {ex.Message}", ex);
                return null;
            }

            return existingStamps;
        }
    }
}

