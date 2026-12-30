using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using StudentSync.Application.Website;
using StudentSync.Contracts;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The public website (owner request 2026-11-27): nothing is public until published; only chosen, active teachers and
/// pictures on the site are visible without signing in; no contact details or student identities; admins only edit.
/// </summary>
public sealed class WebsiteTests(ApiFixture api)
{
    // A 1×1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static async Task<SiteImageDto> UploadAsync(Client client)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(content, "file", "hero.png");
        var response = await client.Http.PostAsync("/api/v1/institution/website/images", form);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SiteImageDto>(ApiFixture.Json))!;
    }

    [Fact]
    public async Task The_website_is_private_until_published_and_shows_only_what_was_chosen()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var anon = api.Anonymous();
        var editor = await admin.Get<SiteEditorDto>("institution/website");
        var url = $"/api/v1/public/site/{editor.Code}";
        var shownImage = await UploadAsync(admin);
        var unusedImage = await UploadAsync(admin);
        var teacher = editor.Teachers.First(t => t.SubjectCount > 0);
        var content = editor.Content with { Headline = "Learn with us", HeroImageId = shownImage.Id, TeacherIds = [teacher.Id], ShowStudentCount = true };
        content = content with { Privacy = "What we collect and why.", EstablishedYear = 2020, Fees = "  From 400 an hour, paid as hour packages " };

        // Saved but not published: invisible from outside, but the admin can preview it.
        await admin.Put("institution/website", new SaveSiteRequest(false, content, editor.RowVersion));
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{shownImage.Id}")).StatusCode);
        Assert.Equal("Learn with us", (await admin.Get<PublicSiteDto>("institution/website/preview")).Content.Headline);

        var saved = await admin.Get<SiteEditorDto>("institution/website");
        await admin.Put("institution/website", new SaveSiteRequest(true, content, saved.RowVersion));

        var response = await anon.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        var site = (await response.Content.ReadFromJsonAsync<PublicSiteDto>(ApiFixture.Json))!;
        Assert.Equal(teacher.Name, Assert.Single(site.Teachers).Name);
        Assert.NotEmpty(site.Offerings);
        Assert.Contains(site.Stats, s => s.Label.Contains("students"));
        // The fee line is shown as written, and a count of one ("1 teacher") is not a headline figure.
        Assert.Equal("From 400 an hour, paid as hour packages", site.Content.Fees);
        Assert.DoesNotContain(site.Stats, s => s.Value is "0" or "1");
        // No ids of teachers, no addresses, nobody else's name.
        Assert.DoesNotContain(teacher.Id.ToString(), json);
        Assert.DoesNotContain("@horizon.example.test", json);
        Assert.DoesNotContain("Aisha", json);
        foreach (var other in editor.Teachers.Where(t => t.Id != teacher.Id)) Assert.DoesNotContain(other.Name, json);

        Assert.Equal(WebsiteService.Slug(teacher.Name), site.Teachers[0].Slug);
        Assert.Contains(site.Offerings, o => o.Chapters.Count > 0);
        Assert.Contains(editor.Code, await anon.GetFromJsonAsync<List<string>>("/api/v1/public/sites") ?? []);

        var image = await anon.GetAsync($"{url}/images/{shownImage.Id}");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{unusedImage.Id}")).StatusCode);

        // Unpublishing takes it, and its pictures, off the internet again.
        saved = await admin.Get<SiteEditorDto>("institution/website");
        await admin.Put("institution/website", new SaveSiteRequest(false, content, saved.RowVersion));
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{shownImage.Id}")).StatusCode);
        Assert.DoesNotContain(editor.Code, await anon.GetFromJsonAsync<List<string>>("/api/v1/public/sites") ?? []);

        // With the chapter list switched off, no chapters leave the system.
        saved = await admin.Get<SiteEditorDto>("institution/website");
        await admin.Put("institution/website", new SaveSiteRequest(false, content with { ShowSyllabus = false }, saved.RowVersion));
        Assert.All((await admin.Get<PublicSiteDto>("institution/website/preview")).Offerings, o => Assert.Empty(o.Chapters));
    }

    [Fact]
    public async Task Only_the_admin_edits_the_website_and_bad_input_is_refused()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        foreach (var account in new[] { Accounts.Amira, Accounts.Aisha })
        {
            var other = await api.LoginAsync(account);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetRaw("institution/website")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.PutRaw("institution/website", new SaveSiteRequest(true, new SiteContentDto(), null))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetRaw("institution/website/preview")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync("/api/v1/institution/website")).StatusCode);

        var editor = await admin.Get<SiteEditorDto>("institution/website");
        async Task Refused(SiteContentDto content) =>
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutRaw("institution/website", new SaveSiteRequest(false, content, editor.RowVersion))).StatusCode);
        await Refused(new SiteContentDto { EstablishedYear = 1800 });
        await Refused(new SiteContentDto { SearchTitle = new string('x', 71) });
        await Refused(new SiteContentDto { Phone = "javascript:alert(1)" });
        await Refused(new SiteContentDto { Email = "not-an-email" });
        await Refused(new SiteContentDto { HeroImageId = Guid.NewGuid() });
        await Refused(new SiteContentDto { Faqs = [new SiteItemDto("Question without an answer", "")] });

        // Another institute's teacher cannot be put on this website: the choice is dropped.
        var outsider = await api.LoginAsync(Accounts.OtherAdmin);
        var theirs = await outsider.Get<SiteEditorDto>("institution/website");
        Assert.NotEqual(editor.Code, theirs.Code);
        Assert.DoesNotContain(theirs.Teachers, t => editor.Teachers.Any(mine => mine.Id == t.Id));
        await outsider.Put("institution/website", new SaveSiteRequest(false, new SiteContentDto { TeacherIds = [editor.Teachers[0].Id] }, theirs.RowVersion));
        Assert.Empty((await outsider.Get<SiteEditorDto>("institution/website")).Content.TeacherIds);
    }

    private static SaveSitePostRequest NewPost(string title, bool published = false, string? slug = null, Guid? cover = null, string? rowVersion = null) =>
        new(title, slug, "A short summary of the post for search results.", "## Heading\n\nSome **useful** words.\n\n- one\n- two", "maths, class 10", cover, published, rowVersion);

    [Fact]
    public async Task Blog_posts_are_drafts_until_published_and_follow_the_website()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var anon = api.Anonymous();
        var editor = await admin.Get<SiteEditorDto>("institution/website");
        var url = $"/api/v1/public/site/{editor.Code}";
        await admin.Put("institution/website", new SaveSiteRequest(true, editor.Content, editor.RowVersion));
        var tag = Guid.NewGuid().ToString("N")[..8];

        // A draft: on the admin's list, nowhere else. Its picture is not served either.
        var cover = await UploadAsync(admin);
        var draft = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"How to revise maths {tag}!", cover: cover.Id));
        Assert.Equal($"how-to-revise-maths-{tag}", draft.Slug);
        Assert.False(draft.Published);
        Assert.Null(draft.PublishedAtUtc);
        Assert.Contains(await admin.Get<List<SitePostListItemDto>>("institution/website/posts"), p => p.Id == draft.Id && !p.Published);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/posts/{draft.Slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{cover.Id}")).StatusCode);
        Assert.DoesNotContain((await anon.GetFromJsonAsync<PublicSiteDto>(url, ApiFixture.Json))!.Posts, p => p.Slug == draft.Slug);

        // Published: listed on the site, readable, picture served, no ids in what leaves.
        var live = await admin.Put<SitePostEditDto>($"institution/website/posts/{draft.Id}", NewPost(draft.Title, published: true, cover: cover.Id, rowVersion: draft.RowVersion));
        Assert.NotNull(live.PublishedAtUtc);
        var listed = Assert.Single((await anon.GetFromJsonAsync<PublicSiteDto>(url, ApiFixture.Json))!.Posts, p => p.Slug == draft.Slug);
        Assert.Equal(["maths", "class 10"], listed.Topics);
        Assert.EndsWith($"/images/{cover.Id}", listed.CoverUrl);
        var response = await anon.GetAsync($"{url}/posts/{draft.Slug.ToUpperInvariant()}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(draft.Id.ToString(), await response.Content.ReadAsStringAsync());
        Assert.Contains("**useful**", (await response.Content.ReadFromJsonAsync<SitePostDto>(ApiFixture.Json))!.Body);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"{url}/images/{cover.Id}")).StatusCode);

        // Editing keeps the first publishing date; a stale copy is refused.
        var edited = await admin.Put<SitePostEditDto>($"institution/website/posts/{draft.Id}", NewPost("A new title " + tag, published: true, cover: cover.Id, rowVersion: live.RowVersion));
        Assert.Equal(live.PublishedAtUtc, edited.PublishedAtUtc);
        Assert.Equal(draft.Slug, edited.Slug);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutRaw($"institution/website/posts/{draft.Id}", NewPost("Late", rowVersion: live.RowVersion))).StatusCode);

        // The same title again gets its own address; a typed address that is taken is refused.
        var twin = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"How to revise maths {tag}"));
        Assert.Equal($"{draft.Slug}-2", twin.Slug);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts", NewPost("Other", slug: draft.Slug))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts", NewPost(""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts", NewPost("Bad picture", cover: Guid.NewGuid()))).StatusCode);

        // Another institute neither sees nor changes it, and its own address space is separate.
        var outsider = await api.LoginAsync(Accounts.OtherAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetRaw($"institution/website/posts/{draft.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.DeleteRaw($"institution/website/posts/{draft.Id}")).StatusCode);
        Assert.DoesNotContain(await outsider.Get<List<SitePostListItemDto>>("institution/website/posts"), p => p.Id == draft.Id);
        var theirs = await outsider.Get<SiteEditorDto>("institution/website");
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/api/v1/public/site/{theirs.Code}/posts/{draft.Slug}")).StatusCode);

        // Unpublishing the website hides its posts and their pictures; publishing it again brings them back.
        var saved = await admin.Get<SiteEditorDto>("institution/website");
        await admin.Put("institution/website", new SaveSiteRequest(false, saved.Content, saved.RowVersion));
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/posts/{draft.Slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{cover.Id}")).StatusCode);
        saved = await admin.Get<SiteEditorDto>("institution/website");
        await admin.Put("institution/website", new SaveSiteRequest(true, saved.Content, saved.RowVersion));
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"{url}/posts/{draft.Slug}")).StatusCode);

        // A date still to come: the post waits, unseen, until then. With the date moved back it is out at once.
        var laterCover = await UploadAsync(admin);
        var later = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Scheduled {tag}", published: true, cover: laterCover.Id) with { PublishOn = DateTime.UtcNow.AddDays(30) });
        Assert.True(later.Scheduled);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{laterCover.Id}")).StatusCode);
        Assert.Contains(await admin.Get<List<SitePostListItemDto>>("institution/website/posts"), p => p.Id == later.Id && p.Scheduled);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/posts/{later.Slug}")).StatusCode);
        Assert.DoesNotContain((await anon.GetFromJsonAsync<PublicSiteDto>(url, ApiFixture.Json))!.Posts, p => p.Slug == later.Slug);
        var backdated = await admin.Put<SitePostEditDto>($"institution/website/posts/{later.Id}", NewPost(later.Title, published: true, cover: laterCover.Id, rowVersion: later.RowVersion) with { PublishOn = new DateTime(2025, 3, 1, 9, 0, 0) });
        Assert.False(backdated.Scheduled);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"{url}/images/{laterCover.Id}")).StatusCode);
        // A picture belongs to one place: another post, or the website itself, cannot take this post's picture.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts", NewPost($"Borrowed {tag}", cover: laterCover.Id))).StatusCode);
        var site = await admin.Get<SiteEditorDto>("institution/website");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutRaw("institution/website", new SaveSiteRequest(true, site.Content with { AboutImageId = laterCover.Id }, site.RowVersion))).StatusCode);

        // Two long titles that start alike still get addresses that fit.
        var longTitle = $"{tag} " + string.Join(' ', Enumerable.Repeat("revision", 10));
        var long1 = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost(longTitle + " one"));
        var long2 = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost(longTitle + " two"));
        Assert.NotEqual(long1.Slug, long2.Slug);
        Assert.All(new[] { long1, long2 }, p => Assert.InRange(p.Slug.Length, 1, 90));
        await admin.DeleteRaw($"institution/website/posts/{long1.Id}");
        await admin.DeleteRaw($"institution/website/posts/{long2.Id}");
        Assert.Equal(new DateTime(2025, 3, 1, 9, 0, 0), backdated.PublishOn);
        Assert.Equal(2025, (await anon.GetFromJsonAsync<SitePostDto>($"{url}/posts/{later.Slug}", ApiFixture.Json))!.PublishedAtUtc.Year);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutRaw($"institution/website/posts/{later.Id}", NewPost(later.Title, rowVersion: backdated.RowVersion) with { PublishOn = DateTime.UtcNow.AddYears(5) })).StatusCode);
        await admin.DeleteRaw($"institution/website/posts/{later.Id}");

        // Deleting removes the page and retires the picture.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"institution/website/posts/{draft.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/posts/{draft.Slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{url}/images/{cover.Id}")).StatusCode);
        await admin.DeleteRaw($"institution/website/posts/{twin.Id}");
    }

    [Fact]
    public async Task Drafts_are_published_together_or_a_few_days_apart()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var one = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Paced one {tag}"));
        var two = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Paced two {tag}"));
        var three = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Paced three {tag}"));
        var four = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Paced four {tag}"));

        // A draft with a date of its own: one first published last month and taken down, one set to come out in 40 days.
        var old = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Paced old {tag}") with { PublishOn = DateTime.UtcNow.AddDays(-30) });
        var dated = await admin.Post<SitePostEditDto>("institution/website/posts", NewPost($"Paced dated {tag}") with { PublishOn = DateTime.UtcNow.AddDays(40) });
        var all = new[] { one, two, three, four, old, dated };

        // The admin's alone; another institute's admin reaches none of these posts (to them, they are not drafts).
        foreach (var account in new[] { Accounts.Amira, Accounts.Aisha })
            Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(account)).PostRaw("institution/website/posts/publish", new PublishDraftsRequest([one.Id]))).StatusCode);
        var outsider = await api.LoginAsync(Accounts.OtherAdmin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await outsider.PostRaw("institution/website/posts/publish", new PublishDraftsRequest([one.Id, two.Id]))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts/publish", new PublishDraftsRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts/publish", new PublishDraftsRequest([one.Id], 31))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts/publish", new PublishDraftsRequest([one.Id], -1))).StatusCode);
        // More than two years ahead is refused, as it is for a single post.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("institution/website/posts/publish", new PublishDraftsRequest(Enumerable.Range(0, 30).Select(_ => Guid.NewGuid()).ToList(), 30))).StatusCode);
        // One id that is not a draft (here: not a post at all) and nothing is published: the dates shown would be wrong.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostRaw("institution/website/posts/publish", new PublishDraftsRequest([one.Id, Guid.NewGuid()], 7))).StatusCode);
        Assert.DoesNotContain(await admin.Get<List<SitePostListItemDto>>("institution/website/posts"), p => p.Published && all.Any(a => a.Id == p.Id));

        // In the order given: the first now, each next one a week after the one before. A repeated id counts once.
        // The two with their own dates keep them and take no place in the sequence.
        var before = DateTime.UtcNow;
        var paced = await admin.Post<PublishDraftsResult>("institution/website/posts/publish", new PublishDraftsRequest([three.Id, old.Id, one.Id, three.Id, dated.Id, two.Id], 7));
        Assert.Equal((5, 3), (paced.Published, paced.Scheduled));
        var list = await admin.Get<List<SitePostListItemDto>>("institution/website/posts");
        SitePostListItemDto Row(Guid id) => list.Single(p => p.Id == id);
        Assert.True(Row(three.Id) is { Published: true, Scheduled: false });
        Assert.InRange(Row(three.Id).PublishedAtUtc!.Value, before.AddMinutes(-1), DateTime.UtcNow);
        Assert.True(Row(one.Id) is { Published: true, Scheduled: true });
        Assert.InRange(Row(one.Id).PublishedAtUtc!.Value, before.AddDays(7).AddMinutes(-1), DateTime.UtcNow.AddDays(7));
        Assert.InRange(Row(two.Id).PublishedAtUtc!.Value, before.AddDays(14).AddMinutes(-1), DateTime.UtcNow.AddDays(14));
        Assert.True(Row(old.Id) is { Published: true, Scheduled: false });
        Assert.Equal(old.PublishedAtUtc, Row(old.Id).PublishedAtUtc);
        Assert.True(Row(dated.Id).Scheduled);
        Assert.Equal(dated.PublishedAtUtc, Row(dated.Id).PublishedAtUtc);
        Assert.False(Row(four.Id).Published);
        Assert.Null(Row(four.Id).StarterOrder);

        // Visitors get the ones that are out; the scheduled ones wait.
        var saved = await admin.Get<SiteEditorDto>("institution/website");
        if (!saved.Published) await admin.Put("institution/website", new SaveSiteRequest(true, saved.Content, saved.RowVersion));
        var anon = api.Anonymous();
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/v1/public/site/{saved.Code}/posts/{three.Slug}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/v1/public/site/{saved.Code}/posts/{old.Slug}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/api/v1/public/site/{saved.Code}/posts/{one.Slug}", TestContext.Current.CancellationToken)).StatusCode);

        // A post that is already out cannot be published again, so its date cannot be moved this way.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostRaw("institution/website/posts/publish", new PublishDraftsRequest([one.Id, four.Id]))).StatusCode);
        var last = await admin.Post<PublishDraftsResult>("institution/website/posts/publish", new PublishDraftsRequest([four.Id]));
        Assert.Equal((1, 0), (last.Published, last.Scheduled));

        foreach (var p in all) await admin.DeleteRaw($"institution/website/posts/{p.Id}");
    }

    [Fact]
    public async Task Only_the_admin_writes_the_blog_and_starter_articles_arrive_as_drafts()
    {
        foreach (var account in new[] { Accounts.Amira, Accounts.Aisha })
        {
            var other = await api.LoginAsync(account);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetRaw("institution/website/posts")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.PostRaw("institution/website/posts", NewPost("Mine", published: true))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.PostRaw("institution/website/posts/starters", null)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().PostAsJsonAsync("/api/v1/institution/website/posts", NewPost("Anyone"), ApiFixture.Json)).StatusCode);

        var admin = await api.LoginAsync(Accounts.Admin);
        var code = (await admin.Get<SiteEditorDto>("institution/website")).Code;
        var first = await admin.Post<StarterPostsResult>("institution/website/posts/starters", null);
        var posts = await admin.Get<List<SitePostListItemDto>>("institution/website/posts");
        var starters = StarterPosts.For(code);
        // The test removes them at the end, so every run adds them all; nothing is published by it, and asking again adds nothing.
        Assert.Equal(starters.Count, first.Added);
        Assert.All(starters, s => Assert.Contains(posts, p => p.Slug == s.Slug && !p.Published && p.Words >= 300));
        Assert.Equal(0, (await admin.Post<StarterPostsResult>("institution/website/posts/starters", null)).Added);
        foreach (var p in posts.Where(p => starters.Any(s => s.Slug == p.Slug))) await admin.DeleteRaw($"institution/website/posts/{p.Id}");
    }

    [Theory]
    [InlineData("Class 11", "class-11")]
    [InlineData("  Computer Science (CS) ", "computer-science-cs")]
    [InlineData("Maths & Physics", "maths-physics")]
    public void Addresses_are_made_from_names(string name, string expected) => Assert.Equal(expected, WebsiteService.Slug(name));
}
