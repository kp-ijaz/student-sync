using StudentSync.Api.Hosting;
using StudentSync.Application.Branding;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Identity;

namespace StudentSync.Api.Endpoints;

public static class BrandingEndpoints
{
    public static void MapBranding(this RouteGroupBuilder api)
    {
        // The brand is on the sign-in page, so reading it needs no sign-in (see BrandingService for what is served).
        var pub = api.MapGroup("/public/brand").WithTags("Branding").AllowAnonymous().RequireRateLimiting("site");
        pub.MapGet("/", (Guid? tenant, BrandingService s, CancellationToken ct) => s.PublicAsync(tenant, ct));
        pub.MapGet("/images/{fileId:guid}", async (Guid fileId, HttpContext http, BrandingService s, CancellationToken ct) =>
        {
            var (content, type) = await s.PublicImageAsync(fileId, ct);
            // A picture never changes under its id; a new upload gets a new id.
            http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(content, type);
        });

        var b = api.MapGroup("/institution/branding").WithTags("Branding").RequirePermission(Permissions.InstitutionSettingsManage);
        b.MapGet("/", (BrandingService s, CancellationToken ct) => s.EditorAsync(ct));
        b.MapPut("/", async (SaveBrandRequest r, BrandingService s, CancellationToken ct) => { await s.SaveAsync(r, ct); return Results.NoContent(); });
        b.MapPost("/images", async (IFormFile? file, BrandingService s, CancellationToken ct) =>
        {
            if (file is null) throw RequestValidationException.For("file", "Choose a picture.");
            await using var stream = file.OpenReadStream();
            return await s.UploadImageAsync(stream, file.FileName, file.ContentType, file.Length, ct);
        }).DisableAntiforgery();
    }
}
