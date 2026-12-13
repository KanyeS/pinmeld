namespace Pinmeld.Api.Features.DataSources.Adapters.Sql;

/// <summary>
/// Reads hand-written SQL just enough to know it's one statement that reads: it skips strings, quoted names and comments
/// the way each database writes them, then looks at what's left. The query also runs in a read-only transaction that's
/// always rolled back (and the docs say to use a read-only database user): this check is the first of those walls.
/// </summary>
internal static class SqlText
{
    /// <summary>What's wrong with this SQL, if anything: more than one statement, or one that doesn't start by reading.</summary>
    public static string? Check(string sql, string kind)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return "Write a query.";
        }

        if (sql.Length > 20_000)
        {
            return "The query is too long.";
        }

        var code = Code(sql, kind);
        if (code is null)
        {
            return "A string, quoted name or comment isn't closed.";
        }

        var trimmed = code.TrimEnd().TrimEnd(';').TrimEnd();
        if (trimmed.Contains(';', StringComparison.Ordinal))
        {
            return "Write one statement: no semicolons between statements.";
        }

        var first = trimmed.TrimStart().TrimStart('(').TrimStart();
        var word = new string([.. first.TakeWhile(char.IsLetter)]).ToUpperInvariant();
        return word is "SELECT" or "WITH" || kind == "postgres" && word is "VALUES" or "TABLE"
            ? null
            : "Charts read data: start the query with SELECT or WITH.";
    }

    /// <summary>
    /// The SQL with strings, quoted names and comments blanked out (so what's left is the statement's own words and
    /// punctuation); null if one isn't closed.
    /// </summary>
    internal static string? Code(string sql, string kind)
    {
        var output = new System.Text.StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            int end;
            if (c == '-' && next == '-' || kind == "mysql" && c == '#')
            {
                end = sql.IndexOf('\n', i);
                end = end < 0 ? sql.Length : end;
            }
            else if (c == '/' && next == '*')
            {
                end = CommentEnd(sql, i, nests: kind is "postgres" or "sqlserver");
                if (end < 0)
                {
                    return null;
                }
            }
            else if (c == '\'' || c == '"' || kind == "mysql" && c == '`' || kind == "sqlserver" && c == '[')
            {
                var close = c == '[' ? ']' : c;
                end = QuotedEnd(sql, i, close, backslash: kind == "mysql" && c != '`' || kind == "postgres" && c == '\'' && i > 0 && sql[i - 1] is 'E' or 'e');
                if (end < 0)
                {
                    return null;
                }
            }
            else if (kind == "postgres" && c == '$' && DollarTag(sql, i) is { } tag)
            {
                var close = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                if (close < 0)
                {
                    return null;
                }

                end = close + tag.Length;
            }
            else
            {
                output.Append(c);
                i++;
                continue;
            }

            output.Append(' ');
            i = end;
        }

        return output.ToString();
    }

    /// <summary>Where a quoted run ends (after its closing quote); a doubled quote is one quote. -1 if it's never closed.</summary>
    private static int QuotedEnd(string sql, int start, char close, bool backslash)
    {
        for (var i = start + 1; i < sql.Length; i++)
        {
            if (backslash && sql[i] == '\\')
            {
                i++;
                continue;
            }

            if (sql[i] == close)
            {
                if (i + 1 < sql.Length && sql[i + 1] == close)
                {
                    i++;
                    continue;
                }

                return i + 1;
            }
        }

        return -1;
    }

    private static int CommentEnd(string sql, int start, bool nests)
    {
        var depth = 0;
        for (var i = start; i < sql.Length - 1; i++)
        {
            if (sql[i] == '/' && sql[i + 1] == '*')
            {
                depth = nests ? depth + 1 : 1;
                i++;
            }
            else if (sql[i] == '*' && sql[i + 1] == '/')
            {
                depth--;
                i++;
                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }

        return -1;
    }

    /// <summary>A Postgres dollar quote's tag ($$ or $name$) starting here, or null.</summary>
    private static string? DollarTag(string sql, int start)
    {
        var i = start + 1;
        while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_'))
        {
            i++;
        }

        return i < sql.Length && sql[i] == '$' && (i == start + 1 || !char.IsDigit(sql[start + 1])) ? sql[start..(i + 1)] : null;
    }
}
