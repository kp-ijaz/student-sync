using System.Diagnostics;
using StudentSync.Domain.Play;

namespace StudentSync.UnitTests;

/// <summary>The chess rules and the computer opponent behind the student games area.</summary>
public sealed class ChessTests
{
    private const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
    private const string Kiwipete = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";
    private const string Position3 = "8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1";
    private const string Position5 = "rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8";

    // Counts the positions reachable in exactly `depth` moves, through the public API only.
    private static long Perft(ChessGame game, int depth)
    {
        var moves = game.LegalMoves();
        if (depth == 1) return moves.Count;
        long total = 0;
        foreach (var move in moves)
        {
            var next = game.Clone();
            Assert.True(next.TryMove(move));
            total += Perft(next, depth - 1);
        }

        return total;
    }

    private static ChessGame Play(ChessGame game, params string[] moves)
    {
        foreach (var move in moves) Assert.True(game.TryMove(move), $"{move} should be legal");
        return game;
    }

    [Theory]
    [InlineData(StartFen, 1, 20)]
    [InlineData(StartFen, 2, 400)]
    [InlineData(StartFen, 3, 8902)]
    [InlineData(StartFen, 4, 197281)]
    [InlineData(Kiwipete, 1, 48)]
    [InlineData(Kiwipete, 2, 2039)]
    [InlineData(Kiwipete, 3, 97862)]
    [InlineData(Position3, 1, 14)]
    [InlineData(Position3, 2, 191)]
    [InlineData(Position3, 3, 2812)]
    [InlineData(Position3, 4, 43238)]
    [InlineData(Position5, 1, 44)]
    [InlineData(Position5, 2, 1486)]
    [InlineData(Position5, 3, 62379)]
    public void Move_generation_matches_the_known_perft_counts(string fen, int depth, long expected) =>
        Assert.Equal(expected, Perft(ChessGame.FromFen(fen), depth));

    [Fact]
    public void A_new_game_starts_from_the_standard_position()
    {
        var game = ChessGame.Start();

        Assert.Equal(StartFen, game.Fen);
        Assert.True(game.WhiteToMove);
        Assert.False(game.InCheck);
        Assert.Equal(ChessOutcome.Playing, game.Outcome);
        Assert.Null(game.OutcomeReason);
        Assert.Null(game.LastMove);
        Assert.Empty(game.Moves);
        Assert.Equal('R', game.PieceAt(0, 0));
        Assert.Equal('K', game.PieceAt(4, 0));
        Assert.Equal('P', game.PieceAt(4, 1));
        Assert.Equal('.', game.PieceAt(4, 3));
        Assert.Equal('q', game.PieceAt(3, 7));
        Assert.Equal('n', game.PieceAt(6, 7));
    }

    [Fact]
    public void Moves_are_recorded_and_the_fen_follows()
    {
        var game = Play(ChessGame.Start(), "e2e4", "c7c5", "g1f3");

        Assert.Equal(["e2e4", "c7c5", "g1f3"], game.Moves);
        Assert.Equal("g1f3", game.LastMove);
        Assert.False(game.WhiteToMove);
        Assert.Equal("rnbqkbnr/pp1ppppp/8/2p5/4P3/5N2/PPPP1PPP/RNBQKB1R b KQkq - 1 2", game.Fen);
    }

    [Fact]
    public void Fools_mate_is_checkmate_and_no_more_moves_are_taken()
    {
        var game = Play(ChessGame.Start(), "f2f3", "e7e5", "g2g4", "d8h4");

        Assert.Equal(ChessOutcome.BlackWins, game.Outcome);
        Assert.Equal("Checkmate", game.OutcomeReason);
        Assert.True(game.InCheck);
        Assert.Empty(game.LegalMoves());

        var fen = game.Fen;
        Assert.False(game.TryMove("e1f2"));
        Assert.False(game.TryMove("a2a3"));
        Assert.Equal(fen, game.Fen);
        Assert.Equal(4, game.Moves.Count);
        Assert.Null(ChessEngine.BestMove(game, 2, 1));
    }

    [Fact]
    public void A_king_with_no_move_and_no_check_is_stalemate()
    {
        var game = ChessGame.FromFen("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1");

        Assert.Equal(ChessOutcome.Draw, game.Outcome);
        Assert.Equal("Stalemate", game.OutcomeReason);
        Assert.False(game.InCheck);
    }

