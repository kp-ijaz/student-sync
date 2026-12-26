using StudentSync.Contracts;
using StudentSync.Domain.Website;

namespace StudentSync.Web.Services;

/// <summary>A topic of the blog with its page address and the posts that carry it, newest first.</summary>
public record BlogTopic(string Name, string Slug, IReadOnlyList<SitePostSummaryDto> Posts);

/// <summary>The blog's topics, worked out from the published posts: nothing is stored for them.</summary>
public static class BlogTopics
{
    public const int PageSize = 12;

    public static string Slug(string topic) => SitePost.SlugFrom(topic);

    /// <summary>Every topic that can have a page (its name has letters or digits), most used first.</summary>
    public static IReadOnlyList<BlogTopic> Of(IReadOnlyList<SitePostSummaryDto> posts) =>
        posts.SelectMany(p => p.Topics.Select(t => (Topic: t, Post: p)))
            .Where(x => Slug(x.Topic).Length > 0)
            .GroupBy(x => Slug(x.Topic))
            .Select(g => new BlogTopic(g.First().Topic, g.Key, g.Select(x => x.Post).Distinct().ToList()))
            .OrderByDescending(t => t.Posts.Count).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static BlogTopic? Find(IReadOnlyList<SitePostSummaryDto> posts, string? slug) =>
        slug is null ? null : Of(posts).FirstOrDefault(t => t.Slug == slug.ToLowerInvariant());

    public static int Pages(int posts) => Math.Max(1, (int)Math.Ceiling(posts / (double)PageSize));

    /// <summary>Other posts to read after this one: those sharing the most topics first, then the newest.</summary>
    public static IReadOnlyList<SitePostSummaryDto> Related(IReadOnlyList<SitePostSummaryDto> posts, string slug, IReadOnlyList<string> topics, int count = 3)
    {
        var mine = topics.Select(Slug).Where(s => s.Length > 0).ToHashSet();
        return posts.Where(p => p.Slug != slug)
            .OrderByDescending(p => p.Topics.Select(Slug).Count(mine.Contains)).ThenByDescending(p => p.PublishedAtUtc)
            .Take(count).ToList();
    }
}
