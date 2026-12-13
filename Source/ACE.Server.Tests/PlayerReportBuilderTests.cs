using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using ACE.Server.Managers;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class PlayerReportBuilderTests
    {
        private static readonly DateTime T0 = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

        private static PlayerReportMessage Msg(ulong id, ulong channel, string author, string text, int minutes = 0,
            bool staff = false, bool inGame = false, ulong replyTo = 0, bool attachment = false) => new()
        {
            MessageId = id,
            ChannelId = channel,
            Place = channel == 1 ? "#general" : channel == 2 ? "#feedback" : "#feedback > Bounty bug",
            AuthorKey = inGame ? "g:" + author.ToLowerInvariant() : "d:" + author,
            AuthorName = author,
            Staff = staff,
            InGame = inGame,
            TimeUtc = T0.AddMinutes(minutes),
            Text = text,
            ReplyToId = replyTo,
            HasAttachment = attachment,
            Url = $"https://discord.com/channels/9/{channel}/{id}",
        };

        // --- channels and in-game chat ---

        [TestMethod]
        public void ParseChannelList_TrimsHashesAndDuplicates()
        {
            var list = PlayerReportBuilder.ParseChannelList(" general, #Feedback ,123456789012345678,,GENERAL;#in-game-general");
            CollectionAssert.AreEqual(new[] { "general", "Feedback", "123456789012345678", "in-game-general" }, list);
            Assert.AreEqual(0, PlayerReportBuilder.ParseChannelList(null).Count);
        }

        [TestMethod]
        public void RelayLine_SplitsAtTheFirstSeparator()
        {
            Assert.IsTrue(PlayerReportBuilder.TryParseRelayLine("Get Off My Lawn : the portal to Aerlinthe : is broken", out var player, out var text));
            Assert.AreEqual("Get Off My Lawn", player);
            Assert.AreEqual("the portal to Aerlinthe : is broken", text);

            Assert.IsTrue(PlayerReportBuilder.TryParseRelayLine("+Genji Glove : restart in 5", out player, out text));
            Assert.AreEqual("+Genji Glove", player);
            Assert.AreEqual("restart in 5", text);
        }

        [TestMethod]
        public void RelayLine_RejectsOtherBotPosts()
        {
            Assert.IsFalse(PlayerReportBuilder.TryParseRelayLine("Server is restarting in 10 minutes.", out _, out _));
            Assert.IsFalse(PlayerReportBuilder.TryParseRelayLine("Bob : ", out _, out _));
            Assert.IsFalse(PlayerReportBuilder.TryParseRelayLine("", out _, out _));
            Assert.IsFalse(PlayerReportBuilder.TryParseRelayLine("time: 10:30 is when it starts", out _, out _));
            Assert.IsFalse(PlayerReportBuilder.TryParseRelayLine("BROADCAST : Double XP starts now!", out _, out _));
            Assert.IsFalse(PlayerReportBuilder.TryParseRelayLine(" : a broadcast with no name", out _, out _));
        }

        [TestMethod]
        public void CleanText_ResolvesMentionsAndFoldsLines()
        {
            var text = PlayerReportBuilder.CleanText("hey <@123> and <@!456>\n\nsee <#789>  <@&42> <:pog:111222333> <a:dance:444>",
                id => id == 123 ? "Nerd Parade" : null,
                id => id == 42 ? "Developer - Code" : null,
                id => id == 789 ? "feedback" : null);

            Assert.AreEqual("hey @Nerd Parade and @someone see #feedback @Developer - Code :pog: :dance:", text);
        }

        [TestMethod]
        public void Cut_EndsWithDotsAndNeverSplitsAnEmoji()
        {
            Assert.AreEqual("abc", PlayerReportBuilder.Cut("abc", 10));
            Assert.AreEqual("abcd...", PlayerReportBuilder.Cut("abcdefghij", 7));

            var emoji = "\U0001F600";   // two UTF-16 chars
            var cut = PlayerReportBuilder.Cut("ab" + emoji + "cdefgh", 6);   // the cut point would fall inside the emoji
            Assert.AreEqual("ab...", cut);
        }

        // --- the size limit ---

        [TestMethod]
        public void FitToBudget_KeepsEverythingThatFits()
        {
            var messages = new List<PlayerReportMessage> { Msg(1, 1, "a", "the bounty ledger crashes me"), Msg(2, 2, "b", "same here") };
            var kept = PlayerReportBuilder.FitToBudget(messages, 10_000, out var leftOut);

            Assert.AreEqual(0, leftOut);
            CollectionAssert.AreEqual(messages, kept);
        }

        [TestMethod]
        public void FitToBudget_DropsChatterBeforeReports()
        {
            var report = Msg(1, 1, "a", "I keep getting disconnected when I zone into Bandit Castle", 0);
            var chatter = Msg(2, 1, "b", "anyone want to group up for the dungeon tonight", 1);
            var lol = Msg(3, 1, "c", "lol", 2);
            var messages = new List<PlayerReportMessage> { report, chatter, lol };

            // room for the report only
            var kept = PlayerReportBuilder.FitToBudget(messages, PlayerReportBuilder.HeadingCost("#general") + PlayerReportBuilder.Cost(report) + 5, out var leftOut);

            Assert.AreEqual(2, leftOut);
            CollectionAssert.AreEqual(new[] { report }, kept);
        }

        [TestMethod]
        public void FitToBudget_GivesAQuietChannelItsShareAndKeepsTheNewest()
        {
            var messages = new List<PlayerReportMessage>();
            for (var i = 0; i < 50; i++)
                messages.Add(Msg((ulong)(100 + i), 1, "p" + i, $"there is a bug with quest number {i} it is broken", i));
            var quiet = Msg(999, 2, "q", "the forge recipe is missing its output", 5);
            messages.Add(quiet);

            var budget = 10 * PlayerReportBuilder.Cost(messages[0]);
            var kept = PlayerReportBuilder.FitToBudget(messages, budget, out var leftOut);

            Assert.IsTrue(kept.Contains(quiet), "the quiet channel keeps its message");
            Assert.AreEqual(messages.Count - kept.Count, leftOut);
            Assert.IsTrue(kept.Sum(PlayerReportBuilder.Cost) + PlayerReportBuilder.HeadingCost("#general") + PlayerReportBuilder.HeadingCost("#feedback") <= budget);
            Assert.IsTrue(PlayerReportBuilder.BuildTranscript(PlayerReportBuilder.Number(kept)).Length <= budget, "the transcript itself fits");

            // inside the busy channel the newest are the ones kept, in the original order
            var busy = kept.Where(m => m.ChannelId == 1).ToList();
            Assert.IsTrue(busy.Count > 0);
            CollectionAssert.AreEqual(busy.OrderBy(m => m.TimeUtc).ToList(), busy);
            Assert.AreEqual(messages.Where(m => m.ChannelId == 1).Max(m => m.TimeUtc), busy.Last().TimeUtc);
            Assert.IsFalse(busy.Any(m => m.MessageId == 100), "the oldest went first");
        }

        [TestMethod]
        public void BuildWithinBudget_CountsTheTranscriptAsSent()
        {
            // 800 picture-only posts by a one-letter author: the markers and headings would push a text-only count far over
            var messages = Enumerable.Range(0, 800).Select(i => Msg((ulong)(1000 + i), 1, "a", "", i % 600, attachment: true)).ToList();

            var (sent, transcript) = PlayerReportBuilder.BuildWithinBudget(messages, 20_000, out var leftOut);

            Assert.IsTrue(transcript.Length <= 20_000, $"transcript is {transcript.Length} characters");
            Assert.IsTrue(leftOut > 0);
            Assert.AreEqual(800, sent.Count + leftOut);
            Assert.AreEqual(PlayerReportBuilder.BuildTranscript(sent), transcript);
        }

        [TestMethod]
        public void BuildWithinBudget_SendsEverythingThatFits()
        {
            var messages = new List<PlayerReportMessage>
            {
                Msg(1, 1, "Ann", "the ledger crashes", 0, replyTo: 99),
                Msg(2, 2, "Ben", "same", 1, staff: true, inGame: true, attachment: true),
            };

            var (sent, transcript) = PlayerReportBuilder.BuildWithinBudget(messages, 20_000, out var leftOut);

            Assert.AreEqual(0, leftOut);
            Assert.AreEqual(2, sent.Count);
            Assert.IsTrue(transcript.Length <= messages.Sum(PlayerReportBuilder.Cost) + PlayerReportBuilder.HeadingCost("#general") + PlayerReportBuilder.HeadingCost("#feedback"),
                "the costs are upper bounds of what is written");
        }

        // --- what Claude reads ---

        [TestMethod]
        public void Number_OrdersByChannelThenTime()
        {
            var numbered = PlayerReportBuilder.Number(new[]
            {
                Msg(1, 1, "a", "second", 5),
                Msg(2, 2, "b", "other channel", 0),
                Msg(3, 1, "c", "first", 1),
            });

            CollectionAssert.AreEqual(new ulong[] { 3, 1, 2 }, numbered.Select(m => m.MessageId).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, numbered.Select(m => m.Ref).ToArray());
        }

        [TestMethod]
        public void Transcript_MarksStaffInGameRepliesAndAttachments()
        {
            var numbered = PlayerReportBuilder.Number(new[]
            {
                Msg(10, 1, "Bob", "the ledger eats my bounties", 0),
                Msg(11, 1, "Genji Glove", "looking at it", 2, staff: true, replyTo: 10),
                Msg(12, 2, "Zed", "", 3, inGame: true, attachment: true),
            });

            var transcript = PlayerReportBuilder.BuildTranscript(numbered);

            StringAssert.Contains(transcript, "== #general (2 messages) ==\n");
            StringAssert.Contains(transcript, "[1] 12-11 08:00 Bob: the ledger eats my bounties\n");
            StringAssert.Contains(transcript, "[2] 12-11 08:02 Genji Glove (staff) (reply to 1): looking at it\n");
            StringAssert.Contains(transcript, "== #feedback (1 message) ==\n");
            StringAssert.Contains(transcript, "[3] 12-11 08:03 Zed (in game): [picture or file]\n");
        }

        [TestMethod]
        public void UserPrompt_SaysWhenAndWhereAndWhatWasLeftOut()
        {
            var prompt = PlayerReportBuilder.BuildUserPrompt("[1] x\n", T0, T0.AddHours(24), new[] { "#general", "#feedback" }, 12);

            StringAssert.Contains(prompt, "2026-12-11 08:00 to 2026-12-12 08:00 UTC, from #general, #feedback.");
            StringAssert.Contains(prompt, "12 very short");
            StringAssert.Contains(prompt, "<messages>\n[1] x\n</messages>");
        }

        [TestMethod]
        public void OutputSchema_EveryObjectIsClosedAndFullyRequired()
        {
            var schema = PlayerReportBuilder.OutputSchema();
            var objects = 0;

            void Check(JsonNode node)
            {
                if (node is not JsonObject obj)
                    return;
                if ((string)obj["type"] == "object")
                {
                    objects++;
                    Assert.IsFalse((bool)obj["additionalProperties"]);
                    var properties = ((JsonObject)obj["properties"]).Select(p => p.Key).OrderBy(k => k).ToArray();
                    var required = ((JsonArray)obj["required"]).Select(r => (string)r).OrderBy(k => k).ToArray();
                    CollectionAssert.AreEqual(properties, required);
                }

                foreach (var child in obj)
                {
                    if (child.Value is JsonObject childObject)
                        Check(childObject);
                }
            }

            Check(schema);
            Assert.AreEqual(2, objects);
            CollectionAssert.AreEqual(PlayerReportBuilder.Severities.ToArray(),
                ((JsonArray)schema["properties"]["items"]["items"]["properties"]["severity"]["enum"]).Select(v => (string)v).ToArray());
        }

        // --- Claude's answer ---

        private static List<PlayerReportMessage> SentMessages() => PlayerReportBuilder.Number(new[]
        {
            Msg(1, 1, "Ann", "server crashed again at 7pm", 0),
            Msg(2, 1, "Ben", "yeah crashed for me too", 1),
            Msg(3, 1, "Ann", "and again", 2),
            Msg(4, 1, "Genji Glove", "we know, fix tonight", 3, staff: true),
            Msg(5, 2, "Cat", "typo in the Bounty Ledger window", 4),
            Msg(6, 2, "Dan", "the T11 quest won't give credit", 5),
        });

        [TestMethod]
        public void ParseAnswer_RanksBySeverityKeepingClaudesOrderInside()
        {
            var json = @"{
              ""overview"": ""Crashes and a broken quest."",
              ""items"": [
                { ""title"": ""Fix the typo"", ""severity"": ""low"", ""category"": ""bug"", ""summary"": ""s"", ""action"": ""a"", ""staff_aware"": false, ""evidence"": [5] },
                { ""title"": ""Fix the quest credit"", ""severity"": ""HIGH"", ""category"": ""content"", ""summary"": ""s"", ""action"": ""a"", ""staff_aware"": false, ""evidence"": [6] },
                { ""title"": ""Fix the evening crash"", ""severity"": ""critical"", ""category"": ""crash"", ""summary"": ""s"", ""action"": ""a"", ""staff_aware"": true, ""evidence"": [2, 1, 3, 4, 2] },
                { ""title"": ""Second high item"", ""severity"": ""high"", ""category"": ""whatever"", ""summary"": ""s"", ""action"": ""a"", ""staff_aware"": false, ""evidence"": [6] }
              ]
            }";

            var parsed = PlayerReportBuilder.ParseAnswer(json, SentMessages());

            Assert.AreEqual("Crashes and a broken quest.", parsed.Overview);
            CollectionAssert.AreEqual(
                new[] { "Fix the evening crash", "Fix the quest credit", "Second high item", "Fix the typo" },
                parsed.Items.Select(i => i.Title).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, parsed.Items.Select(i => i.Rank).ToArray());

            var crash = parsed.Items[0];
            Assert.AreEqual("critical", crash.Severity);
            Assert.IsTrue(crash.StaffAware);
            Assert.AreEqual(4, crash.Mentions, "each message once");
            Assert.AreEqual(2, crash.Reporters, "Ann and Ben; staff aren't counted");
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, crash.Evidence.Select(e => e.Ref).ToArray(), "oldest first");
            Assert.AreEqual("https://discord.com/channels/9/1/1", crash.Evidence[0].Url);

            Assert.AreEqual("high", parsed.Items[1].Severity);
            Assert.AreEqual("other", parsed.Items[2].Category);
            Assert.AreEqual(0, parsed.Notes.Count);
        }

        [TestMethod]
        public void ParseAnswer_DropsItemsWithoutRealEvidence()
        {
            var json = @"{ ""overview"": """", ""items"": [
                { ""title"": ""Made up"", ""severity"": ""critical"", ""category"": ""bug"", ""summary"": """", ""action"": """", ""staff_aware"": false, ""evidence"": [99, 0, -1] },
                { ""title"": ""Real"", ""severity"": ""medium"", ""category"": ""bug"", ""summary"": """", ""action"": """", ""staff_aware"": false, ""evidence"": [5, 77] }
            ] }";

            var parsed = PlayerReportBuilder.ParseAnswer(json, SentMessages());

            Assert.AreEqual(1, parsed.Items.Count);
            Assert.AreEqual("Real", parsed.Items[0].Title);
            CollectionAssert.AreEqual(new[] { 5 }, parsed.Items[0].Evidence.Select(e => e.Ref).ToArray());
            Assert.AreEqual(1, parsed.Notes.Count);
        }

        [TestMethod]
        public void ParseAnswer_RejectsWhatIsNotTheAskedJson()
        {
            Assert.Throws<JsonException>(() => PlayerReportBuilder.ParseAnswer("not json", SentMessages()));
            Assert.ThrowsExactly<FormatException>(() => PlayerReportBuilder.ParseAnswer("[]", SentMessages()));
            Assert.ThrowsExactly<FormatException>(() => PlayerReportBuilder.ParseAnswer(@"{ ""overview"": ""x"" }", SentMessages()));
        }

        [TestMethod]
        public void Severity_IsNormalized()
        {
            Assert.AreEqual("critical", PlayerReportBuilder.NormalizeSeverity(" Critical "));
            Assert.AreEqual("critical", PlayerReportBuilder.NormalizeSeverity("blocker"));
            Assert.AreEqual("high", PlayerReportBuilder.NormalizeSeverity("major"));
            Assert.AreEqual("low", PlayerReportBuilder.NormalizeSeverity("minor"));
            Assert.AreEqual("medium", PlayerReportBuilder.NormalizeSeverity("???"));
            Assert.AreEqual(0, PlayerReportBuilder.SeverityRank("critical"));
            Assert.AreEqual(3, PlayerReportBuilder.SeverityRank("low"));
        }

        // --- the daily report ---

        [TestMethod]
        public void LastSlot_IsTodayOnceTheHourHasCome()
        {
            Assert.AreEqual(new DateTime(2026, 12, 11, 11, 0, 0, DateTimeKind.Utc),
                PlayerReportBuilder.LastSlotUtc(new DateTime(2026, 12, 11, 11, 0, 0, DateTimeKind.Utc), 11));
            Assert.AreEqual(new DateTime(2026, 12, 10, 11, 0, 0, DateTimeKind.Utc),
                PlayerReportBuilder.LastSlotUtc(new DateTime(2026, 12, 11, 10, 59, 0, DateTimeKind.Utc), 11));
            Assert.AreEqual(new DateTime(2026, 12, 31, 23, 0, 0, DateTimeKind.Utc),
                PlayerReportBuilder.LastSlotUtc(new DateTime(2027, 1, 1, 5, 0, 0, DateTimeKind.Utc), 23));
        }

        [TestMethod]
        public void NextDailyRun_FollowsTheSchedulersRules()
        {
            var now = new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
            var slot = new DateTime(2026, 12, 11, 11, 0, 0, DateTimeKind.Utc);

            Assert.AreEqual(slot, PlayerReportBuilder.NextDailyRunUtc(now, 11, false, 0, null, 3), "not made yet: due now");
            Assert.AreEqual(slot.AddDays(1), PlayerReportBuilder.NextDailyRunUtc(now, 11, true, 1, null, 3), "made today: tomorrow");
            Assert.AreEqual(slot.AddDays(1), PlayerReportBuilder.NextDailyRunUtc(now, 11, false, 3, null, 3), "tries used up: tomorrow");
            Assert.AreEqual(now.AddMinutes(20), PlayerReportBuilder.NextDailyRunUtc(now, 11, false, 1, now.AddMinutes(20), 3), "waiting to try again");
            Assert.AreEqual(slot, PlayerReportBuilder.NextDailyRunUtc(now, 11, false, 1, now.AddMinutes(-1), 3), "the wait is over");
        }

        [TestMethod]
        public void MovingTheHourKeepsTheSameDay()
        {
            // made at 11:05 for the 11:00 slot; the hour moves to 12; at 12:05 the latest slot is still on the same UTC day, so the
            // scheduler (which asks whether that day has its report) doesn't make a second one
            var madeFor = PlayerReportBuilder.LastSlotUtc(new DateTime(2026, 12, 11, 11, 5, 0, DateTimeKind.Utc), 11).Date;
            var laterDay = PlayerReportBuilder.LastSlotUtc(new DateTime(2026, 12, 11, 12, 5, 0, DateTimeKind.Utc), 12).Date;

            Assert.AreEqual(madeFor, laterDay);
            Assert.AreEqual(new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc),
                PlayerReportBuilder.NextDailyRunUtc(new DateTime(2026, 12, 11, 12, 5, 0, DateTimeKind.Utc), 12, true, 1, null, 3));
        }

        // --- reading Claude's streamed answer ---

        private static Task<ClaudeAnswer> ReadStream(string sse) =>
            ClaudeApiClient.ReadStreamAsync(new StringReader(sse), CancellationToken.None);

        [TestMethod]
        public async Task Stream_KeepsTextBlocksAndUsage()
        {
            var sse = string.Join("\n", new[]
            {
                "event: message_start",
                @"data: {""type"":""message_start"",""message"":{""id"":""msg_1"",""model"":""claude-sonnet-5-5"",""usage"":{""input_tokens"":1200,""cache_read_input_tokens"":30,""output_tokens"":1}}}",
                "",
                "event: content_block_start",
                @"data: {""type"":""content_block_start"",""index"":0,""content_block"":{""type"":""thinking"",""thinking"":""""}}",
                "",
                @"data: {""type"":""content_block_delta"",""index"":0,""delta"":{""type"":""thinking_delta"",""thinking"":""hmm""}}",
                "",
                "event: ping",
                @"data: {""type"":""ping""}",
                "",
                @"data: {""type"":""content_block_start"",""index"":1,""content_block"":{""type"":""text"",""text"":""""}}",
                "",
                @"data: {""type"":""content_block_delta"",""index"":1,""delta"":{""type"":""text_delta"",""text"":""{\""overview\"":""}}",
                "",
                @"data: {""type"":""content_block_delta"",""index"":1,""delta"":{""type"":""text_delta"",""text"":"" \""ok\""}""}}",
                "",
                @"data: {""type"":""message_delta"",""delta"":{""stop_reason"":""end_turn""},""usage"":{""output_tokens"":345}}",
                "",
                @"data: {""type"":""message_stop""}",
                "",
            });

            var answer = await ReadStream(sse);

            Assert.AreEqual("{\"overview\": \"ok\"}", answer.Text);
            Assert.AreEqual("end_turn", answer.StopReason);
            Assert.AreEqual("claude-sonnet-5-5", answer.Model);
            Assert.AreEqual(1230, answer.InputTokens);
            Assert.AreEqual(345, answer.OutputTokens);
        }

        [TestMethod]
        public async Task Stream_ErrorEventAndCutOffStreamFail()
        {
            var overloaded = "event: error\n" + @"data: {""type"":""error"",""error"":{""type"":""overloaded_error"",""message"":""Overloaded""}}" + "\n\n";
            var ex = await Assert.ThrowsExactlyAsync<ClaudeApiException>(() => ReadStream(overloaded));
            Assert.IsTrue(ex.Retryable);
            StringAssert.Contains(ex.Message, "Overloaded");

            var cutOff = @"data: {""type"":""message_start"",""message"":{""usage"":{""input_tokens"":5}}}" + "\n\n";
            ex = await Assert.ThrowsExactlyAsync<ClaudeApiException>(() => ReadStream(cutOff));
            Assert.IsTrue(ex.Retryable);
        }

        [TestMethod]
        public async Task Stream_StopsAtMessageStop()
        {
            var sse = string.Join("\n", new[]
            {
                @"data: {""type"":""content_block_start"",""index"":0,""content_block"":{""type"":""text"",""text"":""{}""}}",
                "",
                @"data: {""type"":""message_stop""}",
                "",
                "data: {this is never read",
                "",
            });

            var answer = await ReadStream(sse);

            Assert.AreEqual("{}", answer.Text);
        }

        [TestMethod]
        public void RetryDelay_NeverCutsTheApisWaitShort()
        {
            var limited = new ClaudeApiException("429", 429, retryable: true, retryAfter: TimeSpan.FromSeconds(180));
            Assert.IsNull(ClaudeApiClient.RetryDelay(limited, 1), "a wait past a minute ends the tries");

            var shortWait = new ClaudeApiException("429", 429, retryable: true, retryAfter: TimeSpan.FromSeconds(20));
            Assert.AreEqual(TimeSpan.FromSeconds(20), ClaudeApiClient.RetryDelay(shortWait, 1));

            var overloaded = new ClaudeApiException("529", 529, retryable: true);
            Assert.AreEqual(TimeSpan.FromSeconds(2), ClaudeApiClient.RetryDelay(overloaded, 1));
            Assert.IsNull(ClaudeApiClient.RetryDelay(overloaded, 3), "three tries at most");
            Assert.IsNull(ClaudeApiClient.RetryDelay(new ClaudeApiException("401", 401), 1));
        }

        // --- the API key in the startup log ---

        [TestMethod]
        public void ConfigLog_RedactsSecretsWhereverTheyAre()
        {
            var text = string.Join("\n", new[]
            {
                @"  ""Anthropic"": { ""ApiKey"": ""sk-ant-one"" },",
                @"    ""ApiKey"": ""sk-ant-two"" // the key",
                @"    ""JwtSecret"": ""0123456789abcdef"",",
                @"    ""Password"": ""pa\""ss"", ""Username"": ""root"",",   // "pa\"ss": an escaped quote inside the value
                @"    ""PasswordMinLength"": 8,",
                @"    ""DiscordToken"": """",",
            });

            var redacted = ACE.Common.ConfigManager.RedactSecrets(text);

            Assert.IsFalse(redacted.Contains("sk-ant-one"));
            Assert.IsFalse(redacted.Contains("sk-ant-two"));
            Assert.IsFalse(redacted.Contains("0123456789abcdef"));
            Assert.IsFalse(redacted.Contains(@"pa\""ss"));
            StringAssert.Contains(redacted, @"""Password"": ""******"", ""Username"": ""root"",", "the whole value, and the field after it kept");
            StringAssert.Contains(redacted, @"""ApiKey"": ""******"" },");
            StringAssert.Contains(redacted, @"""ApiKey"": ""******"" // the key");
            StringAssert.Contains(redacted, @"""PasswordMinLength"": 8");
            StringAssert.Contains(redacted, @"""DiscordToken"": """"");
        }

        // --- who can see it ---

        [TestMethod]
        public void Page_IsForAdminsOnly()
        {
            var page = PortalAccessManager.PageDefinitions.First(p => p.Key == PortalPages.PlayerReports);
            Assert.AreEqual((int)ACE.Entity.Enum.AccessLevel.Admin, page.DefaultMinLevel);
            Assert.AreEqual("/player-reports", page.Route);
        }

        [TestMethod]
        public void Page_StaysAdminOnlyWhateverIsStored()
        {
            // a lower level stored for the page (an old row, or the database edited by hand) is raised to Admin
            Assert.AreEqual((int)ACE.Entity.Enum.AccessLevel.Admin, PortalAccessManager.ApplyFloor(PortalPages.PlayerReports, 0));
            Assert.AreEqual((int)ACE.Entity.Enum.AccessLevel.Admin,
                PortalAccessManager.ApplyFloor(PortalPages.PlayerReports, (int)ACE.Entity.Enum.AccessLevel.Developer));

            // and Portal Security can't store one
            Assert.IsFalse(PortalAccessManager.UpdateLevels(
                new Dictionary<string, int> { [PortalPages.PlayerReports] = (int)ACE.Entity.Enum.AccessLevel.Developer }, out var error));
            StringAssert.Contains(error, "can't be opened below");
        }
    }
}
