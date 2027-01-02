using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Caching.Memory;
using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>
/// The brand as the pages use it: the admin's words, colours and fonts, and an address for every logo. A logo the admin
/// has not uploaded falls back to the built-in artwork, but only while the name is still the built-in one: the built-in
/// pictures spell that name, so under another name the pages show the name as text instead.
/// </summary>
public sealed record BrandView(BrandContentDto Content, string Version)
{
    public static readonly BrandView Default = new(BrandDefaults.Content, "0");

    public string Name => Content.Name;
    public string ShortName => Content.ShortName;
    public string? Tagline => Content.Tagline;
    public string? ServiceLine => Content.ServiceLine;
    public BrandColorsDto Colors => Content.Colors;
    private bool BuiltInArtwork => Content.Name == BrandDefaults.Name;

    /// <summary>Wide logo (symbol and name) for a dark or a light background; null when there is none to show.</summary>
    public string? Logo(bool onDark) => Image(onDark ? Content.LogoDarkId : Content.LogoLightId, onDark ? "logo-dark.png" : "logo-light.png");

    /// <summary>The symbol alone for a dark or a light background; null when there is none to show.</summary>
    public string? Symbol(bool onDark) => Image(onDark ? Content.SymbolDarkId : Content.SymbolLightId, onDark ? "symbol-dark.png" : "symbol-light.png");

    /// <summary>The square home-screen picture. There must always be one, so the built-in icon is the last resort.</summary>
    public string AppIcon(string builtIn) => Content.AppIconId is { } id ? ImageUrl(id) : $"/icons/{builtIn}";
    public bool HasOwnAppIcon => Content.AppIconId is not null;

    /// <summary>One sentence for search results and the home-screen prompt.</summary>
    public string Description => string.Join(" · ", new[] { Content.ServiceLine, Content.Tagline }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } text
        ? $"{Name} — {text}" : Name;

    public static string ImageUrl(Guid id) => $"/brand/image/{id:N}";

    private string? Image(Guid? id, string builtIn) => id is { } own ? ImageUrl(own) : BuiltInArtwork ? $"/images/brand/{builtIn}" : null;
}

/// <summary>
/// Reads the brand from the API and keeps it, so pages do not ask on every render. A change made by the admin shows at
/// once in this web app (<see cref="Forget"/>) and within <see cref="Fresh"/> anywhere else. When the API cannot be
/// reached the last known brand is used, or the built-in one.
/// </summary>
public sealed class BrandReader(IHttpClientFactory clients, IMemoryCache cache, ILogger<BrandReader> logger)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<Guid, (BrandView View, DateTime ReadUtc)> _kept = new();

    public static Guid? TenantOf(ClaimsPrincipal? user) => Guid.TryParse(user?.FindFirstValue("tenant"), out var id) ? id : null;

    public ValueTask<BrandView> GetAsync(ClaimsPrincipal? user, CancellationToken ct = default) => GetAsync(TenantOf(user), ct);

    /// <summary>The brand of an institute; with no institute, the brand of the sign-in page.</summary>
    public async ValueTask<BrandView> GetAsync(Guid? tenantId, CancellationToken ct = default)
    {
        var key = tenantId ?? Guid.Empty;
        var known = _kept.TryGetValue(key, out var kept);
        if (known && DateTime.UtcNow - kept.ReadUtc < Fresh) return kept.View;
        var view = known ? kept.View : BrandView.Default;
        try
        {
            var dto = await clients.CreateClient("api-anon").GetFromJsonAsync<BrandDto>(
                tenantId is { } id ? $"api/v1/public/brand?tenant={id}" : "api/v1/public/brand", ApiClient.Json, ct);
            if (dto?.Content is not null) view = new BrandView(dto.Content with { Colors = dto.Content.Colors ?? BrandDefaults.Colors }, dto.Version);
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning("The brand could not be read ({Reason}); showing the last known one", e.GetType().Name);
        }
        // Also remembered after a failure, so an API that is down is asked once a minute, not on every page.
        _kept[key] = (view, DateTime.UtcNow);
        return view;
    }

    /// <summary>Called when the admin saves the brand, so the next page shows it.</summary>
    public void Forget() => _kept.Clear();

    private const int UnknownImagesPerMinute = 300;
    private long _askWindow; private int _asked;
    private bool MayAskForUnknownImage()
    {
        var minute = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
        if (Interlocked.Exchange(ref _askWindow, minute) != minute) Interlocked.Exchange(ref _asked, 0);
        return Interlocked.Increment(ref _asked) <= UnknownImagesPerMinute;
    }

    /// <summary>The bytes of a brand picture, or null when it is not part of a brand. Pictures never change under their id.</summary>
    public async Task<(byte[] Bytes, string ContentType)?> ImageAsync(Guid id, CancellationToken ct)
    {
        var key = "brand-image:" + id.ToString("N");
        if (cache.TryGetValue(key, out (byte[], string)? kept)) return kept;
        // Real pictures are few and stay in memory for hours. Ids nobody has seen are asked of the API only so many
        // times a minute, all visitors together, so made-up ids cannot use up the website's shared allowance there.
        if (!MayAskForUnknownImage()) return null;
        try
        {
            using var response = await clients.CreateClient("api-anon").GetAsync($"api/v1/public/brand/images/{id}", ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                cache.Set<(byte[], string)?>(key, null, TimeSpan.FromMinutes(1));
                return null;
            }
            if (!response.IsSuccessStatusCode) return null;
            (byte[], string)? image = (await response.Content.ReadAsByteArrayAsync(ct), response.Content.Headers.ContentType?.MediaType ?? "image/png");
            cache.Set(key, image, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(6) });
            return image;
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return null; }
    }
}

