using System.Collections.ObjectModel;
using System.Text;

namespace StudentSync.Domain.Play;

/// <summary>How a chess game stands: still being played, won by one side, or drawn.</summary>
public enum ChessOutcome
{
    Playing,
    WhiteWins,
    BlackWins,
    Draw,
}

/// <summary>
/// One game of chess with the full rules: legal moves only, castling, en passant, promotion, and the endings
/// (checkmate, stalemate, fifty-move rule, threefold repetition, not enough pieces). Moves are written in UCI
/// form ("e2e4", "e7e8q", castling as the king's move "e1g1"). Instances are independent; not thread-safe.
/// </summary>
public sealed class ChessGame
{
    private static readonly ReadOnlyCollection<string> NoMoves = new(Array.Empty<string>());

    private readonly List<string> _moves;

    // Repetition keys since the last pawn move or capture (earlier positions can never come back).
    private readonly List<string> _keys;
    private int[] _legal = [];
    private string[] _legalUci = [];
    private ReadOnlyCollection<string> _legalView = NoMoves;

    private ChessGame(ChessPosition position, List<string> moves, List<string> keys)
    {
        Position = position;
        _moves = moves;
        _keys = keys;
    }

    internal ChessPosition Position { get; }

    /// <summary>A new game from the standard starting position.</summary>
    public static ChessGame Start() => FromFen("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");

    /// <summary>A game from a FEN position. Throws <see cref="FormatException"/> when the FEN is not a valid position.</summary>
    public static ChessGame FromFen(string fen)
    {
        var position = ChessPosition.Parse(fen);
        var game = new ChessGame(position, [], [position.RepetitionKey()]);
        game.Refresh();
        return game;
    }

    /// <summary>The position as full FEN (pieces, side to move, castling, en passant, halfmove clock, move number).</summary>
    public string Fen => Position.ToFen();

    /// <summary>True when it is White's turn.</summary>
    public bool WhiteToMove => Position.White;

    /// <summary>True when the side to move is in check.</summary>
    public bool InCheck { get; private set; }

    /// <summary>Whether the game is still on, and who won if not.</summary>
    public ChessOutcome Outcome { get; private set; }

    /// <summary>"Checkmate", "Stalemate", "Fifty-move rule", "Repetition" or "Not enough pieces"; null while playing.</summary>
    public string? OutcomeReason { get; private set; }

    /// <summary>
    /// The piece on a square: file 0..7 = a..h, rank 0..7 = 1..8. Upper-case for White ('P','N','B','R','Q','K'),
    /// lower-case for Black, '.' when empty.
    /// </summary>
    public char PieceAt(int file, int rank)
    {
        if (file is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(file));
        if (rank is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(rank));
        return ChessPosition.PieceChar(Position.Board[rank * 8 + file]);
    }

    /// <summary>Every legal move in UCI form; empty once the game is over.</summary>
    public IReadOnlyList<string> LegalMoves() => Outcome == ChessOutcome.Playing ? _legalView : NoMoves;

    /// <summary>
    /// Plays a legal move. Returns false and changes nothing when the move is illegal or malformed, when a
    /// promotion has no piece letter, or when the game is over.
    /// </summary>
    public bool TryMove(string uci)
    {
        if (uci is null || Outcome != ChessOutcome.Playing) return false;
        var index = Array.IndexOf(_legalUci, uci);
        if (index < 0) return false;

        Position.Make(_legal[index]);
        _moves.Add(uci);
        if (Position.HalfMoves == 0) _keys.Clear();
        _keys.Add(Position.RepetitionKey());
        Refresh();
        return true;
    }

    /// <summary>The moves played so far in UCI form, since <see cref="Start"/> or <see cref="FromFen"/>.</summary>
    public IReadOnlyList<string> Moves => _moves.AsReadOnly();

    /// <summary>The last move played, or null when none has been.</summary>
    public string? LastMove => _moves.Count == 0 ? null : _moves[^1];

    /// <summary>An independent copy of this game, including its history.</summary>
    public ChessGame Clone()
    {
        // The legal-move arrays are replaced, never edited, so the copy can share them.
        return new ChessGame(Position.Copy(), [.. _moves], [.. _keys])
        {
            _legal = _legal,
            _legalUci = _legalUci,
            _legalView = _legalView,
            InCheck = InCheck,
            Outcome = Outcome,
            OutcomeReason = OutcomeReason,
        };
    }

