using System;

namespace ACE.Database.Models.Auth;

/// <summary>The web portal's saved layout of mod menu pages (one row).</summary>
public partial class PortalModMenuLayout
{
    public byte Id { get; set; }

    public int Revision { get; set; }

    public string LayoutJson { get; set; } = "";

    public string UpdatedBy { get; set; }

    public DateTime UpdatedAt { get; set; }
}
