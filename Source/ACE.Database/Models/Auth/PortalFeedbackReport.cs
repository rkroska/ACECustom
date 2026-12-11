using System;

namespace ACE.Database.Models.Auth;

/// <summary>A bug report or idea a player sent through the web portal.</summary>
public partial class PortalFeedbackReport
{
    public int Id { get; set; }

    public uint AccountId { get; set; }

    public string AccountName { get; set; }

    public string Type { get; set; } = "";

    public string Title { get; set; } = "";

    public string Description { get; set; } = "";

    public string CharacterName { get; set; }

    public string Page { get; set; }

    public string Status { get; set; } = "";

    public string Reply { get; set; }

    public string UpdatedBy { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>The staff reply is new to the sender.</summary>
    public bool ReplyUnread { get; set; }
}
