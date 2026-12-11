using System;
using System.Collections.Generic;

namespace ACE.Server.Managers
{
    /// <summary>A Player Reports request that can't be done, said in plain words for the portal page.</summary>
    public sealed class PlayerReportsException : Exception
    {
        /// <summary>A report is already being made (the page answers 409).</summary>
        public bool Busy { get; }

        public PlayerReportsException(string message, bool busy = false) : base(message)
        {
            Busy = busy;
        }
    }

    /// <summary>One report: the action items from one stretch of Discord messages, most critical first. Stored whole as JSON.</summary>
    public sealed class PlayerReportDto
    {
        public long Id { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime WindowStartUtc { get; set; }
        public DateTime WindowEndUtc { get; set; }
        /// <summary>"daily" (made on its own) or "manual" (Run now on the page).</summary>
        public string Trigger { get; set; }
        /// <summary>The portal account that pressed Run now (null for the daily report).</summary>
        public string RequestedBy { get; set; }
        public string Model { get; set; }
        /// <summary>Claude's two or three sentences on the day.</summary>
        public string Overview { get; set; }
        public List<PlayerReportChannelDto> Channels { get; set; } = new();
        public int MessagesRead { get; set; }
        public int MessagesSent { get; set; }
        /// <summary>Messages read but not sent to Claude, to stay under player_reports_max_chars.</summary>
        public int MessagesLeftOut { get; set; }
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public double Seconds { get; set; }
        /// <summary>Ranked: Rank 1 is the most important.</summary>
        public List<PlayerReportItemDto> Items { get; set; } = new();
        /// <summary>Things the admins should know about how the report was made (a channel the bot can't read, and so on).</summary>
        public List<string> Notes { get; set; } = new();
    }

    public sealed class PlayerReportChannelDto
    {
        public string Id { get; set; }
        /// <summary>"#general".</summary>
        public string Name { get; set; }
        /// <summary>Open threads (or forum posts) in it that had messages in the window.</summary>
        public int Threads { get; set; }
        public int MessagesRead { get; set; }
        public int MessagesSent { get; set; }
    }

    /// <summary>One action item.</summary>
    public sealed class PlayerReportItemDto
    {
        public int Rank { get; set; }
        /// <summary>critical, high, medium or low (PlayerReportBuilder.Severities).</summary>
        public string Severity { get; set; }
        /// <summary>crash, server, exploit, bug, content, balance, website, discord, suggestion or other.</summary>
        public string Category { get; set; }
        public string Title { get; set; }
        /// <summary>What players report.</summary>
        public string Summary { get; set; }
        /// <summary>What the devs should do next.</summary>
        public string Action { get; set; }
        /// <summary>A staff member already answered about it in these messages.</summary>
        public bool StaffAware { get; set; }
        /// <summary>Different people (not staff) among the messages that report it.</summary>
        public int Reporters { get; set; }
        /// <summary>Messages that report or confirm it.</summary>
        public int Mentions { get; set; }
        /// <summary>Those messages, oldest first (at most PlayerReportBuilder.MaxEvidence).</summary>
        public List<PlayerReportEvidenceDto> Evidence { get; set; } = new();
    }

    /// <summary>A message an action item is based on, with its link in Discord.</summary>
    public sealed class PlayerReportEvidenceDto
    {
        public int Ref { get; set; }
        public string Author { get; set; }
        /// <summary>"#general", or "#feedback > thread name".</summary>
        public string Place { get; set; }
        public DateTime TimeUtc { get; set; }
        public string Text { get; set; }
        public string Url { get; set; }
        /// <summary>In-game chat the bot mirrors to Discord.</summary>
        public bool InGame { get; set; }
        public bool Staff { get; set; }
        public bool HasAttachment { get; set; }
    }

