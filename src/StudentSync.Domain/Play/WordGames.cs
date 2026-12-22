namespace StudentSync.Domain.Play;

/// <summary>Where a word lies in a word search: the first letter and the step to the next one.</summary>
public sealed record WordPlacement(string Word, int Row, int Col, int StepRow, int StepCol);

public sealed record WordSearchPuzzle(string Theme, string[] Rows, IReadOnlyList<string> Words, IReadOnlyList<WordPlacement> Placements);

/// <summary>The day's word search, built from a seed, and the check of what a student found (pure, unit-tested).</summary>
public static class WordSearch
{
    // School words by theme, 3 to 9 letters, so the grid is also a little revision.
    private static readonly (string Theme, string[] Words)[] Themes =
    [
        ("Science", ["ATOM", "CELL", "ENERGY", "FORCE", "GRAVITY", "MAGNET", "PLANT", "OXYGEN", "LIGHT", "SOUND", "METAL", "LIQUID", "SOLID", "MOTION", "CIRCUIT", "FOSSIL"]),
        ("Maths", ["ANGLE", "CIRCLE", "DIGIT", "EQUAL", "FACTOR", "GRAPH", "MEDIAN", "NUMBER", "PRIME", "RATIO", "SQUARE", "SUM", "RADIUS", "DECIMAL", "AVERAGE", "PERCENT"]),
        ("Geography", ["RIVER", "OCEAN", "DESERT", "ISLAND", "VALLEY", "FOREST", "CLIMATE", "MAP", "DELTA", "PLAIN", "CANYON", "GLACIER", "HARBOUR", "EQUATOR", "PLATEAU", "MONSOON"]),
        ("Space", ["EARTH", "MARS", "MOON", "ORBIT", "PLANET", "COMET", "STAR", "SATURN", "GALAXY", "ROCKET", "VENUS", "SOLAR", "METEOR", "JUPITER", "NEPTUNE", "ECLIPSE"]),
        ("Human body", ["HEART", "LUNGS", "BRAIN", "BONE", "MUSCLE", "BLOOD", "SKIN", "NERVE", "LIVER", "KIDNEY", "TEETH", "SPINE", "TONGUE", "STOMACH", "SKULL", "VEIN"]),
        ("English", ["NOUN", "VERB", "ADVERB", "CLAUSE", "COMMA", "PLURAL", "TENSE", "PREFIX", "SUFFIX", "RHYME", "SIMILE", "VOWEL", "PHRASE", "SUBJECT", "OBJECT", "SYNONYM"]),
        ("Animals", ["TIGER", "EAGLE", "WHALE", "CAMEL", "ZEBRA", "OTTER", "PANDA", "SHARK", "FALCON", "RABBIT", "MONKEY", "DOLPHIN", "GIRAFFE", "PENGUIN", "LIZARD", "BEAVER"]),
    ];

    public static (int Size, int Words) Shape(int level) => level switch { 1 => (8, 6), 2 => (10, 8), _ => (12, 10) };

    public static WordSearchPuzzle Generate(string seed, int level)
    {
        var rng = new StableRandom(seed);
        var (size, count) = Shape(level);
        var (theme, all) = Themes[rng.Next(Themes.Length)];
        // Easy: across and down. Medium: also diagonal. Hard: also backwards.
        (int, int)[] steps = level switch
        {
            1 => [(0, 1), (1, 0)],
            2 => [(0, 1), (1, 0), (1, 1)],
            _ => [(0, 1), (1, 0), (1, 1), (0, -1), (-1, 0), (-1, -1), (1, -1), (-1, 1)],
        };
        var words = all.Where(w => w.Length <= size).ToList();
        rng.Shuffle(words);
        var grid = new char[size, size];
        var placed = new List<WordPlacement>();
        foreach (var word in words)
        {
            if (placed.Count == count) break;
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var (dr, dc) = steps[rng.Next(steps.Length)];
                int r = rng.Next(size), c = rng.Next(size);
                if (!Fits(grid, size, word, r, c, dr, dc)) continue;
                for (var i = 0; i < word.Length; i++) grid[r + dr * i, c + dc * i] = word[i];
                placed.Add(new WordPlacement(word, r, c, dr, dc));
                break;
            }
        }
        var rows = new string[size];
        for (var r = 0; r < size; r++)
        {
            var line = new char[size];
            for (var c = 0; c < size; c++) line[c] = grid[r, c] == '\0' ? (char)('A' + rng.Next(26)) : grid[r, c];
            rows[r] = new string(line);
        }
        return new WordSearchPuzzle(theme, rows, placed.Select(p => p.Word).Order().ToList(), placed);
    }

    private static bool Fits(char[,] grid, int size, string word, int r, int c, int dr, int dc)
    {
        for (var i = 0; i < word.Length; i++)
        {
            int rr = r + dr * i, cc = c + dc * i;
            if (rr < 0 || cc < 0 || rr >= size || cc >= size) return false;
            if (grid[rr, cc] != '\0' && grid[rr, cc] != word[i]) return false;
        }
        return true;
    }

    /// <summary>The word that lies between two cells of the grid (in either direction), when it is one of the puzzle's words.</summary>
    public static string? WordBetween(WordSearchPuzzle p, int r1, int c1, int r2, int c2)
    {
        int size = p.Rows.Length, dr = Math.Sign(r2 - r1), dc = Math.Sign(c2 - c1);
        int len = Math.Max(Math.Abs(r2 - r1), Math.Abs(c2 - c1)) + 1;
        if (r1 < 0 || c1 < 0 || r2 < 0 || c2 < 0 || r1 >= size || c1 >= size || r2 >= size || c2 >= size) return null;
        // Only straight lines: along a row, a column or an exact diagonal.
        if (!(r1 == r2 || c1 == c2 || Math.Abs(r2 - r1) == Math.Abs(c2 - c1))) return null;
        var letters = new char[len];
        for (var i = 0; i < len; i++) letters[i] = p.Rows[r1 + dr * i][c1 + dc * i];
        var text = new string(letters);
        var back = new string(letters.Reverse().ToArray());
        return p.Words.FirstOrDefault(w => w == text || w == back);
    }

    /// <summary>True when every word of the puzzle is found by the given pairs of cells.</summary>
    public static bool AllFound(WordSearchPuzzle p, IEnumerable<(int R1, int C1, int R2, int C2)> found) =>
        found.Select(f => WordBetween(p, f.R1, f.C1, f.R2, f.C2)).Where(w => w is not null).Distinct().Count() == p.Words.Count;
}

