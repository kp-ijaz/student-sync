using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Distributed;
using Serilog;
using StudentSync.Contracts;
using StudentSync.Domain.Marketing;
using StudentSync.Web.Components;
using StudentSync.Web.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration).Enrich.FromLogContext().WriteTo.Console());

// Phones drop the live connection whenever the screen locks or the browser goes to the background. Keep a dropped
// session for 10 minutes (default 3) so coming back resumes where people were instead of reloading the page.
builder.Services.AddRazorComponents().AddInteractiveServerComponents(o =>
{
    o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(10);
    // Shared by everybody: well above what one address may open in a minute (RateLimits:LiveConnectionsPerMinute),
    // so one visitor cannot push everybody else's paused pages out.
    o.DisconnectedCircuitMaxRetained = 1000;
})
// A blog post can be 20,000 characters, and letters of some scripts take three bytes each: more than the 32 KB a
// single message may carry by default, which would drop the connection when the article box is left.
.AddHubOptions(o => o.MaximumReceiveMessageSize = 128 * 1024);
// Cookie and antiforgery keys; persisted when a path is configured so restarts don't sign everyone out.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("StudentSync.Web");
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath) dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
// The form token's cookie travels over HTTPS only wherever the site is served over HTTPS (it has no such rule by default).
builder.Services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "ss_session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.LoginPath = "/login";
    o.LogoutPath = "/account/logout";
    o.AccessDeniedPath = "/forbidden";
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.SlidingExpiration = true;
    // The cookie is only valid while its server-side token session exists.
    o.Events.OnValidatePrincipal = async ctx =>
    {
        var sid = ctx.Principal?.FindFirstValue("sid");
        var store = ctx.HttpContext.RequestServices.GetRequiredService<SessionStore>();
        if (sid is null || await store.GetAsync(sid) is null)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    };
});
builder.Services.AddAuthorization();

// Signed-in sessions (tokens per session id): on disk when Sessions:StorePath is set, so a restart or redeploy does not
// sign everyone out (one web node); otherwise in memory. Several web nodes need a shared cache (Redis / PostgreSQL).
if (builder.Configuration["Sessions:StorePath"] is { Length: > 0 } sessionPath)
    builder.Services.AddSingleton<IDistributedCache>(new FileDistributedCache(Path.GetFullPath(sessionPath, builder.Environment.ContentRootPath)));
else
    builder.Services.AddDistributedMemoryCache();
