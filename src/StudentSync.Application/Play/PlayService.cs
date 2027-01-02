using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Assessments;
using StudentSync.Domain.Assignments;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;
using StudentSync.Domain.Play;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Play;

/// <summary>
/// Play &amp; learn (owner request 2026-12-22): brain teasers, maths questions and video quizzes, stars, streaks, badges,
/// the leaderboard and prizes, and the rules for when games may be played. Students see only their own work; a
/// puzzle's answers leave the server only once it is solved or given up; other students appear on the leaderboard as a
/// first name and a number of stars, nothing else.
/// </summary>
public sealed class PlayService(IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock, AuditService audit, CentreService centre, NotificationService notifications)
{
    /// <summary>Wrong tries before a student may give up and see the answer.</summary>
    public const int TriesBeforeReveal = 3;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------------- Who is playing ----------------

    /// <summary>The signed-in student (not deleted). Everyone else is refused.</summary>
    public async Task<Guid> StudentAsync(CancellationToken ct)
    {
        access.Require(Permissions.PlayUse);
        if (!await db.Students.AnyAsync(s => s.Id == user.UserId && s.Status != PersonStatus.Archived, ct)) throw new ForbiddenException();
        return user.UserId;
    }

    // ---------------- Settings and the gate ----------------

    private async Task<PlaySettings> SettingsRowAsync(CancellationToken ct) => await db.PlaySettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new PlaySettings();

    public async Task<PlaySettingsDto> SettingsAsync(CancellationToken ct)
    {
        access.Require(Permissions.PlayManage);
        var s = await SettingsRowAsync(ct);
        return new PlaySettingsDto(s.Enabled, s.DailyMinutes, s.StudyFirst, s.Leaderboard);
    }

    public async Task SaveSettingsAsync(PlaySettingsDto r, CancellationToken ct)
    {
        RequireAdmin();
        if (r.DailyMinutes is < 0 or > PlaySettings.MaxDailyMinutes) throw RequestValidationException.For("dailyMinutes", $"Choose between 0 (no limit) and {PlaySettings.MaxDailyMinutes} minutes.");
        var s = await db.PlaySettings.FirstOrDefaultAsync(ct);
        var before = s is null ? "defaults" : Describe(s);
        if (s is null) db.PlaySettings.Add(s = new PlaySettings());
        (s.Enabled, s.DailyMinutes, s.StudyFirst, s.Leaderboard) = (r.Enabled, r.DailyMinutes, r.StudyFirst, r.Leaderboard);
        audit.Record("play.settings", "PlaySettings", s.Id, $"{before} -> {Describe(s)}");
        await db.SaveChangesAsync(ct);
    }

    private static string Describe(PlaySettings s) => $"{(s.Enabled ? "on" : "off")}, {s.DailyMinutes} min/day, study first {(s.StudyFirst ? "yes" : "no")}, leaderboard {(s.Leaderboard ? "on" : "off")}";

    private void RequireAdmin()
    {
        access.Require(Permissions.PlayManage);
        if (!access.IsAdmin) throw new ForbiddenException();
    }

    /// <summary>True when the student has studied today: attended a class, handed in an assignment or an exam, or solved a brain question.</summary>
    private async Task<bool> StudiedTodayAsync(Guid studentId, DateOnly today, string tz, CancellationToken ct)
    {
        if (await db.PuzzleAttempts.AnyAsync(a => a.StudentId == studentId && a.SolvedOn == today, ct)) return true;
        // Two days back covers every time zone; the exact day is compared after converting to the centre's clock.
        var since = clock.UtcNow.AddDays(-2);
        bool Today(DateTime utc) => DateOnly.FromDateTime(ZonedTime.ToLocal(utc, tz)) == today;
        var attended = await db.Attendance.Where(a => a.StudentId == studentId && (a.Status == AttendanceStatus.Present || a.Status == AttendanceStatus.Late))
            .Join(db.Sessions.Where(s => s.StartUtc >= since), a => a.SessionId, s => s.Id, (a, s) => s.StartUtc).ToListAsync(ct);
        if (attended.Any(Today)) return true;
        var handedIn = await db.Submissions.Where(x => x.StudentId == studentId && x.Status != SubmissionStatus.Draft && x.SubmittedAtUtc >= since).Select(x => x.SubmittedAtUtc!.Value).ToListAsync(ct);
        if (handedIn.Any(Today)) return true;
        var exams = await db.ExamAttempts.Where(x => x.StudentId == studentId && x.Status != AttemptStatus.InProgress && x.SubmittedAtUtc >= since).Select(x => x.SubmittedAtUtc!.Value).ToListAsync(ct);
        return exams.Any(Today);
    }