    [Theory]
    [InlineData("8/8/4k3/8/8/3K4/8/8 w - - 0 1")]
    [InlineData("8/8/4k3/8/8/3KB3/8/8 w - - 0 1")]
    [InlineData("8/8/4kn2/8/8/3K4/8/8 b - - 0 1")]
    public void Bare_kings_or_a_single_minor_piece_cannot_win(string fen)
    {
        var game = ChessGame.FromFen(fen);

        Assert.Equal(ChessOutcome.Draw, game.Outcome);
        Assert.Equal("Not enough pieces", game.OutcomeReason);
    }

    [Fact]
    public void Capturing_the_last_piece_ends_the_game_as_a_draw()
    {
        var game = Play(ChessGame.FromFen("8/8/4k3/8/8/3Kr3/8/8 w - - 0 1"), "d3e3");

        Assert.Equal(ChessOutcome.Draw, game.Outcome);
        Assert.Equal("Not enough pieces", game.OutcomeReason);
    }

    [Fact]
    public void The_same_position_three_times_is_a_draw()
    {
        var game = Play(ChessGame.Start(), "g1f3", "g8f6", "f3g1", "f6g8", "g1f3", "g8f6", "f3g1");
        Assert.Equal(ChessOutcome.Playing, game.Outcome);

        Assert.True(game.TryMove("f6g8"));

        Assert.Equal(ChessOutcome.Draw, game.Outcome);
        Assert.Equal("Repetition", game.OutcomeReason);
        Assert.False(game.TryMove("e2e4"));
    }

    [Fact]
    public void Fifty_moves_without_a_pawn_move_or_capture_is_a_draw()
    {
        var game = ChessGame.FromFen("8/8/4k3/8/8/3K4/R7/8 w - - 99 80");
        Assert.Equal(ChessOutcome.Playing, game.Outcome);

        Assert.True(game.TryMove("a2a3"));

        Assert.Equal(ChessOutcome.Draw, game.Outcome);
        Assert.Equal("Fifty-move rule", game.OutcomeReason);
    }

    [Fact]
    public void Castling_moves_the_king_and_the_rook_and_ends_the_rights()
    {
        var game = ChessGame.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1");
        Assert.Contains("e1g1", game.LegalMoves());
        Assert.Contains("e1c1", game.LegalMoves());

        Play(game, "e1g1");
        Assert.Equal('K', game.PieceAt(6, 0));
        Assert.Equal('R', game.PieceAt(5, 0));
        Assert.Equal('.', game.PieceAt(4, 0));
        Assert.Equal('.', game.PieceAt(7, 0));

        Play(game, "e8c8");
        Assert.Equal('k', game.PieceAt(2, 7));
        Assert.Equal('r', game.PieceAt(3, 7));
        Assert.Equal('.', game.PieceAt(4, 7));
        Assert.Equal('.', game.PieceAt(0, 7));
        Assert.Equal("2kr3r/8/8/8/8/8/8/R4RK1 w - - 2 2", game.Fen);
    }