// "Keep me signed in": a persistent cookie that slides this long; keep it at or below the API's Jwt:RefreshTokenDays.
var persistentSession = TimeSpan.FromDays(builder.Configuration.GetValue("Sessions:PersistentDays", 30));
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<MarkdownRenderer>();
builder.Services.AddHttpClient<ApiClient>(c => c.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://localhost:5080/"));
builder.Services.AddHttpClient("api-anon", c => c.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://localhost:5080/"));
// Large uploads passed on from the browser: no overall time limit (a video on a slow phone line takes many minutes);
// the upload ends when the browser's request ends.
builder.Services.AddHttpClient("api-upload", c => { c.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://localhost:5080/"); c.Timeout = Timeout.InfiniteTimeSpan; });
builder.Services.AddMemoryCache();
// The public website and enquiry pages, per visitor: far more than a person reading the site needs, and it stops one
// visitor's flood from using up what everybody shares further in (the API's allowance for the website).
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var perMinute = builder.Configuration.GetValue("RateLimits:PublicPagesPerMinute", 300);
    var livePerMinute = builder.Configuration.GetValue("RateLimits:LiveConnectionsPerMinute", 240);
    var liveOpen = builder.Configuration.GetValue("RateLimits:LiveConnectionsOpen", 200);
    // How many live connections one address may hold open at the same time (the per-minute limit below only says
    // how fast they may be opened). A whole office behind one address fits; tens of thousands held open do not.
    var openConnections = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        http.Request.Path.StartsWithSegments("/_blazor") && http.WebSockets.IsWebSocketRequest
            ? RateLimitPartition.GetConcurrencyLimiter("open|" + VisitorKey.Of(http.Connection.RemoteIpAddress),
                _ => new ConcurrencyLimiterOptions { PermitLimit = liveOpen, QueueLimit = 0 })
            : RateLimitPartition.GetNoLimiter(""));
    var perVisitor = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    {
        var path = http.Request.Path;
        var isPublicPage = path.StartsWithSegments("/tuition") || path.StartsWithSegments("/enquire")
                           || path.Equals("/sitemap.xml", StringComparison.OrdinalIgnoreCase) || path.Equals("/llms.txt", StringComparison.OrdinalIgnoreCase);
        var visitor = VisitorKey.Of(http.Connection.RemoteIpAddress);
        if (isPublicPage)
            return RateLimitPartition.GetFixedWindowLimiter(visitor, _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) });
        // Each live page holds a connection and memory on the server, and opening one needs no sign-in (the "not
        // found" page is live). One address may open so many a minute: far above a busy office, far below a flood.
        // The brand's pictures, the app's manifest and the offline page need no sign-in either.
        if (path.StartsWithSegments("/brand") || path.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase) || path.Equals("/offline.html", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("brand|" + visitor, _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute * 2, Window = TimeSpan.FromMinutes(1) });
        // The sign-in form itself (the API counts the tries; this stops one address from posting without end).
        if (path.StartsWithSegments("/account/login") && HttpMethods.IsPost(http.Request.Method))
            return RateLimitPartition.GetFixedWindowLimiter("account|" + visitor, _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) });
        if (path.StartsWithSegments("/_blazor") && (HttpMethods.IsPost(http.Request.Method) || http.WebSockets.IsWebSocketRequest))
            return RateLimitPartition.GetFixedWindowLimiter("live|" + visitor, _ => new FixedWindowRateLimiterOptions { PermitLimit = livePerMinute, Window = TimeSpan.FromMinutes(1) });
        return RateLimitPartition.GetNoLimiter("");
    });
    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(perVisitor, openConnections);
});
// Live pages opened without a sign-in (the sign-in page, "not found") get a smaller allowance of their own. A dropped
// live page is kept for ten minutes and the list of kept pages is one list for everybody (1,000): at this rate one
// address cannot fill it, so people coming back from a locked phone still find their page.
var guestLivePerMinute = builder.Configuration.GetValue("RateLimits:GuestLiveConnectionsPerMinute", 80);
var guestLive = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    RateLimitPartition.GetFixedWindowLimiter(VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = guestLivePerMinute, Window = TimeSpan.FromMinutes(1) }));
builder.Services.AddScoped<PublicSiteReader>();
builder.Services.AddSingleton<BrandReader>();
builder.Services.AddSingleton<PushKeyReader>();
builder.Services.AddScoped<BrandState>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddScoped<ShellState>();
builder.Services.AddScoped<AdmissionTestSession>();
builder.Services.AddScoped<RealtimeService>();
builder.Services.AddHealthChecks();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
// The API's public address (files, pictures and videos are served from there), named in the policy for a local
// copy that runs without https.
var apiOrigin = Uri.TryCreate(app.Configuration["Api:PublicBaseUrl"], UriKind.Absolute, out var apiPublic) ? " " + apiPublic.GetLeftPart(UriPartial.Authority) : "";
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    // Scripts run only from this site and the maths library's CDN (whose files carry integrity hashes in App.razor);
    // the one inline block, the import map, carries this request's nonce. Anything injected into a page does not run.
    var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
    ctx.Items[CspNonce.Key] = nonce;
    // Everything else is named too, so that anything not listed is refused: styles and fonts from this site, the
    // brand's web fonts and the maths library; frames only the video player of a brain question; connections only to
    // this site (and the font and maths hosts, which the page also reads for offline use). Pictures and videos may come from any https address (the API's host, a picture a teacher linked).
    const string maths = "https://cdnjs.cloudflare.com/ajax/libs/KaTeX/0.16.11/";
    var live = (ctx.Request.IsHttps ? "wss://" : "ws://") + ctx.Request.Host;
    h.ContentSecurityPolicy = $"default-src 'self'; script-src 'self' {maths} 'nonce-{nonce}'; "
        + $"style-src 'self' 'unsafe-inline' https://fonts.googleapis.com {maths}; font-src 'self' data: https://fonts.gstatic.com {maths}; "
        + $"img-src 'self' data: blob: https:{apiOrigin}; media-src 'self' blob: https:{apiOrigin}; "
        + $"frame-src 'self' https://www.youtube-nocookie.com{apiOrigin}; connect-src 'self' {live} https://fonts.googleapis.com https://fonts.gstatic.com {maths}; worker-src 'self'; manifest-src 'self'; "
        + "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    await next();
});
app.UseRateLimiter();
// Nothing but an upload is large. The sign-in and enquiry forms are a few hundred bytes and are read before anything
// else looks at them (the form's security token), so their size is limited here, before that.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    if (!HttpMethods.IsGet(ctx.Request.Method) && !path.StartsWithSegments("/upload"))
    {
        long limit = path.StartsWithSegments("/account") || path.StartsWithSegments("/enquire") ? 64_000 : 1_000_000;
        if (ctx.Request.ContentLength > limit) { ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge; return; }
        if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = limit;
    }
    await next();
});
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseSerilogRequestLogging();
app.UseAuthentication();
app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated != true && ctx.Request.Path.StartsWithSegments("/_blazor")
        && (HttpMethods.IsPost(ctx.Request.Method) || ctx.WebSockets.IsWebSocketRequest))
    {
        using var lease = guestLive.AttemptAcquire(ctx);
        if (!lease.IsAcquired)
        {
            // A bare answer: the "not found" page is not drawn for a refused connection.
            if (ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
            ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }
    }
    await next();
});
app.UseAuthorization();
app.UseAntiforgery();
// A form whose security token no longer fits: the page was open for a long time, came back from the phone's memory,
// or the person signed in or out in another tab since. Left alone this ends in "server error" (the 400 is shown as a
// page, which fails again on the same form). Nothing of the form is read or acted on; the person gets a fresh page.
app.Use(async (ctx, next) =>
{
    var signedIn = ctx.User.Identity?.IsAuthenticated == true;
    var path = ctx.Request.Path;
    if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Features.Get<Microsoft.AspNetCore.Antiforgery.IAntiforgeryValidationFeature>() is { IsValid: false })
    {
        var fresh = path.StartsWithSegments("/account/login") ? (signedIn ? "/" : "/login?error=expired")
            : path.StartsWithSegments("/account") ? (signedIn ? "/" : "/login")
            : path.StartsWithSegments("/enquire") && path.Value!.EndsWith("/send", StringComparison.OrdinalIgnoreCase) ? path.Value[..^"/send".Length] + "?error=failed"
            : path + ctx.Request.QueryString; // a form on a page: the page again
        ctx.Response.Redirect(fresh);
        return;
    }
    // Already signed in: the sign-in form would carry a token for nobody and be refused. Home instead.
    if (signedIn && HttpMethods.IsGet(ctx.Request.Method) && path.Equals("/login", StringComparison.OrdinalIgnoreCase) && !ctx.Request.Query.ContainsKey("signedOut"))
    {
        ctx.Response.Redirect("/");
        return;
    }
    await next();
});