    /// <summary>Whether the student may play a game now. Never changes anything.</summary>
    public async Task<PlayGateDto> GateAsync(Guid studentId, CancellationToken ct)
    {
        var s = await SettingsRowAsync(ct);
        var (_, tz) = await centre.GetAsync(ct);
        var today = await centre.TodayAsync(ct);
        var used = await db.PlayDays.Where(d => d.StudentId == studentId && d.Day == today).Select(d => (int?)d.Seconds).FirstOrDefaultAsync(ct) ?? 0;
        var studied = !s.StudyFirst || await StudiedTodayAsync(studentId, today, tz, ct);
        var reason = !s.Enabled ? "Games are switched off by your centre for now."
            : !studied ? "Games open after you have studied today: attend a class, hand in an assignment, or solve one brain question."
            : s.DailyMinutes > 0 && used >= s.DailyMinutes * 60 ? $"You have used today's {s.DailyMinutes} minutes of games. They come back tomorrow."
            : null;
        return new PlayGateDto(s.Enabled, s.StudyFirst, studied, s.DailyMinutes, used, reason is null, reason);
    }

    /// <summary>
    /// Called on every game action: refuses when games are locked, and counts the time since the last action as play
    /// time (a gap over 90 seconds is a pause and counts as 90). The clock is the server's, so it cannot be skipped.
    /// </summary>
    public async Task EnterGameAsync(Guid studentId, CancellationToken ct)
    {
        var gate = await GateAsync(studentId, ct);
        if (!gate.CanPlay) throw new DomainException(gate.Reason!, "play_locked");
        var today = await centre.TodayAsync(ct);
        var now = clock.UtcNow;
        var day = await db.PlayDays.FirstOrDefaultAsync(d => d.StudentId == studentId && d.Day == today, ct);
        if (day is null)
        {
            db.PlayDays.Add(new PlayDay { StudentId = studentId, Day = today, Seconds = 0, LastBeatUtc = now });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { /* another request created today's row at the same moment: nothing lost */ }
            return;
        }
        var gap = (int)(now - day.LastBeatUtc).TotalSeconds;
        // A longer gap is a pause, but this move was still thought about: it counts as the longest gap that is play,
        // so a game cannot be played for nothing by moving slowly with the "still playing" signal switched off.
        if (gap > 0) day.Seconds += Math.Min(gap, 90);
        day.LastBeatUtc = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The game screens call this while a game is open, so time spent thinking counts too. Returns the gate afterwards.</summary>
    public async Task<PlayGateDto> BeatAsync(CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        if ((await GateAsync(me, ct)).CanPlay) await EnterGameAsync(me, ct);
        return await GateAsync(me, ct);
    }

    // ---------------- Stars ----------------

    private async Task<(int Earned, int Held)> StarsAsync(Guid studentId, CancellationToken ct)
    {
        var earned = (await db.PuzzleAttempts.Where(a => a.StudentId == studentId).SumAsync(a => (int?)a.StarsEarned, ct) ?? 0)
            + (await db.GameRounds.Where(g => g.StudentId == studentId).SumAsync(g => (int?)g.StarsEarned, ct) ?? 0);
        var held = await db.PrizeClaims.Where(c => c.StudentId == studentId && c.Status != PrizeClaimStatus.Refused).SumAsync(c => (int?)c.Stars, ct) ?? 0;
        return (earned, held);
    }

    private async Task<List<DateOnly>> DaysAsync(Guid studentId, CancellationToken ct)
    {
        var a = await db.PuzzleAttempts.Where(x => x.StudentId == studentId && x.SolvedOn != null && x.StarsEarned > 0).Select(x => x.SolvedOn!.Value).Distinct().ToListAsync(ct);
        var g = await db.GameRounds.Where(x => x.StudentId == studentId && x.StarsEarned > 0).Select(x => x.Day).Distinct().ToListAsync(ct);
        return a.Concat(g).Distinct().ToList();
    }

    private async Task<PuzzleLevel?> BandAsync(Guid studentId, CancellationToken ct)
    {
        var name = await db.Students.Where(s => s.Id == studentId).Join(db.GradeLevels, s => s.GradeLevelId, g => g.Id, (s, g) => g.Name).FirstOrDefaultAsync(ct);
        return PlayRules.Band(name);
    }

    // ---------------- The student's hub ----------------

    public async Task<PlayHubDto> HubAsync(CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        await EnsureStarterAsync(ct);
        var today = await centre.TodayAsync(ct);
        var (earned, held) = await StarsAsync(me, ct);
        var days = await DaysAsync(me, ct);
        var attempts = await db.PuzzleAttempts.Where(a => a.StudentId == me && a.Solved).Join(db.Puzzles, a => a.PuzzleId, p => p.Id, (a, p) => new { p.Kind, a.SolvedOn, a.StarsEarned }).ToListAsync(ct);
        var rounds = await db.GameRounds.Where(g => g.StudentId == me).Select(g => new { g.Game, g.Level, g.Day, g.Finished, g.Won, g.StarsEarned }).ToListAsync(ct);
        var won = rounds.Where(r => r.StarsEarned > 0 && r.Won).ToList();
        var stats = new PlayStats(earned, PlayRules.BestStreak(days), attempts.Count(a => a.Kind != PuzzleKind.VideoQuiz), attempts.Count(a => a.Kind == PuzzleKind.VideoQuiz),
            won.Count(r => r.Game == GameKind.Sudoku), won.Count(r => r.Game is GameKind.WordSearch or GameKind.WordGuess), won.Count(r => r.Game == GameKind.Chess), won.Count(r => r.Level == 3));
        var band = await BandAsync(me, ct);
        var open = (await db.Puzzles.Where(p => p.IsPublished && !db.PuzzleAttempts.Any(a => a.PuzzleId == p.Id && a.StudentId == me && (a.Solved || a.Revealed)))
            .Select(p => new { p.Kind, p.Level }).ToListAsync(ct)).Where(p => PlayRules.Suits(p.Level, band)).ToList();
        var settings = await SettingsRowAsync(ct);
        return new PlayHubDto(earned, earned - held, PlayRules.Streak(days, today), stats.BestStreak,
            attempts.Where(a => a.SolvedOn == today).Sum(a => a.StarsEarned) + rounds.Where(r => r.Day == today).Sum(r => r.StarsEarned),
            await GateAsync(me, ct), PlayRules.Badges(stats).Select(b => new PlayBadgeDto(b.Key, b.Name, b.How, b.Earned)).ToList(),
            rounds.Where(r => r.Day == today).Select(r => new GameTileDto(r.Game, r.Level, r.Finished, r.Won, r.StarsEarned)).ToList(),
            settings.Leaderboard, settings.Leaderboard ? await LeadersAsync(me, today, ct) : [],
            open.Count(p => p.Kind == PuzzleKind.Teaser), open.Count(p => p.Kind == PuzzleKind.Maths), open.Count(p => p.Kind == PuzzleKind.VideoQuiz),
            await db.Prizes.CountAsync(p => p.IsActive, ct));
    }

    /// <summary>This week's top ten (Monday to today) and the student's own line: first names and stars only.</summary>
    private async Task<List<LeaderRowDto>> LeadersAsync(Guid me, DateOnly today, CancellationToken ct)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var active = db.Students.Where(s => s.Status != PersonStatus.Archived).Select(s => s.Id);
        var a = await db.PuzzleAttempts.Where(x => x.SolvedOn >= monday && x.StarsEarned > 0 && active.Contains(x.StudentId)).GroupBy(x => x.StudentId)
            .Select(g => new { Id = g.Key, Stars = g.Sum(x => x.StarsEarned) }).ToListAsync(ct);
        var r = await db.GameRounds.Where(x => x.Day >= monday && x.StarsEarned > 0 && active.Contains(x.StudentId)).GroupBy(x => x.StudentId)
            .Select(g => new { Id = g.Key, Stars = g.Sum(x => x.StarsEarned) }).ToListAsync(ct);
        var totals = a.Concat(r).GroupBy(x => x.Id).Select(g => (Id: g.Key, Stars: g.Sum(x => x.Stars))).OrderByDescending(x => x.Stars).ThenBy(x => x.Id).ToList();
        var shown = totals.Take(10).ToList();
        var mine = totals.FindIndex(x => x.Id == me);
        if (mine >= 10) shown.Add(totals[mine]);
        var ids = shown.Select(x => x.Id).ToList();
        var names = await db.Users.Where(u => u.TenantId == user.TenantId && ids.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return shown.Select(x => new LeaderRowDto(totals.IndexOf(x) + 1, PlayRules.FirstName(names.GetValueOrDefault(x.Id, "Student")), x.Stars, x.Id == me)).ToList();
    }

    // ---------------- Brain questions (student) ----------------

    private static List<PuzzleQuestion> Questions(Puzzle p) => JsonSerializer.Deserialize<List<PuzzleQuestion>>(p.QuestionsJson, Json) ?? [];

    public async Task<List<PuzzleCardDto>> PuzzlesAsync(PuzzleKind? kind, CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        await EnsureStarterAsync(ct);
        var band = await BandAsync(me, ct);
        var q = db.Puzzles.Where(p => p.IsPublished);
        if (kind is { } k) q = q.Where(p => p.Kind == k);
        var rows = await q.OrderBy(p => p.Stars).ThenBy(p => p.Title).Select(p => new { p.Id, p.Kind, p.Title, p.Level, p.Stars, HasVideo = p.VideoUrl != null }).Take(500).ToListAsync(ct);
        var mine = await db.PuzzleAttempts.Where(a => a.StudentId == me).ToDictionaryAsync(a => a.PuzzleId, ct);
        return rows.Where(p => PlayRules.Suits(p.Level, band) || mine.ContainsKey(p.Id))
            .Select(p => { var a = mine.GetValueOrDefault(p.Id); return new PuzzleCardDto(p.Id, p.Kind, p.Title, p.Level, p.Stars, a?.Solved ?? false, a?.Revealed ?? false, a?.StarsEarned ?? 0, p.HasVideo); })
            .OrderBy(p => p.Solved || p.Revealed).ThenBy(p => p.Stars).ThenBy(p => p.Title).ToList();
    }

    private async Task<Puzzle> PublishedAsync(Guid id, CancellationToken ct) =>
        await db.Puzzles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.IsPublished, ct) ?? throw new NotFoundException("Puzzle");

