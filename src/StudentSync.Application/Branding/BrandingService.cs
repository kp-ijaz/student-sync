using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Contracts;
using StudentSync.Domain.Branding;
using StudentSync.Domain.Content;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Tenancy;

namespace StudentSync.Application.Branding;

/// <summary>
/// The brand of the app (owner request 2026-12-22): name, words, logos, colours and fonts, changed by the admin without
/// a code change. The brand is public by nature (it is on the sign-in page), so anyone may read it; only an admin with
/// the settings permission may change it, and only a picture that is part of a brand right now is served.
/// </summary>
public sealed class BrandingService(IAppDbContext db, ICurrentUser user, AccessPolicy access, AuditService audit, FileService files,
    IFileStorage storage, IClock clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------- Admin ----------

    public async Task<BrandEditorDto> EditorAsync(CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var row = await db.BrandProfiles.FirstOrDefaultAsync(ct);
        return new(row is null ? BrandDefaults.Content : Read(row), row is null ? null : RowVersions.Encode(row.RowVersion));
    }

    public async Task SaveAsync(SaveBrandRequest r, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var content = await CleanAsync(r.Content ?? throw RequestValidationException.For("content", "Content is required."), ct);
        var row = await db.BrandProfiles.FirstOrDefaultAsync(ct);
        var before = row is null ? BrandDefaults.Content : Read(row);
        if (row is null) db.BrandProfiles.Add(row = new BrandProfile());
        // A form opened before the first save carries no version; it must not overwrite what was saved since.
        else if (string.IsNullOrEmpty(r.RowVersion)) throw new ConflictException("The brand was changed by someone else. Reload and try again.", "concurrency_conflict");
        else RowVersions.Apply(db, row, r.RowVersion);
        row.ContentJson = JsonSerializer.Serialize(content, Json);

        // Pictures that are no longer part of the brand are retired, so their old links stop working.
        var kept = ImageIds(content).ToHashSet();
        var dropped = ImageIds(before).Where(id => !kept.Contains(id)).ToList();
        foreach (var file in await db.Files.Where(f => dropped.Contains(f.Id) && f.Purpose == FilePurpose.BrandImage && f.DeletedAtUtc == null).ToListAsync(ct))
            file.DeletedAtUtc = clock.UtcNow;

        audit.Record("branding.updated", "BrandProfile", row.Id, before.Name == content.Name ? content.Name : $"{before.Name} → {content.Name}");
        await db.SaveChangesAsync(ct);
    }

    public async Task<BrandImageDto> UploadImageAsync(Stream content, string fileName, string contentType, long length, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var file = await files.UploadAsync(content, fileName, contentType, length, FilePurpose.BrandImage, ct);
        return new(file.Id);
    }

    // ---------- Everyone ----------

    /// <summary>The brand of the given institute, or of the institute this installation belongs to when none (or an
    /// unknown one) is given: the sign-in page has to show a brand before anyone has said who they are.</summary>
    public async Task<BrandDto> PublicAsync(Guid? tenantId, CancellationToken ct)
    {
        var id = await TenantAsync(tenantId, ct);
        var row = id is null ? null : await db.BrandProfiles.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == id, ct);
        return row is null ? BrandDto.Default : new(Read(row), RowVersions.Encode(row.RowVersion));
    }

    /// <summary>A picture that is part of some institute's brand right now; any other file id is "not found".</summary>
    public async Task<(Stream Content, string ContentType)> PublicImageAsync(Guid fileId, CancellationToken ct)
    {
        var file = await db.Files.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == fileId && f.Purpose == FilePurpose.BrandImage && f.DeletedAtUtc == null, ct);
        var row = file is null ? null : await db.BrandProfiles.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == file.TenantId, ct);
        if (file is null || row is null || !ImageIds(Read(row)).Contains(fileId)) throw new NotFoundException("Image");
        return (await storage.OpenReadAsync(file.StorageKey, ct), file.ContentType);
    }

    /// <summary>The brand name for messages sent on an institute's behalf (emails, texts, calendar files).</summary>
    public async Task<string> NameAsync(Guid? tenantId, CancellationToken ct) => (await PublicAsync(tenantId, ct)).Content.Name;

    // The institute this installation belongs to: there is one (owner decision 2026-11-01). A demo institute beside it
    // never decides the brand of the sign-in page.
    private async Task<Guid?> TenantAsync(Guid? asked, CancellationToken ct)
    {
        if (asked is { } id && await db.Tenants.AnyAsync(x => x.Id == id && x.Status == TenantStatus.Active, ct)) return id;
        return await db.Tenants.Where(x => x.Status == TenantStatus.Active)
            .OrderBy(x => x.IsDemo).ThenBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
    }

    private static BrandContentDto Read(BrandProfile row) => JsonSerializer.Deserialize<BrandContentDto>(row.ContentJson, Json) ?? BrandDefaults.Content;

    private static IEnumerable<Guid> ImageIds(BrandContentDto c) =>
        new[] { c.LogoLightId, c.LogoDarkId, c.SymbolLightId, c.SymbolDarkId, c.AppIconId }.OfType<Guid>();

    private async Task<BrandContentDto> CleanAsync(BrandContentDto c, CancellationToken ct)
    {
        var colors = c.Colors ?? throw RequestValidationException.For("colors", "Colours are required.");
        var cleaned = new BrandColorsDto(Colour(colors.Dark, "dark"), Colour(colors.Ink, "ink"), Colour(colors.Main, "main"),
            Colour(colors.Bright, "bright"), Colour(colors.Soft, "soft"), Colour(colors.OnDark, "onDark"));
        // The surfaces and pairs that carry running text. Everything else is adjusted to stay readable when the theme is written.
        if (BrandPalette.Contrast(cleaned.Dark, "#FFFFFF") < 7)
            throw RequestValidationException.For("dark", "This background is too light: white words on it would be hard to read. Choose a darker one.");
        if (BrandPalette.Contrast(cleaned.Ink, "#FFFFFF") < 7)
            throw RequestValidationException.For("ink", "This text colour is too light to read on white. Choose a darker one.");
        if (BrandPalette.Contrast(cleaned.OnDark, cleaned.Dark) < 4.5)
            throw RequestValidationException.For("onDark", "This text colour is hard to read on the dark background. Choose a lighter text or a darker background.");

        var ids = ImageIds(c).Distinct().ToList();
        if (ids.Count > 0)
        {
            var found = await db.Files.CountAsync(f => ids.Contains(f.Id) && f.Purpose == FilePurpose.BrandImage && f.DeletedAtUtc == null, ct);
            if (found != ids.Count) throw RequestValidationException.For("images", "One of the pictures could not be found. Upload it again.");
        }

        var iconSize = c.AppIconId is { } icon ? await IconSizeAsync(icon, ct) : (int?)null;
        var name = Text.Required(c.Name, "name", 40);
        return new BrandContentDto
        {
            Name = name,
            ShortName = Text.Optional(c.ShortName, "shortName", 12) ?? (name.Length <= 12 ? name : name[..12]),
            Tagline = Text.Optional(c.Tagline, "tagline", 80),
            ServiceLine = Text.Optional(c.ServiceLine, "serviceLine", 60),
            Colors = cleaned,
            HeadingFont = Font(c.HeadingFont, "headingFont"),
            BodyFont = Font(c.BodyFont, "bodyFont"),
            LogoLightId = c.LogoLightId,
            LogoDarkId = c.LogoDarkId,
            SymbolLightId = c.SymbolLightId,
            SymbolDarkId = c.SymbolDarkId,
            AppIconId = c.AppIconId,
            AppIconSize = iconSize,
        };
    }

    public const int MinIconSize = 512;

    // Phones refuse a home-screen icon whose stated size is wrong, so the size is read from the picture itself:
    // a PNG starts with an 8-byte signature and the IHDR chunk, which holds width and height at bytes 16 to 23.
    private async Task<int> IconSizeAsync(Guid fileId, CancellationToken ct)
    {
        var file = await db.Files.FirstAsync(f => f.Id == fileId, ct);
        var head = new byte[24];
        await using (var stream = await storage.OpenReadAsync(file.StorageKey, ct))
        {
            if (file.ContentType != "image/png" || await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct) < head.Length)
                throw RequestValidationException.For("appIcon", "The app icon must be a PNG picture.");
        }
        var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20));
        if (width != height) throw RequestValidationException.For("appIcon", $"The app icon must be square. This picture is {width} × {height}.");
        if (width < MinIconSize) throw RequestValidationException.For("appIcon", $"The app icon must be at least {MinIconSize} × {MinIconSize}. This picture is {width} × {height}.");
        return width;
    }

    private static string Colour(string? value, string field) =>
        BrandPalette.IsHex(value?.Trim()) ? value!.Trim().ToUpperInvariant() : throw RequestValidationException.For(field, "Choose a colour (for example #009EA0).");

    private static string Font(string? value, string field) =>
        BrandDefaults.Fonts.FirstOrDefault(f => string.Equals(f, value?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw RequestValidationException.For(field, "Choose a font from the list.");
}