app.MapStaticAssets();
app.MapHealthChecks("/health/live");
app.MapBrand();

// ---------- Public website: what search engines may read ----------
app.MapGet("/robots.txt", (HttpContext http) => Results.Text(
    $"User-agent: *\nAllow: /$\nAllow: /llms.txt$\nAllow: /tuition/\nAllow: /enquire/\nAllow: /css/\nAllow: /images/\nDisallow: /\nSitemap: {http.Request.Scheme}://{http.Request.Host}/sitemap.xml\n",
    "text/plain")).AllowAnonymous();

app.MapGet("/sitemap.xml", async (HttpContext http, PublicSiteReader reader, CancellationToken ct) =>
{
    var origin = $"{http.Request.Scheme}://{http.Request.Host}";
    var pages = new List<(string Url, DateTime? Changed)>();
    // A partial list would tell search engines pages had gone, so any failure asks them to come back later.
    if (await reader.PublishedCodesAsync(ct) is not { } codes) return Results.StatusCode(503);
    foreach (var code in codes)
    {
        var (site, failed) = await reader.ReadAsync(code, ct);
        if (failed) return Results.StatusCode(503);
        if (site is null) continue;
        var home = $"{origin}/tuition/{site.Code}";
        pages.Add((home, null));
        pages.AddRange(PublicSitePages.For(site).Select(p => ($"{home}/{p.Slug}", (DateTime?)null)));
        pages.AddRange(site.Offerings.Select(o => ($"{home}/{o.GradeSlug}/{o.SubjectSlug}", (DateTime?)null)));
        pages.AddRange(site.Teachers.Select(t => ($"{home}/teachers/{t.Slug}", (DateTime?)null)));
        if (site.Content.Privacy is not null) pages.Add(($"{home}/privacy", null));
        // The blog, with the day each post last changed so search engines know when to read it again.
        if (site.Posts.Count > 0) pages.Add(($"{home}/blog", site.Posts.Max(p => p.UpdatedAtUtc ?? p.PublishedAtUtc)));
        // A topic gets a listed page once it gathers more than one post; a page with a single post adds nothing.
        pages.AddRange(BlogTopics.Of(site.Posts).Where(t => t.Posts.Count > 1).Select(t => ($"{home}/blog/topic/{t.Slug}", (DateTime?)t.Posts.Max(p => p.UpdatedAtUtc ?? p.PublishedAtUtc))));
        pages.AddRange(site.Posts.Select(p => ($"{home}/blog/{p.Slug}", (DateTime?)(p.UpdatedAtUtc ?? p.PublishedAtUtc))));
    }
    System.Xml.Linq.XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    var xml = new System.Xml.Linq.XElement(ns + "urlset", pages.Select(p => new System.Xml.Linq.XElement(ns + "url", new System.Xml.Linq.XElement(ns + "loc", new Uri(p.Url).AbsoluteUri),
        p.Changed is { } changed ? new System.Xml.Linq.XElement(ns + "lastmod", changed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) : null)));
    return Results.Text(xml.ToString(), "application/xml");
}).AllowAnonymous();