    private void Refresh()
    {
        Span<int> buffer = stackalloc int[ChessPosition.MaxMoves];
        var count = Position.GenerateLegal(buffer);
        _legal = buffer[..count].ToArray();
        _legalUci = new string[count];
        for (var i = 0; i < count; i++) _legalUci[i] = ChessPosition.ToUci(_legal[i]);
        _legalView = new ReadOnlyCollection<string>(_legalUci);
        InCheck = Position.InCheck();

        if (count == 0)
        {
            if (InCheck) End(Position.White ? ChessOutcome.BlackWins : ChessOutcome.WhiteWins, "Checkmate");
            else End(ChessOutcome.Draw, "Stalemate");
        }
        else if (Position.InsufficientMaterial()) End(ChessOutcome.Draw, "Not enough pieces");
        else if (Position.HalfMoves >= 100) End(ChessOutcome.Draw, "Fifty-move rule");
        else if (Repetitions() >= 3) End(ChessOutcome.Draw, "Repetition");
        else End(ChessOutcome.Playing, null);
    }

    private void End(ChessOutcome outcome, string? reason)
    {
        Outcome = outcome;
        OutcomeReason = reason;
    }

    private int Repetitions()
    {
        var current = _keys[^1];
        var seen = 0;
        foreach (var key in _keys)
        {
            if (string.Equals(key, current, StringComparison.Ordinal)) seen++;
        }

        return seen;
    }
}

/// <summary>
/// A simple, deterministic computer opponent: alpha-beta search over material and piece-square scores.
/// </summary>
public static class ChessEngine
{
    private const int Infinity = 1_000_000;
    private const int Mate = 100_000;

    // How far below the best move (in centipawns) the easy level may still pick, so a child can beat it.
    private const int EasyMargin = 150;

    private static readonly int[] PieceValue = [0, 100, 320, 330, 500, 900, 0];

    // Piece-square tables from White's side, rank 8 first (as printed on a board), indexed [piece * 64 + square].
    private static readonly int[] SquareBonus =
    [
        // (unused: no piece)
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0,
        // pawn
        0, 0, 0, 0, 0, 0, 0, 0,
        50, 50, 50, 50, 50, 50, 50, 50,
        10, 10, 20, 30, 30, 20, 10, 10,
        5, 5, 10, 25, 25, 10, 5, 5,
        0, 0, 0, 20, 20, 0, 0, 0,
        5, -5, -10, 0, 0, -10, -5, 5,
        5, 10, 10, -20, -20, 10, 10, 5,
        0, 0, 0, 0, 0, 0, 0, 0,
        // knight
        -50, -40, -30, -30, -30, -30, -40, -50,
        -40, -20, 0, 0, 0, 0, -20, -40,
        -30, 0, 10, 15, 15, 10, 0, -30,
        -30, 5, 15, 20, 20, 15, 5, -30,
        -30, 0, 15, 20, 20, 15, 0, -30,
        -30, 5, 10, 15, 15, 10, 5, -30,
        -40, -20, 0, 5, 5, 0, -20, -40,
        -50, -40, -30, -30, -30, -30, -40, -50,
        // bishop
        -20, -10, -10, -10, -10, -10, -10, -20,
        -10, 0, 0, 0, 0, 0, 0, -10,
        -10, 0, 5, 10, 10, 5, 0, -10,
        -10, 5, 5, 10, 10, 5, 5, -10,
        -10, 0, 10, 10, 10, 10, 0, -10,
        -10, 10, 10, 10, 10, 10, 10, -10,
        -10, 5, 0, 0, 0, 0, 5, -10,
        -20, -10, -10, -10, -10, -10, -10, -20,
        // rook
        0, 0, 0, 0, 0, 0, 0, 0,
        5, 10, 10, 10, 10, 10, 10, 5,
        -5, 0, 0, 0, 0, 0, 0, -5,
        -5, 0, 0, 0, 0, 0, 0, -5,
        -5, 0, 0, 0, 0, 0, 0, -5,
        -5, 0, 0, 0, 0, 0, 0, -5,
        -5, 0, 0, 0, 0, 0, 0, -5,
        0, 0, 0, 5, 5, 0, 0, 0,
        // queen
        -20, -10, -10, -5, -5, -10, -10, -20,
        -10, 0, 0, 0, 0, 0, 0, -10,
        -10, 0, 5, 5, 5, 5, 0, -10,
        -5, 0, 5, 5, 5, 5, 0, -5,
        0, 0, 5, 5, 5, 5, 0, -5,
        -10, 5, 5, 5, 5, 5, 0, -10,
        -10, 0, 5, 0, 0, 0, 0, -10,
        -20, -10, -10, -5, -5, -10, -10, -20,
        // king
        -30, -40, -40, -50, -50, -40, -40, -30,
        -30, -40, -40, -50, -50, -40, -40, -30,
        -30, -40, -40, -50, -50, -40, -40, -30,
        -30, -40, -40, -50, -50, -40, -40, -30,
        -20, -30, -30, -40, -40, -30, -30, -20,
        -10, -20, -20, -20, -20, -20, -20, -10,
        20, 20, 0, 0, 0, 0, 20, 20,
        20, 30, 10, 0, 0, 10, 30, 20,
    ];