    /// <summary>A report in the page's list.</summary>
    public sealed class PlayerReportListItemDto
    {
        public long Id { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime WindowStartUtc { get; set; }
        public DateTime WindowEndUtc { get; set; }
        public string Trigger { get; set; }
        public string RequestedBy { get; set; }
        public int ItemCount { get; set; }
        public int CriticalCount { get; set; }
        public int HighCount { get; set; }
    }

    public sealed class PlayerReportSettingsDto
    {
        /// <summary>Make the report on its own once a day.</summary>
        public bool Enabled { get; set; }
        /// <summary>Channel ids (as text) or names, in order.</summary>
        public List<string> Channels { get; set; } = new();
        public int HourUtc { get; set; }
        public int WindowHours { get; set; }
        public string Model { get; set; }
        public int MaxChars { get; set; }
    }

    /// <summary>A Discord channel the report can read (text, announcement or forum).</summary>
    public sealed class PlayerReportChannelOptionDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public bool Forum { get; set; }
        /// <summary>The bot has View Channel and Read Message History there.</summary>
        public bool CanRead { get; set; }
        public bool Selected { get; set; }
    }

    /// <summary>How one report that ended went.</summary>
    public sealed class PlayerReportRunDto
    {
        /// <summary>Its number (StartedRun, RunsFinished).</summary>
        public long Run { get; set; }
        public bool Ok { get; set; }
        /// <summary>The report it saved (null when it failed).</summary>
        public long? ReportId { get; set; }
        /// <summary>Why it failed (null when it worked).</summary>
        public string Error { get; set; }
        public DateTime FinishedUtc { get; set; }
    }

    public sealed class PlayerReportsStatusDto
    {
        public PlayerReportSettingsDto Settings { get; set; }
        public bool ApiKeySet { get; set; }
        /// <summary>"Config.js" or "the ANTHROPIC_API_KEY environment variable" (never the key).</summary>
        public string ApiKeySource { get; set; }
        public bool Connected { get; set; }
        public string GuildName { get; set; }
        public List<PlayerReportChannelOptionDto> Channels { get; set; } = new();
        /// <summary>Entries in player_reports_channels that match no channel.</summary>
        public List<string> MissingChannels { get; set; } = new();
        public bool Running { get; set; }
        public string RunningStep { get; set; }
        public DateTime? RunningSinceUtc { get; set; }
        /// <summary>"the daily report" or the account that pressed Run now.</summary>
        public string RunningFor { get; set; }
        /// <summary>Changes each time the server starts. Report numbers start again at 1 then, so a number means a report only
        /// together with this.</summary>
        public string ServerInstance { get; set; }
        /// <summary>Reports started since the server started; each one's number is the count when it started.</summary>
        public long RunsStarted { get; set; }
        /// <summary>The number of the last report that ended (made or failed).</summary>
        public long RunsFinished { get; set; }
        /// <summary>Run now's answer only: the number of the report it started. It has ended once RunsFinished reaches it.</summary>
        public long? StartedRun { get; set; }
        /// <summary>How the last few reports that ended went, oldest first, each by its number.</summary>
        public List<PlayerReportRunDto> RecentRuns { get; set; } = new();
        /// <summary>When the daily report can next run, by the scheduler's rules (null when it is off). In the past = due now.</summary>
        public DateTime? NextRunUtc { get; set; }
        public DateTime? LastDailyUtc { get; set; }
        /// <summary>Tries at today's daily report so far (three at most).</summary>
        public int DailyTriesToday { get; set; }
        public string LastError { get; set; }
        public DateTime? LastErrorUtc { get; set; }
        /// <summary>Save settings' answer only: the settings are in use, but writing them to the database isn't confirmed yet.</summary>
        public bool SettingsSavePending { get; set; }
        public List<string> Problems { get; set; } = new();
        public List<string> SuggestedModels { get; set; } = new();
        public int KeepDays { get; set; }
        public int MinChars { get; set; }
        public int MaxChars { get; set; }
        public int MaxWindowHours { get; set; }
    }
}