// A plain-text guide to the public website for AI assistants (the llms.txt convention): the same published pages
// and posts as the sitemap, with a line on each. Nothing here that the website does not already show.
app.MapGet("/llms.txt", async (HttpContext http, PublicSiteReader reader, CancellationToken ct) =>
{
    var origin = $"{http.Request.Scheme}://{http.Request.Host}";
    if (await reader.PublishedCodesAsync(ct) is not { } codes) return Results.StatusCode(503);
    // Typed text goes on one line and cannot start a heading or a link of its own.
    static string Line(string? text) => StudentSync.Domain.Website.PostMarkup.GuideLine(text);
    var text = new System.Text.StringBuilder();
    foreach (var code in codes)
    {
        var (site, failed) = await reader.ReadAsync(code, ct);
        if (failed) return Results.StatusCode(503);
        if (site is null) continue;
        var home = $"{origin}/tuition/{site.Code}";
        var c = site.Content;
        text.Append("# ").Append(Line(site.InstituteName)).Append("\n\n");
        if (Line(string.IsNullOrWhiteSpace(c.SearchDescription) ? c.Intro : c.SearchDescription) is { Length: > 0 } about) text.Append("> ").Append(about).Append("\n\n");
        text.Append("One-to-one online tuition for school students. Classes are live, with one teacher and one student.\n\n## Pages\n\n");
        text.Append($"- [Home]({home})\n");
        foreach (var p in PublicSitePages.For(site)) text.Append($"- [{p.Label}]({home}/{p.Slug}): {p.Description}\n");
        if (site.Offerings.Count > 0)
        {
            text.Append("\n## Classes and subjects\n\n");
            foreach (var o in site.Offerings) text.Append($"- [{Line(o.Grade)} {Line(o.Subject)} online tuition]({home}/{o.GradeSlug}/{o.SubjectSlug}){(o.Syllabi.Count > 0 ? ": " + Line(string.Join(", ", o.Syllabi)) : "")}\n");
        }
        if (site.Posts.Count > 0)
        {
            text.Append($"\n## Articles\n\n- [All articles]({home}/blog)\n");
            foreach (var p in site.Posts) text.Append($"- [{Line(p.Title)}]({home}/blog/{p.Slug}): {Line(p.Summary)}\n");
        }
        if (site.EnquiryOpen) text.Append($"\n## Contact\n\n- [Ask for a free demo class]({home}/contact)\n");
        text.Append('\n');
    }
    if (text.Length == 0) return Results.NotFound();
    // Read by crawlers in bursts; a few minutes old is fine (a newly published post shows after that).
    http.Response.Headers.CacheControl = "public, max-age=300";
    return Results.Text(text.ToString(), "text/plain; charset=utf-8");
}).AllowAnonymous();

