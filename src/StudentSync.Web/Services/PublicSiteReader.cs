using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>
/// Reads a published website for the public pages and the sitemap. An answer is kept for a short while, so a burst of
/// visitors costs the API one call; publishing and unpublishing therefore take up to <see cref="Keep"/> to show.
/// "There is no such website or article" is kept too: asking again and again for addresses that do not exist must not
/// cost the API a call each time (it would use up the allowance the real website needs).
/// </summary>
public sealed class PublicSiteReader(IHttpClientFactory clients, IMemoryCache cache)
{
    // Keep the legacy institution record unchanged while using the public brand on the website.
    public static string DisplayName(string name) =>
        name.Trim() is "Student Sync" or "StudentSync" ? BrandDefaults.Name : name;

    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(30);

    /// <summary>The site, or null with <c>Failed</c> false when there is none, true when it could not be read just now.</summary>
    public async Task<(PublicSiteDto? Site, bool Failed)> ReadAsync(string code, CancellationToken ct = default)
    {
        var key = "public-site:" + code.Trim().ToLowerInvariant();
        if (cache.TryGetValue(key, out PublicSiteDto? kept)) return (kept, false);
        // A code no published website has: answered from the short list of those that exist, without asking the API
        // (made-up addresses, each one new, would otherwise cost a request each).
        if (await PublishedCodesAsync(ct) is { } codes && !codes.Contains(code.Trim(), StringComparer.OrdinalIgnoreCase)) return (null, false);
        try
        {
            using var response = await clients.CreateClient("api-anon").GetAsync($"api/v1/public/site/{Uri.EscapeDataString(code)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) { cache.Set<PublicSiteDto?>(key, null, Keep); return (null, false); }
            if (!response.IsSuccessStatusCode) return (null, true);
            var site = await response.Content.ReadFromJsonAsync<PublicSiteDto>(ApiClient.Json, ct);
            if (site is not null)
            {
                site = site with { InstituteName = DisplayName(site.InstituteName) };
                cache.Set(key, site, Keep);
            }
            return (site, site is null);
        }
        // TaskCanceledException is how HttpClient reports a timeout.
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return (null, true); }
    }

    /// <summary>One published blog post, kept as briefly as the site; null with <c>Failed</c> false when there is none.</summary>
    public async Task<(SitePostDto? Post, bool Failed)> PostAsync(string code, string slug, CancellationToken ct = default)
    {
        var key = $"public-post:{code.Trim().ToLowerInvariant()}:{slug.Trim().ToLowerInvariant()}";
        if (cache.TryGetValue(key, out SitePostDto? kept)) return (kept, false);
        // An article of a website that does not exist: answered from what is already known about the website.
        var (site, siteFailed) = await ReadAsync(code, ct);
        if (site is null && !siteFailed) return (null, false);
        // The website already lists its published articles: an address that is not among them is not asked for.
        if (site is not null && !site.Posts.Any(p => string.Equals(p.Slug, slug.Trim(), StringComparison.OrdinalIgnoreCase))) return (null, false);
        try
        {
            using var response = await clients.CreateClient("api-anon").GetAsync($"api/v1/public/site/{Uri.EscapeDataString(code)}/posts/{Uri.EscapeDataString(slug)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) { cache.Set<SitePostDto?>(key, null, Keep); return (null, false); }
            if (!response.IsSuccessStatusCode) return (null, true);
            var post = await response.Content.ReadFromJsonAsync<SitePostDto>(ApiClient.Json, ct);
            if (post is not null) cache.Set(key, post, Keep);
            return (post, post is null);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return (null, true); }
    }

    /// <summary>Codes of published websites; null when they could not be read.</summary>
    public async Task<IReadOnlyList<string>?> PublishedCodesAsync(CancellationToken ct)
    {
        if (cache.TryGetValue("public-sites", out List<string>? kept) && kept is not null) return kept;
        try
        {
            var codes = await clients.CreateClient("api-anon").GetFromJsonAsync<List<string>>("api/v1/public/sites", ct);
            if (codes is not null) cache.Set("public-sites", codes, TimeSpan.FromSeconds(60));
            return codes;
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return null; }
    }
}
