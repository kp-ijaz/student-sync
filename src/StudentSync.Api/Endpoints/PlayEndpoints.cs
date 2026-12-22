using StudentSync.Application.Play;
using StudentSync.Contracts;
using StudentSync.Domain.Play;

namespace StudentSync.Api.Endpoints;

/// <summary>
/// Play &amp; learn (owner request 2026-12-22). Students: the hub, brain questions, the four games and prizes — always
/// their own. Teachers and the admin: puzzles and students' stars. The admin alone: the rules, prizes and requests.
/// Every rule is checked in the services.
/// </summary>
public static class PlayEndpoints
{
    public static void MapPlay(this RouteGroupBuilder api)
    {
        var p = api.MapGroup("/play").WithTags("Play");
        p.MapGet("/hub", (PlayService s, CancellationToken ct) => s.HubAsync(ct));
        p.MapGet("/gate", async (PlayService s, CancellationToken ct) => await s.GateAsync(await s.StudentAsync(ct), ct));

        p.MapPost("/beat", (PlayService s, CancellationToken ct) => s.BeatAsync(ct));

        p.MapGet("/puzzles", (PuzzleKind? kind, PlayService s, CancellationToken ct) => s.PuzzlesAsync(kind, ct));
        p.MapGet("/puzzles/{id:guid}", (Guid id, PlayService s, CancellationToken ct) => s.PuzzleAsync(id, ct));
        p.MapPost("/puzzles/{id:guid}/hint", (Guid id, PlayService s, CancellationToken ct) => s.HintAsync(id, ct));
        p.MapPost("/puzzles/{id:guid}/answer", (Guid id, SubmitPuzzleRequest r, PlayService s, CancellationToken ct) => s.SubmitAsync(id, r, ct));
        p.MapPost("/puzzles/{id:guid}/reveal", (Guid id, PlayService s, CancellationToken ct) => s.RevealAsync(id, ct));

        p.MapGet("/sudoku", (int level, GameService s, CancellationToken ct) => s.SudokuAsync(level, ct));
        p.MapPost("/sudoku", (SudokuSubmit r, GameService s, CancellationToken ct) => s.SubmitSudokuAsync(r, ct));
        p.MapGet("/word-search", (int level, GameService s, CancellationToken ct) => s.WordSearchAsync(level, ct));
        p.MapPost("/word-search/check", (WordSearchCheck r, GameService s, CancellationToken ct) => s.CheckWordAsync(r, ct));
        p.MapPost("/word-search", (WordSearchSubmit r, GameService s, CancellationToken ct) => s.SubmitWordSearchAsync(r, ct));
        p.MapGet("/word-guess", (int level, GameService s, CancellationToken ct) => s.WordGuessAsync(level, ct));
        p.MapPost("/word-guess", (GuessRequest r, GameService s, CancellationToken ct) => s.GuessAsync(r, ct));
        p.MapGet("/chess", (int level, GameService s, CancellationToken ct) => s.ChessAsync(level, ct));
        p.MapPost("/chess/move", (ChessMoveRequest r, GameService s, CancellationToken ct) => s.ChessMoveAsync(r, ct));
        p.MapPost("/chess/new", (int level, GameService s, CancellationToken ct) => s.NewChessAsync(level, ct));

        p.MapGet("/prizes", (PlayService s, CancellationToken ct) => s.MyPrizesAsync(ct));
        p.MapPost("/prizes/{id:guid}/claim", async (Guid id, PlayService s, CancellationToken ct) => new IdResponse(await s.ClaimAsync(id, ct)));

        var m = api.MapGroup("/play/manage").WithTags("Play");
        m.MapGet("/puzzles", (PuzzleKind? kind, PlayService s, CancellationToken ct) => s.ManageListAsync(kind, ct));
        m.MapPost("/puzzles", async (SavePuzzleRequest r, PlayService s, CancellationToken ct) => new IdResponse(await s.SavePuzzleAsync(null, r, ct)));
        m.MapPut("/puzzles/{id:guid}", async (Guid id, SavePuzzleRequest r, PlayService s, CancellationToken ct) => new IdResponse(await s.SavePuzzleAsync(id, r, ct)));
        m.MapDelete("/puzzles/{id:guid}", async (Guid id, PlayService s, CancellationToken ct) => { await s.DeletePuzzleAsync(id, ct); return Results.NoContent(); });
        m.MapGet("/students", (PlayService s, CancellationToken ct) => s.StudentsAsync(ct));
        m.MapGet("/settings", (PlayService s, CancellationToken ct) => s.SettingsAsync(ct));
        m.MapPut("/settings", async (PlaySettingsDto r, PlayService s, CancellationToken ct) => { await s.SaveSettingsAsync(r, ct); return Results.NoContent(); });
        m.MapGet("/prizes", (PlayService s, CancellationToken ct) => s.PrizesAsync(ct));
        m.MapPost("/prizes", async (SavePrizeRequest r, PlayService s, CancellationToken ct) => new IdResponse(await s.SavePrizeAsync(null, r, ct)));
        m.MapPut("/prizes/{id:guid}", async (Guid id, SavePrizeRequest r, PlayService s, CancellationToken ct) => new IdResponse(await s.SavePrizeAsync(id, r, ct)));
        m.MapDelete("/prizes/{id:guid}", async (Guid id, PlayService s, CancellationToken ct) => { await s.DeletePrizeAsync(id, ct); return Results.NoContent(); });
        m.MapGet("/claims", (PrizeClaimStatus? status, PlayService s, CancellationToken ct) => s.ClaimsAsync(status, ct));
        m.MapPost("/claims/{id:guid}/decide", async (Guid id, DecideClaimRequest r, PlayService s, CancellationToken ct) => { await s.DecideClaimAsync(id, r, ct); return Results.NoContent(); });
    }
}