// The blog as a feed, for readers and for services that announce new posts.
app.MapGet("/tuition/{code}/blog/feed.xml", async (string code, HttpContext http, PublicSiteReader reader, CancellationToken ct) =>
{
    var (site, failed) = await reader.ReadAsync(code, ct);
    if (failed) return Results.StatusCode(503);
    if (site is null || site.Posts.Count == 0) return Results.NotFound();
    var home = $"{http.Request.Scheme}://{http.Request.Host}/tuition/{site.Code}";
    var channel = new System.Xml.Linq.XElement("channel",
        new System.Xml.Linq.XElement("title", $"{site.InstituteName} blog"),
        new System.Xml.Linq.XElement("link", $"{home}/blog"),
        new System.Xml.Linq.XElement("description", $"Study tips, exam preparation and advice for parents from {site.InstituteName}."),
        new System.Xml.Linq.XElement("lastBuildDate", site.Posts.Max(p => p.UpdatedAtUtc ?? p.PublishedAtUtc).ToString("r")),
        site.Posts.Take(30).Select(p => new System.Xml.Linq.XElement("item",
            new System.Xml.Linq.XElement("title", p.Title),
            new System.Xml.Linq.XElement("link", $"{home}/blog/{p.Slug}"),
            new System.Xml.Linq.XElement("guid", new System.Xml.Linq.XAttribute("isPermaLink", "true"), $"{home}/blog/{p.Slug}"),
            new System.Xml.Linq.XElement("pubDate", p.PublishedAtUtc.ToString("r")),
            new System.Xml.Linq.XElement("description", p.Summary),
            p.Topics.Select(t => new System.Xml.Linq.XElement("category", t)))));
    return Results.Text(new System.Xml.Linq.XElement("rss", new System.Xml.Linq.XAttribute("version", "2.0"), channel).ToString(), "application/rss+xml");
}).AllowAnonymous();

// ---------- Public enquiry form (no sign-in): a plain form post, forwarded to the API ----------
app.MapPost("/enquire/{code}/send", async (string code, [FromForm] string? studentName, [FromForm] string? phone, [FromForm] string? guardianName,
    [FromForm] string? gradeLevelId, [FromForm] string? interest, [FromForm] string? website, [FromForm] string? topic,
    [FromForm] string? subject, [FromForm] string? post, [FromForm] string? preferredTime, HttpContext http, IHttpClientFactory factory) =>
{
    var safeCode = Uri.EscapeDataString(code);
    // Configured classes retain their ID. Before the catalogue is set up, keep the requested
    // class alongside the subject and message in the lead's "Asked about" field.
    interest = EnquiryFields.Interest(topic, gradeLevelId, subject, interest, post);
    var fromPost = EnquiryFields.PostSlug(post);
    var from = (topic == "Free demo" ? "&demo=1" : "") + (fromPost is null ? "" : $"&from={fromPost}");
    var request = new PublicEnquiryRequest(studentName ?? "", phone ?? "", guardianName, Guid.TryParse(gradeLevelId, out var g) ? g : null, interest, website, fromPost, MarketingRules.PreferredTime(preferredTime));
    try
    {
        // The API limits the form per visitor: pass the visitor's address on, as sign-in does.
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/v1/public/enquiry/{safeCode}") { Content = JsonContent.Create(request, options: ApiClient.Json) };
        if (http.Connection.RemoteIpAddress is { } visitor) message.Headers.TryAddWithoutValidation("X-Forwarded-For", visitor.ToString());
        using var response = await factory.CreateClient("api-anon").SendAsync(message);
        if (response.IsSuccessStatusCode) return Results.Redirect($"/enquire/{safeCode}?sent=1");
        var error = await ApiClient.ToExceptionAsync(response);
        // Only a short code travels in the address; the page turns it into words.
        var reason = error.Status switch { 400 => error.Errors?.Keys.FirstOrDefault() ?? "invalid", 429 or 422 => "busy", 404 => "closed", _ => "failed" };
        return Results.Redirect($"/enquire/{safeCode}?error={Uri.EscapeDataString(reason)}{from}");
    }
    catch (HttpRequestException) { return Results.Redirect($"/enquire/{safeCode}?error=failed{from}"); }
    catch (TaskCanceledException) { return Results.Redirect($"/enquire/{safeCode}?error=busy{from}"); }
}).AllowAnonymous();

