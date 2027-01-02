using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Domain.Play;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Play &amp; learn (owner request 2026-12-22): students solve brain questions and play the day's games for stars, the
/// server decides every result and never sends an answer early, stars are earned once, games obey the centre's rules
/// (on/off, study first, minutes a day), stars buy prizes exactly once, and only students play while only teachers and
/// the admin manage.
/// </summary>
public sealed class PlayTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(Client Student, Guid Id)> StudentAsync(Client admin, string name)
    {
        var tag = Tag();
        var email = $"play-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"PL-{tag}", null, null, "Asia/Dubai"));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, "PlayPass123"));
        return (await api.LoginAsync(email, "PlayPass123"), created.Id);
    }

    private static Task Rules(Client admin, bool enabled = true, int minutes = 30, bool studyFirst = false, bool leaderboard = true) =>
        admin.Put("play/manage/settings", new PlaySettingsDto(enabled, minutes, studyFirst, leaderboard));

    private static async Task<Guid> PuzzleAsync(Client author, string tag, int stars = 3, string? hint = "Think of the tens.") =>
        (await author.Post<IdResponse>("play/manage/puzzles", new SavePuzzleRequest(PuzzleKind.Teaser, $"Riddle {tag}", "A made-up riddle for the test.", null, PuzzleLevel.Everyone, stars, hint, true,
        [
            new PuzzleQuestion("How many?", AnswerKind.Number, [], "4217", $"Because-{tag}"),
            new PuzzleQuestion("Which day?", AnswerKind.Choice, ["Monday", "Tuesday", "Friday"], "Tuesday"),
        ]))).Id;

    private static async Task<int> Solve(Client student, Guid puzzle) =>
        (await student.Post<SubmitPuzzleResponse>($"play/puzzles/{puzzle}/answer", new SubmitPuzzleRequest(["4217", "Tuesday"]))).StarsEarned;

    private static async Task Locked(Client student, string path)
    {
        var r = await student.GetRaw(path);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Equal("play_locked", await Client.Code(r));
    }

    [Fact]
    public async Task A_brain_question_gives_stars_once_and_never_shows_its_answer_early()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        await Rules(admin);
        var tag = Tag();
        var id = await PuzzleAsync(admin, tag);
        var (student, _) = await StudentAsync(admin, "Solver");

        Assert.Contains(await student.Get<List<PuzzleCardDto>>("play/puzzles"), p => p.Id == id && !p.Solved);
        var before = await student.Get<PlayHubDto>("play/hub");
        Assert.Equal(0, before.Stars);

        // Nothing that gives the answer away is sent while it is unsolved: not the answers, the explanation or the hint.
        async Task NoLeak(string body)
        {
            Assert.DoesNotContain("4217", body);
            Assert.DoesNotContain($"Because-{tag}", body);
            await Task.CompletedTask;
        }
        var raw = await (await student.GetRaw($"play/puzzles/{id}")).Content.ReadAsStringAsync();
        await NoLeak(raw);
        Assert.DoesNotContain("Think of the tens.", raw);
        await NoLeak(await (await student.GetRaw("play/puzzles")).Content.ReadAsStringAsync());

        // A wrong try says which question was wrong and still shows nothing; the answer cannot be shown before three tries.
        var wrongRaw = await student.PostRaw($"play/puzzles/{id}/answer", new SubmitPuzzleRequest(["1", "Tuesday"]));
        await NoLeak(await wrongRaw.Content.ReadAsStringAsync());
        var wrong = (await wrongRaw.Content.ReadFromJsonAsync<SubmitPuzzleResponse>(ApiFixture.Json))!;
        Assert.False(wrong.Solved);
        Assert.Equal([false, true], wrong.Correct);
        Assert.Equal(1, wrong.Puzzle.Tries);
        var early = await student.PostRaw($"play/puzzles/{id}/reveal", null);
        Assert.Equal("too_early", await Client.Code(early));
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostRaw($"play/puzzles/{id}/answer", new SubmitPuzzleRequest(["4217"]))).StatusCode);

        // The hint costs one star. Solving shows the answers and the explanation, and earns the stars once.
        Assert.Equal("Think of the tens.", (await student.Post<PuzzleViewDto>($"play/puzzles/{id}/hint", null)).Hint);
        Assert.Equal(2, await Solve(student, id));
        var solved = await student.Get<PuzzleViewDto>($"play/puzzles/{id}");
        Assert.True(solved.Solved);
        Assert.Equal("4217", solved.Questions[0].Answer);
        Assert.Equal($"Because-{tag}", solved.Questions[0].Explanation);
        await Solve(student, id);
        var after = await student.Get<PlayHubDto>("play/hub");
        Assert.Equal(2, after.Stars);
        Assert.Equal(2, after.StarsToday);
        Assert.Equal(1, after.Streak);
        Assert.Contains(after.Badges, b => b.Key == "first" && b.Earned);

        // Shown answers earn nothing: three wrong tries, look at the answer, then "solve" it.
        var second = await PuzzleAsync(admin, Tag());
        var (other, _) = await StudentAsync(admin, "Peeker");
        for (var i = 0; i < 3; i++) await other.Post<SubmitPuzzleResponse>($"play/puzzles/{second}/answer", new SubmitPuzzleRequest(["1", "Monday"]));
        var shown = await other.Post<PuzzleViewDto>($"play/puzzles/{second}/reveal", null);
        Assert.True(shown.Revealed);
        Assert.Equal("4217", shown.Questions[0].Answer);
        Assert.Equal(0, await Solve(other, second));
        Assert.Equal(0, (await other.Get<PlayHubDto>("play/hub")).Stars);

        // A hidden puzzle is not offered and cannot be opened.
        var edit = (await admin.Get<List<PuzzleEditDto>>("play/manage/puzzles")).Single(p => p.Id == second);
        await admin.Put($"play/manage/puzzles/{second}", new SavePuzzleRequest(edit.Kind, edit.Title, edit.Body, null, edit.Level, edit.Stars, edit.Hint, false, edit.Questions));
        Assert.DoesNotContain(await student.Get<List<PuzzleCardDto>>("play/puzzles"), p => p.Id == second);
        Assert.Equal(HttpStatusCode.NotFound, (await student.GetRaw($"play/puzzles/{second}")).StatusCode);
    }

    [Fact]
    public async Task The_starter_set_is_there_once_and_cannot_be_deleted()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var first = (await admin.Get<List<PuzzleEditDto>>("play/manage/puzzles")).Where(p => p.BuiltIn).ToList();
        var again = (await admin.Get<List<PuzzleEditDto>>("play/manage/puzzles")).Where(p => p.BuiltIn).ToList();
        Assert.True(first.Count >= 30, $"{first.Count} starter puzzles");
        Assert.Equal(first.Count, again.Count);
        Assert.Equal(first.Count, first.Select(p => p.Title).Distinct().Count());
        var boat = Assert.Single(first, p => p.Title == "The boat and the river");
        Assert.Equal("5", boat.Questions[0].Answer);
        var r = await admin.DeleteRaw($"play/manage/puzzles/{boat.Id}");
        Assert.Equal("builtin_puzzle", await Client.Code(r));
        Assert.Contains(first, p => p.Kind == PuzzleKind.Maths && p.Level == PuzzleLevel.Junior);
        Assert.Contains(first, p => p.Kind == PuzzleKind.Maths && p.Level == PuzzleLevel.Senior);
    }

    [Fact]
    public async Task Each_game_is_decided_by_the_server_and_its_stars_are_earned_once_a_day()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        await Rules(admin);
        var (student, _) = await StudentAsync(admin, "Player");
        // The centre's "today" can differ from the UTC date: find the day whose puzzle the server served.
        var days = new[] { 0, 1, -1 }.Select(d => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(d)).ToList();

        // Sudoku: an unfinished or wrong grid wins nothing; the right grid wins once.
        var sudoku = await student.Get<SudokuDto>("play/sudoku?level=2");
        var grid = days.Select(d => Sudoku.Generate($"Sudoku:2:{d:yyyyMMdd}:{student.UserId:N}", 2)).Single(p => p.GivensText == sudoku.Givens);
        var day = days.Single(d => Sudoku.Generate($"Sudoku:2:{d:yyyyMMdd}:{student.UserId:N}", 2).GivensText == sudoku.Givens);
        Assert.Equal(81, sudoku.Givens.Length);
        Assert.Null(sudoku.Solution);
        Assert.False((await student.Post<GameResultDto>("play/sudoku", new SudokuSubmit(2, sudoku.Givens.Replace('0', '1')))).Won);
        var won = await student.Post<GameResultDto>("play/sudoku", new SudokuSubmit(2, string.Concat(grid.Solution)));
        Assert.True(won.Won);
        Assert.Equal(2, won.StarsEarned);
        await student.Post<GameResultDto>("play/sudoku", new SudokuSubmit(2, string.Concat(grid.Solution)));
        Assert.Equal(2, (await student.Get<PlayHubDto>("play/hub")).Stars);
        var done = await student.Get<SudokuDto>("play/sudoku?level=2");
        Assert.True(done.Finished);
        Assert.Equal(string.Concat(grid.Solution), done.Solution);   // shown only once it is solved
        Assert.Equal(HttpStatusCode.BadRequest, (await student.GetRaw("play/sudoku?level=9")).StatusCode);

        // Word search: the server says which word a line is; every word must be found.
        var search = await student.Get<WordSearchDto>("play/word-search?level=1");
        var hidden = WordSearch.Generate($"WordSearch:1:{day:yyyyMMdd}:{student.UserId:N}", 1);
        Assert.Equal(hidden.Rows, search.Rows);
        var lines = hidden.Placements.Select(w => new WordLine(w.Row, w.Col, w.Row + w.StepRow * (w.Word.Length - 1), w.Col + w.StepCol * (w.Word.Length - 1))).ToList();
        Assert.Equal(hidden.Placements[0].Word, (await student.Post<WordSearchFound>("play/word-search/check", new WordSearchCheck(1, lines[0]))).Word);
        Assert.Null((await student.Post<WordSearchFound>("play/word-search/check", new WordSearchCheck(1, new WordLine(0, 0, 0, 0)))).Word);
        Assert.False((await student.Post<GameResultDto>("play/word-search", new WordSearchSubmit(1, lines.Skip(1).ToList()))).Won);
        Assert.Equal(1, (await student.Post<GameResultDto>("play/word-search", new WordSearchSubmit(1, lines))).StarsEarned);

        // Guess the word: the word is never sent while the round is open.
        var answer = WordGuess.Pick($"WordGuess:3:{day:yyyyMMdd}:{student.UserId:N}", 3); // each student has their own hidden word
        var miss = answer == "SCHOOL" ? "LESSON" : "SCHOOL";
        var open = await student.PostRaw("play/word-guess", new GuessRequest(3, miss));
        var openBody = await open.Content.ReadAsStringAsync();
        Assert.DoesNotContain(answer, openBody);
        var row = (await open.Content.ReadFromJsonAsync<WordGuessDto>(ApiFixture.Json))!;
        Assert.False(row.Finished);
        Assert.Equal(WordGuess.Mark(answer, miss), row.Guesses.Single().Marks);
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostRaw("play/word-guess", new GuessRequest(3, "AB1"))).StatusCode);
        var right = await student.Post<WordGuessDto>("play/word-guess", new GuessRequest(3, answer.ToLowerInvariant()));
        Assert.True(right.Won);
        Assert.Equal(answer, right.Answer);
        Assert.Equal(3, right.StarsEarned);

        // Six wrong guesses end the round with no stars and show the word.
        var easy = WordGuess.Pick($"WordGuess:1:{day:yyyyMMdd}:{student.UserId:N}", 1); // each student has their own hidden word
        var wrongWord = easy == "BOOK" ? "DESK" : "BOOK";
        WordGuessDto lost = null!;
        for (var i = 0; i < PlayRules.MaxGuesses; i++) lost = await student.Post<WordGuessDto>("play/word-guess", new GuessRequest(1, wrongWord));
        Assert.True(lost.Finished && !lost.Won);
        Assert.Equal(easy, lost.Answer);
        Assert.Equal(0, lost.StarsEarned);
        var late = await student.Post<WordGuessDto>("play/word-guess", new GuessRequest(1, easy));   // the right word after the round is over changes nothing
        Assert.Equal((false, 0, PlayRules.MaxGuesses), (late.Won, late.StarsEarned, late.Guesses.Count));

        // Chess: the student is white, only legal moves are played and the server answers each one.
        var chess = await student.Get<ChessDto>("play/chess?level=1");
        Assert.Equal("rnbqkbnrpppppppp................................PPPPPPPPRNBQKBNR", chess.Board);
        Assert.True(chess.YourMove);
        Assert.Equal(20, chess.LegalMoves.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostRaw("play/chess/move", new ChessMoveRequest(1, "e2e5"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostRaw("play/chess/move", new ChessMoveRequest(1, "e7e5"))).StatusCode);
        var moved = await student.Post<ChessDto>("play/chess/move", new ChessMoveRequest(1, "e2e4"));
        Assert.Equal(2, moved.MovesPlayed);
        Assert.True(moved.YourMove);
        Assert.Equal('P', moved.Board[4 * 8 + 4]);
        Assert.Equal(2, (await student.Get<ChessDto>("play/chess?level=1")).MovesPlayed);
        Assert.Equal(0, (await student.Post<ChessDto>("play/chess/new?level=1", null)).MovesPlayed);

        // Everything adds up once: 2 (Sudoku, medium) + 1 (word search, easy) + 3 (guess the word, hard).
        var hub = await student.Get<PlayHubDto>("play/hub");
        Assert.Equal(6, hub.Stars);
        Assert.Contains(hub.Today, t => t.Game == GameKind.Sudoku && t.Level == 2 && t.Won && t.StarsEarned == 2);
        Assert.Contains(hub.Badges, b => b.Key == "hard" && b.Earned);
        var me = Assert.Single(hub.Leaders, l => l.Me);
        Assert.Equal(6, me.Stars);
        Assert.All(hub.Leaders, l => Assert.DoesNotContain(' ', l.FirstName));

        // The teacher's and admin's table shows the same figures.
        var line = Assert.Single(await admin.Get<List<StudentStarsDto>>("play/manage/students"), s => s.StudentId == student.UserId);
        Assert.Equal((6, 0, 3), (line.Stars, line.Spent, line.GamesWon));
    }

    [Fact]
    public async Task Games_follow_the_centres_rules_and_brain_questions_stay_open()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var (student, id) = await StudentAsync(admin, "Ruled");
        var puzzle = await PuzzleAsync(admin, Tag(), stars: 1, hint: null);
        try
        {
            // Switched off: no game opens, brain questions do.
            await Rules(admin, enabled: false);
            foreach (var path in new[] { "play/sudoku?level=1", "play/word-search?level=1", "play/word-guess?level=1", "play/chess?level=1" }) await Locked(student, path);
            Assert.False((await student.Get<PlayGateDto>("play/gate")).CanPlay);
            Assert.Equal(HttpStatusCode.OK, (await student.GetRaw($"play/puzzles/{puzzle}")).StatusCode);

            // Study first: locked until something was studied today; solving a brain question counts.
            await Rules(admin, studyFirst: true);
            var gate = await student.Get<PlayGateDto>("play/gate");
            Assert.False(gate.StudiedToday);
            Assert.False(gate.CanPlay);
            await Locked(student, "play/sudoku?level=1");
            Assert.False((await student.Post<PlayGateDto>("play/beat", null)).CanPlay);
            Assert.Equal(1, await Solve(student, puzzle));
            Assert.True((await student.Get<PlayGateDto>("play/gate")).CanPlay);
            Assert.Equal(HttpStatusCode.OK, (await student.GetRaw("play/sudoku?level=1")).StatusCode);

            // Minutes a day: once used up, games close until tomorrow; no limit (0) opens them again.
            await Rules(admin, minutes: 10);
            using (var scope = api.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.Equal(1, await db.PlayDays.IgnoreQueryFilters().Where(d => d.StudentId == id).ExecuteUpdateAsync(u => u.SetProperty(d => d.Seconds, 600)));
            }
            var used = await student.Get<PlayGateDto>("play/gate");
            Assert.False(used.CanPlay);
            Assert.Equal(600, used.UsedSeconds);
            await Locked(student, "play/chess?level=1");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await student.PostRaw("play/sudoku", new SudokuSubmit(1, new string('1', 81)))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await student.GetRaw("play/puzzles")).StatusCode);
            await Rules(admin, minutes: 0);
            Assert.True((await student.Get<PlayGateDto>("play/gate")).CanPlay);

            // The rules are the admin's, within limits; the leaderboard can be hidden.
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutRaw("play/manage/settings", new PlaySettingsDto(true, 999, false, true))).StatusCode);
            await Rules(admin, leaderboard: false);
            var hub = await student.Get<PlayHubDto>("play/hub");
            Assert.False(hub.LeaderboardOn);
            Assert.Empty(hub.Leaders);
        }
        finally { await Rules(admin); }
    }

    [Fact]
    public async Task Stars_buy_a_prize_once_and_come_back_when_it_is_refused()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        await Rules(admin);
        var tag = Tag();
        var (student, _) = await StudentAsync(admin, "Saver");
        var prize = (await admin.Post<IdResponse>("play/manage/prizes", new SavePrizeRequest($"Notebook {tag}", "A5, ruled", 2))).Id;
        var dear = (await admin.Post<IdResponse>("play/manage/prizes", new SavePrizeRequest($"Bag {tag}", null, 50))).Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("play/manage/prizes", new SavePrizeRequest($"Free {tag}", null, 0))).StatusCode);

        // No stars yet: nothing can be asked for.
        Assert.Equal("not_enough_stars", await Client.Code(await student.PostRaw($"play/prizes/{prize}/claim", null)));
        Assert.Equal(3, await Solve(student, await PuzzleAsync(admin, Tag(), hint: null)));
        var shop = await student.Get<StudentPrizesDto>("play/prizes");
        Assert.Equal(3, shop.StarsToSpend);
        Assert.True(shop.Prizes.Single(p => p.Id == prize).CanAfford);
        Assert.False(shop.Prizes.Single(p => p.Id == dear).CanAfford);

        // Asking holds the stars at once, so the same stars cannot be spent twice.
        var claim = (await student.Post<IdResponse>($"play/prizes/{prize}/claim", null)).Id;
        Assert.Equal(1, (await student.Get<StudentPrizesDto>("play/prizes")).StarsToSpend);
        Assert.Equal("not_enough_stars", await Client.Code(await student.PostRaw($"play/prizes/{prize}/claim", null)));
        var hub = await student.Get<PlayHubDto>("play/hub");
        Assert.Equal((3, 1), (hub.Stars, hub.StarsToSpend));
        Assert.Contains(await admin.Get<List<PrizeClaimDto>>("play/manage/claims?status=Requested"), c => c.Id == claim && c.Stars == 2);

        // Refused: the stars return. Asked again and given: they are spent for good, and it cannot be answered twice.
        await admin.Post($"play/manage/claims/{claim}/decide", new DecideClaimRequest(false, "Out of stock"));
        var back = await student.Get<StudentPrizesDto>("play/prizes");
        Assert.Equal(3, back.StarsToSpend);
        Assert.Contains(back.Mine, c => c.Id == claim && c.Status == PrizeClaimStatus.Refused && c.Note == "Out of stock");
        var again = (await student.Post<IdResponse>($"play/prizes/{prize}/claim", null)).Id;
        await admin.Post($"play/manage/claims/{again}/decide", new DecideClaimRequest(true));
        Assert.Equal("claim_closed", await Client.Code(await admin.PostRaw($"play/manage/claims/{again}/decide", new DecideClaimRequest(false))));
        Assert.Equal(1, (await student.Get<StudentPrizesDto>("play/prizes")).StarsToSpend);
        Assert.Equal(2, (await admin.Get<List<StudentStarsDto>>("play/manage/students")).Single(s => s.StudentId == student.UserId).Spent);
        Assert.Contains((await student.Get<PagedResult<NotificationDto>>("notifications")).Items, n => n.Type == Domain.Communication.NotificationType.PrizeAnswered && n.Body.Contains($"Notebook {tag}"));

        // A prize that was asked for is switched off, not deleted; an untouched one is deleted. Neither is offered any more.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"play/manage/prizes/{prize}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"play/manage/prizes/{dear}")).StatusCode);
        var prizes = await admin.Get<List<PrizeDto>>("play/manage/prizes");
        Assert.False(prizes.Single(p => p.Id == prize).IsActive);
        Assert.DoesNotContain(prizes, p => p.Id == dear);
        Assert.DoesNotContain((await student.Get<StudentPrizesDto>("play/prizes")).Prizes, p => p.Id == prize || p.Id == dear);
        Assert.Equal(HttpStatusCode.NotFound, (await student.PostRaw($"play/prizes/{prize}/claim", null)).StatusCode);
    }

    [Fact]
    public async Task Only_students_play_and_only_teachers_and_the_admin_manage()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        await Rules(admin);
        var tag = Tag();
        var amira = await api.LoginAsync(Accounts.Amira);
        var priya = await api.LoginAsync(Accounts.Priya);
        var (student, _) = await StudentAsync(admin, "Watcher");

        // A teacher writes questions and changes only their own; the admin changes anyone's.
        var own = await PuzzleAsync(amira, tag);
        var request = new SavePuzzleRequest(PuzzleKind.VideoQuiz, $"Video {tag}", "Watch, then answer.", "https://www.youtube.com/watch?v=dQw4w9WgXcQ", PuzzleLevel.Everyone, 2, null, true,
            [new PuzzleQuestion("What was it about?", AnswerKind.Text, [], "fractions|fraction")]);
        Assert.Equal(HttpStatusCode.Forbidden, (await priya.PutRaw($"play/manage/puzzles/{own}", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await priya.DeleteRaw($"play/manage/puzzles/{own}")).StatusCode);
        var list = await priya.Get<List<PuzzleEditDto>>("play/manage/puzzles");
        Assert.False(list.Single(p => p.Id == own).CanEdit);
        Assert.All(list.Where(p => p.BuiltIn), p => Assert.False(p.CanEdit));
        await amira.Put($"play/manage/puzzles/{own}", request);
        await admin.Put($"play/manage/puzzles/{own}", request with { Stars = 3 });
        Assert.Equal(HttpStatusCode.BadRequest, (await amira.PostRaw("play/manage/puzzles", request with { VideoUrl = null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await amira.PostRaw("play/manage/puzzles", request with { VideoUrl = "javascript:alert(1)" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await amira.PostRaw("play/manage/puzzles", request with { Stars = 9 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await amira.PostRaw("play/manage/puzzles", request with { Questions = [] })).StatusCode);

        // A video quiz is solved like any other; once stars were earned from it, it is hidden rather than deleted.
        var view = await student.Get<PuzzleViewDto>($"play/puzzles/{own}");
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", view.VideoUrl);
        Assert.Equal(3, (await student.Post<SubmitPuzzleResponse>($"play/puzzles/{own}/answer", new SubmitPuzzleRequest(["Fractions"]))).StarsEarned);
        Assert.Equal("puzzle_has_stars", await Client.Code(await amira.DeleteRaw($"play/manage/puzzles/{own}")));
        var spare = await PuzzleAsync(amira, Tag());
        Assert.Equal(HttpStatusCode.NoContent, (await amira.DeleteRaw($"play/manage/puzzles/{spare}")).StatusCode);

        // Rules, prizes and requests are the admin's alone. A teacher sees stars of their own students only.
        Assert.Equal(HttpStatusCode.Forbidden, (await amira.PutRaw("play/manage/settings", new PlaySettingsDto(false, 0, false, false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await amira.PostRaw("play/manage/prizes", new SavePrizeRequest("X", null, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await amira.GetRaw("play/manage/claims")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await amira.PostRaw($"play/manage/claims/{Guid.NewGuid()}/decide", new DecideClaimRequest(true))).StatusCode);
        Assert.True((await admin.Get<PlaySettingsDto>("play/manage/settings")).Enabled);
        Assert.DoesNotContain(await amira.Get<List<StudentStarsDto>>("play/manage/students"), s => s.StudentId == student.UserId);
        Assert.Contains(await admin.Get<List<StudentStarsDto>>("play/manage/students"), s => s.StudentId == student.UserId && s.Stars == 3);

        // Students cannot manage; teachers and the admin have no games; the other sign-ins have neither.
        string[] manage = ["play/manage/puzzles", "play/manage/students", "play/manage/settings", "play/manage/prizes", "play/manage/claims"];
        string[] play = ["play/hub", "play/gate", "play/puzzles", $"play/puzzles/{own}", "play/sudoku?level=1", "play/word-search?level=1", "play/word-guess?level=1", "play/chess?level=1", "play/prizes"];
        foreach (var path in manage) Assert.True((await student.GetRaw(path)).StatusCode == HttpStatusCode.Forbidden, $"student GET {path}");
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostRaw("play/manage/puzzles", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PutRaw("play/manage/settings", new PlaySettingsDto(true, 0, false, true))).StatusCode);
        foreach (var client in new[] { admin, amira })
            foreach (var path in play) Assert.True((await client.GetRaw(path)).StatusCode == HttpStatusCode.Forbidden, $"{client.Auth.User.Role} GET {path}");

        var hrMail = $"hrp-{tag}@horizon.example.test";
        var hrMade = await admin.Post<CreatedPersonResponse>("hr/team", new CreateHrUserRequest($"Accounts {tag} (Demo)", hrMail));
        var mkMail = $"mkp-{tag}@horizon.example.test";
        var mkMade = await admin.Post<CreatedPersonResponse>("marketing/team", new CreateMarketingUserRequest($"Marketer {tag} (Demo)", mkMail));
        foreach (var (mail, temp) in new[] { (hrMail, hrMade.TemporaryPassword), (mkMail, mkMade.TemporaryPassword) })
        {
            await (await api.LoginAsync(mail, temp)).Post("me/password", new ChangePasswordRequest(temp, "OfficePass123"));
            var office = await api.LoginAsync(mail, "OfficePass123");
            foreach (var path in manage.Concat(play)) Assert.True((await office.GetRaw(path)).StatusCode == HttpStatusCode.Forbidden, $"{office.Auth.User.Role} GET {path}");
        }
        foreach (var path in manage.Concat(play)) Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync("/api/v1/" + path)).StatusCode);

        // Another institute sees none of this centre's questions or students and cannot touch them.
        var elsewhere = await api.LoginAsync(Accounts.OtherAdmin);
        Assert.DoesNotContain(await elsewhere.Get<List<PuzzleEditDto>>("play/manage/puzzles"), p => p.Id == own || p.Title.Contains(tag));
        Assert.DoesNotContain(await elsewhere.Get<List<StudentStarsDto>>("play/manage/students"), s => s.StudentId == student.UserId);
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.PutRaw($"play/manage/puzzles/{own}", request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.DeleteRaw($"play/manage/puzzles/{own}")).StatusCode);
    }

    [Fact]
    public async Task A_deleted_student_leaves_the_stars_table_and_the_leaderboard()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        await Rules(admin);
        var (gone, goneId) = await StudentAsync(admin, "Leaver");
        var (stays, _) = await StudentAsync(admin, "Stayer");
        var puzzle = await PuzzleAsync(admin, Tag(), hint: null);
        Assert.Equal(3, await Solve(gone, puzzle));
        Assert.Equal(3, await Solve(stays, puzzle));
        Assert.Contains((await stays.Get<PlayHubDto>("play/hub")).Leaders, l => l.FirstName == "Leaver");

        // With money on record the student is set to Deleted, not removed.
        await admin.Post<IdResponse>($"students/{goneId}/packages", new SavePackageRequest(10, 5000, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-20), PaidNow: 1000));
        Assert.False((await (await admin.DeleteRaw($"students/{goneId}")).Content.ReadFromJsonAsync<RemovePersonResponse>(ApiFixture.Json))!.Deleted);

        Assert.DoesNotContain(await admin.Get<List<StudentStarsDto>>("play/manage/students"), s => s.StudentId == goneId);
        var hub = await stays.Get<PlayHubDto>("play/hub");
        Assert.DoesNotContain(hub.Leaders, l => l.FirstName == "Leaver");
        Assert.Contains(hub.Leaders, l => l.Me);
        Assert.Contains((await gone.GetRaw("play/hub")).StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact]
    public async Task Each_student_has_their_own_puzzles()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        await Rules(admin);
        var (first, _) = await StudentAsync(admin, "Solver");
        var (second, _) = await StudentAsync(admin, "Solver");
        var a = await first.Get<SudokuDto>("play/sudoku?level=1");
        Assert.NotEqual(a.Givens, (await second.Get<SudokuDto>("play/sudoku?level=1")).Givens);
        Assert.Equal(a.Givens, (await first.Get<SudokuDto>("play/sudoku?level=1")).Givens); // and keeps it all day
        var w1 = await first.Get<WordSearchDto>("play/word-search?level=1");
        var w2 = await second.Get<WordSearchDto>("play/word-search?level=1");
        Assert.NotEqual(string.Join("", w1.Rows), string.Join("", w2.Rows));
    }
}