    /// <summary>
    /// The move the computer plays. Level 1 = easy, 2 = medium, 3 = hard. Deterministic: the same position,
    /// level and seed always return the same move. Returns null when there is no legal move.
    /// </summary>
    public static string? BestMove(ChessGame game, int level, int seed)
    {
        ArgumentNullException.ThrowIfNull(game);
        var moves = game.LegalMoves();
        if (moves.Count == 0) return null;
        level = Math.Clamp(level, 1, 3);

        var scores = new int[moves.Count];
        var best = -Infinity;
        for (var i = 0; i < moves.Count; i++)
        {
            var next = game.Clone();
            next.TryMove(moves[i]);
            int score;
            if (next.Outcome != ChessOutcome.Playing)
            {
                score = next.OutcomeReason == "Checkmate" ? Mate : 0;
            }
            else
            {
                // The easy level needs every move's true score (it picks within a margin). The others only need
                // to know which moves equal the best, so a move that cannot reach the best so far is cut short.
                var beta = level == 1 || best == -Infinity ? Infinity : -best + 1;
                score = -Search(next.Position, level - 1, -Infinity, beta, 1, level == 3);
            }

            scores[i] = score;
            if (score > best) best = score;
        }

        // A forced mate is always played, even on easy.
        var margin = level == 1 && best < Mate - 1000 ? EasyMargin : 0;
        var candidates = new List<string>();
        for (var i = 0; i < moves.Count; i++)
        {
            if (scores[i] >= best - margin) candidates.Add(moves[i]);
        }

        return candidates[(int)(StableRandom(game.Fen, level, seed) % (ulong)candidates.Count)];
    }

    // FNV-1a over the position, level and seed, then one xorshift* round: the same on every runtime and process,
    // unlike string.GetHashCode or a seeded System.Random.
    private static ulong StableRandom(string fen, int level, int seed)
    {
        const ulong prime = 1099511628211UL;
        var hash = 14695981039346656037UL;
        foreach (var c in fen)
        {
            hash = (hash ^ (byte)c) * prime;
        }

        hash = (hash ^ (byte)level) * prime;
        for (var shift = 0; shift < 32; shift += 8)
        {
            hash = (hash ^ (byte)(seed >> shift)) * prime;
        }

        hash ^= hash >> 12;
        hash ^= hash << 25;
        hash ^= hash >> 27;
        return (hash * 2685821657736338717UL) >> 16;
    }

    private static int Search(ChessPosition position, int depth, int alpha, int beta, int ply, bool quiesce)
    {
        if (depth == 0) return quiesce ? Quiesce(position, alpha, beta) : Evaluate(position);

        Span<int> moves = stackalloc int[ChessPosition.MaxMoves];
        var count = position.GeneratePseudoLegal(moves, capturesOnly: false);
        Span<int> order = stackalloc int[count];
        ScoreMoves(position, moves[..count], order);

        var best = -Infinity;
        var legal = 0;
        for (var i = 0; i < count; i++)
        {
            var move = TakeBest(moves[..count], order, i);
            var undo = position.Make(move);
            if (position.MoverLeftKingInCheck())
            {
                position.Unmake(move, undo);
                continue;
            }

            legal++;
            var score = -Search(position, depth - 1, -beta, -alpha, ply + 1, quiesce);
            position.Unmake(move, undo);
            if (score > best) best = score;
            if (score > alpha) alpha = score;
            if (alpha >= beta) break;
        }

        // Mates found sooner score higher, so the engine does not dawdle.
        if (legal == 0) return position.InCheck() ? -Mate + ply : 0;
        return best;
    }