// ---------- Sign-in / sign-out (plain form posts so the session cookie can be set) ----------
app.MapPost("/account/login", async ([FromForm] string email, [FromForm] string password, [FromForm] string? institutionCode, [FromForm] string? returnUrl,
    [FromForm] string? remember, HttpContext http, IHttpClientFactory factory, SessionStore store) =>
{
    var keep = remember == "true";
    var client = factory.CreateClient("api-anon");
    var safeReturn = !string.IsNullOrEmpty(returnUrl) && Uri.IsWellFormedUriString(returnUrl, UriKind.Relative) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") ? returnUrl : "/";
    // After a failed attempt the form is shown again with the email filled in. It travels in a two-minute cookie that
    // only the sign-in page receives, never in the address (addresses end up in browser history and server logs).
    void RememberEmail() => http.Response.Cookies.Append(TriedEmail.Cookie, Uri.EscapeDataString(email.Length > 256 ? "" : email),
        new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/login", MaxAge = TimeSpan.FromMinutes(2), IsEssential = true });
    HttpResponseMessage response;
    try
    {
        // The API limits sign-in attempts per visitor and records the address in the audit log: pass the visitor's on.
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/login") { Content = JsonContent.Create(new LoginRequest(email, password, institutionCode, "web"), options: ApiClient.Json) };
        if (http.Connection.RemoteIpAddress is { } visitor) request.Headers.TryAddWithoutValidation("X-Forwarded-For", visitor.ToString());
        response = await client.SendAsync(request);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) // unreachable, or no answer in time
    {
        RememberEmail();
        return Results.Redirect($"/login?error=unavailable&returnUrl={Uri.EscapeDataString(safeReturn)}{(keep ? "" : "&keep=0")}");
    }
    if (!response.IsSuccessStatusCode)
    {
        var error = await ApiClient.ToExceptionAsync(response);
        RememberEmail();
        return Results.Redirect($"/login?error={Uri.EscapeDataString(error.Code)}&institution={Uri.EscapeDataString(institutionCode ?? "")}&returnUrl={Uri.EscapeDataString(safeReturn)}{(keep ? "" : "&keep=0")}");
    }
    var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(ApiClient.Json))!;
    var sid = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    await store.SaveAsync(sid, new SessionTokens(auth.AccessToken, auth.AccessTokenExpiresAtUtc, auth.RefreshToken, auth.RefreshTokenExpiresAtUtc, auth.User));
    var identity = new ClaimsIdentity([new Claim("sid", sid), new Claim(ClaimTypes.Name, auth.User.FullName), new Claim(ClaimTypes.Role, auth.User.Role.ToString()),
        new Claim(ClaimTypes.NameIdentifier, auth.User.Id.ToString()),
        // Which institute's brand to show (Admin ▸ Branding).
        new Claim("tenant", auth.User.TenantId?.ToString() ?? "")], CookieAuthenticationDefaults.AuthenticationScheme);
    // Kept: a persistent cookie that survives closing the browser or app and slides for persistentSession (the
    // handler keeps the issued-to-expiry span when it renews). Not kept: a browser-session cookie (ExpireTimeSpan).
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
        new AuthenticationProperties { IsPersistent = keep, ExpiresUtc = keep ? DateTimeOffset.UtcNow.Add(persistentSession) : null });
    if (auth.User.MustChangePassword) return Results.Redirect("/change-password");
    return Results.Redirect(safeReturn == "/" ? Navigation.Home(auth.User.Role) : safeReturn);
}).AllowAnonymous();

