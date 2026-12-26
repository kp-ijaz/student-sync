using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>
/// Reads a published website for the public pages and the sitemap. A good answer is kept for a short while, so a burst of
/// visitors costs the API one call; unpublishing therefore takes up to <see cref="Keep"/> to show.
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
        try
        {
            using var response = await clients.CreateClient("api-anon").GetAsync($"api/v1/public/site/{Uri.EscapeDataString(code)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return (null, false);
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
        try
        {
            using var response = await clients.CreateClient("api-anon").GetAsync($"api/v1/public/site/{Uri.EscapeDataString(code)}/posts/{Uri.EscapeDataString(slug)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return (null, false);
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
        try
        {
            return await clients.CreateClient("api-anon").GetFromJsonAsync<List<string>>("api/v1/public/sites", ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { return null; }
    }
}
