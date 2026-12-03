using System.Collections.Generic;
using System.Linq;
using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class DiscordRolePlannerTests
    {
        private const ulong EventRole = 900000000000000001;
        private const ulong RetiredRole = 900000000000000002;
        private const ulong DevRole = 900000000000000003;
        private const ulong LeadDevRole = 900000000000000004;
        private const ulong OtherRole = 900000000000000005;

        private static readonly DiscordRoleSettings Settings = new(EventRole, RetiredRole, new[] { DevRole, LeadDevRole }, 0);

        private static DiscordMemberInfo Member(ulong id, string username, params ulong[] roles) =>
            new(id, username, null, null, false, roles);

        // --- plans ---

        [TestMethod]
        public void Retire_RemovesEveryActiveRoleAndAddsRetired()
        {
            var change = DiscordRolePlanner.PlanRetire(Member(1, "a", DevRole, LeadDevRole, OtherRole), Settings);

            Assert.IsNotNull(change);
            CollectionAssert.AreEqual(new[] { RetiredRole }, change.Add.ToArray());
            CollectionAssert.AreEquivalent(new[] { DevRole, LeadDevRole }, change.Remove.ToArray());
        }

        [TestMethod]
        public void Retire_SomeoneWithoutDevRole_OnlyGetsRetired()
        {
            var change = DiscordRolePlanner.PlanRetire(Member(1, "a", OtherRole), Settings);

            Assert.IsNotNull(change);
            CollectionAssert.AreEqual(new[] { RetiredRole }, change.Add.ToArray());
            Assert.AreEqual(0, change.Remove.Count);
        }

        [TestMethod]
        public void Retire_AlreadyRetired_IsNoChange()
        {
            Assert.IsNull(DiscordRolePlanner.PlanRetire(Member(1, "a", RetiredRole, OtherRole), Settings));
        }

        [TestMethod]
        public void Retire_RetiredButStillDev_OnlyLosesDev()
        {
            var change = DiscordRolePlanner.PlanRetire(Member(1, "a", RetiredRole, DevRole), Settings);

            Assert.IsNotNull(change);
            Assert.AreEqual(0, change.Add.Count);
            CollectionAssert.AreEqual(new[] { DevRole }, change.Remove.ToArray());
        }

        [TestMethod]
        public void Activate_GivesDevRoleAndTakesRetired()
        {
            var change = DiscordRolePlanner.PlanActivate(Member(1, "a", RetiredRole), Settings, LeadDevRole);

            Assert.IsNotNull(change);
            CollectionAssert.AreEqual(new[] { LeadDevRole }, change.Add.ToArray());
            CollectionAssert.AreEqual(new[] { RetiredRole }, change.Remove.ToArray());
        }

        [TestMethod]
        public void Activate_AlreadyActive_IsNoChange()
        {
            Assert.IsNull(DiscordRolePlanner.PlanActivate(Member(1, "a", DevRole), Settings, DevRole));
        }

        [TestMethod]
        public void RemoveEvent_OnlyTouchesTheEventRole()
        {
            var change = DiscordRolePlanner.PlanRemoveEvent(Member(1, "a", EventRole, DevRole), Settings);

            Assert.IsNotNull(change);
            Assert.AreEqual(0, change.Add.Count);
            CollectionAssert.AreEqual(new[] { EventRole }, change.Remove.ToArray());
            Assert.IsNull(DiscordRolePlanner.PlanRemoveEvent(Member(2, "b", DevRole), Settings));
        }

        [TestMethod]
        public void AddRole_And_RemoveRole_TouchOnlyThatRole()
        {
            var member = Member(1, "a", DevRole);

            var add = DiscordRolePlanner.Plan(DiscordRoleAction.AddRole, member, Settings, OtherRole);
            Assert.IsNotNull(add);
            CollectionAssert.AreEqual(new[] { OtherRole }, add.Add.ToArray());
            Assert.AreEqual(0, add.Remove.Count);
            Assert.IsNull(DiscordRolePlanner.Plan(DiscordRoleAction.AddRole, member, Settings, DevRole), "already has it");

            var remove = DiscordRolePlanner.Plan(DiscordRoleAction.RemoveRole, member, Settings, DevRole);
            Assert.IsNotNull(remove);
            CollectionAssert.AreEqual(new[] { DevRole }, remove.Remove.ToArray());
            Assert.AreEqual(0, remove.Add.Count);
            Assert.IsNull(DiscordRolePlanner.Plan(DiscordRoleAction.RemoveRole, member, Settings, OtherRole), "doesn't have it");

            Assert.IsNotNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.AddRole, Settings, 0), "needs a role");
            Assert.IsNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.RemoveRole, new DiscordRoleSettings(0, 0, new ulong[0], 0), OtherRole),
                "needs no Discord Roles settings");
            CollectionAssert.AreEqual(new[] { OtherRole },
                DiscordRolePlanner.RolesTouched(DiscordRoleAction.AddRole, Settings, OtherRole).ToArray());
        }

        [TestMethod]
        public void Plan_NeverChangesBots()
        {
            var bot = new DiscordMemberInfo(1, "somebot", null, null, true, new[] { DevRole });

            Assert.IsNull(DiscordRolePlanner.Plan(DiscordRoleAction.Retire, bot, Settings));
        }

        [TestMethod]
        public void RolesTouched_ListsOnlyTheRolesAnActionChanges()
        {
            CollectionAssert.AreEquivalent(new[] { DevRole, LeadDevRole, RetiredRole },
                DiscordRolePlanner.RolesTouched(DiscordRoleAction.Retire, Settings, 0).ToArray());
            CollectionAssert.AreEquivalent(new[] { DevRole, RetiredRole },
                DiscordRolePlanner.RolesTouched(DiscordRoleAction.Activate, Settings, DevRole).ToArray());
            CollectionAssert.AreEqual(new[] { EventRole },
                DiscordRolePlanner.RolesTouched(DiscordRoleAction.RemoveEvent, Settings, 0).ToArray());
        }

        [TestMethod]
        public void RolesGiven_CoversEveryRoleAnActionHandsOut()
        {
            // retiring hands out the Retired Dev role, so the Administrator check has to look at it too
            CollectionAssert.AreEqual(new[] { RetiredRole }, DiscordRolePlanner.RolesGiven(DiscordRoleAction.Retire, Settings, 0).ToArray());
            CollectionAssert.AreEqual(new[] { DevRole }, DiscordRolePlanner.RolesGiven(DiscordRoleAction.Activate, Settings, DevRole).ToArray());
            CollectionAssert.AreEqual(new[] { OtherRole }, DiscordRolePlanner.RolesGiven(DiscordRoleAction.AddRole, Settings, OtherRole).ToArray());
            Assert.AreEqual(0, DiscordRolePlanner.RolesGiven(DiscordRoleAction.RemoveRole, Settings, OtherRole).Count);
            Assert.AreEqual(0, DiscordRolePlanner.RolesGiven(DiscordRoleAction.RemoveEvent, Settings, 0).Count);
        }

        [TestMethod]
        public void PlanKey_ChangesWhenTheRolesAChangeUsesChange()
        {
            var before = DiscordRolePlanner.PlanKey(DiscordRoleAction.Retire, Settings, 0);

            var reordered = new DiscordRoleSettings(EventRole, RetiredRole, new[] { LeadDevRole, DevRole }, 0);
            Assert.AreEqual(before, DiscordRolePlanner.PlanKey(DiscordRoleAction.Retire, reordered, 0), "the same roles in another order");

            var swapped = new DiscordRoleSettings(EventRole, DevRole, new[] { RetiredRole, LeadDevRole }, 0);
            Assert.AreNotEqual(before, DiscordRolePlanner.PlanKey(DiscordRoleAction.Retire, swapped, 0), "the same roles, given and taken the other way");

            var otherRetired = new DiscordRoleSettings(EventRole, OtherRole, new[] { DevRole, LeadDevRole }, 0);
            Assert.AreNotEqual(before, DiscordRolePlanner.PlanKey(DiscordRoleAction.Retire, otherRetired, 0));

            Assert.AreNotEqual(
                DiscordRolePlanner.PlanKey(DiscordRoleAction.AddRole, Settings, OtherRole),
                DiscordRolePlanner.PlanKey(DiscordRoleAction.RemoveRole, Settings, OtherRole));
        }

        [TestMethod]
        public void CheckSettingsForAction_NeedsTheRolesItUses()
        {
            var empty = new DiscordRoleSettings(0, 0, new ulong[0], 0);

            Assert.IsNotNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.Retire, empty, 0));
            Assert.IsNotNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.RemoveEvent, empty, 0));
            Assert.IsNotNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.Activate, Settings, OtherRole));
            Assert.IsNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.Activate, Settings, LeadDevRole));
            Assert.IsNull(DiscordRolePlanner.CheckSettingsForAction(DiscordRoleAction.Retire, Settings, 0));
        }

        // --- id lists and actions ---

        [TestMethod]
        public void ParseIdList_SkipsJunkAndRepeats()
        {
            var ids = DiscordRolePlanner.ParseIdList(" 123, 456;abc 123\n0 789 ");

            CollectionAssert.AreEqual(new ulong[] { 123, 456, 789 }, ids.ToArray());
            Assert.AreEqual("123,456,789", DiscordRolePlanner.FormatIdList(ids));
            Assert.AreEqual(0, DiscordRolePlanner.ParseIdList("").Count);
        }

        [TestMethod]
        public void TryParseId_TakesIdsAndMentions()
        {
            Assert.IsTrue(DiscordRolePlanner.TryParseId("123456789012345678", out var plain));
            Assert.AreEqual(123456789012345678UL, plain);
            Assert.IsTrue(DiscordRolePlanner.TryParseId("<@!123456789012345678>", out var mention));
            Assert.AreEqual(123456789012345678UL, mention);
            Assert.IsFalse(DiscordRolePlanner.TryParseId("0", out _));
            Assert.IsFalse(DiscordRolePlanner.TryParseId("-5", out _));
            Assert.IsFalse(DiscordRolePlanner.TryParseId("nope", out _));
        }

        [TestMethod]
        public void TryParseSnowflake_TakesOnlyRealIdsAndMentions()
        {
            Assert.IsTrue(DiscordRolePlanner.TryParseSnowflake("123456789012345678", out var plain));
            Assert.AreEqual(123456789012345678UL, plain);
            Assert.IsTrue(DiscordRolePlanner.TryParseSnowflake(" <@123456789012345678> ", out var mention));
            Assert.AreEqual(123456789012345678UL, mention);

            // digit-only names go to the name search
            Assert.IsFalse(DiscordRolePlanner.TryParseSnowflake("2024", out _));
            Assert.IsFalse(DiscordRolePlanner.TryParseSnowflake("12345678901234", out _));
            Assert.IsFalse(DiscordRolePlanner.TryParseSnowflake("nerdparade", out _));
            Assert.IsTrue(DiscordRolePlanner.TryParseId("2024", out _), "setting lists stay lenient");
        }

        [TestMethod]
        public void TryParseAction_KnowsTheThreeActions()
        {
            Assert.IsTrue(DiscordRolePlanner.TryParseAction("retire", out var retire));
            Assert.AreEqual(DiscordRoleAction.Retire, retire);
            Assert.IsTrue(DiscordRolePlanner.TryParseAction(" Activate ", out var activate));
            Assert.AreEqual(DiscordRoleAction.Activate, activate);
            Assert.IsTrue(DiscordRolePlanner.TryParseAction("remove-event", out var remove));
            Assert.AreEqual(DiscordRoleAction.RemoveEvent, remove);
            Assert.IsTrue(DiscordRolePlanner.TryParseAction("add-role", out var addRole));
            Assert.AreEqual(DiscordRoleAction.AddRole, addRole);
            Assert.IsTrue(DiscordRolePlanner.TryParseAction("remove-role", out var removeRole));
            Assert.AreEqual(DiscordRoleAction.RemoveRole, removeRole);
            Assert.IsFalse(DiscordRolePlanner.TryParseAction("ban", out _));
            Assert.AreEqual("remove-event", DiscordRolePlanner.ActionKey(DiscordRoleAction.RemoveEvent));
        }

        [TestMethod]
        public void ParseNameList_DropsThePlusAndRepeats()
        {
            var names = DiscordRolePlanner.ParseNameList("+Bananator, +Genji Glove;+Get Off My Lawn\n Faultless,+bananator,, ");

            CollectionAssert.AreEqual(new[] { "Bananator", "Genji Glove", "Get Off My Lawn", "Faultless" }, names.ToArray());
            Assert.AreEqual(0, DiscordRolePlanner.ParseNameList("").Count);
        }

        // --- settings ---

        private static Dictionary<ulong, DiscordRoleFacts> Roles(params DiscordRoleFacts[] roles) => roles.ToDictionary(r => r.Id);

        [TestMethod]
        public void ValidateSettings_AcceptsAPlainSetup()
        {
            var roles = Roles(
                new DiscordRoleFacts(EventRole, "Event", false, false, 0),
                new DiscordRoleFacts(RetiredRole, "Retired Dev", false, false, 0),
                new DiscordRoleFacts(DevRole, "Dev", false, false, 1UL << 13),
                new DiscordRoleFacts(LeadDevRole, "Lead Dev", false, false, 1UL << 3));

            Assert.AreEqual(0, DiscordRolePlanner.ValidateSettings(Settings, roles).Count);
        }

        [TestMethod]
        public void ValidateSettings_RefusesAnEventRoleWithModeratorPermissions()
        {
            var roles = Roles(
                new DiscordRoleFacts(EventRole, "Event", false, false, (1UL << 3) | (1UL << 11)),
                new DiscordRoleFacts(RetiredRole, "Retired Dev", false, false, 0),
                new DiscordRoleFacts(DevRole, "Dev", false, false, 0),
                new DiscordRoleFacts(LeadDevRole, "Lead Dev", false, false, 0));

            var errors = DiscordRolePlanner.ValidateSettings(Settings, roles);

            Assert.AreEqual(1, errors.Count);
            StringAssert.Contains(errors[0], "Administrator");
        }

        [TestMethod]
        public void ValidateSettings_RefusesAnEventRoleThatAChannelGivesModeratorPermissions()
        {
            var roles = Roles(
                new DiscordRoleFacts(EventRole, "Event", false, false, 0, new[]
                {
                    new DiscordChannelAllow("events", (1UL << 10) | (1UL << 11)),   // view and send: fine
                    new DiscordChannelAllow("announcements", 1UL << 13),          // manage messages: not fine
                }),
                new DiscordRoleFacts(RetiredRole, "Retired Dev", false, false, 0),
                new DiscordRoleFacts(DevRole, "Dev", false, false, 0),
                new DiscordRoleFacts(LeadDevRole, "Lead Dev", false, false, 0));

            var errors = DiscordRolePlanner.ValidateSettings(Settings, roles);

            Assert.AreEqual(1, errors.Count, string.Join(" | ", errors));
            StringAssert.Contains(errors[0], "#announcements (Manage Messages)");
            Assert.IsFalse(errors[0].Contains("#events"), "seeing and writing in a channel is fine");
        }

        [TestMethod]
        public void RiskyChannelAllows_ComeOutInTheSameOrderEveryTime()
        {
            const ulong manageMessages = 1UL << 13;
            var list = DiscordRolePlanner.RiskyChannelAllows(new[]
            {
                new DiscordChannelAllow("rules", manageMessages),
                new DiscordChannelAllow("announcements", manageMessages),
                new DiscordChannelAllow("general", 1UL << 11),   // send messages: not listed
            });

            CollectionAssert.AreEqual(new[] { "#announcements (Manage Messages)", "#rules (Manage Messages)" }, list.ToArray());
        }

        [TestMethod]
        public void RiskyChannelAllows_NameTheCategory_AndTheKeysUseChannelIds()
        {
            const ulong manageMessages = 1UL << 13;
            var allows = new[]
            {
                new DiscordChannelAllow("staff", manageMessages, 111, "Moderation"),
                new DiscordChannelAllow("staff", manageMessages, 222, "Events"),
            };

            CollectionAssert.AreEqual(new[] { "#staff in Events (Manage Messages)", "#staff in Moderation (Manage Messages)" },
                DiscordRolePlanner.RiskyChannelAllows(allows).ToArray());
            CollectionAssert.AreEqual(new[] { "111:Manage Messages", "222:Manage Messages" },
                DiscordRolePlanner.RiskyChannelAllowKeys(allows).ToArray(), "same name, told apart by ID");
        }

        [TestMethod]
        public void RanksAbove_UsesPositionThenTheOlderRole()
        {
            Assert.IsTrue(DiscordRolePlanner.RanksAbove(6, 900, 5, 100), "higher position");
            Assert.IsFalse(DiscordRolePlanner.RanksAbove(5, 100, 6, 900), "lower position");
            Assert.IsTrue(DiscordRolePlanner.RanksAbove(5, 100, 5, 900), "a tie: the older (lower ID) role ranks above");
            Assert.IsFalse(DiscordRolePlanner.RanksAbove(5, 900, 5, 100), "a tie the other way round");
            Assert.IsFalse(DiscordRolePlanner.RanksAbove(5, 100, 5, 100), "a role doesn't rank above itself");
        }

        [TestMethod]
        public void EventButtons_CarryTheirRole()
        {
            var join = DiscordRolePlanner.EventButtonId(true, EventRole);
            var leave = DiscordRolePlanner.EventButtonId(false, EventRole);

            Assert.IsTrue(DiscordRolePlanner.TryParseEventButton(join, out var isJoin, out var roleId));
            Assert.IsTrue(isJoin);
            Assert.AreEqual(EventRole, roleId);

            Assert.IsTrue(DiscordRolePlanner.TryParseEventButton(leave, out isJoin, out roleId));
            Assert.IsFalse(isJoin);
            Assert.AreEqual(EventRole, roleId);

            Assert.IsTrue(DiscordRolePlanner.TryParseEventButton("ilt-event-role:join", out isJoin, out roleId), "an ID without a role");
            Assert.AreEqual(0UL, roleId);
            Assert.IsFalse(DiscordRolePlanner.TryParseEventButton("someone-else:join:1", out _, out _));
            Assert.IsFalse(DiscordRolePlanner.TryParseEventButton("ilt-event-role:dance:1", out _, out _));
        }

        [TestMethod]
        public void RiskyPermissionNames_IncludesPinMessagesAndBypassSlowmode()
        {
            CollectionAssert.AreEqual(new[] { "Pin Messages" }, DiscordRolePlanner.RiskyPermissionNames(1UL << 51).ToArray());
            CollectionAssert.AreEqual(new[] { "Bypass Slowmode" }, DiscordRolePlanner.RiskyPermissionNames(1UL << 52).ToArray());
        }

        [TestMethod]
        public void ValidateSettings_RefusesMissingEveryoneManagedAndSharedRoles()
        {
            var roles = Roles(
                new DiscordRoleFacts(EventRole, "@everyone", true, false, 0),
                new DiscordRoleFacts(DevRole, "Some Bot", false, true, 0));
            var shared = new DiscordRoleSettings(EventRole, DevRole, new[] { DevRole, LeadDevRole }, 0);

            var errors = DiscordRolePlanner.ValidateSettings(shared, roles);

            Assert.IsTrue(errors.Any(e => e.Contains("@everyone")), string.Join(" | ", errors));
            Assert.IsTrue(errors.Any(e => e.Contains("belongs to a bot")), string.Join(" | ", errors));
            Assert.IsTrue(errors.Any(e => e.Contains("no role with ID " + LeadDevRole)), string.Join(" | ", errors));
            Assert.IsTrue(errors.Any(e => e.Contains("can't also be an active Dev role")), string.Join(" | ", errors));
        }

        [TestMethod]
        public void RiskyPermissionNames_IgnoresOrdinaryPermissions()
        {
            // view channel, send messages, add reactions, connect, speak
            ulong ordinary = (1UL << 10) | (1UL << 11) | (1UL << 6) | (1UL << 20) | (1UL << 21);

            Assert.AreEqual(0, DiscordRolePlanner.RiskyPermissionNames(ordinary).Count);
            CollectionAssert.AreEqual(new[] { "Manage Roles", "Timeout Members" },
                DiscordRolePlanner.RiskyPermissionNames(ordinary | (1UL << 28) | (1UL << 40)).ToArray());
        }

        // --- pasted lists of people ---

        private static readonly List<DiscordMemberInfo> People = new()
        {
            new DiscordMemberInfo(111111111111111111, "nerdparade", "Nerd Parade", null, false, new[] { DevRole }),
            new DiscordMemberInfo(222222222222222222, "caleb_dev", "Caleb", "Caleb (ILT)", false, new[] { DevRole }),
            new DiscordMemberInfo(333333333333333333, "olddev", "Sam", null, false, new ulong[0]),
            new DiscordMemberInfo(444444444444444444, "samuel", "Sam", null, false, new ulong[0]),
            new DiscordMemberInfo(555555555555555555, "shadow", null, null, false, new ulong[0]),
        };

        [TestMethod]
        public void ResolveLookup_ReadsMentionsIdsAndNames()
        {
            var result = DiscordRolePlanner.ResolveLookup(
                "<@111111111111111111>, 222222222222222222\n@shadow; Caleb (ILT)", People);

            CollectionAssert.AreEqual(new[] { 111111111111111111UL, 222222222222222222UL, 555555555555555555UL },
                result.UserIds.ToArray());
            Assert.AreEqual(0, result.NotFound.Count, string.Join(" | ", result.NotFound));
            Assert.AreEqual(0, result.Ambiguous.Count);
        }

        [TestMethod]
        public void ResolveLookup_MatchesDisplayNamesWithSpaces()
        {
            var result = DiscordRolePlanner.ResolveLookup("Nerd Parade", People);

            CollectionAssert.AreEqual(new[] { 111111111111111111UL }, result.UserIds.ToArray());
        }

        [TestMethod]
        public void ResolveLookup_SplitsSpaceSeparatedUsernames()
        {
            var result = DiscordRolePlanner.ResolveLookup("shadow caleb_dev nobody", People);

            CollectionAssert.AreEqual(new[] { 555555555555555555UL, 222222222222222222UL }, result.UserIds.ToArray());
            CollectionAssert.AreEqual(new[] { "nobody" }, result.NotFound.ToArray());
        }

        [TestMethod]
        public void ResolveLookup_ReportsAmbiguousAndUnknown()
        {
            var result = DiscordRolePlanner.ResolveLookup("Sam, 999999999999999999, <@888888888888888888>, <@&123456789012345678>", People);

            Assert.AreEqual(0, result.UserIds.Count);
            Assert.AreEqual(1, result.Ambiguous.Count);
            Assert.AreEqual("Sam", result.Ambiguous[0].Text);
            CollectionAssert.AreEquivalent(new[] { 333333333333333333UL, 444444444444444444UL }, result.Ambiguous[0].Matches.ToArray());
            CollectionAssert.AreEquivalent(
                new[] { "999999999999999999", "<@888888888888888888>", "<@&123456789012345678>" },
                result.NotFound.ToArray());
        }

        [TestMethod]
        public void ResolveLookup_UsernameBeatsDisplayName()
        {
            // "samuel" is a username; nobody's display name gets a say
            var result = DiscordRolePlanner.ResolveLookup("SAMUEL", People);

            CollectionAssert.AreEqual(new[] { 444444444444444444UL }, result.UserIds.ToArray());
        }

        [TestMethod]
        public void ResolveLookup_RefusesAListThatIsTooLong()
        {
            var text = "shadow, " + new string('x', DiscordRolePlanner.MaxLookupLength);

            var result = DiscordRolePlanner.ResolveLookup(text, People);

            Assert.IsTrue(result.TooLong);
            Assert.AreEqual(0, result.UserIds.Count, "nothing is matched from a list that was not read whole");
            Assert.IsFalse(DiscordRolePlanner.ResolveLookup("shadow", People).TooLong);
        }

        [TestMethod]
        public void ResolveLookup_ListsEachPersonOnce()
        {
            var result = DiscordRolePlanner.ResolveLookup("shadow, @shadow, 555555555555555555, <@555555555555555555>", People);

            CollectionAssert.AreEqual(new[] { 555555555555555555UL }, result.UserIds.ToArray());
        }

        // --- the record of a change ---

        [TestMethod]
        public void JoinWithLimit_EndsWithACountWhenNamesDontFit()
        {
            var names = Enumerable.Range(1, 50).Select(i => "Person" + i).ToList();

            var text = DiscordRolePlanner.JoinWithLimit(names, 60);

            Assert.IsTrue(text.Length <= 60, text);
            StringAssert.EndsWith(text, "more");
            StringAssert.StartsWith(text, "Person1, Person2");
            Assert.AreEqual("a, b", DiscordRolePlanner.JoinWithLimit(new[] { "a", "b" }, 60));
        }

        [TestMethod]
        public void BuildJobSummary_StaysUnderDiscordsLimit()
        {
            var changed = Enumerable.Range(1, 400).Select(i => "Retired Dev Number " + i).ToList();
            var failed = Enumerable.Range(1, 50).Select(i => "Failed Person " + i + " (not in the Discord server)").ToList();

            var text = DiscordRolePlanner.BuildJobSummary("adminaccount", DiscordRoleAction.Retire, "Dev -> Retired Dev", changed, 3, failed);

            Assert.IsTrue(text.Length <= 1900, text.Length.ToString());
            StringAssert.StartsWith(text, "Discord Roles: adminaccount (web portal) retired 400 members (Dev -> Retired Dev). Already right: 3. Failed: 50.");
            StringAssert.Contains(text, "\nChanged: Retired Dev Number 1, ");
            StringAssert.Contains(text, "\nFailed: Failed Person 1 ");
        }
    }
}
