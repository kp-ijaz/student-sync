using System.Net;
using System.Text.Json;
using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>
/// What the browser itself asks for about the brand, outside any page: its pictures, the home-screen manifest and the
/// offline page. All of it follows Admin ▸ Branding, so none of it is a fixed file.
/// </summary>
public static class BrandEndpoints
{
    public static void MapBrand(this WebApplication app)
    {
        // Logos and the app icon, served from this site so the home screen, the browser tab and the pages all use one address.
        app.MapGet("/brand/image/{id:guid}", async (Guid id, BrandReader brands, HttpContext http) =>
        {
            if (await brands.ImageAsync(id, http.RequestAborted) is not { } image) return Results.NotFound();
            // A picture never changes under its id; a new upload gets a new id.
            http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.Bytes(image.Bytes, image.ContentType);
        }).AllowAnonymous();

        app.MapGet("/manifest.webmanifest", async (BrandReader brands, HttpContext http) =>
        {
            var brand = await brands.GetAsync(http.User, http.RequestAborted);
            var colors = BrandTheme.Safe(brand.Colors);
            object[] icons = brand.Content is { AppIconId: { } id, AppIconSize: { } size }
                ? [new { src = BrandView.ImageUrl(id), sizes = $"{size}x{size}", type = "image/png", purpose = "any" }]
                :
                [
                    new { src = "/icons/icon-192.png", sizes = "192x192", type = "image/png", purpose = "any" },
                    new { src = "/icons/icon-512.png", sizes = "512x512", type = "image/png", purpose = "any" },
                    new { src = "/icons/icon-maskable-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" },
                ];
            var manifest = new
            {
                name = brand.Name,
                short_name = brand.ShortName,
                description = brand.Description,
                id = "/",
                start_url = "/",
                scope = "/",
                display = "standalone",
                background_color = colors.Dark,
                theme_color = colors.Dark,
                icons,
            };
            http.Response.Headers.CacheControl = "no-cache";
            return Results.Text(JsonSerializer.Serialize(manifest), "application/manifest+json");
        }).AllowAnonymous();

        // Shown by the service worker when there is no connection. It is fetched once while online and kept, so it
        // carries its own colours and needs nothing else from the network except the style sheet kept beside it.
        app.MapGet("/offline.html", async (BrandReader brands, HttpContext http) =>
        {
            var brand = await brands.GetAsync(http.User, http.RequestAborted);
            var name = WebUtility.HtmlEncode(brand.Name);
            http.Response.Headers.CacheControl = "no-cache";
            return Results.Content(OfflinePage.Replace("{name}", name).Replace("{theme}", BrandTheme.Css(brand.Content)), "text/html; charset=utf-8");
        }).AllowAnonymous();
    }

    private const string OfflinePage = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Offline · {name}</title>
        <link rel="stylesheet" href="/css/app.css">
        <style>{theme}</style>
        </head>
        <body>
        <main class="content" style="max-width:760px">
          <div class="card" style="margin-top:32px">
            <h1>You're offline</h1>
            <p class="muted">{name} needs a connection for live classes, submissions and messages. Notes you saved for offline reading on this device are below.</p>
            <div id="notes"></div>
            <button class="btn btn-primary" onclick="location.reload()">Try again</button>
          </div>
        </main>
        <script>
          (function () {
            const owner = localStorage.getItem("ss-offline-owner");
            const notes = owner ? JSON.parse(localStorage.getItem("ss-offline-" + owner) || "{}") : {};
            const host = document.getElementById("notes");
            const entries = Object.values(notes);
            if (entries.length === 0) { host.innerHTML = '<p class="small muted">No notes saved for offline reading.</p>'; return; }
            for (const n of entries) {
              const art = document.createElement("article");
              art.className = "card tight"; art.style.marginBottom = "12px";
              const h = document.createElement("h2"); h.textContent = n.title; art.appendChild(h);
              const body = document.createElement("div"); body.className = "prose";
              // Content was sanitised on the server when it was saved.
              body.innerHTML = n.html; art.appendChild(body);
              host.appendChild(art);
            }
          })();
        </script>
        </body>
        </html>
        """;
}