// ---------- Notifications on this device (Web Push) ----------
// Called by wwwroot/js/app.js and the service worker, which hold the browser's subscription; the signed-in session
// cookie says whose device it is. JSON only: a page on another site cannot send JSON here with the cookie.
var push = app.MapGroup("/account/push").RequireAuthorization();
static async Task<IResult> PushCall(Func<Task<IResult>> call)
{
    try { return await call(); }
    catch (ApiException ex) { return Results.Json(new { message = ex.Describe() }, statusCode: ex.Status); }
    // The API did not answer in time or could not be reached: say so instead of failing as a server error.
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return Results.Json(new { message = "The app is temporarily unreachable. Please try again shortly." }, statusCode: 503); }
}
push.MapPost("/", (PushSubscriptionForm f, HttpContext http, ApiClient api) => PushCall(async () =>
{
    await api.ForSession(http.User).PostAsync("devices", new RegisterDeviceRequest("web", f.Endpoint ?? "", f.P256dh, f.Auth), http.RequestAborted);
    return Results.NoContent();
}));
push.MapPost("/off", (PushSubscriptionForm f, HttpContext http, ApiClient api) => PushCall(async () =>
{
    await api.ForSession(http.User).PostAsync("devices/remove", new UnregisterDeviceRequest(f.Endpoint ?? ""), http.RequestAborted);
    return Results.NoContent();
}));
push.MapPost("/test", (HttpContext http, ApiClient api) => PushCall(async () =>
    Results.Json(await api.ForSession(http.User).PostAsync<PushTestResult>("notifications/push/test", null, http.RequestAborted))));

// The time zone of the device in use (wwwroot/js/app.js). Two things follow it: this session shows every time in it
// (each device keeps its own, so a phone in the UAE and a computer in Kerala on one account both read right), and the
// account takes it, so notifications are worded for where the person was last. Answers whether the page must be shown
// again (only when the zone on screen changed). JSON only, like the push calls above.
app.MapPost("/account/time-zone", (DeviceTimeZoneRequest r, HttpContext http, ApiClient api) => PushCall(async () =>
{
    var session = api.ForSession(http.User);
    var shown = (await session.MeAsync()).TimeZoneId;
    var account = await session.PutAsync<CurrentUserDto>("me/time-zone", r, http.RequestAborted); // refuses what is not a time zone
    await session.UseDeviceZoneAsync(account, account.TimeZoneId);
    return Results.Json(new { reload = shown != account.TimeZoneId });
})).RequireAuthorization();

// ---------- Uploads straight from the browser (videos, class recordings, class materials, attachments) ----------
// The browser sends the file here as an ordinary upload (wwwroot/js/app.js, ss.upload) and this passes the bytes on to
// the API as they arrive, with the session's token: nothing is kept on this server and the file no longer travels over
// the live connection, so a dropped connection does not stop it and the browser can show real progress. The API checks
// who may add to the class, the file and every field. Only the app's own script can call this: the X-Upload header
// cannot be sent by a form or a page of another site.
static Task<IResult> ForwardUpload(string apiPath, HttpContext http, ApiClient api, IHttpClientFactory factory) => PushCall(async () =>
{
    if (http.Request.Headers["X-Upload"] != "1" || http.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
        return Results.Json(new { message = "The upload could not be read. Please try again." }, statusCode: 400);
    var tokens = await api.ForSession(http.User).TokensAsync();
    using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/" + apiPath) { Content = new StreamContent(http.Request.Body) };
    request.Content.Headers.TryAddWithoutValidation("Content-Type", http.Request.ContentType);
    request.Content.Headers.ContentLength = http.Request.ContentLength;
    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);
    try
    {
        using var response = await factory.CreateClient("api-upload").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted);
        if (!response.IsSuccessStatusCode) throw await ApiClient.ToExceptionAsync(response);
        // What the API answered (the new file's id and name, for attachments) goes back to the page.
        var answer = await response.Content.ReadAsStringAsync(http.RequestAborted);
        return answer.Length == 0 ? Results.NoContent() : Results.Content(answer, "application/json");
    }
    catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { return Results.Empty; } // cancelled in the browser
    catch (HttpRequestException) { return Results.Json(new { message = "The upload did not finish. Check your connection and try again." }, statusCode: 502); }
});
app.MapPost("/upload/sessions/{id:guid}/{kind:regex(^(videos|recordings)$)}", (Guid id, string kind, HttpContext http, ApiClient api, IHttpClientFactory factory) =>
    ForwardUpload($"sessions/{id}/{kind}", http, api, factory)).RequireAuthorization().DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(2_000_000_000));