    // Plays out captures (and promotions) so the search never stops in the middle of an exchange.
    private static int Quiesce(ChessPosition position, int alpha, int beta)
    {
        var best = Evaluate(position);
        if (best >= beta) return best;
        if (best > alpha) alpha = best;

        Span<int> moves = stackalloc int[ChessPosition.MaxMoves];
        var count = position.GeneratePseudoLegal(moves, capturesOnly: true);
        Span<int> order = stackalloc int[count];
        ScoreMoves(position, moves[..count], order);

        for (var i = 0; i < count; i++)
        {
            var move = TakeBest(moves[..count], order, i);
            var undo = position.Make(move);
            if (position.MoverLeftKingInCheck())
            {
                position.Unmake(move, undo);
                continue;
            }

            var score = -Quiesce(position, -beta, -alpha);
            position.Unmake(move, undo);
            if (score > best) best = score;
            if (score > alpha) alpha = score;
            if (alpha >= beta) break;
        }

        return best;
    }

    // Most valuable victim, least valuable attacker first; then promotions; quiet moves last.
    private static void ScoreMoves(ChessPosition position, ReadOnlySpan<int> moves, Span<int> order)
    {
        var board = position.Board;
        for (var i = 0; i < moves.Length; i++)
        {
            var move = moves[i];
            var victim = ChessPosition.IsEnPassant(move) ? 1 : Math.Abs(board[ChessPosition.To(move)]);
            var score = 0;
            if (victim != 0) score = 10_000 + 10 * PieceValue[victim] - PieceValue[Math.Abs(board[ChessPosition.From(move)])];
            score += PieceValue[ChessPosition.Promotion(move)];
            order[i] = score;
        }
    }

    private static int TakeBest(Span<int> moves, Span<int> order, int start)
    {
        var bestIndex = start;
        for (var j = start + 1; j < moves.Length; j++)
        {
            if (order[j] > order[bestIndex]) bestIndex = j;
        }

        (moves[start], moves[bestIndex]) = (moves[bestIndex], moves[start]);
        (order[start], order[bestIndex]) = (order[bestIndex], order[start]);
        return moves[start];
    }

    // Material plus piece-square bonus, from the point of view of the side to move.
    private static int Evaluate(ChessPosition position)
    {
        var board = position.Board;
        var score = 0;
        for (var square = 0; square < 64; square++)
        {
            var piece = board[square];
            if (piece > 0) score += PieceValue[piece] + SquareBonus[piece * 64 + (square ^ 56)];
            else if (piece < 0) score -= PieceValue[-piece] + SquareBonus[-piece * 64 + square];
        }

        return position.White ? score : -score;
    }
}

/// <summary>What <see cref="ChessPosition.Make"/> overwrote, so the move can be taken back.</summary>
internal readonly record struct ChessUndo(int Captured, int Castling, int EnPassant, int HalfMoves);

/// <summary>
/// The board and move rules. Squares are 0..63 (a1 = 0, h1 = 7, a8 = 56); pieces are 1..6 (pawn, knight, bishop,
/// rook, queen, king), positive for White and negative for Black. A move is packed into an int: from, to (6 bits
/// each), promotion piece (3 bits) and flags.
/// </summary>
internal sealed class ChessPosition
{
    public const int MaxMoves = 256;

    private const int Pawn = 1, Knight = 2, Bishop = 3, Rook = 4, Queen = 5, King = 6;
    private const int EnPassantFlag = 1 << 15, CastleFlag = 1 << 16, DoublePushFlag = 1 << 17;
    private const int WhiteKingSide = 1, WhiteQueenSide = 2, BlackKingSide = 4, BlackQueenSide = 8;
    private const string PieceLetters = ".PNBRQK";

    private static readonly int[] KnightFile = [1, 2, 2, 1, -1, -2, -2, -1];
    private static readonly int[] KnightRank = [2, 1, -1, -2, -2, -1, 1, 2];

    // Rook directions first (0..3), then bishop directions (4..7).
    private static readonly int[] RayFile = [1, -1, 0, 0, 1, 1, -1, -1];
    private static readonly int[] RayRank = [0, 0, 1, -1, 1, -1, 1, -1];

    public readonly int[] Board = new int[64];
    public bool White = true;
    public int Castling;
    public int EnPassant = -1;
    public int HalfMoves;
    public int MoveNumber = 1;
    private int _whiteKing;
    private int _blackKing;

