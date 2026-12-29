namespace Simplic.OxS.ABAC.Runtime;

/// <summary>
/// Matches policy action patterns against actions.
/// <para>
/// A <c>*</c> stands for any text, including none, and may appear anywhere and more than once:
/// <c>oxs:hr.*</c> covers every HR action, <c>oxs:*:write</c> every write action of every service and
/// <c>oxs:hr.employee*:read</c> every read action around employees. A pattern without <c>*</c> must equal
/// the action. Matching ignores case.
/// </para>
/// </summary>
public static class AbacActionPattern
{
    /// <summary>Returns <c>true</c> when <paramref name="pattern"/> matches <paramref name="action"/>.</summary>
    public static bool Matches(string? pattern, string? action)
    {
        if (string.IsNullOrEmpty(pattern) || action == null)
            return false;

        if (!pattern.Contains('*'))
            return string.Equals(pattern, action, StringComparison.OrdinalIgnoreCase);

        // Greedy wildcard matching with backtracking to the last '*' (linear in practice, no regex).
        int p = 0, a = 0, star = -1, mark = 0;
        while (a < action.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && CharEquals(pattern[p], action[a]))
            {
                p++;
                a++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = a;
            }
            else if (star >= 0)
            {
                p = star + 1;
                a = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;

        return p == pattern.Length;
    }

    /// <summary>Returns <c>true</c> when any of <paramref name="patterns"/> matches <paramref name="action"/>.</summary>
    public static bool MatchesAny(IEnumerable<string>? patterns, string action)
    {
        foreach (var pattern in patterns ?? [])
        {
            if (Matches(pattern, action))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The fixed text before the first <c>*</c>; every action the pattern matches starts with it.
    /// For a pattern without <c>*</c> this is the whole pattern.
    /// </summary>
    public static string LiteralPrefix(string pattern)
    {
        var index = pattern.IndexOf('*');
        return index < 0 ? pattern : pattern[..index];
    }

    private static bool CharEquals(char x, char y)
        => x == y || char.ToUpperInvariant(x) == char.ToUpperInvariant(y);
}
