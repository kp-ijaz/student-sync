using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Assessments;
using StudentSync.Domain.Content;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Content;

/// <summary>
/// Uploads go to private object storage. Downloads require a short-lived, user-bound token that is only issued
/// after checking that the caller can access a record referencing the file.
/// </summary>
public sealed class FileService(IAppDbContext db, ICurrentUser user, ITenantContext tenant, AccessPolicy access, IFileStorage storage, IFileAccessTokens tokens, IClock clock, AuditService audit)
{
    private static readonly Dictionary<FilePurpose, (long MaxBytes, string[] Types)> Rules = new()
    {
        [FilePurpose.Material] = (50_000_000, ["application/pdf", "image/png", "image/jpeg", "image/webp", "text/plain", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.openxmlformats-officedocument.presentationml.presentation", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"]),
        [FilePurpose.NoteImage] = (10_000_000, ["image/png", "image/jpeg", "image/webp"]),
        // Pictures, short videos and PDFs added to a lesson note (a photo of the board, a clip of a worked example).
        [FilePurpose.NoteAttachment] = (NoteAttachmentMaxBytes, ["image/png", "image/jpeg", "image/webp", "video/mp4", "video/quicktime", "video/webm", "application/pdf"]),
        [FilePurpose.QuestionImage] = (10_000_000, ["image/png", "image/jpeg", "image/webp"]),
        [FilePurpose.Recording] = (2_000_000_000, ["video/mp4", "video/quicktime", "video/webm", "audio/mpeg", "audio/mp4", "audio/webm", "audio/wav"]),
        // video/quicktime: iPhone camera-roll videos are QuickTime .mov files.
        [FilePurpose.PrerecordedVideo] = (2_000_000_000, ["video/mp4", "video/quicktime", "video/webm"]),
        // Website pictures: JPEG/PNG only, so their metadata can be removed before anyone on the internet sees them.
        [FilePurpose.SiteImage] = (5_000_000, ["image/png", "image/jpeg"]),
        // Logos and the app icon: shown to everyone, signed in or not, so the same two formats and no metadata.
        [FilePurpose.BrandImage] = (2_000_000, ["image/png", "image/jpeg"]),
        [FilePurpose.Transcript] = (5_000_000, ["text/vtt", "application/x-subrip", "text/plain"]),
        [FilePurpose.AssignmentAttachment] = (25_000_000, ["application/pdf", "image/png", "image/jpeg", "image/webp", "text/plain", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"]),
        [FilePurpose.Submission] = (25_000_000, ["application/pdf", "image/png", "image/jpeg", "image/webp", "text/plain", "audio/mpeg", "audio/mp4", "audio/webm", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"]),
        [FilePurpose.DoubtAttachment] = (15_000_000, ["application/pdf", "image/png", "image/jpeg", "image/webp", "audio/mpeg", "audio/mp4", "audio/webm"]),
        [FilePurpose.MessageAttachment] = (15_000_000, ["application/pdf", "image/png", "image/jpeg", "image/webp"]),
        // Profile photos: metadata (EXIF GPS etc.) is stripped before storage, so only formats we can strip are accepted.
        [FilePurpose.Avatar] = (5_000_000, ["image/jpeg", "image/png"]),
        // A school progress report: a PDF or a phone photo of the printed report.
        [FilePurpose.SchoolReport] = (15_000_000, ["application/pdf", "image/png", "image/jpeg", "image/webp"]),
    };

    public const long NoteAttachmentMaxBytes = 200_000_000;
    public const long NotePhotoMaxBytes = 25_000_000;

    /// <summary>Space always left free on the disk that holds the files: the database and the nightly backup live there too.</summary>
    public const long DiskReserveBytes = 3_000_000_000;

    /// <summary>
    /// Whether an upload of <paramref name="length"/> bytes fits. It is written twice for a moment (checked copy, then
    /// the stored file), and <see cref="DiskReserveBytes"/> must stay free afterwards. Unknown free space never blocks.
    /// </summary>
    public static bool HasRoomFor(long length, long? freeBytes) => freeBytes is not { } free || free - 2 * length >= DiskReserveBytes;

    // Magic numbers for formats where a mismatched declared type is a realistic attack vector.
    private static bool SignatureMatches(string contentType, ReadOnlySpan<byte> head) => contentType switch
    {
        "application/pdf" => head.StartsWith("%PDF"u8),
        "image/png" => head.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }),
        "image/jpeg" => head.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        "image/webp" => head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8),
        _ when contentType.StartsWith("application/vnd.openxmlformats") => head.StartsWith("PK"u8),
        _ => true,
    };

    /// <summary>What somebody who does not teach may upload in 24 hours (see UploadAsync).</summary>
    public const int DailyFilesPerPerson = 60;
    public const long DailyBytesPerPerson = 300_000_000;

    /// <summary>
    /// The general upload address takes only these kinds of file, each from the people who use it
    /// (the other kinds have an address of their own, which checks the class or the person).
    /// </summary>
    public void EnsureMayUploadLoose(FilePurpose purpose)
    {
        string[] needs = purpose switch
        {
            FilePurpose.Submission => [Permissions.AssignmentsSubmit],
            FilePurpose.DoubtAttachment => [Permissions.DoubtsAsk, Permissions.DoubtsAnswer],
            FilePurpose.MessageAttachment => [Permissions.MessagesSend],
            FilePurpose.QuestionImage => [Permissions.ExamsManage],
            FilePurpose.SchoolReport => [Permissions.UsersManage],
            _ => throw RequestValidationException.For("purpose", "Use the dedicated upload endpoint for this file type."),
        };
        if (!needs.Any(user.Has)) throw new ForbiddenException("You cannot upload this kind of file.");
    }

    /// <summary>
    /// Asked before a file is received (the API's <c>UploadGate</c>): the answers that need nothing of the file. The
    /// same rules run again once it has arrived, with its true size; here they keep a refused file off the server's
    /// temporary space altogether. <paramref name="length"/> is what the sender says it will send, when it says so.
    /// </summary>
    public async Task EnsureMayReceiveAsync(long? length, CancellationToken ct)
    {
        var size = Math.Max(0, length ?? 0);
        if (!user.Has(Permissions.ContentManage) && await OverAllowanceAsync(size, ct))
            throw new Domain.Common.DomainException(AllowanceUsed, "upload_allowance");
        if (!HasRoomFor(size, storage.FreeBytes) || (TempFreeBytes() is { } tempFree && tempFree < size + TempReserveBytes))
            throw new Domain.Common.DomainException(NoRoom, "storage_full");
    }

    private const string AllowanceUsed = "You have sent a lot of files today. Please try again tomorrow, or ask your teacher.";
    private const string NoRoom = "The server is short of space for files. Please tell the centre's admin; nothing was uploaded.";

    private async Task<bool> OverAllowanceAsync(long length, CancellationToken ct)
    {
        var since = clock.UtcNow.AddDays(-1);
        var recent = await db.Files.Where(f => f.UploadedByUserId == user.UserId && f.CreatedAtUtc >= since)
            .GroupBy(_ => 1).Select(g => new { Count = g.Count(), Bytes = g.Sum(f => f.SizeBytes) }).FirstOrDefaultAsync(ct);
        return recent is not null && (recent.Count >= DailyFilesPerPerson || recent.Bytes + length > DailyBytesPerPerson);
    }

    // One upload at a time for a person with a daily allowance: twenty sent at once would each see room left.
    private static readonly SemaphoreSlim[] AllowanceGates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    public async Task<FileDto> UploadAsync(Stream content, string fileName, string contentType, long length, FilePurpose purpose, CancellationToken ct)
    {
        if (user.Has(Permissions.ContentManage))
            return await UploadOneAsync(content, fileName, contentType, length, purpose, ct);
        var gate = AllowanceGates[(user.UserId.GetHashCode() & int.MaxValue) % AllowanceGates.Length];
        await gate.WaitAsync(ct);
        try { return await UploadOneAsync(content, fileName, contentType, length, purpose, ct); }
        finally { gate.Release(); }
    }

    private async Task<FileDto> UploadOneAsync(Stream content, string fileName, string contentType, long length, FilePurpose purpose, CancellationToken ct)
    {
        if (tenant.TenantId is not { } tenantId) throw new ForbiddenException("Files belong to an institution.");
        if (!Rules.TryGetValue(purpose, out var rule)) throw RequestValidationException.For("purpose", "Unsupported upload purpose.");
        contentType = contentType.Split(';')[0].Trim().ToLowerInvariant();
        if (contentType is "application/octet-stream" or "" && fileName.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase)) contentType = "text/vtt";
        if (contentType is "application/octet-stream" or "" && fileName.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)) contentType = "application/x-subrip";
        // Mobile pickers often send videos as application/octet-stream; infer the type from the extension (still checked against the allow-list).
        if (contentType is "application/octet-stream" or "" && fileName.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)) contentType = "video/quicktime";
        if (contentType is "application/octet-stream" or "" && fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) contentType = "video/mp4";
        if (!rule.Types.Contains(contentType)) throw RequestValidationException.For("file", $"Files of type '{contentType}' are not allowed here.");
        if (length <= 0) throw RequestValidationException.For("file", "The file is empty.");
        if (length > rule.MaxBytes) throw RequestValidationException.For("file", $"The file is larger than {rule.MaxBytes / 1_000_000} MB.");
        // Plan storage limit (counts live files only).
        var plan = await db.Subscriptions.Where(x => x.TenantId == tenantId).Select(x => (int?)x.Plan!.MaxStorageMb).FirstOrDefaultAsync(ct);
        if (plan is { } maxMb)
        {
            var used = await db.Files.Where(f => f.DeletedAtUtc == null).SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;
            if (used + length > maxMb * 1_000_000L)
                throw new Domain.Common.DomainException("Your institution has reached its storage limit. Remove old files or upgrade the plan.", "storage_limit");
        }
        // People who do not teach (students, and the marketing and accounts teams) send small files now and then: homework,
        // a photo with a doubt or a message. A daily allowance stops one account from filling the disk.
        if (!user.Has(Permissions.ContentManage) && await OverAllowanceAsync(length, ct))
            throw new Domain.Common.DomainException(AllowanceUsed, "upload_allowance");
        // A full disk stops the database, so an upload that would not leave room is refused before a byte is written.
        if (!HasRoomFor(length, storage.FreeBytes))
            throw new Domain.Common.DomainException(NoRoom, "storage_full");
        // The file is checked in the server's temporary folder first, which can be another disk.
        if (TempFreeBytes() is { } tempFree && tempFree < length + TempReserveBytes)
            throw new Domain.Common.DomainException(NoRoom, "storage_full");
        var safeName = Path.GetFileName(fileName).Trim();
        if (safeName.Length is 0 or > 200) safeName = "file";

        // Buffer to a temp file so we can verify the signature and hash before storing.
        var temp = Path.GetTempFileName();
        try
        {
            string sha;
            long size;
            await using (var fs = File.Create(temp))
            {
                await content.CopyToAsync(fs, ct);
                size = fs.Length;
            }
            if (size > rule.MaxBytes) throw RequestValidationException.For("file", "The file is too large.");
            await using (var fs = File.OpenRead(temp))
            {
                var head = new byte[16];
                var read = await fs.ReadAsync(head, ct);
                if (!SignatureMatches(contentType, head.AsSpan(0, read))) throw RequestValidationException.For("file", "The file contents do not match its type.");
            }
            // A photo on a note is read whole to clean it (below), so it has a limit of its own, far under a video's.
            var notePhoto = purpose == FilePurpose.NoteAttachment && contentType is "image/jpeg" or "image/png";
            if (notePhoto && size > NotePhotoMaxBytes) throw RequestValidationException.For("file", $"A picture can be up to {NotePhotoMaxBytes / 1_000_000} MB.");
            // Every photo loses where and with what it was taken, whatever it is sent for: a page of homework, a picture
            // with a doubt or a message is taken at home as much as a profile photo is. (Read whole, so up to 25 MB.)
            var photo = contentType is "image/jpeg" or "image/png" or "image/webp" && size <= NotePhotoMaxBytes;
            if (purpose is FilePurpose.Avatar or FilePurpose.SiteImage or FilePurpose.BrandImage || notePhoto || photo)
            {
                // Privacy: phone photos carry GPS position and device details. Drop metadata before the file is stored.
                byte[] stripped;
                try { stripped = ImageMetadataStripper.Strip(await File.ReadAllBytesAsync(temp, ct), contentType); }
                catch (InvalidImageException) { throw RequestValidationException.For("file", "The picture could not be read. Please send it as a JPEG or PNG photo."); }
                await File.WriteAllBytesAsync(temp, stripped, ct);
                size = stripped.Length;
            }
            await using (var fs = File.OpenRead(temp))
            {
                sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            }
            var key = $"{tenantId:N}/{clock.UtcNow:yyyy/MM}/{Guid.NewGuid():N}";
            await using (var fs = File.OpenRead(temp)) await storage.SaveAsync(key, fs, ct);
            var file = new StoredFile
            {
                StorageKey = key,
                FileName = safeName,
                ContentType = contentType,
                SizeBytes = size,
                Sha256 = sha,
                Purpose = purpose,
                UploadedByUserId = user.UserId,
            };
            db.Files.Add(file);
            try { await db.SaveChangesAsync(ct); }
            catch
            {
                // Not recorded (the sender gave up, or the database refused): the stored bytes would be left with no owner.
                try { await storage.DeleteAsync(key, CancellationToken.None); } catch (IOException) { }
                throw;
            }
            return new FileDto(file.Id, file.FileName, file.ContentType, file.SizeBytes);
        }
        finally { File.Delete(temp); }
    }

    private const long TempReserveBytes = 200_000_000;

    private static long? TempFreeBytes()
    {
        try { return new DriveInfo(Path.GetTempPath()).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Validates that files were uploaded by the caller for this purpose before they are attached to a record.</summary>
    public async Task<List<Guid>> ClaimAsync(IEnumerable<Guid>? fileIds, FilePurpose purpose, CancellationToken ct)
    {
        var ids = fileIds?.Distinct().ToList() ?? [];
        if (ids.Count == 0) return ids;
        if (ids.Count > 10) throw RequestValidationException.For("fileIds", "Attach at most 10 files.");
        var owned = await db.Files.CountAsync(f => ids.Contains(f.Id) && f.UploadedByUserId == user.UserId && f.Purpose == purpose && f.DeletedAtUtc == null, ct);
        if (owned != ids.Count) throw RequestValidationException.For("fileIds", "One or more attachments are invalid.");
        return ids;
    }

    public async Task<FileLinkDto> CreateLinkAsync(Guid fileId, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == fileId && f.DeletedAtUtc == null, ct) ?? throw new NotFoundException("File");
        if (!await CanAccessAsync(file, ct)) throw new NotFoundException("File");
        if (file.Purpose is FilePurpose.Recording or FilePurpose.PrerecordedVideo) audit.Record("recording.access", "StoredFile", file.Id, null);
        await db.SaveChangesAsync(ct);
        // A video is fetched piece by piece while it plays, so its link lasts as long as a lesson clip might.
        var lifetime = TimeSpan.FromMinutes(file.Purpose is FilePurpose.Recording or FilePurpose.PrerecordedVideo || file.ContentType.StartsWith("video/", StringComparison.Ordinal) ? 30 : 5);
        var token = tokens.Create(file.Id, user.UserId, file.TenantId, lifetime, clock.UtcNow);
        return new FileLinkDto($"/api/v1/files/download?token={Uri.EscapeDataString(token)}", clock.UtcNow.Add(lifetime));
    }

    private async Task<bool> CanAccessAsync(StoredFile file, CancellationToken ct)
    {
        var id = file.Id;
        var sessions = await access.VisibleSessionsAsync(ct);
        if (file.UploadedByUserId == user.UserId)
        {
            // A file sent for a class belongs to the class once it is attached there: a teacher who no longer has the
            // class does not keep its recording or note video. Until it is attached, and for every other kind, a
            // person opens what they sent.
            Guid? ofClass = file.Purpose switch
            {
                FilePurpose.Recording => await db.Recordings.Where(x => x.FileId == id).Select(x => (Guid?)x.SessionId).FirstOrDefaultAsync(ct),
                FilePurpose.PrerecordedVideo => await db.PrerecordedVideos.Where(x => x.FileId == id && x.DeletedAtUtc == null).Select(x => (Guid?)x.SessionId).FirstOrDefaultAsync(ct),
                FilePurpose.NoteAttachment => await db.NoteAttachments.Where(a => a.FileId == id).Join(db.Notes, a => a.NoteId, n => n.Id, (a, n) => (Guid?)n.SessionId).FirstOrDefaultAsync(ct),
                _ => null,
            };
            return ofClass is not { } classId || await sessions.AnyAsync(s => s.Id == classId, ct);
        }
        var staff = access.IsAdmin || access.IsTeacher;

        switch (file.Purpose)
        {
            case FilePurpose.Material:
                {
                    var m = await db.Materials.FirstOrDefaultAsync(x => x.FileId == id, ct);
                    return m is not null && await ContentService.CanViewMaterialAsync(db, access, user, m, ct);
                }
            case FilePurpose.Recording:
                {
                    var r = await db.Recordings.FirstOrDefaultAsync(x => x.FileId == id && x.Status == RecordingStatus.Available, ct);
                    if (r is null || !await sessions.AnyAsync(s => s.Id == r.SessionId, ct)) return false;
                    // Consent taken back after the class: the recording is no longer played to the class. Whoever
                    // runs the class and the admin still open it, to decide what happens to it.
                    var session = await db.Sessions.FirstAsync(s => s.Id == r.SessionId, ct);
                    if (access.CanManageSession(session)) return true;
                    var answers = await db.Consents.Where(c => c.SessionId == r.SessionId && c.Type == ConsentType.Recording)
                        .OrderByDescending(c => c.RecordedAtUtc).Select(c => new { c.StudentId, c.Granted }).ToListAsync(ct);
                    return answers.GroupBy(c => c.StudentId).All(g => g.First().Granted); // each student's latest answer
                }
            case FilePurpose.PrerecordedVideo:
                {
                    // Locked videos are refused here even if the client somehow knows the file id.
                    var v = await db.PrerecordedVideos.FirstOrDefaultAsync(x => x.FileId == id && x.DeletedAtUtc == null, ct);
                    var session = v is null ? null : await sessions.FirstOrDefaultAsync(s => s.Id == v.SessionId, ct);
                    return session is not null && (access.CanManageSession(session) || v!.IsUnlocked(session, clock.UtcNow));
                }
            case FilePurpose.QuestionImage:
                {
                    // Staff who may manage the question; students only while/after they take a published exam containing it.
                    var questionIds = db.Questions.Where(q => q.ImageFileId == id).Select(q => q.Id);
                    if (access.IsAdmin) return await questionIds.AnyAsync(ct);
                    if (access.IsTeacher)
                        return await db.Questions.AnyAsync(q => q.ImageFileId == id && db.TeacherSubjects.Any(t => t.SubjectId == q.SubjectId && t.TeacherId == user.UserId), ct)
                            || await db.ExamQuestions.AnyAsync(eq => questionIds.Contains(eq.QuestionId) && db.Exams.Any(e => e.Id == eq.ExamId && e.TeacherId == user.UserId), ct);
                    if (access.IsStudent)
                        return await db.ExamQuestions.AnyAsync(eq => questionIds.Contains(eq.QuestionId)
                            && db.Exams.Any(e => e.Id == eq.ExamId && e.Status != ExamStatus.Draft && e.Recipients.Any(r => r.StudentId == user.UserId)), ct);
                    return false;
                }
            case FilePurpose.SchoolReport:
                {
                    // Same people who may view the student's profile: admins, the student's teachers, the student.
                    var studentId = await db.StudentSchoolReports.Where(r => r.FileId == id).Select(r => (Guid?)r.StudentId).FirstOrDefaultAsync(ct);
                    return studentId is { } sid && await (await access.VisibleStudentIdsAsync(ct)).AnyAsync(x => x == sid, ct);
                }
            case FilePurpose.SiteImage:
            case FilePurpose.BrandImage:
                return access.IsAdmin;
            case FilePurpose.Transcript:
                // A transcript is kept as text on its class, never as a file: a file with this purpose belongs to nothing.
                return false;
            case FilePurpose.AssignmentAttachment:
                {
                    var assignmentIds = db.AssignmentAttachments.Where(a => a.FileId == id).Select(a => a.AssignmentId);
                    if (access.IsAdmin) return await assignmentIds.AnyAsync(ct);
                    if (access.IsTeacher) return await db.Assignments.AnyAsync(a => assignmentIds.Contains(a.Id) && a.TeacherId == user.UserId, ct);
                    var students = access.IsParent ? await access.ChildIdsAsync(ct) : [user.UserId];
                    return await db.AssignmentRecipients.AnyAsync(r => assignmentIds.Contains(r.AssignmentId) && students.Contains(r.StudentId)
                        && db.Assignments.Any(a => a.Id == r.AssignmentId && a.Status != Domain.Assignments.AssignmentStatus.Draft), ct);
                }
            case FilePurpose.Submission:
                {
                    var sub = await db.SubmissionFiles.Where(f => f.FileId == id)
                        .Join(db.Submissions, f => f.SubmissionId, s => s.Id, (f, s) => new { s.StudentId, s.AssignmentId }).FirstOrDefaultAsync(ct);
                    if (sub is null) return false;
                    if (access.IsAdmin) return true;
                    if (access.IsTeacher) return await db.Assignments.AnyAsync(a => a.Id == sub.AssignmentId && a.TeacherId == user.UserId, ct);
                    if (access.IsParent) return (await access.ChildIdsAsync(ct)).Contains(sub.StudentId);
                    return false;
                }
            case FilePurpose.DoubtAttachment:
                {
                    var doubt = await db.DoubtAttachments.Where(a => a.FileId == id).Join(db.Doubts, a => a.DoubtId, d => d.Id, (a, d) => d).FirstOrDefaultAsync(ct);
                    if (doubt is null) return false;
                    // The student who asked reads every file on their own doubt, including what the teacher attached to a reply.
                    if (access.IsAdmin || doubt.AssignedTeacherId == user.UserId || doubt.StudentId == user.UserId) return true;
                    if (access.IsTeacher) return doubt.AssignedTeacherId is null && await access.TeacherTeachesStudentAsync(user.UserId, doubt.StudentId, ct);
                    return access.IsParent && (await access.ChildIdsAsync(ct)).Contains(doubt.StudentId);
                }
            case FilePurpose.MessageAttachment:
                return await db.Messages.AnyAsync(m => m.AttachmentFileId == id
                    && db.ConversationParticipants.Any(p => p.ConversationId == m.ConversationId && p.UserId == user.UserId), ct);
            case FilePurpose.Avatar:
                {
                    // Staff photos: anyone signed in at the institution. Student photos: the student, admins and
                    // teachers who teach them — never other students or parents.
                    var owner = await db.Users.Where(u => u.PhotoFileId == id && u.TenantId == file.TenantId).Select(u => new { u.Id, u.Role }).FirstOrDefaultAsync(ct);
                    if (owner is null || user.TenantId != file.TenantId) return false;
                    if (owner.Id == user.UserId) return true;
                    return owner.Role switch
                    {
                        UserRole.Teacher or UserRole.InstitutionAdmin => true,
                        UserRole.Student => access.IsAdmin || (access.IsTeacher && await access.TeacherTeachesStudentAsync(user.UserId, owner.Id, ct)),
                        _ => false,
                    };
                }
            case FilePurpose.NoteAttachment:
                {
                    // Follows the note: whoever runs the class, or the people of the class once the note is published to them.
                    var note = await db.NoteAttachments.Where(a => a.FileId == id).Join(db.Notes, a => a.NoteId, n => n.Id, (a, n) => n).FirstOrDefaultAsync(ct);
                    var session = note is null ? null : await sessions.FirstOrDefaultAsync(s => s.Id == note.SessionId, ct);
                    return session is not null && (access.CanManageSession(session) || (note!.Status == PublicationStatus.Published && note.Visibility == NoteVisibility.Participants));
                }
            case FilePurpose.NoteImage:
                {
                    // Note images are referenced from note Markdown; access follows the note, and only a note of the person
                    // who uploaded the picture counts (naming somebody else's picture in a note opens nothing).
                    var marker = id.ToString();
                    var uploader = file.UploadedByUserId;
                    return await db.Notes.AnyAsync(n => n.BodyMarkdown.Contains(marker) && n.AuthorUserId == uploader && sessions.Any(s => s.Id == n.SessionId)
                        && (staff || (n.Status == PublicationStatus.Published && n.Visibility == NoteVisibility.Participants)), ct);
                }
            default:
                return false;
        }
    }
}
