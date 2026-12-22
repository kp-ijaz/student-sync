using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using StudentSync.Contracts;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The brand (owner request 2026-12-22): anyone may read it, since it is on the sign-in page; only an admin changes it,
/// for their own institute only; colours that would make text unreadable are refused; and only a picture that is part
/// of a brand right now is served without sign-in.
/// </summary>
public sealed class BrandingTests(ApiFixture api)
{
    // A PNG header that states the given size (the app-icon check reads only the header).
    private static byte[] Png(int width, int height)
    {
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var ihdr = new byte[25];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, 13);
        "IHDR"u8.CopyTo(ihdr.AsSpan(4));
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(8), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(12), height);
        ihdr[16] = 8;
        ihdr[17] = 6;
        byte[] iend = [0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82];
        return [.. signature, .. ihdr, .. iend];
    }

    private static async Task<Guid> UploadAsync(Client client, byte[] png)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(content, "file", "logo.png");
        var response = await client.Http.PostAsync("/api/v1/institution/branding/images", form);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<BrandImageDto>(ApiFixture.Json))!.Id;
    }

    private static async Task<BrandDto> PublicAsync(HttpClient anon, Guid? tenant) =>
        (await anon.GetFromJsonAsync<BrandDto>("/api/v1/public/brand" + (tenant is { } id ? $"?tenant={id}" : ""), ApiFixture.Json))!;

    private static async Task RestoreAsync(Client admin)
    {
        var editor = await admin.Get<BrandEditorDto>("institution/branding");
        await admin.Put("institution/branding", new SaveBrandRequest(BrandDefaults.Content, editor.RowVersion));
    }

    [Fact]
    public async Task The_admin_changes_the_brand_for_their_own_institute_and_everyone_can_read_it()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var other = await api.LoginAsync(Accounts.OtherAdmin);
        var anon = api.Anonymous();
        var mine = admin.Auth.User.TenantId;

        var editor = await admin.Get<BrandEditorDto>("institution/branding");
        var content = editor.Content with
        {
            Name = "Lantern Tutors",
            ShortName = "Lantern",
            Tagline = "One lesson at a time.",
            HeadingFont = "Lexend",
            Colors = editor.Content.Colors with { Main = "#b4005a" },
        };
        await admin.Put("institution/branding", new SaveBrandRequest(content, editor.RowVersion));
        try
        {
            var seen = await PublicAsync(anon, mine);
            Assert.Equal("Lantern Tutors", seen.Content.Name);
            Assert.Equal("#B4005A", seen.Content.Colors.Main);
            Assert.Equal("Lexend", seen.Content.HeadingFont);
            Assert.NotEqual("0", seen.Version);

            // The other institute keeps the built-in brand, as editor and as visitor.
            Assert.Equal(BrandDefaults.Name, (await other.Get<BrandEditorDto>("institution/branding")).Content.Name);
            Assert.Equal(BrandDefaults.Name, (await PublicAsync(anon, other.Auth.User.TenantId)).Content.Name);

            // An unknown institute gets a brand all the same (the sign-in page needs one) and learns nothing from it.
            Http.Status(HttpStatusCode.OK, await anon.GetAsync($"/api/v1/public/brand?tenant={Guid.NewGuid()}"));

            // A stale editor cannot overwrite a newer save.
            Http.Status(HttpStatusCode.Conflict, await admin.PutRaw("institution/branding", new SaveBrandRequest(content, editor.RowVersion)));
        }
        finally { await RestoreAsync(admin); }
        Assert.Equal(BrandDefaults.Name, (await PublicAsync(anon, mine)).Content.Name);
    }

    [Fact]
    public async Task Only_an_admin_can_open_or_change_the_brand()
    {
        var request = new SaveBrandRequest(BrandDefaults.Content with { Name = "Taken over" }, null);
        foreach (var account in new[] { Accounts.Amira, Accounts.Aisha })
        {
            var client = await api.LoginAsync(account);
            Http.Status(HttpStatusCode.Forbidden, await client.GetRaw("institution/branding"));
            Http.Status(HttpStatusCode.Forbidden, await client.PutRaw("institution/branding", request));
            using var form = new MultipartFormDataContent { { new ByteArrayContent(Png(64, 64)), "file", "logo.png" } };
            Http.Status(HttpStatusCode.Forbidden, await client.Http.PostAsync("/api/v1/institution/branding/images", form));
        }
        var anon = api.Anonymous();
        Http.Status(HttpStatusCode.Unauthorized, await anon.GetAsync("/api/v1/institution/branding"));
        Http.Status(HttpStatusCode.Unauthorized, await anon.PutAsJsonAsync("/api/v1/institution/branding", request, ApiFixture.Json));
    }

    [Fact]
    public async Task Unreadable_colours_unknown_fonts_and_empty_names_are_refused()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var good = BrandDefaults.Content;
        BrandContentDto[] bad =
        [
            good with { Name = " " },
            good with { Name = new string('x', 41) },
            good with { HeadingFont = "Comic Sans MS" },
            good with { BodyFont = "\";}body{display:none" },
            good with { Colors = good.Colors with { Main = "teal" } },
            good with { Colors = good.Colors with { Bright = "#12345" } },
            good with { Colors = good.Colors with { Soft = "red;}body{display:none" } },
            // Text that would be too faint: pale ink on white, a pale "dark" background, dark words on the dark background.
            good with { Colors = good.Colors with { Ink = "#9AD0D0" } },
            good with { Colors = good.Colors with { Dark = "#8FB8C8" } },
            good with { Colors = good.Colors with { OnDark = "#10294A" } },
        ];
        foreach (var content in bad)
            Http.Status(HttpStatusCode.BadRequest, await admin.PutRaw("institution/branding", new SaveBrandRequest(content, null)));
        Assert.Equal(BrandDefaults.Name, (await admin.Get<BrandEditorDto>("institution/branding")).Content.Name);
    }

    [Fact]
    public async Task Only_pictures_that_are_part_of_the_brand_are_public_and_the_app_icon_must_be_a_large_square()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var other = await api.LoginAsync(Accounts.OtherAdmin);
        var anon = api.Anonymous();
        var logo = await UploadAsync(admin, Png(600, 120));
        var unused = await UploadAsync(admin, Png(600, 120));
        var icon = await UploadAsync(admin, Png(1024, 1024));
        var theirs = await UploadAsync(other, Png(600, 120));

        // Uploaded but not saved: not public yet.
        Http.Status(HttpStatusCode.NotFound, await anon.GetAsync($"/api/v1/public/brand/images/{logo}"));

        var editor = await admin.Get<BrandEditorDto>("institution/branding");
        // Another institute's picture, a wide picture as the icon, and a small icon are all refused.
        Http.Status(HttpStatusCode.BadRequest, await admin.PutRaw("institution/branding", new SaveBrandRequest(editor.Content with { LogoLightId = theirs }, editor.RowVersion)));
        Http.Status(HttpStatusCode.BadRequest, await admin.PutRaw("institution/branding", new SaveBrandRequest(editor.Content with { AppIconId = logo }, editor.RowVersion)));
        var small = await UploadAsync(admin, Png(256, 256));
        Http.Status(HttpStatusCode.BadRequest, await admin.PutRaw("institution/branding", new SaveBrandRequest(editor.Content with { AppIconId = small }, editor.RowVersion)));

        // AppIconSize is worked out by the server, whatever the client claims.
        await admin.Put("institution/branding", new SaveBrandRequest(editor.Content with { LogoLightId = logo, AppIconId = icon, AppIconSize = 7 }, editor.RowVersion));
        try
        {
            var seen = await PublicAsync(anon, admin.Auth.User.TenantId);
            Assert.Equal(logo, seen.Content.LogoLightId);
            Assert.Equal(1024, seen.Content.AppIconSize);
            var image = await anon.GetAsync($"/api/v1/public/brand/images/{logo}");
            Http.Status(HttpStatusCode.OK, image);
            Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
            Http.Status(HttpStatusCode.NotFound, await anon.GetAsync($"/api/v1/public/brand/images/{unused}"));
            Http.Status(HttpStatusCode.NotFound, await anon.GetAsync($"/api/v1/public/brand/images/{theirs}"));
            // A brand picture is not reachable through the website's picture address either.
            Http.Status(HttpStatusCode.NotFound, await anon.GetAsync($"/api/v1/public/site/horizon-demo/images/{logo}"));
        }
        finally { await RestoreAsync(admin); }

        // Taken out of the brand: the old link stops working.
        Http.Status(HttpStatusCode.NotFound, await anon.GetAsync($"/api/v1/public/brand/images/{logo}"));
    }
}
