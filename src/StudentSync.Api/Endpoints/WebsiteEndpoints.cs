using StudentSync.Application.Common;
using StudentSync.Application.Website;
using StudentSync.Contracts;
using StudentSync.Domain.Identity;
using StudentSync.Api.Hosting;

namespace StudentSync.Api.Endpoints;

public static class WebsiteEndpoints
{
    public static void MapWebsite(this RouteGroupBuilder api)
    {
        // The published website: no sign-in, read only (see WebsiteService for what is and is not shown).
        var pub = api.MapGroup("/public/site").WithTags("Website").AllowAnonymous().RequireRateLimiting("site");
        api.MapGet("/public/sites", (WebsiteService s, CancellationToken ct) => s.PublishedCodesAsync(ct))
            .WithTags("Website").AllowAnonymous().RequireRateLimiting("site");
        pub.MapGet("/{code}", (string code, WebsiteService s, CancellationToken ct) => s.PublicAsync(code, ct));
        pub.MapGet("/{code}/posts/{slug}", (string code, string slug, SitePostService s, CancellationToken ct) => s.PublicAsync(code, slug, ct));
        pub.MapGet("/{code}/images/{fileId:guid}", async (string code, Guid fileId, HttpContext http, WebsiteService s, CancellationToken ct) =>
        {
            var (content, type) = await s.PublicImageAsync(code, fileId, ct);
            // Short, so a picture or teacher taken off the website disappears from caches soon.
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.File(content, type);
        }).RequireRateLimiting("site-images");

        var w = api.MapGroup("/institution/website").WithTags("Website").RequirePermission(Permissions.InstitutionSettingsManage);
        w.MapGet("/", (WebsiteService s, CancellationToken ct) => s.EditorAsync(ct));
        w.MapPut("/", async (SaveSiteRequest r, WebsiteService s, CancellationToken ct) => { await s.SaveAsync(r, ct); return Results.NoContent(); });
        w.MapGet("/preview", (WebsiteService s, CancellationToken ct) => s.PreviewAsync(ct));
        w.MapPost("/images", async (IFormFile? file, WebsiteService s, CancellationToken ct) =>
        {
            if (file is null) throw RequestValidationException.For("file", "Choose a picture.");
            await using var stream = file.OpenReadStream();
            return await s.UploadImageAsync(stream, file.FileName, file.ContentType, file.Length, ct);
        }).DisableAntiforgery();

        // The blog: drafts until published, admin only like the rest of the website.
        w.MapGet("/posts", (SitePostService s, CancellationToken ct) => s.ListAsync(ct));
        w.MapGet("/posts/{id:guid}", (Guid id, SitePostService s, CancellationToken ct) => s.GetAsync(id, ct));
        w.MapPost("/posts", (SaveSitePostRequest r, SitePostService s, CancellationToken ct) => s.CreateAsync(r, ct));
        w.MapPut("/posts/{id:guid}", (Guid id, SaveSitePostRequest r, SitePostService s, CancellationToken ct) => s.UpdateAsync(id, r, ct));
        w.MapDelete("/posts/{id:guid}", async (Guid id, SitePostService s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); });
        w.MapPost("/posts/publish", (PublishDraftsRequest r, SitePostService s, CancellationToken ct) => s.PublishDraftsAsync(r, ct));
        w.MapPost("/posts/starters", async (SitePostService s, CancellationToken ct) => new StarterPostsResult(await s.AddStarterDraftsAsync(ct)));
    }
}