    [Fact]
    public void Castling_is_refused_out_of_check_through_check_and_after_the_rook_is_lost()
    {
        // In check from the rook on e8.
        var inCheck = ChessGame.FromFen("4r1k1/8/8/8/8/8/8/R3K2R w KQ - 0 1");
        Assert.True(inCheck.InCheck);
        Assert.DoesNotContain("e1g1", inCheck.LegalMoves());
        Assert.DoesNotContain("e1c1", inCheck.LegalMoves());

        // The rook on f8 covers f1: king side is out, queen side is fine.
        var through = ChessGame.FromFen("5rk1/8/8/8/8/8/8/R3K2R w KQ - 0 1");
        Assert.DoesNotContain("e1g1", through.LegalMoves());
        Assert.Contains("e1c1", through.LegalMoves());

        // A rook that has moved away and back cannot castle.
        var moved = Play(ChessGame.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1"), "h1h2", "a8a7", "h2h1", "a7a8");
        Assert.DoesNotContain("e1g1", moved.LegalMoves());
        Assert.Contains("e1c1", moved.LegalMoves());
        Assert.EndsWith(" w Qk - 4 3", moved.Fen);

        // Taking a rook on its first square ends that side's right too.
        var taken = Play(ChessGame.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1"), "a1a8");
        Assert.EndsWith(" b Kk - 0 1", taken.Fen);

        // A king that has moved cannot castle on either side.
        var king = Play(ChessGame.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1"), "e1e2", "e8e7", "e2e1", "e7e8");
        Assert.EndsWith(" w - - 4 3", king.Fen);
    }

    [Fact]
    public void En_passant_takes_the_pawn_that_just_passed()
    {
        var game = Play(ChessGame.Start(), "e2e4", "a7a6", "e4e5", "d7d5");
        Assert.Contains(" d6 ", game.Fen);

        Assert.True(game.TryMove("e5d6"));

        Assert.Equal('P', game.PieceAt(3, 5));
        Assert.Equal('.', game.PieceAt(3, 4));
        Assert.Equal('.', game.PieceAt(4, 4));
    }

    [Fact]
    public void En_passant_is_only_allowed_straight_away_and_never_exposes_the_king()
    {
        var late = Play(ChessGame.Start(), "e2e4", "a7a6", "e4e5", "d7d5", "h2h3", "h7h6");
        Assert.False(late.TryMove("e5d6"));

        // Taking would remove both pawns from the fifth rank and open the rook's line to the king.
        var pinned = ChessGame.FromFen("8/8/8/KPp4r/8/8/8/7k w - c6 0 1");
        Assert.DoesNotContain("b5c6", pinned.LegalMoves());
        Assert.False(pinned.TryMove("b5c6"));
    }

    [Fact]
    public void Promotion_needs_a_piece_and_offers_all_four()
    {
        var game = ChessGame.FromFen("8/P6k/8/8/8/8/8/K7 w - - 0 1");
        var moves = game.LegalMoves();
        Assert.Contains("a7a8q", moves);
        Assert.Contains("a7a8r", moves);
        Assert.Contains("a7a8b", moves);
        Assert.Contains("a7a8n", moves);

        var fen = game.Fen;
        Assert.False(game.TryMove("a7a8"));
        Assert.False(game.TryMove("a7a8k"));
        Assert.Equal(fen, game.Fen);

        Assert.True(game.TryMove("a7a8n"));
        Assert.Equal('N', game.PieceAt(0, 7));
        Assert.Equal('.', game.PieceAt(0, 6));

        var queen = Play(ChessGame.FromFen("8/P6k/8/8/8/8/8/K7 w - - 0 1"), "a7a8q");
        Assert.Equal('Q', queen.PieceAt(0, 7));

        var black = Play(ChessGame.FromFen("7k/8/8/8/8/8/p7/7K b - - 0 1"), "a2a1r");
        Assert.Equal('r', black.PieceAt(0, 0));
        Assert.True(black.InCheck);
    }

    [Theory]
    [InlineData("e2e5")]      // too far
    [InlineData("e1e2")]      // own piece in the way
    [InlineData("e7e5")]      // the other side's piece
    [InlineData("b1b3")]      // not how a knight moves
    [InlineData("e2e4q")]     // not a promotion
    [InlineData("")]
    [InlineData("e2")]
    [InlineData("e2e9")]
    [InlineData("i2i4")]
    [InlineData("E2E4")]
    [InlineData("e2-e4")]
    [InlineData("O-O")]
    public void Illegal_and_malformed_moves_are_refused_and_change_nothing(string move)
    {
        var game = ChessGame.Start();

        Assert.False(game.TryMove(move));

        Assert.Equal(StartFen, game.Fen);
        Assert.Empty(game.Moves);
    }

    [Fact]
    public void A_pinned_piece_cannot_move_and_a_check_must_be_answered()
    {
        // The knight on e2 shields the king from the rook on e8.
        var pinned = ChessGame.FromFen("4r2k/8/8/8/8/8/4N3/4K3 w - - 0 1");
        Assert.DoesNotContain(pinned.LegalMoves(), m => m.StartsWith("e2", StringComparison.Ordinal));

        var check = ChessGame.FromFen("4r2k/8/8/8/8/8/3N4/4K3 w - - 0 1");
        Assert.True(check.InCheck);
        Assert.False(check.TryMove("d2c4"));
        Assert.True(check.TryMove("d2e4"));
    }

    [Theory]
    [InlineData(StartFen)]
    [InlineData(Kiwipete)]
    [InlineData(Position3)]
    [InlineData(Position5)]
    [InlineData("rnbqkbnr/pp1ppppp/8/2p5/4P3/8/PPPP1PPP/RNBQKBNR w KQkq c6 0 2")]
    [InlineData("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1")]
    [InlineData("8/8/4k3/8/8/3K4/R7/8 b - - 37 112")]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R b Kq - 5 20")]
    public void A_fen_reads_back_exactly(string fen) => Assert.Equal(fen, ChessGame.FromFen(fen).Fen);

    [Theory]
    [InlineData("")]
    [InlineData("not a fen")]
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR")]                    // board only
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP w KQkq - 0 1")]                // seven ranks
    [InlineData("rnbqkbnr/pppppppp/9/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1")]       // nine squares
    [InlineData("rnbqkbnr/ppppxppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1")]       // unknown piece
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR x KQkq - 0 1")]       // unknown side
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KXkq - 0 1")]       // unknown castling
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq e9 0 1")]      // no such square
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - x 1")]       // counter not a number
    [InlineData("rnbq1bnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQ - 0 1")]         // no black king
    [InlineData("4r2k/8/8/8/8/8/8/4K3 b - - 0 1")]                                 // the side that moved is in check
    public void A_bad_fen_is_rejected(string fen) => Assert.Throws<FormatException>(() => ChessGame.FromFen(fen));

    [Fact]
    public void A_clone_is_independent()
    {
        var game = Play(ChessGame.Start(), "e2e4");
        var copy = game.Clone();

        Assert.True(copy.TryMove("e7e5"));

        Assert.Equal(["e2e4"], game.Moves);
        Assert.Equal(["e2e4", "e7e5"], copy.Moves);
        Assert.Equal('p', game.PieceAt(4, 6));
        Assert.Equal('p', copy.PieceAt(4, 4));
        Assert.NotEqual(game.Fen, copy.Fen);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_computer_takes_a_mate_in_one_at_every_level(int level)
    {
        var game = ChessGame.FromFen("6k1/5ppp/8/8/8/8/8/R3K3 w - - 0 1");

        for (var seed = 0; seed < 20; seed++)
        {
            Assert.Equal("a1a8", ChessEngine.BestMove(game, level, seed));
        }

        // And as Black: the queen mates on h4 after 1.f3 e5 2.g4.
        var fools = Play(ChessGame.Start(), "f2f3", "e7e5", "g2g4");
        Assert.Equal("d8h4", ChessEngine.BestMove(fools, level, 5));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_computer_gives_the_same_move_for_the_same_position_level_and_seed(int level)
    {
        var game = Play(ChessGame.Start(), "e2e4", "e7e5", "g1f3", "b8c6");
        var fen = game.Fen;

        var first = ChessEngine.BestMove(game, level, 42);
        var second = ChessEngine.BestMove(game, level, 42);
        var onCopy = ChessEngine.BestMove(game.Clone(), level, 42);
        var fromFen = ChessEngine.BestMove(ChessGame.FromFen(fen), level, 42);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(first, onCopy);
        Assert.Equal(first, fromFen);
        Assert.Equal(fen, game.Fen); // thinking does not move the pieces
        Assert.Equal(4, game.Moves.Count);
    }

    [Fact]
    public void The_easy_level_varies_its_opening_move_with_the_seed()
    {
        var game = ChessGame.Start();

        var picks = Enumerable.Range(0, 40).Select(seed => ChessEngine.BestMove(game, 1, seed)).Distinct().Count();

        Assert.True(picks > 1, "Forty seeds should not all give the same first move.");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 77)]
    [InlineData(2, 2)]
    [InlineData(2, 78)]
    [InlineData(3, 3)]
    [InlineData(3, 79)]
    public void The_computer_only_plays_legal_moves_through_a_whole_game(int level, int seed)
    {
        var game = ChessGame.Start();

        for (var ply = 0; ply < 60 && game.Outcome == ChessOutcome.Playing; ply++)
        {
            var move = ChessEngine.BestMove(game, level, seed + ply);

            Assert.NotNull(move);
            Assert.Contains(move, game.LegalMoves());
            Assert.True(game.TryMove(move));
        }
    }

    [Fact]
    public void The_hard_level_takes_a_queen_left_hanging()
    {
        var white = ChessGame.FromFen("4k3/8/8/3q4/8/8/8/3RK3 w - - 0 1");
        Assert.Equal("d1d5", ChessEngine.BestMove(white, 3, 0));

        var black = ChessGame.FromFen("3rk3/8/8/3Q4/8/8/8/4K3 b - - 0 1");
        Assert.Equal("d8d5", ChessEngine.BestMove(black, 3, 0));
    }

    [Fact]
    public void The_computer_has_no_move_when_the_game_is_over()
    {
        Assert.Null(ChessEngine.BestMove(ChessGame.FromFen("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1"), 3, 0));
        Assert.Null(ChessEngine.BestMove(ChessGame.FromFen("8/8/4k3/8/8/3K4/8/8 w - - 0 1"), 1, 0));
    }

    [Fact]
    public void The_hard_level_answers_a_busy_middlegame_quickly()
    {
        var game = ChessGame.FromFen(Kiwipete);
        var watch = Stopwatch.StartNew();

        var move = ChessEngine.BestMove(game, 3, 1);

        watch.Stop();
        Assert.NotNull(move);
        Assert.Contains(move, game.LegalMoves());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Level 3 took {watch.ElapsedMilliseconds} ms.");
    }
}
