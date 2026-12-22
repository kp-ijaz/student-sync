using StudentSync.Domain.Common;

namespace StudentSync.Domain.Branding;

/// <summary>
/// The institute's own brand (owner request 2026-12-22): name, words, colours, fonts and which uploaded pictures are
/// its logos. One row per institute; no row means the built-in brand.
/// </summary>
public class BrandProfile : TenantEntity
{
    public string ContentJson { get; set; } = "{}";
}
