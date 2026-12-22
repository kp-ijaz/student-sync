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
        content = content with { Privacy = "What we collect and why.", EstablishedYear = 2020 };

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

    [Theory]
    [InlineData("Class 11", "class-11")]
    [InlineData("  Computer Science (CS) ", "computer-science-cs")]
    [InlineData("Maths & Physics", "maths-physics")]
    public void Addresses_are_made_from_names(string name, string expected) => Assert.Equal(expected, WebsiteService.Slug(name));
}
