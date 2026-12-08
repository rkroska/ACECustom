using System;

namespace ACE.Database.Models.Auth;

/// <summary>
/// One tool on the web portal's Player Tools page that an admin added or changed (one row per tool). A tool the admin
/// added keeps its whole setup here, and its HTML page when it has one; a built-in or mod tool keeps only the admin's
/// changes to it.
/// </summary>
public partial class PortalPlayerTool
{
    public string ToolId { get; set; } = "";

    public int Revision { get; set; }

    public string SettingsJson { get; set; } = "";

    public string FileName { get; set; }

    public string Html { get; set; }

    public int HtmlSize { get; set; }

    public string UpdatedBy { get; set; }

    public DateTime UpdatedAt { get; set; }
}