    public static int From(int move) => move & 63;

    public static int To(int move) => (move >> 6) & 63;

    public static int Promotion(int move) => (move >> 12) & 7;

    public static bool IsEnPassant(int move) => (move & EnPassantFlag) != 0;

    public static char PieceChar(int piece) =>
        piece >= 0 ? PieceLetters[piece] : char.ToLowerInvariant(PieceLetters[-piece]);

    public static string ToUci(int move)
    {
        var from = From(move);
        var to = To(move);
        var promotion = Promotion(move);
        Span<char> text = stackalloc char[5];
        text[0] = (char)('a' + (from & 7));
        text[1] = (char)('1' + (from >> 3));
        text[2] = (char)('a' + (to & 7));
        text[3] = (char)('1' + (to >> 3));
        if (promotion == 0) return new string(text[..4]);
        text[4] = char.ToLowerInvariant(PieceLetters[promotion]);
        return new string(text);
    }

    public ChessPosition Copy()
    {
        var copy = new ChessPosition
        {
            White = White,
            Castling = Castling,
            EnPassant = EnPassant,
            HalfMoves = HalfMoves,
            MoveNumber = MoveNumber,
            _whiteKing = _whiteKing,
            _blackKing = _blackKing,
        };
        Array.Copy(Board, copy.Board, 64);
        return copy;
    }

    public static ChessPosition Parse(string fen)
    {
        if (string.IsNullOrWhiteSpace(fen)) throw new FormatException("The FEN is empty.");
        var parts = fen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 6) throw new FormatException("A FEN has six parts.");

        var position = new ChessPosition();
        var ranks = parts[0].Split('/');
        if (ranks.Length != 8) throw new FormatException("A FEN board has eight ranks.");
        int whiteKings = 0, blackKings = 0;
        for (var row = 0; row < 8; row++)
        {
            var rank = 7 - row;
            var file = 0;
            foreach (var c in ranks[row])
            {
                if (c is >= '1' and <= '8')
                {
                    file += c - '0';
                    continue;
                }

                var piece = PieceLetters.IndexOf(char.ToUpperInvariant(c), 1);
                if (piece < 1 || file > 7) throw new FormatException("The FEN board is not valid.");
                if (piece == Pawn && rank is 0 or 7) throw new FormatException("A pawn cannot stand on the first or last rank.");
                var square = rank * 8 + file;
                if (char.IsUpper(c))
                {
                    position.Board[square] = piece;
                    if (piece == King)
                    {
                        whiteKings++;
                        position._whiteKing = square;
                    }
                }
                else
                {
                    position.Board[square] = -piece;
                    if (piece == King)
                    {
                        blackKings++;
                        position._blackKing = square;
                    }
                }

                file++;
            }

            if (file != 8) throw new FormatException("Each FEN rank has eight squares.");
        }

        if (whiteKings != 1 || blackKings != 1) throw new FormatException("Each side has exactly one king.");

        position.White = parts[1] switch
        {
            "w" => true,
            "b" => false,
            _ => throw new FormatException("The side to move is 'w' or 'b'."),
        };

        if (parts[2] != "-")
        {
            foreach (var c in parts[2])
            {
                var right = c switch
                {
                    'K' => WhiteKingSide,
                    'Q' => WhiteQueenSide,
                    'k' => BlackKingSide,
                    'q' => BlackQueenSide,
                    _ => throw new FormatException("The castling part is not valid."),
                };
                if ((position.Castling & right) != 0) throw new FormatException("The castling part is not valid.");
                position.Castling |= right;
            }

            if (parts[2].Length == 0 || !position.CastlingMatchesBoard())
            {
                throw new FormatException("Castling rights need the king and rook on their first squares.");
            }
        }

        if (parts[3] != "-")
        {
            var text = parts[3];
            if (text.Length != 2 || text[0] is < 'a' or > 'h' || text[1] != (position.White ? '6' : '3'))
            {
                throw new FormatException("The en passant square is not valid.");
            }

            var square = (text[1] - '1') * 8 + (text[0] - 'a');
            var pawnSquare = position.White ? square - 8 : square + 8;
            var behind = position.White ? square + 8 : square - 8;
            if (position.Board[pawnSquare] != (position.White ? -Pawn : Pawn) || position.Board[square] != 0 || position.Board[behind] != 0)
            {
                throw new FormatException("The en passant square has no pawn that just moved two squares.");
            }

            position.EnPassant = square;
        }

