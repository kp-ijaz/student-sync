namespace StudentSync.Domain.Play;

/// <summary>A Sudoku with exactly one solution. Cells are row by row; 0 = empty.</summary>
public sealed record SudokuPuzzle(int[] Givens, int[] Solution)
{
    public string GivensText => string.Concat(Givens);
}

/// <summary>Builds the day's Sudoku from a seed and checks a filled grid (pure, unit-tested).</summary>
public static class Sudoku
{
    /// <summary>How many numbers are given at each level (1 easy, 2 medium, 3 hard). Fewer is harder.</summary>
    public static int GivensFor(int level) => level switch { 1 => 40, 2 => 32, _ => 27 };

    public static SudokuPuzzle Generate(string seed, int level)
    {
        var rng = new StableRandom(seed);
        var solution = new int[81];
        Fill(solution, rng);
        var givens = (int[])solution.Clone();
        var order = Enumerable.Range(0, 81).ToList();
        rng.Shuffle(order);
        var left = 81;
        var target = GivensFor(level);
        foreach (var cell in order)
        {
            if (left <= target) break;
            var kept = givens[cell];
            givens[cell] = 0;
            // A number is removed only while the puzzle still has one solution.
            if (CountSolutions((int[])givens.Clone(), 2) == 1) left--;
            else givens[cell] = kept;
        }
        return new SudokuPuzzle(givens, solution);
    }

    /// <summary>True when <paramref name="grid"/> (81 digits) keeps every given and is a complete, valid Sudoku.</summary>
    public static bool IsSolved(SudokuPuzzle puzzle, string? grid)
    {
        if (grid is null || grid.Length != 81) return false;
        for (var i = 0; i < 81; i++)
        {
            var d = grid[i] - '0';
            if (d is < 1 or > 9 || d != puzzle.Solution[i]) return false;
        }
        return true;
    }

    private static bool Fill(int[] g, StableRandom rng)
    {
        var cell = Array.IndexOf(g, 0);
        if (cell < 0) return true;
        var digits = Enumerable.Range(1, 9).ToList();
        rng.Shuffle(digits);
        foreach (var d in digits)
        {
            if (!Fits(g, cell, d)) continue;
            g[cell] = d;
            if (Fill(g, rng)) return true;
            g[cell] = 0;
        }
        return false;
    }

    private static bool Fits(int[] g, int cell, int d)
    {
        int r = cell / 9, c = cell % 9, br = r / 3 * 3, bc = c / 3 * 3;
        for (var i = 0; i < 9; i++)
            if (g[r * 9 + i] == d || g[i * 9 + c] == d || g[(br + i / 3) * 9 + bc + i % 3] == d) return false;
        return true;
    }

    /// <summary>Counts solutions up to <paramref name="limit"/>, always filling the cell with the fewest choices first.</summary>
    private static int CountSolutions(int[] g, int limit)
    {
        int best = -1, bestCount = 10;
        for (var cell = 0; cell < 81; cell++)
        {
            if (g[cell] != 0) continue;
            var n = 0;
            for (var d = 1; d <= 9; d++) if (Fits(g, cell, d)) n++;
            if (n == 0) return 0;
            if (n < bestCount) { (best, bestCount) = (cell, n); if (n == 1) break; }
        }
        if (best < 0) return 1;
        var total = 0;
        for (var d = 1; d <= 9 && total < limit; d++)
        {
            if (!Fits(g, best, d)) continue;
            g[best] = d;
            total += CountSolutions(g, limit - total);
            g[best] = 0;
        }
        return total;
    }
}