public enum LetterMark { Absent, Present, Correct }

/// <summary>Guess the word: a hidden school word, six tries, and a mark for every letter of a guess (pure, unit-tested).</summary>
public static class WordGuess
{
    private static readonly string[][] Lists =
    [
        ["BOOK", "DESK", "MATH", "QUIZ", "TEST", "PLAN", "GOAL", "IDEA", "FACT", "READ", "WORD", "MARK", "TIME", "ROOT", "LEAF", "SEED", "RAIN", "WIND", "STAR", "MOON", "GOLD", "IRON", "SALT", "HEAT", "WAVE", "ATOM", "CELL", "CUBE", "AREA", "ZERO"],
        ["LEARN", "STUDY", "CLASS", "GRADE", "CHALK", "PAPER", "ANGLE", "PRIME", "GRAPH", "RATIO", "PLANT", "WATER", "EARTH", "LIGHT", "SOUND", "FORCE", "METAL", "RIVER", "OCEAN", "CLOUD", "STORM", "HEART", "BRAIN", "NERVE", "ORBIT", "COMET", "SOLAR", "POWER", "MOTOR", "LEVER", "SCALE", "RULER", "ESSAY", "STORY", "RHYME", "VOWEL", "TENSE", "MONTH", "DAILY", "SMART"],
        ["SCHOOL", "LESSON", "ANSWER", "PENCIL", "ERASER", "FIGURE", "CIRCLE", "SQUARE", "NUMBER", "FACTOR", "MEDIAN", "ENERGY", "MAGNET", "OXYGEN", "PLANET", "GALAXY", "ROCKET", "DESERT", "ISLAND", "FOREST", "VALLEY", "MUSCLE", "KIDNEY", "LIQUID", "MOTION", "FOSSIL", "ADVERB", "CLAUSE", "PLURAL", "PREFIX", "SUFFIX", "PHRASE", "SIMILE", "RADIUS", "VOLUME", "LENGTH", "DEGREE", "SYMBOL", "METHOD", "THEORY"],
    ];

    public static int Letters(int level) => level switch { 1 => 4, 2 => 5, _ => 6 };

    public static string Pick(string seed, int level)
    {
        var list = Lists[Math.Clamp(level, 1, 3) - 1].Where(w => w.Length == Letters(level)).ToArray();
        return list[new StableRandom(seed).Next(list.Length)];
    }

    /// <summary>
    /// Marks each letter of a guess: in the right place, in the word elsewhere, or not in the word. A letter is marked
    /// "elsewhere" no more often than it is left in the answer.
    /// </summary>
    public static LetterMark[] Mark(string answer, string guess)
    {
        var marks = new LetterMark[answer.Length];
        var left = new Dictionary<char, int>();
        for (var i = 0; i < answer.Length; i++)
        {
            if (guess[i] == answer[i]) marks[i] = LetterMark.Correct;
            else left[answer[i]] = left.GetValueOrDefault(answer[i]) + 1;
        }
        for (var i = 0; i < answer.Length; i++)
        {
            if (marks[i] == LetterMark.Correct || left.GetValueOrDefault(guess[i]) == 0) continue;
            marks[i] = LetterMark.Present;
            left[guess[i]]--;
        }
        return marks;
    }

    /// <summary>A guess must be letters only and as long as the answer; any such word is accepted (there is no dictionary).</summary>
    public static string? Clean(string? guess, int letters)
    {
        var g = (guess ?? "").Trim().ToUpperInvariant();
        return g.Length == letters && g.All(c => c is >= 'A' and <= 'Z') ? g : null;
    }
}