        if (!int.TryParse(parts[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out position.HalfMoves)
            || !int.TryParse(parts[5], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out position.MoveNumber)
            || position.MoveNumber < 1)
        {
            throw new FormatException("The move counters are not valid.");
        }

        // The side that just moved cannot have left its own king in check.
        if (position.IsAttacked(position.White ? position._blackKing : position._whiteKing, position.White))
        {
            throw new FormatException("The side not to move is in check.");
        }

        return position;
    }

    public string ToFen()
    {
        var text = new StringBuilder(90);
        AppendPlacement(text);
        text.Append(' ');
        if (EnPassant < 0) text.Append('-');
        else text.Append((char)('a' + (EnPassant & 7))).Append((char)('1' + (EnPassant >> 3)));
        text.Append(' ').Append(HalfMoves).Append(' ').Append(MoveNumber);
        return text.ToString();
    }

    /// <summary>
    /// Identifies a position for the repetition rule: pieces, side to move, castling rights, and the en passant
    /// square only when a pawn could actually use it (otherwise the same position would look different).
    /// </summary>
    public string RepetitionKey()
    {
        var text = new StringBuilder(80);
        AppendPlacement(text);
        if (EnPassant >= 0 && EnPassantHasTaker())
        {
            text.Append(' ').Append(EnPassant);
        }

        return text.ToString();
    }

    public bool InCheck() => IsAttacked(White ? _whiteKing : _blackKing, !White);

    /// <summary>After <see cref="Make"/>: did the side that just moved leave its own king attacked?</summary>
    public bool MoverLeftKingInCheck() => IsAttacked(White ? _blackKing : _whiteKing, White);