// A material is at most 50 MB (the API's rule); a little more is let through so the API can say so itself.
app.MapPost("/upload/materials", (HttpContext http, ApiClient api, IHttpClientFactory factory) =>
    ForwardUpload("materials/file", http, api, factory)).RequireAuthorization().DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(60_000_000));
// Attachments to doubts and handed-in work (the API's "files": it refuses the kinds that have their own address and
// applies each kind's size and type rules), and a teacher's files on an assignment. At most 25 MB each.
app.MapPost("/upload/files", (HttpContext http, ApiClient api, IHttpClientFactory factory) =>
    ForwardUpload("files", http, api, factory)).RequireAuthorization().DisableAntiforgery();
// Pictures, videos and PDFs for a lesson note: up to 200 MB each (the API's rule; a little more is let through).
app.MapPost("/upload/notes", (HttpContext http, ApiClient api, IHttpClientFactory factory) =>
    ForwardUpload("notes/attachments", http, api, factory)).RequireAuthorization().DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(210_000_000));
app.MapPost("/upload/assignments/{id:guid}/attachments", (Guid id, HttpContext http, ApiClient api, IHttpClientFactory factory) =>
    ForwardUpload($"assignments/{id}/attachments", http, api, factory)).RequireAuthorization().DisableAntiforgery();

// After a password change the browser gets a new session cookie and the old one stops: a copy of the old cookie taken
// earlier (another profile, a shared computer) is signed out like every other sign-in. Nothing else changes.
app.MapGet("/account/fresh", async (HttpContext http, SessionStore store) =>
{
    var ticket = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    if (ticket.Principal?.FindFirstValue("sid") is not { } old || await store.GetAsync(old) is not { } tokens) return Results.Redirect("/login");
    var sid = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    await store.SaveAsync(sid, tokens);
    await store.RemoveAsync(old);
    var identity = new ClaimsIdentity(ticket.Principal.Claims.Where(c => c.Type != "sid").Append(new Claim("sid", sid)), CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
        new AuthenticationProperties { IsPersistent = ticket.Properties?.IsPersistent ?? false, ExpiresUtc = ticket.Properties?.ExpiresUtc });
    return Results.Redirect(Navigation.Home(tokens.User.Role));
}).RequireAuthorization();

app.MapPost("/account/logout", async (HttpContext http, SessionStore store, IHttpClientFactory factory) =>
{
    if (http.User.FindFirstValue("sid") is { } sid)
    {
        if (await store.GetAsync(sid) is { } tokens)
        {
            // The device's push subscription travels with the form, so a signed-out device hears nothing more.
            var device = http.Request.HasFormContentType ? (await http.Request.ReadFormAsync())["pushEndpoint"].ToString() : null;
            try { await factory.CreateClient("api-anon").PostAsJsonAsync("api/v1/auth/logout", new LogoutRequest(tokens.RefreshToken, string.IsNullOrEmpty(device) ? null : device)); }
            catch (HttpRequestException) { /* token expires on its own */ }
        }
        await store.RemoveAsync(sid);
    }
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login?signedOut=1");
});

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

/// <summary>A browser's push subscription as app.js sends it.</summary>
public sealed record PushSubscriptionForm(string? Endpoint, string? P256dh, string? Auth);
