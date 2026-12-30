using System.Net;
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
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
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
}