/// <summary>The brand for whoever is using this page: their institute's when signed in, otherwise the sign-in brand.</summary>
public sealed class BrandState(BrandReader reader, AuthenticationStateProvider auth)
{
    public async ValueTask<BrandView> GetAsync() => await reader.GetAsync((await auth.GetAuthenticationStateAsync()).User);
}

/// <summary>Base for the small components that show the brand (logo, symbol, loading mark, page title).</summary>
public abstract class BrandAware : ComponentBase
{
    [Inject] private BrandState State { get; set; } = default!;
    protected BrandView Brand { get; private set; } = BrandView.Default;

    protected override async Task OnInitializedAsync() => Brand = await State.GetAsync();
}

/// <summary>
/// Turns the six brand colours and two fonts into the app's design tokens (DESIGN.md §1). Each token is adjusted so that
/// text on it stays readable (WCAG AA) whatever colours the admin picks.
/// </summary>
public static class BrandTheme
{
    private const string White = "#FFFFFF";

    /// <summary>The <c>:root</c> block that overrides the defaults in app.css.</summary>
    public static string Css(BrandContentDto brand) => ":root{" + Declarations(brand) + "}";

    /// <summary>The token declarations alone, for a <c>style</c> attribute (the preview under Admin ▸ Branding).</summary>
    public static string Declarations(BrandContentDto brand)
    {
        var c = Safe(brand.Colors);
        var main = BrandPalette.Readable(c.Main, White);
        var onBright = Best(c.Bright, c.Ink, c.Dark, White);
        var onSoft = Best(c.Soft, c.Ink, c.Dark, White);
        var accent = BrandPalette.Mix(c.Bright, c.Ink, 0.35);
        // The far end of the gradient must still carry the light text that sits on it.
        var gradEnd = BrandPalette.Readable(BrandPalette.Mix(c.Ink, c.Main, 0.32), c.OnDark);
        var (r, g, b) = BrandPalette.Rgb(c.Ink);
        var tint = BrandPalette.Mix(c.Ink, c.Main, 0.5);

        var sb = new StringBuilder();
        void Set(string name, string value) => sb.Append("--").Append(name).Append(':').Append(value).Append(';');
        Set("ss-dark", c.Dark);
        Set("ss-on-dark", c.OnDark);
        Set("ss-ink", c.Ink);
        Set("ss-ink-rgb", $"{r} {g} {b}");
        Set("ss-main", main);
        Set("ss-main-700", BrandPalette.Mix(main, "#000000", 0.18));
        Set("ss-main-deep", BrandPalette.Mix(c.Dark, main, 0.4));
        Set("ss-main-50", BrandPalette.Mix(c.Main, White, 0.9));
        Set("ss-main-100", BrandPalette.Mix(c.Main, White, 0.8));
        Set("ss-bright", c.Bright);
        Set("ss-on-bright", onBright);
        Set("ss-soft", c.Soft);
        Set("ss-on-soft", onSoft);
        Set("ss-soft-50", BrandPalette.Mix(c.Soft, White, 0.62));
        Set("ss-accent-deep", BrandPalette.Readable(accent, White));
        Set("ss-accent-text", BrandPalette.Readable(accent, White, 7));
        Set("ss-bg", BrandPalette.Mix(tint, White, 0.955));
        Set("ss-fill", BrandPalette.Mix(tint, White, 0.93));
        Set("ss-border", BrandPalette.Mix(tint, White, 0.86));
        Set("grad-brand", $"linear-gradient(135deg,{c.Dark} 0%,{BrandPalette.Mix(c.Dark, gradEnd, 0.55)} 55%,{gradEnd} 100%)");
        Set("font-head", $"\"{Font(brand.HeadingFont, BrandDefaults.HeadingFont)}\",system-ui,sans-serif");
        Set("font-body", $"\"{Font(brand.BodyFont, BrandDefaults.BodyFont)}\",system-ui,-apple-system,\"Segoe UI\",sans-serif");
        return sb.ToString();
    }

    /// <summary>Google Fonts request for the two brand fonts: body weights 400 to 700, heading weights up to 800.</summary>
    public static string FontsQuery(BrandContentDto brand)
    {
        var head = Font(brand.HeadingFont, BrandDefaults.HeadingFont);
        var body = Font(brand.BodyFont, BrandDefaults.BodyFont);
        static string Family(string name, string weights) => $"family={name.Replace(' ', '+')}:wght@{weights}";
        return head == body ? Family(head, "400;500;600;700;800") : Family(body, "400;500;600;700") + "&" + Family(head, "600;700;800");
    }

    /// <summary>The colours as given when they are valid, otherwise the built-in ones: the values go into a style sheet.</summary>
    public static BrandColorsDto Safe(BrandColorsDto? c)
    {
        var d = BrandDefaults.Colors;
        static string Pick(string? value, string fallback) => BrandPalette.IsHex(value) ? value!.ToUpperInvariant() : fallback;
        return c is null ? d : new(Pick(c.Dark, d.Dark), Pick(c.Ink, d.Ink), Pick(c.Main, d.Main), Pick(c.Bright, d.Bright), Pick(c.Soft, d.Soft), Pick(c.OnDark, d.OnDark));
    }

    private static string Font(string? name, string fallback) => BrandDefaults.Fonts.FirstOrDefault(f => f == name) ?? fallback;

    // The first candidate that is readable as text on the background, else black or white, whichever is clearer.
    private static string Best(string background, params string[] candidates) =>
        candidates.FirstOrDefault(x => BrandPalette.Contrast(x, background) >= 4.5)
            ?? (BrandPalette.Contrast("#000000", background) >= BrandPalette.Contrast(White, background) ? "#000000" : White);
}
