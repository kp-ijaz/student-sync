using StudentSync.Domain.Common;

namespace StudentSync.Domain.Website;

/// <summary>
/// The institute's public website (owner request 2026-11-27). One row per institute. Only the admin's own words,
/// pictures and choices are stored here; teachers, classes, subjects and counts are read live from the working records.
/// </summary>
public class PublicSite : TenantEntity
{
    /// <summary>Whether anyone without a sign-in can see the website. Off until the admin publishes it.</summary>
    public bool IsPublished { get; set; }
    public string ContentJson { get; set; } = "{}";
}
