using System.Buffers.Binary;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Infrastructure.Persistence;
using System.Net.Http.Json;
using StudentSync.Contracts;
using StudentSync.Domain.Content;
using StudentSync.Domain.Scheduling;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Pictures, videos and PDFs on a lesson note (owner request 2026-12-30): the teacher adds them while writing, they
/// are read by whoever may read the note and by nobody else, and they leave with the note.
/// </summary>
public sealed class NoteFilesTests(ApiFixture api)
{
    // Structurally valid pictures (the server never decodes pixels, but it reads the structure to remove metadata).
    private static byte[] Chunk(string type, byte[] data)
    {
        var c = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(c, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(c, 4);
        data.CopyTo(c, 8);
        return c;
    }
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        .. Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]), .. Chunk("IDAT", [0x78, 0x9C, 1, 2, 3]), .. Chunk("IEND", []),
    ];
    private static byte[] Segment(byte marker, byte[] payload)
    {
        var seg = new byte[4 + payload.Length];
        seg[0] = 0xFF; seg[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(seg.AsSpan(2), (ushort)(payload.Length + 2));
        payload.CopyTo(seg, 4);
        return seg;
    }
    /// <summary>A small JPEG carrying where it was taken, as a phone camera writes it.</summary>
    private static readonly byte[] JpegWithGps =
    [
        0xFF, 0xD8,
        .. Segment(0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]),
        .. Segment(0xE1, [.. "Exif\0\0"u8, .. "GPSLatitude=25.2048;GPSLongitude=55.2708"u8]),
        .. Segment(0xDB, [0, .. Enumerable.Range(1, 64).Select(i => (byte)i)]),
        .. Segment(0xC0, [8, 0, 16, 0, 16, 1, 1, 0x11, 0]),
        .. Segment(0xDA, [1, 1, 0, 0, 63, 0]),
        0x12, 0x34, 0xFF, 0x00, 0x56, 0xFF, 0xD9,
    ];
    // "....ftypisom": the start of an MP4 file.
    private static readonly byte[] Mp4 = [0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D, 0, 0, 0, 0];

    private sealed record World(Client Admin, Client Teacher, Client Student, Client Outsider, Client OtherTeacher, Guid Session, string Tag);

    private async Task<World> SetUp()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var subject = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Notes {tag}"))).Id;
        async Task<(Client Client, Guid Id)> Person(string kind, string name)
        {
            var email = $"{name.ToLowerInvariant()}-{tag}@horizon.example.test";
            var created = kind == "teacher"
                ? await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"{name} {tag} (Demo Teacher)", email, null, null, null, "Asia/Dubai", [subject]))
                : await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{tag}", null, null, "Asia/Dubai"));
            var first = await api.LoginAsync(email, created.TemporaryPassword);
            await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Notes-{tag}-Pw1"));
            return (await api.LoginAsync(email, $"Notes-{tag}-Pw1"), created.Id);
        }
        var teacher = await Person("teacher", "Writer");
        var other = await Person("teacher", "Elsewhere");
        var student = await Person("student", "Reader");
        var outsider = await Person("student", "Outsider");
        await admin.Post<IdResponse>($"students/{student.Id}/packages", new SavePackageRequest(10, 3000, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-350)), PaidNow: 3000));
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-Random.Shared.Next(40, 300)));
        var session = (await admin.Post<CreateSessionResponse>("sessions", new CreateSessionRequest($"Notes class {tag}", SessionType.OneToOne, teacher.Id, null, null, null, subject, null,
            [student.Id], "Asia/Dubai", day, new TimeOnly(Random.Shared.Next(6, 21), 0), 60, DeliveryMode.Online, null, null, null, null))).SessionIds.Single();
        return new World(admin, teacher.Client, student.Client, outsider.Client, other.Client, session, tag);
    }

    private static async Task<HttpResponseMessage> UploadRaw(Client who, byte[] bytes, string type, string name)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(type);
        form.Add(content, "file", name);
        return await who.Http.PostAsync("/api/v1/notes/attachments", form);
    }

    private static async Task<FileDto> Upload(Client who, byte[] bytes, string type, string name)
    {
        var r = await UploadRaw(who, bytes, type, name);
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        return (await r.Content.ReadFromJsonAsync<FileDto>(ApiFixture.Json))!;
    }

    private static async Task<HttpStatusCode> Link(Client who, Guid file) => (await who.GetRaw($"files/{file}/link")).StatusCode;
    private static async Task<NoteDto> Note(Client who, Guid session, Guid note) => (await who.Get<List<NoteDto>>($"sessions/{session}/notes")).Single(n => n.Id == note);

    [Fact]
    public async Task A_note_holds_pictures_and_videos_and_only_its_readers_open_them()
    {
        var w = await SetUp();
        var picture = await Upload(w.Teacher, Png, "image/png", "board.png");
        var video = await Upload(w.Teacher, Mp4, "video/mp4", "worked-example.mp4");

        // A file that is on no note yet is its uploader's alone.
        Assert.Equal(HttpStatusCode.OK, await Link(w.Teacher, picture.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Admin, picture.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Student, picture.Id));

        // Pictures alone make a note: the text may be empty.
        var id = (await w.Teacher.Post<IdResponse>($"sessions/{w.Session}/notes", new SaveNoteRequest($"Board {w.Tag}", "", NoteVisibility.Participants, false, null, [picture.Id, video.Id]))).Id;
        var draft = await Note(w.Teacher, w.Session, id);
        Assert.Equal(["board.png", "worked-example.mp4"], draft.Attachments.Select(a => a.FileName));
        Assert.Equal("", draft.BodyMarkdown);

        // A draft is the teacher's and the admin's; the student sees neither the note nor its files.
        Assert.Equal(HttpStatusCode.OK, await Link(w.Teacher, picture.Id));
        Assert.Equal(HttpStatusCode.OK, await Link(w.Admin, video.Id));
        Assert.DoesNotContain(await w.Student.Get<List<NoteDto>>($"sessions/{w.Session}/notes"), n => n.Id == id);
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Student, picture.Id));

        // Published: the student of the class reads the note with its files and can open each one.
        await w.Teacher.Post($"notes/{id}/publish");
        Assert.Equal(2, (await Note(w.Student, w.Session, id)).Attachments.Count);
        var link = await w.Student.Get<FileLinkDto>($"files/{video.Id}/link");
        var download = await api.Anonymous().GetAsync(link.Url);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Mp4, await download.Content.ReadAsByteArrayAsync());
        var library = await w.Student.Get<PagedResult<NoteDto>>("library/notes?pageSize=50");
        Assert.Equal(2, library.Items.Single(n => n.Id == id).Attachments.Count);

        // Nobody outside the class: another student, another teacher, another institute.
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Outsider, picture.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.OtherTeacher, picture.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Link(await api.LoginAsync(Accounts.OtherAdmin), picture.Id));

        // A note kept for the teacher keeps its files from the student too, even when published.
        var current = await Note(w.Teacher, w.Session, id);
        await w.Teacher.Put($"notes/{id}", new SaveNoteRequest(current.Title, "", NoteVisibility.TeacherOnly, false, current.RowVersion));
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Student, picture.Id));
        Assert.Equal(2, (await Note(w.Teacher, w.Session, id)).Attachments.Count); // no list sent: the files stay
    }

    [Fact]
    public async Task Files_are_checked_claimed_once_and_leave_with_the_note()
    {
        var w = await SetUp();

        // Only people who write notes upload for one, and only pictures, videos and PDFs whose content matches.
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadRaw(w.Student, Png, "image/png", "mine.png")).StatusCode);
        Assert.False((await UploadRaw(w.Teacher, "MZ not a picture"u8.ToArray(), "image/png", "fake.png")).IsSuccessStatusCode);
        Assert.False((await UploadRaw(w.Teacher, "hello"u8.ToArray(), "text/plain", "words.txt")).IsSuccessStatusCode);
        // The general upload address does not take note files (its size limit is the small one).
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Png) { Headers = { ContentType = new("image/png") } }, "file", "a.png" }, { new StringContent("NoteAttachment"), "purpose" } })
            Assert.False((await w.Teacher.Http.PostAsync("/api/v1/files", form)).IsSuccessStatusCode);

        var one = await Upload(w.Teacher, Png, "image/png", "one.png");
        var two = await Upload(w.Teacher, Png, "image/png", "two.png");
        var foreign = await Upload(w.OtherTeacher, Png, "image/png", "theirs.png");

        // Words or files: a note with neither is refused; so is a file somebody else uploaded.
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Teacher.PostRaw($"sessions/{w.Session}/notes", new SaveNoteRequest($"Empty {w.Tag}", "", NoteVisibility.Participants, false, null, []))).StatusCode);
        Assert.False((await w.Teacher.PostRaw($"sessions/{w.Session}/notes", new SaveNoteRequest($"Borrowed {w.Tag}", "Text.", NoteVisibility.Participants, false, null, [foreign.Id]))).IsSuccessStatusCode);

        var first = (await w.Teacher.Post<IdResponse>($"sessions/{w.Session}/notes", new SaveNoteRequest($"First {w.Tag}", "Text.", NoteVisibility.Participants, false, null, [one.Id, two.Id]))).Id;
        // A file is on one note only.
        Assert.False((await w.Teacher.PostRaw($"sessions/{w.Session}/notes", new SaveNoteRequest($"Second {w.Tag}", "Text.", NoteVisibility.Participants, false, null, [one.Id]))).IsSuccessStatusCode);

        // More than a note holds is refused whole.
        var many = new List<Guid>();
        for (var i = 0; i <= SessionNoteAttachment.MaxPerNote; i++) many.Add((await Upload(w.Teacher, Png, "image/png", $"p{i}.png")).Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Teacher.PostRaw($"sessions/{w.Session}/notes", new SaveNoteRequest($"Many {w.Tag}", "Text.", NoteVisibility.Participants, false, null, many))).StatusCode);

        // Saving with a new list reorders, adds and drops; a dropped file's link stops.
        var three = await Upload(w.Teacher, Png, "image/png", "three.png");
        var note = await Note(w.Teacher, w.Session, first);
        await w.Teacher.Put($"notes/{first}", new SaveNoteRequest(note.Title, note.BodyMarkdown, note.Visibility, false, note.RowVersion, [three.Id, one.Id]));
        note = await Note(w.Teacher, w.Session, first);
        Assert.Equal(["three.png", "one.png"], note.Attachments.Select(a => a.FileName));
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Teacher, two.Id));

        // Taking every file off a note with no words is refused; with words it is fine.
        await w.Teacher.Put($"notes/{first}", new SaveNoteRequest(note.Title, "", note.Visibility, false, note.RowVersion));
        note = await Note(w.Teacher, w.Session, first);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Teacher.PutRaw($"notes/{first}", new SaveNoteRequest(note.Title, "", note.Visibility, false, note.RowVersion, []))).StatusCode);

        // Deleting the note retires its files.
        Assert.True((await w.Teacher.DeleteRaw($"notes/{first}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Teacher, one.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Admin, three.Id));
    }

    [Fact]
    public async Task A_photo_loses_where_it_was_taken_and_an_older_copy_of_the_note_cannot_take_files_off()
    {
        var w = await SetUp();

        // A phone photo says where it was taken (a board photographed at the teacher's home): that never reaches a student.
        var photo = await Upload(w.Teacher, JpegWithGps, "image/jpeg", "board.jpg");
        var id = (await w.Teacher.Post<IdResponse>($"sessions/{w.Session}/notes", new SaveNoteRequest($"Photo {w.Tag}", "Text.", NoteVisibility.Participants, false, null, [photo.Id]))).Id;
        await w.Teacher.Post($"notes/{id}/publish");
        var link = await w.Student.Get<FileLinkDto>($"files/{photo.Id}/link");
        var bytes = await (await api.Anonymous().GetAsync(link.Url)).Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 20 && bytes[0] == 0xFF && bytes[1] == 0xD8);
        Assert.DoesNotContain("GPS", Encoding.ASCII.GetString(bytes));
        Assert.DoesNotContain("Exif", Encoding.ASCII.GetString(bytes));
        Assert.False((await UploadRaw(w.Teacher, [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3], "image/jpeg", "broken.jpg")).IsSuccessStatusCode);

        // The teacher and the admin both have the note open. The admin adds a picture; the teacher's older copy is then
        // refused, so the admin's picture is not quietly taken off again.
        var stale = await Note(w.Teacher, w.Session, id);
        var added = await Upload(w.Admin, Png, "image/png", "from-admin.png");
        var adminCopy = await Note(w.Admin, w.Session, id);
        await w.Admin.Put($"notes/{id}", new SaveNoteRequest(adminCopy.Title, adminCopy.BodyMarkdown, adminCopy.Visibility, false, adminCopy.RowVersion, [photo.Id, added.Id]));
        var late = await w.Teacher.PutRaw($"notes/{id}", new SaveNoteRequest(stale.Title, stale.BodyMarkdown, stale.Visibility, false, stale.RowVersion, [photo.Id]));
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(2, (await Note(w.Teacher, w.Session, id)).Attachments.Count);

        // Unpublished again: the student's link to a file stops with the note.
        await w.Teacher.Post($"notes/{id}/unpublish");
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Student, photo.Id));
    }

    [Fact]
    public async Task Files_of_a_note_that_was_never_saved_are_cleared_and_removed_files_leave_storage()
    {
        var w = await SetUp();
        var abandoned = await Upload(w.Teacher, Png, "image/png", "abandoned.png");
        var fresh = await Upload(w.Teacher, Png, "image/png", "fresh.png");
        var kept = await Upload(w.Teacher, Png, "image/png", "kept.png");
        var dropped = await Upload(w.Teacher, Png, "image/png", "dropped.png");
        var note = (await w.Teacher.Post<IdResponse>($"sessions/{w.Session}/notes", new SaveNoteRequest($"Kept {w.Tag}", "Text.", NoteVisibility.Participants, false, null, [kept.Id, dropped.Id]))).Id;
        var saved = await Note(w.Teacher, w.Session, note);
        await w.Teacher.Put($"notes/{note}", new SaveNoteRequest(saved.Title, saved.BodyMarkdown, saved.Visibility, false, saved.RowVersion, [kept.Id]));

        var tenant = w.Teacher.Auth.User.TenantId!.Value;
        async Task<T> InTenant<T>(Func<IServiceProvider, Task<T>> work)
        {
            using var scope = api.Factory.Services.CreateScope();
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenant);
            return await work(scope.ServiceProvider);
        }
        Task<int> Purge() => InTenant(sp => sp.GetRequiredService<ContentService>().PurgeNoteFilesAsync(sp.GetRequiredService<IFileStorage>(), CancellationToken.None));
        Task<int> Age(Guid file, bool deleted, int days) => InTenant(sp => deleted
            ? sp.GetRequiredService<AppDbContext>().Files.Where(f => f.Id == file).ExecuteUpdateAsync(u => u.SetProperty(f => f.DeletedAtUtc, DateTime.UtcNow.AddDays(-days)))
            : sp.GetRequiredService<AppDbContext>().Files.Where(f => f.Id == file).ExecuteUpdateAsync(u => u.SetProperty(f => f.CreatedAtUtc, DateTime.UtcNow.AddDays(-days))));
        Task<string> Key(Guid file) => InTenant(sp => sp.GetRequiredService<AppDbContext>().Files.Where(f => f.Id == file).Select(f => f.StorageKey).SingleAsync());

        // Four days later: the file whose note was never saved is retired; a file just uploaded and a file on a note stay.
        await Age(abandoned.Id, deleted: false, 4);
        await Age(kept.Id, deleted: false, 4);
        await Purge();
        Assert.Equal(HttpStatusCode.NotFound, await Link(w.Teacher, abandoned.Id));
        Assert.Equal(HttpStatusCode.OK, await Link(w.Teacher, fresh.Id));
        Assert.Equal(HttpStatusCode.OK, await Link(w.Teacher, kept.Id));

        // A file taken off its note keeps its bytes for a week, then they are removed; the record stays.
        var before = await Key(dropped.Id);
        await Purge();
        Assert.Equal(before, await Key(dropped.Id));
        await Age(dropped.Id, deleted: true, 8);
        await Age(abandoned.Id, deleted: true, 8);
        await Purge();
        Assert.StartsWith("purged/", await Key(dropped.Id));
        Assert.StartsWith("purged/", await Key(abandoned.Id)); // two purged files: their keys stay unique
        await Assert.ThrowsAnyAsync<Exception>(() => InTenant(async sp => { await using var stream = await sp.GetRequiredService<IFileStorage>().OpenReadAsync(before, CancellationToken.None); return 0; }));
        Assert.Equal(HttpStatusCode.OK, await Link(w.Teacher, kept.Id));
        // Running it again finds nothing more to do for these files.
        await Purge();
        Assert.StartsWith("purged/", await Key(dropped.Id));
    }
}