    private static PuzzleViewDto View(Puzzle p, PuzzleAttempt? a)
    {
        var done = a is { Solved: true } or { Revealed: true };
        return new PuzzleViewDto(p.Id, p.Kind, p.Title, p.Body, p.VideoUrl, p.Level, p.Stars, p.Hint is not null, a is { HintUsed: true } || done ? p.Hint : null, a?.Tries ?? 0,
            a?.Solved ?? false, a?.Revealed ?? false, a?.StarsEarned ?? 0, !done && (a?.Tries ?? 0) >= TriesBeforeReveal,
            Questions(p).Select(q => new PuzzleQuestionDto(q.Prompt, q.Kind, q.Options, done ? q.Answer.Split('|')[0] : null, done ? q.Explanation : null)).ToList());
    }

    public async Task<PuzzleViewDto> PuzzleAsync(Guid id, CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        var p = await PublishedAsync(id, ct);
        return View(p, await db.PuzzleAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.PuzzleId == id && a.StudentId == me, ct));
    }

    private async Task<PuzzleAttempt> AttemptAsync(Guid puzzleId, Guid me, CancellationToken ct)
    {
        var a = await db.PuzzleAttempts.FirstOrDefaultAsync(x => x.PuzzleId == puzzleId && x.StudentId == me, ct);
        if (a is not null) return a;
        db.PuzzleAttempts.Add(a = new PuzzleAttempt { PuzzleId = puzzleId, StudentId = me });
        return a;
    }

    /// <summary>Shows the hint; solving afterwards earns one star less.</summary>
    public async Task<PuzzleViewDto> HintAsync(Guid id, CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        var p = await PublishedAsync(id, ct);
        if (p.Hint is null) throw new DomainException("This one has no hint.", "no_hint");
        var a = await AttemptAsync(id, me, ct);
        if (!a.Solved && !a.Revealed) a.HintUsed = true;
        await SaveAttemptAsync(ct);
        return View(p, a);
    }

    /// <summary>Checks the answers. Every question must be right; the reply says which ones were, never what the answer is.</summary>
    public async Task<SubmitPuzzleResponse> SubmitAsync(Guid id, SubmitPuzzleRequest r, CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        var p = await PublishedAsync(id, ct);
        var questions = Questions(p);
        if (r.Answers is null || r.Answers.Count != questions.Count) throw RequestValidationException.For("answers", "Answer every question.");
        var a = await AttemptAsync(id, me, ct);
        if (a.Solved || a.Revealed) return new SubmitPuzzleResponse(a.Solved, questions.Select(_ => a.Solved).ToList(), a.StarsEarned, View(p, a));
        var correct = questions.Select((q, i) => PlayRules.IsCorrect(q, r.Answers[i])).ToList();
        a.Tries++;
        if (correct.All(c => c))
        {
            a.Solved = true;
            a.StarsEarned = PlayRules.PuzzleStars(p.Stars, a.HintUsed, false, wrongTries: a.Tries - 1);
            a.SolvedAtUtc = clock.UtcNow;
            a.SolvedOn = await centre.TodayAsync(ct);
        }
        await SaveAttemptAsync(ct);
        return new SubmitPuzzleResponse(a.Solved, correct, a.StarsEarned, View(p, a));
    }

    /// <summary>Gives up: the answer and the explanation are shown and the puzzle earns no stars.</summary>
    public async Task<PuzzleViewDto> RevealAsync(Guid id, CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        var p = await PublishedAsync(id, ct);
        var a = await AttemptAsync(id, me, ct);
        if (!a.Solved && !a.Revealed)
        {
            if (a.Tries < TriesBeforeReveal) throw new DomainException($"Try {TriesBeforeReveal} times before looking at the answer.", "too_early");
            a.Revealed = true;
            await SaveAttemptAsync(ct);
        }
        return View(p, a);
    }

    private async Task SaveAttemptAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new DomainException("That was sent twice. Open the puzzle again.", "attempt_conflict"); }
    }

    // ---------------- Prizes (student) ----------------

    public async Task<StudentPrizesDto> MyPrizesAsync(CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        var (earned, held) = await StarsAsync(me, ct);
        var prizes = await db.Prizes.Where(p => p.IsActive).OrderBy(p => p.Stars).ThenBy(p => p.Name).ToListAsync(ct);
        var mine = await db.PrizeClaims.Where(c => c.StudentId == me).OrderByDescending(c => c.CreatedAtUtc).Take(50).ToListAsync(ct);
        return new StudentPrizesDto(earned - held, prizes.Select(p => new StudentPrizeDto(p.Id, p.Name, p.Description, p.Stars, earned - held >= p.Stars)).ToList(),
            mine.Select(c => new PrizeClaimDto(c.Id, c.StudentId, "", c.PrizeName, c.Stars, c.Status, c.CreatedAtUtc, c.Note)).ToList());
    }

    /// <summary>
    /// Asks for a prize and holds its stars. The balance is checked again after saving, so two requests sent at the same
    /// moment cannot spend the same stars: the one that would overdraw is taken back.
    /// </summary>
    public async Task<Guid> ClaimAsync(Guid prizeId, CancellationToken ct)
    {
        var me = await StudentAsync(ct);
        var prize = await db.Prizes.FirstOrDefaultAsync(p => p.Id == prizeId && p.IsActive, ct) ?? throw new NotFoundException("Prize");
        var (earned, held) = await StarsAsync(me, ct);
        if (earned - held < prize.Stars) throw new DomainException($"You need {prize.Stars - (earned - held)} more stars for this.", "not_enough_stars");
        var claim = new PrizeClaim { PrizeId = prize.Id, StudentId = me, PrizeName = prize.Name, Stars = prize.Stars, Status = PrizeClaimStatus.Requested };
        db.PrizeClaims.Add(claim);
        await db.SaveChangesAsync(ct);
        (earned, held) = await StarsAsync(me, ct);
        if (held > earned)
        {
            db.PrizeClaims.Remove(claim);
            await db.SaveChangesAsync(ct);
            throw new DomainException("You do not have enough stars for this.", "not_enough_stars");
        }
        var admins = await db.Users.Where(u => u.TenantId == user.TenantId && u.IsActive && u.Role == UserRole.InstitutionAdmin).Select(u => u.Id).ToListAsync(ct);
        var name = await db.Users.Where(u => u.Id == me).Select(u => u.FullName).FirstAsync(ct);
        await notifications.NotifyAsync(admins, NotificationType.PrizeAnswered, "Prize asked for", $"{name} asks for \"{prize.Name}\" ({prize.Stars} stars).", "/play/manage?tab=prizes", $"prize-asked:{claim.Id}", ct);
        await db.SaveChangesAsync(ct);
        return claim.Id;
    }

    // ---------------- Teachers and the admin: puzzles ----------------

    public async Task<List<PuzzleEditDto>> ManageListAsync(PuzzleKind? kind, CancellationToken ct)
    {
        access.Require(Permissions.PlayManage);
        await EnsureStarterAsync(ct);
        var q = db.Puzzles.AsNoTracking();
        if (kind is { } k) q = q.Where(p => p.Kind == k);
        var rows = await q.OrderBy(p => p.BuiltInKey != null).ThenBy(p => p.Level).ThenBy(p => p.Title).Take(1000).ToListAsync(ct);
        var ids = rows.Select(p => p.CreatedByUserId).Distinct().ToList();
        var authors = await db.Users.Where(u => u.TenantId == user.TenantId && ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var solved = await db.PuzzleAttempts.Where(a => a.Solved).GroupBy(a => a.PuzzleId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        return rows.Select(p => new PuzzleEditDto(p.Id, p.Kind, p.Title, p.Body, p.VideoUrl, p.Level, p.Stars, p.Hint, p.IsPublished, p.BuiltInKey is not null, CanEdit(p),
            p.BuiltInKey is not null ? "Starter set" : authors.GetValueOrDefault(p.CreatedByUserId), solved.GetValueOrDefault(p.Id), Questions(p))).ToList();
    }

    /// <summary>The admin changes any puzzle; a teacher only the ones they wrote.</summary>
    private bool CanEdit(Puzzle p) => access.IsAdmin || (p.BuiltInKey is null && p.CreatedByUserId == user.UserId);

    public async Task<Guid> SavePuzzleAsync(Guid? id, SavePuzzleRequest r, CancellationToken ct)
    {
        access.Require(Permissions.PlayManage);
        if (!Enum.IsDefined(r.Kind)) throw RequestValidationException.For("kind", "Choose what kind of puzzle this is.");
        if (!Enum.IsDefined(r.Level)) throw RequestValidationException.For("level", "Choose which classes it is for.");
        if (r.Stars is < 1 or > 3) throw RequestValidationException.For("stars", "Choose 1, 2 or 3 stars.");
        var questions = (r.Questions ?? []).Select(q => new PuzzleQuestion((q.Prompt ?? "").Trim(), q.Kind,
            q.Kind == AnswerKind.Choice ? (q.Options ?? []).Select(o => (o ?? "").Trim()).Where(o => o.Length > 0).ToList() : [], (q.Answer ?? "").Trim(),
            string.IsNullOrWhiteSpace(q.Explanation) ? null : q.Explanation.Trim())).ToList();
        if (questions.Any(q => !Enum.IsDefined(q.Kind) || q.Prompt.Length > 500 || q.Answer.Length > 200 || (q.Explanation?.Length ?? 0) > 1000 || q.Options.Any(o => o.Length > 200)))
            throw RequestValidationException.For("questions", "A question, an option or an explanation is too long.");
        try { PlayRules.Validate(questions); }
        catch (DomainException ex) { throw RequestValidationException.For("questions", ex.Message); }
        var video = Text.OptionalUrl(r.VideoUrl, "videoUrl");
        if (r.Kind == PuzzleKind.VideoQuiz && video is null) throw RequestValidationException.For("videoUrl", "A video quiz needs the link to its video.");
        if (video is { Length: > 500 }) throw RequestValidationException.For("videoUrl", "The link is too long.");

        Puzzle p;
        if (id is { } pid)
        {
            p = await db.Puzzles.FirstOrDefaultAsync(x => x.Id == pid, ct) ?? throw new NotFoundException("Puzzle");
            if (!CanEdit(p)) throw new ForbiddenException("You can change only the puzzles you wrote.");
        }
        else db.Puzzles.Add(p = new Puzzle { CreatedByUserId = user.UserId });
        (p.Kind, p.Title, p.Body, p.VideoUrl, p.Level, p.Stars, p.Hint, p.IsPublished) =
            (r.Kind, Text.Required(r.Title, "title", 150), Text.Optional(r.Body, "body", 4000) ?? "", video, r.Level, r.Stars, Text.Optional(r.Hint, "hint", 500), r.IsPublished);
        p.QuestionsJson = JsonSerializer.Serialize(questions, Json);
        audit.Record(id is null ? "play.puzzle_added" : "play.puzzle_updated", "Puzzle", p.Id, $"{r.Kind} · {p.Title} · {(p.IsPublished ? "published" : "hidden")}");
        await db.SaveChangesAsync(ct);
        return p.Id;
    }

    /// <summary>
    /// Deletes a puzzle of the centre's own (students keep the stars they earned from other puzzles; this one's attempts
    /// go with it). A starter puzzle is hidden instead, so it is not added again.
    /// </summary>
    public async Task DeletePuzzleAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.PlayManage);
        var p = await db.Puzzles.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Puzzle");
        if (!CanEdit(p)) throw new ForbiddenException("You can delete only the puzzles you wrote.");
        if (p.BuiltInKey is not null) throw new DomainException("A starter puzzle cannot be deleted. Hide it instead.", "builtin_puzzle");
        if (await db.PuzzleAttempts.AnyAsync(a => a.PuzzleId == id && a.StarsEarned > 0, ct))
            throw new DomainException("Students have earned stars from this puzzle. Hide it instead, so they keep their stars.", "puzzle_has_stars");
        db.Puzzles.Remove(p);
        audit.Record("play.puzzle_deleted", "Puzzle", id, $"{p.Kind} · {p.Title}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Adds the starter set once per institute. Safe to call any number of times, also at the same moment.</summary>
    public async Task EnsureStarterAsync(CancellationToken ct)
    {
        var have = await db.Puzzles.Where(p => p.BuiltInKey != null).Select(p => p.BuiltInKey!).ToListAsync(ct);
        var missing = StarterPuzzles.All.Where(s => !have.Contains(s.Key)).ToList();
        if (missing.Count == 0) return;
        var added = missing.Select(s => new Puzzle
        {
            Kind = s.Kind,
            Level = s.Level,
            Stars = s.Stars,
            Title = s.Title,
            Body = s.Body,
            Hint = s.Hint,
            BuiltInKey = s.Key,
            IsPublished = true,
            CreatedByUserId = user.UserId,
            QuestionsJson = JsonSerializer.Serialize(new[] { s.Question }, Json),
        }).ToList();
        db.Puzzles.AddRange(added);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // Someone else added the set at the same moment (unique key): drop ours.
            foreach (var p in added) db.Puzzles.Remove(p);
            await db.SaveChangesAsync(ct);
        }
    }

    // ---------------- The admin: prizes and requests ----------------

    public async Task<List<PrizeDto>> PrizesAsync(CancellationToken ct)
    {
        RequireAdmin();
        var claims = await db.PrizeClaims.GroupBy(c => c.PrizeId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        return (await db.Prizes.OrderByDescending(p => p.IsActive).ThenBy(p => p.Stars).ThenBy(p => p.Name).ToListAsync(ct))
            .Select(p => new PrizeDto(p.Id, p.Name, p.Description, p.Stars, p.IsActive, claims.GetValueOrDefault(p.Id))).ToList();
    }

    public async Task<Guid> SavePrizeAsync(Guid? id, SavePrizeRequest r, CancellationToken ct)
    {
        RequireAdmin();
        if (r.Stars is < 1 or > 100_000) throw RequestValidationException.For("stars", "Enter how many stars it costs.");
        Prize p;
        if (id is { } pid) p = await db.Prizes.FirstOrDefaultAsync(x => x.Id == pid, ct) ?? throw new NotFoundException("Prize");
        else db.Prizes.Add(p = new Prize());
        (p.Name, p.Description, p.Stars, p.IsActive) = (Text.Required(r.Name, "name", 100), Text.Optional(r.Description, "description", 300), r.Stars, r.IsActive);
        audit.Record(id is null ? "play.prize_added" : "play.prize_updated", "Prize", p.Id, $"{p.Name} · {p.Stars} stars · {(p.IsActive ? "on" : "off")}");
        await db.SaveChangesAsync(ct);
        return p.Id;
    }

    /// <summary>Deletes a prize nobody asked for; one that was asked for is switched off instead, so the requests stay on record.</summary>
    public async Task DeletePrizeAsync(Guid id, CancellationToken ct)
    {
        RequireAdmin();
        var p = await db.Prizes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Prize");
        if (await db.PrizeClaims.AnyAsync(c => c.PrizeId == id, ct))
        {
            p.IsActive = false;
            audit.Record("play.prize_updated", "Prize", id, $"{p.Name} · switched off (it has requests)");
        }
        else
        {
            db.Prizes.Remove(p);
            audit.Record("play.prize_deleted", "Prize", id, p.Name);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<PrizeClaimDto>> ClaimsAsync(PrizeClaimStatus? status, CancellationToken ct)
    {
        RequireAdmin();
        var q = db.PrizeClaims.Where(c => db.Students.Any(s => s.Id == c.StudentId && s.Status != PersonStatus.Archived));
        if (status is { } st) q = q.Where(c => c.Status == st);
        var rows = await q.OrderBy(c => c.Status).ThenByDescending(c => c.CreatedAtUtc).Take(300).ToListAsync(ct);
        var ids = rows.Select(c => c.StudentId).Distinct().ToList();
        var names = await db.Users.Where(u => u.TenantId == user.TenantId && ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(c => new PrizeClaimDto(c.Id, c.StudentId, names.GetValueOrDefault(c.StudentId, "—"), c.PrizeName, c.Stars, c.Status, c.CreatedAtUtc, c.Note)).ToList();
    }

    /// <summary>Marks a request as given, or refuses it (the stars go back to the student). Decided once.</summary>
    public async Task DecideClaimAsync(Guid id, DecideClaimRequest r, CancellationToken ct)
    {
        RequireAdmin();
        var c = await db.PrizeClaims.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Request");
        if (c.Status != PrizeClaimStatus.Requested) throw new DomainException("This request is already answered.", "claim_closed");
        (c.Status, c.Note, c.DecidedByUserId, c.DecidedAtUtc) = (r.Give ? PrizeClaimStatus.Given : PrizeClaimStatus.Refused, Text.Optional(r.Note, "note", 300), user.UserId, clock.UtcNow);
        audit.Record("play.prize_decided", "PrizeClaim", id, $"{c.PrizeName} · {c.Stars} stars · {c.Status}");
        await notifications.NotifyAsync([c.StudentId], NotificationType.PrizeAnswered, r.Give ? "Your prize is ready" : "Prize request refused",
            r.Give ? $"\"{c.PrizeName}\" is yours. Collect it from the office." : $"\"{c.PrizeName}\" was not given and your {c.Stars} stars are back.{(c.Note is { } n ? " " + n : "")}",
            "/play/prizes", $"prize-answered:{id}", ct);
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Teachers and the admin: how students are doing ----------------

    /// <summary>Stars per student: every student for the admin, the teacher's own students for a teacher. Deleted students are left out.</summary>
    public async Task<List<StudentStarsDto>> StudentsAsync(CancellationToken ct)
    {
        access.Require(Permissions.PlayManage);
        var visible = await access.VisibleStudentIdsAsync(ct);
        var students = await db.Students.Where(s => s.Status != PersonStatus.Archived && visible.Contains(s.Id))
            .Select(s => new { s.Id, Name = s.User!.FullName, Class = db.GradeLevels.Where(g => g.Id == s.GradeLevelId).Select(g => g.Name).FirstOrDefault() }).ToListAsync(ct);
        var ids = students.Select(s => s.Id).ToList();
        var attempts = await db.PuzzleAttempts.Where(a => ids.Contains(a.StudentId) && a.Solved).Select(a => new { a.StudentId, a.StarsEarned, a.SolvedOn }).ToListAsync(ct);
        var rounds = await db.GameRounds.Where(g => ids.Contains(g.StudentId) && g.StarsEarned > 0).Select(g => new { g.StudentId, g.StarsEarned, g.Day }).ToListAsync(ct);
        var spent = await db.PrizeClaims.Where(c => ids.Contains(c.StudentId) && c.Status != PrizeClaimStatus.Refused).GroupBy(c => c.StudentId)
            .Select(g => new { g.Key, N = g.Sum(c => c.Stars) }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        var today = await centre.TodayAsync(ct);
        return students.Select(s =>
        {
            var a = attempts.Where(x => x.StudentId == s.Id).ToList();
            var g = rounds.Where(x => x.StudentId == s.Id).ToList();
            var days = a.Where(x => x.SolvedOn is not null && x.StarsEarned > 0).Select(x => x.SolvedOn!.Value).Concat(g.Select(x => x.Day)).Distinct().ToList();
            return new StudentStarsDto(s.Id, s.Name, s.Class, a.Sum(x => x.StarsEarned) + g.Sum(x => x.StarsEarned), spent.GetValueOrDefault(s.Id), PlayRules.Streak(days, today),
                a.Count, g.Count, days.Count == 0 ? null : days.Max());
        }).OrderByDescending(s => s.Stars).ThenBy(s => s.Name).ToList();
    }
}