    /// <summary>King against king, or king and one bishop or knight against king.</summary>
    public bool InsufficientMaterial()
    {
        var minors = 0;
        foreach (var piece in Board)
        {
            switch (Math.Abs(piece))
            {
                case 0 or King:
                    break;
                case Knight or Bishop:
                    if (++minors > 1) return false;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    public bool IsAttacked(int square, bool byWhite)
    {
        var file = square & 7;
        var rank = square >> 3;
        var sign = byWhite ? 1 : -1;

        // A pawn attacks one rank forward, so the attacker stands one rank behind the square (from its own side).
        var pawnRank = rank - sign;
        if (pawnRank is >= 0 and <= 7)
        {
            if (file > 0 && Board[pawnRank * 8 + file - 1] == sign * Pawn) return true;
            if (file < 7 && Board[pawnRank * 8 + file + 1] == sign * Pawn) return true;
        }

        for (var i = 0; i < 8; i++)
        {
            var f = file + KnightFile[i];
            var r = rank + KnightRank[i];
            if ((uint)f < 8 && (uint)r < 8 && Board[r * 8 + f] == sign * Knight) return true;
        }

        for (var direction = 0; direction < 8; direction++)
        {
            var f = file + RayFile[direction];
            var r = rank + RayRank[direction];
            var first = true;
            while ((uint)f < 8 && (uint)r < 8)
            {
                var piece = Board[r * 8 + f] * sign;
                if (piece != 0)
                {
                    if (piece == Queen || piece == (direction < 4 ? Rook : Bishop) || (first && piece == King)) return true;
                    break;
                }

                first = false;
                f += RayFile[direction];
                r += RayRank[direction];
            }
        }

        return false;
    }

    public int GenerateLegal(Span<int> moves)
    {
        Span<int> pseudo = stackalloc int[MaxMoves];
        var count = GeneratePseudoLegal(pseudo, capturesOnly: false);
        var legal = 0;
        for (var i = 0; i < count; i++)
        {
            var undo = Make(pseudo[i]);
            if (!MoverLeftKingInCheck()) moves[legal++] = pseudo[i];
            Unmake(pseudo[i], undo);
        }

        return legal;
    }

    /// <summary>
    /// Moves that follow how the pieces move but may leave the own king in check (the caller tests that after
    /// <see cref="Make"/>). Castling is already checked for attacked squares. With <paramref name="capturesOnly"/>,
    /// only captures and promotions.
    /// </summary>
    public int GeneratePseudoLegal(Span<int> moves, bool capturesOnly)
    {
        var count = 0;
        var sign = White ? 1 : -1;
        for (var from = 0; from < 64; from++)
        {
            var piece = Board[from] * sign;
            if (piece <= 0) continue;
            var file = from & 7;
            var rank = from >> 3;

            switch (piece)
            {
                case Pawn:
                    count = GeneratePawn(moves, count, from, file, rank, sign, capturesOnly);
                    break;

                case Knight:
                    for (var i = 0; i < 8; i++)
                    {
                        count = AddStep(moves, count, from, file + KnightFile[i], rank + KnightRank[i], sign, capturesOnly);
                    }

                    break;

                case King:
                    for (var i = 0; i < 8; i++)
                    {
                        count = AddStep(moves, count, from, file + RayFile[i], rank + RayRank[i], sign, capturesOnly);
                    }

                    if (!capturesOnly) count = GenerateCastling(moves, count);
                    break;

                default:
                    var firstRay = piece == Bishop ? 4 : 0;
                    var lastRay = piece == Rook ? 4 : 8;
                    for (var direction = firstRay; direction < lastRay; direction++)
                    {
                        var f = file + RayFile[direction];
                        var r = rank + RayRank[direction];
                        while ((uint)f < 8 && (uint)r < 8)
                        {
                            var to = r * 8 + f;
                            var target = Board[to] * sign;
                            if (target > 0) break;
                            if (target < 0)
                            {
                                moves[count++] = from | (to << 6);
                                break;
                            }

                            if (!capturesOnly) moves[count++] = from | (to << 6);
                            f += RayFile[direction];
                            r += RayRank[direction];
                        }
                    }

                    break;
            }
        }

        return count;
    }

    public ChessUndo Make(int move)
    {
        var from = From(move);
        var to = To(move);
        var promotion = Promotion(move);
        var piece = Board[from];
        var captured = Board[to];
        var undo = new ChessUndo(captured, Castling, EnPassant, HalfMoves);

        Board[from] = 0;
        Board[to] = promotion == 0 ? piece : (White ? promotion : -promotion);

        if ((move & EnPassantFlag) != 0)
        {
            Board[White ? to - 8 : to + 8] = 0;
        }
        else if ((move & CastleFlag) != 0)
        {
            MoveCastlingRook(to, back: false);
        }

        if (piece == King) _whiteKing = to;
        else if (piece == -King) _blackKing = to;

        Castling &= CastlingKept(from) & CastlingKept(to);
        EnPassant = (move & DoublePushFlag) != 0 ? (from + to) / 2 : -1;
        HalfMoves = piece == Pawn || piece == -Pawn || captured != 0 ? 0 : HalfMoves + 1;
        if (!White) MoveNumber++;
        White = !White;
        return undo;
    }

    public void Unmake(int move, ChessUndo undo)
    {
        White = !White;
        if (!White) MoveNumber--;
        Castling = undo.Castling;
        EnPassant = undo.EnPassant;
        HalfMoves = undo.HalfMoves;

        var from = From(move);
        var to = To(move);
        var piece = Promotion(move) == 0 ? Board[to] : (White ? Pawn : -Pawn);
        Board[from] = piece;
        Board[to] = undo.Captured;

        if ((move & EnPassantFlag) != 0)
        {
            Board[White ? to - 8 : to + 8] = White ? -Pawn : Pawn;
        }
        else if ((move & CastleFlag) != 0)
        {
            MoveCastlingRook(to, back: true);
        }

        if (piece == King) _whiteKing = from;
        else if (piece == -King) _blackKing = from;
    }

    // Rights that survive a move touching this square: a king or rook leaving home, or a rook captured at home.
    private static int CastlingKept(int square) => square switch
    {
        4 => ~(WhiteKingSide | WhiteQueenSide),
        0 => ~WhiteQueenSide,
        7 => ~WhiteKingSide,
        60 => ~(BlackKingSide | BlackQueenSide),
        56 => ~BlackQueenSide,
        63 => ~BlackKingSide,
        _ => ~0,
    };

    private void MoveCastlingRook(int kingTo, bool back)
    {
        // King to the g-file: rook h → f. King to the c-file: rook a → d.
        var kingSide = (kingTo & 7) == 6;
        var home = kingSide ? kingTo + 1 : kingTo - 2;
        var castled = kingSide ? kingTo - 1 : kingTo + 1;
        var (source, target) = back ? (castled, home) : (home, castled);
        Board[target] = Board[source];
        Board[source] = 0;
    }

    private bool CastlingMatchesBoard() =>
        ((Castling & (WhiteKingSide | WhiteQueenSide)) == 0 || Board[4] == King)
        && ((Castling & WhiteKingSide) == 0 || Board[7] == Rook)
        && ((Castling & WhiteQueenSide) == 0 || Board[0] == Rook)
        && ((Castling & (BlackKingSide | BlackQueenSide)) == 0 || Board[60] == -King)
        && ((Castling & BlackKingSide) == 0 || Board[63] == -Rook)
        && ((Castling & BlackQueenSide) == 0 || Board[56] == -Rook);

    private bool EnPassantHasTaker()
    {
        var file = EnPassant & 7;
        var from = White ? EnPassant - 8 : EnPassant + 8;
        var pawn = White ? Pawn : -Pawn;
        return (file > 0 && Board[from - 1] == pawn) || (file < 7 && Board[from + 1] == pawn);
    }

    private void AppendPlacement(StringBuilder text)
    {
        for (var rank = 7; rank >= 0; rank--)
        {
            var empty = 0;
            for (var file = 0; file < 8; file++)
            {
                var piece = Board[rank * 8 + file];
                if (piece == 0)
                {
                    empty++;
                    continue;
                }

                if (empty > 0) text.Append(empty);
                empty = 0;
                text.Append(PieceChar(piece));
            }

            if (empty > 0) text.Append(empty);
            if (rank > 0) text.Append('/');
        }

        text.Append(White ? " w " : " b ");
        if (Castling == 0)
        {
            text.Append('-');
            return;
        }

        if ((Castling & WhiteKingSide) != 0) text.Append('K');
        if ((Castling & WhiteQueenSide) != 0) text.Append('Q');
        if ((Castling & BlackKingSide) != 0) text.Append('k');
        if ((Castling & BlackQueenSide) != 0) text.Append('q');
    }

    private int AddStep(Span<int> moves, int count, int from, int file, int rank, int sign, bool capturesOnly)
    {
        if ((uint)file >= 8 || (uint)rank >= 8) return count;
        var to = rank * 8 + file;
        var target = Board[to] * sign;
        if (target > 0 || (target == 0 && capturesOnly)) return count;
        moves[count++] = from | (to << 6);
        return count;
    }

    private int GeneratePawn(Span<int> moves, int count, int from, int file, int rank, int sign, bool capturesOnly)
    {
        var forward = sign * 8;
        var promotes = rank == (White ? 6 : 1);
        var to = from + forward;

        if (Board[to] == 0)
        {
            if (promotes)
            {
                count = AddPromotions(moves, count, from, to);
            }
            else if (!capturesOnly)
            {
                moves[count++] = from | (to << 6);
                if (rank == (White ? 1 : 6) && Board[to + forward] == 0)
                {
                    moves[count++] = from | ((to + forward) << 6) | DoublePushFlag;
                }
            }
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var f = file + side;
            if ((uint)f >= 8) continue;
            var target = to + side;
            if (Board[target] * sign < 0)
            {
                if (promotes) count = AddPromotions(moves, count, from, target);
                else moves[count++] = from | (target << 6);
            }
            else if (target == EnPassant)
            {
                moves[count++] = from | (target << 6) | EnPassantFlag;
            }
        }

        return count;
    }

    private static int AddPromotions(Span<int> moves, int count, int from, int to)
    {
        for (var piece = Queen; piece >= Knight; piece--)
        {
            moves[count++] = from | (to << 6) | (piece << 12);
        }

        return count;
    }

    private int GenerateCastling(Span<int> moves, int count)
    {
        var home = White ? 4 : 60;
        var kingSide = White ? WhiteKingSide : BlackKingSide;
        var queenSide = White ? WhiteQueenSide : BlackQueenSide;
        if ((Castling & (kingSide | queenSide)) == 0) return count;

        // Not out of check, and not through an attacked square; the landing square is tested like any king move.
        var enemy = !White;
        if ((Castling & kingSide) != 0 && Board[home + 1] == 0 && Board[home + 2] == 0
            && !IsAttacked(home, enemy) && !IsAttacked(home + 1, enemy))
        {
            moves[count++] = home | ((home + 2) << 6) | CastleFlag;
        }

        if ((Castling & queenSide) != 0 && Board[home - 1] == 0 && Board[home - 2] == 0 && Board[home - 3] == 0
            && !IsAttacked(home, enemy) && !IsAttacked(home - 1, enemy))
        {
            moves[count++] = home | ((home - 2) << 6) | CastleFlag;
        }

        return count;
    }
}
