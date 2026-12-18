using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Formatting;
using SqlPrompter.Core.Lexing;
using SqlPrompter.Core.Sql;

namespace SqlPrompter.Core.Editing
{
    /// <summary>Add Square Brackets and Apply Casing (#583): change single words of the script and nothing else (no layout, no white space).</summary>
    public static class IdentifierRefactorings
    {
        /// <summary>
        /// Keywords that are not reserved and that the casing of the formatter does not know: they are never identifiers when they stand alone, so they get no
        /// brackets. A part of a name with a dot (<c>t.Rows</c>) gets them anyway.
        /// </summary>
        private static readonly HashSet<string> NotIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GO", "THROW", "TRY", "CATCH", "APPLY", "PARTITION", "OUTPUT", "OUT", "READONLY", "TIES", "MAX",
            "UNBOUNDED", "PRECEDING", "FOLLOWING", "ROW", "ROWS", "RANGE", "ONLY", "NEXT", "FIRST", "LAST", "OFFSET",
            "MATCHED", "TARGET", "SOURCE", "AT", "ZONE", "INCLUDE", "WINDOW", "USING",
            "XML", "JSON", "AUTO", "PATH", "RAW", "EXPLICIT", "ELEMENTS", "ROOT", "TYPE", "XMLSCHEMA", "XMLDATA", "BINARY", "BASE64",
            "INCLUDE_NULL_VALUES", "WITHOUT_ARRAY_WRAPPER", "XSINIL", "ABSENT",
            "LEVEL", "ISOLATION", "COMMITTED", "UNCOMMITTED", "REPEATABLE", "SERIALIZABLE", "SNAPSHOT",
            "ENCRYPTION", "SCHEMABINDING", "RECOMPILE", "NATIVE_COMPILATION", "OWNER", "CALLER", "SELF", "RETURNS", "CALLED", "INPUT", "INLINE",
            "PERSISTED", "SPARSE", "FILESTREAM", "MASKED", "HIDDEN", "GENERATED", "ALWAYS", "START", "PERIOD", "SYSTEM_TIME", "SYSTEM_VERSIONING",
            "DATA_COMPRESSION", "PAGE", "NONE", "ONLINE", "SORT_IN_TEMPDB", "DROP_EXISTING", "PAD_INDEX", "STATISTICS_NORECOMPUTE",
            "ALLOW_ROW_LOCKS", "ALLOW_PAGE_LOCKS", "IGNORE_DUP_KEY", "LOCK_ESCALATION", "DELAY", "TIMEOUT", "RECEIVE", "SEND", "CONVERSATION",
            "DIALOG", "MARK", "DELAYED_DURABILITY", "LOGIN", "PASSWORD", "STATUSONLY", "CONTAINED", "FORMAT", "NOINIT", "INIT", "STATS",
            "LOCAL", "GLOBAL", "STATIC", "KEYSET", "DYNAMIC", "FAST_FORWARD", "FORWARD_ONLY", "SCROLL", "SCROLL_LOCKS", "OPTIMISTIC", "READ_ONLY",
            "TYPE_WARNING", "PRIOR", "ABSOLUTE", "RELATIVE", "CYCLE", "INCREMENT", "MINVALUE", "MAXVALUE", "CACHE", "SEQUENCE", "RESTART",
            "REBUILD", "REORGANIZE",
        };

        /// <summary>Keywords that start a statement: the end of the options of a statement without a semicolon.</summary>
        private static readonly HashSet<string> StatementStarts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "CREATE", "ALTER", "DROP", "EXEC", "EXECUTE", "DECLARE", "SET", "IF", "WHILE", "BEGIN", "END",
            "USE", "GO", "PRINT", "RETURN", "RAISERROR", "THROW", "TRUNCATE", "GRANT", "DENY", "REVOKE", "BACKUP", "RESTORE", "DBCC", "WITH", "COMMIT", "ROLLBACK",
        };
        /// <summary>Functions whose first argument is a date part (<c>DATEADD(day, ...)</c>), which is no identifier.</summary>
        private static readonly HashSet<string> DatePartFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATEPART", "DATENAME", "DATETRUNC", "DATE_BUCKET",
        };

        /// <summary>
        /// Puts every identifier (object, column, alias, schema, database, temporary table) in square brackets. Bracketed and double-quoted names, variables,
        /// keywords, data types, built-in functions, date parts, labels, strings and comments stay as they are.
        /// </summary>
        public static string AddBrackets(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            var all = Lexer.Tokenize(text);
            var code = all.Where(t => t.Kind != TokenKind.Comment).ToList();
            var keywordLike = KeywordLike(code);
            var keyword = new bool[code.Count];
            var name = new bool[code.Count];
            MarkHintsAndOptions(code, keyword, name);
            var edits = new List<Tuple<int, int, string>>();
            for (var i = 0; i < code.Count; i++)
            {
                var token = code[i];
                if (token.Kind != TokenKind.Word || keywordLike[i] || keyword[i] || IsSqlCmd(text, token))
                {
                    continue;
                }

                var previous = i > 0 ? code[i - 1] : null;
                var next = i + 1 < code.Count ? code[i + 1] : null;
                var qualified = (previous != null && previous.Kind == TokenKind.Dot) || (next != null && next.Kind == TokenKind.Dot);
                if (Keywords.IsReserved(token.Text) || (!qualified && NotIdentifiers.Contains(token.Text)))
                {
                    continue;
                }

                // A function call (a user function has a schema, so its name parts are qualified), a label, a static method (geography::Point).
                // A table before its hints (FROM T (NOLOCK)) and an index in FORCESEEK (ix (a, b)) are names although a parenthesis follows.
                // So is the table of INSERT INTO T (a, b) and CREATE TABLE T (...), and a common table expression cte (a, b) AS (...).
                var tableBeforeColumns = previous != null && (previous.IsWord("INTO") || previous.IsWord("INSERT") || previous.IsWord("TABLE"));
                if (!tableBeforeColumns && next != null && next.Kind == TokenKind.OpenParen)
                {
                    var close = MatchingParen(code, i + 1);
                    tableBeforeColumns = close + 2 < code.Count && code[close + 1].IsWord("AS") && code[close + 2].Kind == TokenKind.OpenParen;
                }
                if (next != null && next.Kind == TokenKind.OpenParen && !qualified && !name[i] && !tableBeforeColumns)
                {
                    continue;
                }

                // COLLATE Latin1_General_CI_AS, OUTPUT $action, INNER HASH JOIN, NEXT VALUE FOR, AT TIME ZONE.
                if ((previous != null && previous.IsWord("COLLATE")) || (token.Start > 0 && text[token.Start - 1] == '$') ||
                    (next != null && next.IsWord("JOIN") && previous != null && (previous.IsWord("INNER") || previous.IsWord("OUTER") || previous.IsWord("LEFT") || previous.IsWord("RIGHT") || previous.IsWord("FULL"))) ||
                    (token.IsWord("VALUE") && previous != null && previous.IsWord("NEXT") && next != null && next.IsWord("FOR")) ||
                    (token.IsWord("TIME") && previous != null && previous.IsWord("AT") && next != null && next.IsWord("ZONE")))
                {
                    continue;
                }

                if ((next != null && next.Kind == TokenKind.Operator && next.Text.StartsWith(":", StringComparison.Ordinal)) ||
                    (previous != null && previous.Kind == TokenKind.Operator && previous.Text.EndsWith(":", StringComparison.Ordinal)))
                {
                    continue;
                }

                if (previous != null && previous.Kind == TokenKind.OpenParen && i >= 2 && code[i - 2].Kind == TokenKind.Word && DatePartFunctions.Contains(code[i - 2].Text))
                {
                    continue;
                }

                if (IsXmlMethod(code, i))
                {
                    continue;
                }

                edits.Add(Tuple.Create(token.Start, token.End, "[" + token.Text.Replace("]", "]]") + "]"));
            }

            return Apply(text, edits);
        }

        /// <summary>Keywords, built-in functions, data types and global variables (<c>@@ROWCOUNT</c>) get the case of the style; nothing else changes.</summary>
        public static string ApplyCasing(string text, FormatStyle style)
        {
            if (string.IsNullOrEmpty(text) || style == null)
            {
                return text ?? string.Empty;
            }

            var code = Lexer.Tokenize(text).Where(t => t.Kind != TokenKind.Comment).ToList();
            var edits = new List<Tuple<int, int, string>>();
            foreach (var statement in Statements(code))
            {
                var cased = FormatTokens.CaseAll(statement, style);
                for (var i = 0; i < statement.Count; i++)
                {
                    var token = statement[i];
                    if ((token.Kind == TokenKind.Word || token.Kind == TokenKind.Variable) && !string.Equals(cased[i], token.Text, StringComparison.Ordinal))
                    {
                        edits.Add(Tuple.Create(token.Start, token.End, cased[i]));
                    }
                }
            }

            return Apply(text, edits);
        }

        /// <summary>For each token: the casing of the formatter treats it as a keyword, a built-in function or a data type where it stands.</summary>
        private static bool[] KeywordLike(List<Token> code)
        {
            var result = new bool[code.Count];
            var upper = new FormatStyle { KeywordCase = CaseStyle.Upper, FunctionCase = CaseStyle.Upper, DataTypeCase = CaseStyle.Upper };
            var lower = new FormatStyle { KeywordCase = CaseStyle.Lower, FunctionCase = CaseStyle.Lower, DataTypeCase = CaseStyle.Lower };
            var offset = 0;
            foreach (var statement in Statements(code))
            {
                var up = FormatTokens.CaseAll(statement, upper);
                var low = FormatTokens.CaseAll(statement, lower);
                for (var i = 0; i < statement.Count; i++)
                {
                    var t = statement[i].Text;
                    result[offset + i] = statement[i].Kind == TokenKind.Word && (!string.Equals(up[i], t, StringComparison.Ordinal) || !string.Equals(low[i], t, StringComparison.Ordinal));
                }

                offset += statement.Count;
            }

            return result;
        }

        /// <summary>
        /// Marks the words that are keywords by their place although neither the reserved words nor the casing of the formatter know them (#602): table
        /// hints with and without WITH, the options of WITH ( ... ) and OPTION ( ... ), SET options and their values, DBCC and the options of RAISERROR.
        /// A word left without brackets stays valid T-SQL, a bracketed keyword does not, so in doubt a word is marked as a keyword.
        /// </summary>
        private static void MarkHintsAndOptions(List<Token> code, bool[] keyword, bool[] name)
        {
            MarkStatementOptions(code, keyword);


            for (var open = 0; open < code.Count; open++)
            {
                if (code[open].Kind != TokenKind.OpenParen)
                {
                    continue;
                }

                var close = MatchingParen(code, open);
                var opener = open > 0 && code[open - 1].Kind == TokenKind.Word ? code[open - 1] : null;
                if (opener != null && opener.IsWord("OPTION"))
                {
                    // OPTION (MAXDOP 1, OPTIMIZE FOR (@p UNKNOWN), TABLE HINT (T, NOLOCK)): the object of TABLE HINT is the only name.
                    for (var k = open + 1; k < close; k++)
                    {
                        if (code[k].Kind == TokenKind.Word && (ContextKeywords.IsQueryHint(code[k].Text) || ContextKeywords.IsTableHint(code[k].Text)))
                        {
                            keyword[k] = true;
                        }
                    }
                }
                else if (opener != null && opener.IsWord("WITH"))
                {
                    // FROM T WITH (NOLOCK, INDEX (ix)), CREATE INDEX ... WITH (FILLFACTOR = 90, ONLINE = ON (...)); not OPENJSON (...) WITH (Id int '$.id').
                    MarkOptionList(code, open, close, keyword, name);
                }
                else if (IsHintListWithoutWith(code, open, close))
                {
                    // FROM T (NOLOCK), JOIN U AS b (NOLOCK, INDEX (ix)): deprecated, but valid.
                    name[open - 1] = true;
                    MarkOptionList(code, open, close, keyword, name);
                }
            }
        }

        /// <summary>
        /// The words that are keywords after a statement keyword: SET options and their values (also without a semicolon, where the statement splitter
        /// glues SET to the statement before it), DBCC with its arguments and options, and the options of RAISERROR ( ... ) WITH.
        /// </summary>
        private static void MarkStatementOptions(List<Token> code, bool[] keyword)
        {
            for (var i = 0; i + 1 < code.Count; i++)
            {
                var next = code[i + 1];
                var afterNext = i + 2 < code.Count ? code[i + 2] : null;
                if (code[i].IsWord("SET") && next.Kind == TokenKind.Word && !next.IsWord("IDENTITY_INSERT") &&
                    (afterNext == null || (afterNext.Kind != TokenKind.Operator && afterNext.Kind != TokenKind.Dot)))
                {
                    // SET DEADLOCK_PRIORITY LOW, SET DATEFORMAT dmy, SET STATISTICS IO, TIME ON; not UPDATE ... SET a = 1 or SET a.b = 1.
                    keyword[i + 1] = true;
                    for (var k = i + 2; k < code.Count && k < i + 8; k++)
                    {
                        var token = code[k];
                        if (token.Kind == TokenKind.Semicolon || (token.Kind == TokenKind.Word && Keywords.IsReserved(token.Text) && !token.IsWord("ON") && !token.IsWord("OFF")))
                        {
                            break;
                        }

                        if (token.Kind == TokenKind.Word)
                        {
                            keyword[k] = true;
                            if (token.IsWord("ON") || token.IsWord("OFF"))
                            {
                                break;
                            }
                        }
                    }
                }
                else if (code[i].IsWord("DBCC") && next.Kind == TokenKind.Word)
                {
                    // DBCC CHECKIDENT ('dbo.T', RESEED, 0) WITH NO_INFOMSGS: names are in strings or stay as plain words.
                    keyword[i + 1] = true;
                    var k = i + 2;
                    if (k < code.Count && code[k].Kind == TokenKind.OpenParen)
                    {
                        var close = MatchingParen(code, k);
                        for (; k < close; k++)
                        {
                            if (code[k].Kind == TokenKind.Word && code[k - 1].Kind != TokenKind.Dot && (k + 1 >= code.Count || code[k + 1].Kind != TokenKind.Dot))
                            {
                                keyword[k] = true;
                            }
                        }

                        k = close + 1;
                    }

                    MarkWithOptions(code, k, keyword);
                }
                else if (code[i].IsWord("WITH") && next.Kind == TokenKind.Word &&
                         (afterNext == null || (!afterNext.IsWord("AS") && afterNext.Kind != TokenKind.OpenParen && afterNext.Kind != TokenKind.Dot)))
                {
                    // UPDATE STATISTICS T WITH FULLSCAN, BACKUP ... WITH COMPRESSION, GROUP BY a WITH ROLLUP; not WITH cte AS ( or WITH cte (a) AS (.
                    MarkWithOptions(code, i, keyword);
                }
                else if (code[i].IsWord("ALTER") && next.IsWord("DATABASE"))
                {
                    // ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 4, ALTER DATABASE CURRENT SET RECOVERY SIMPLE: options up to the next statement.
                    var k = i + 2;
                    if (k < code.Count && code[k].IsWord("SCOPED"))
                    {
                        keyword[k] = true;
                        if (k + 1 < code.Count && code[k + 1].IsWord("CONFIGURATION"))
                        {
                            keyword[k + 1] = true;
                        }
                    }

                    while (k < code.Count && !code[k].IsWord("SET") && code[k].Kind != TokenKind.Semicolon && k < i + 6)
                    {
                        k++;
                    }

                    if (k < code.Count && code[k].IsWord("SET"))
                    {
                        for (k++; k < code.Count && code[k].Kind != TokenKind.Semicolon && !StatementStarts.Contains(code[k].Text); k++)
                        {
                            if (code[k].Kind == TokenKind.Word && code[k - 1].Kind != TokenKind.Dot && (k + 1 >= code.Count || code[k + 1].Kind != TokenKind.Dot))
                            {
                                keyword[k] = true;
                            }
                        }
                    }
                }
                else if (code[i].IsWord("RAISERROR") && next.Kind == TokenKind.OpenParen)
                {
                    // RAISERROR ('x', 16, 1) WITH NOWAIT, LOG, SETERROR.
                    MarkWithOptions(code, MatchingParen(code, i + 1) + 1, keyword);
                }
            }
        }

        /// <summary>
        /// The options after WITH at <paramref name="k"/>: <c>WITH NOWAIT, LOG</c>, <c>WITH FULLSCAN, NORECOMPUTE</c>, <c>WITH COMPRESSION, STATS = 10</c>,
        /// <c>WITH SAMPLE 50 PERCENT</c>. A word value after an equals sign is an option value too.
        /// </summary>
        private static void MarkWithOptions(List<Token> code, int k, bool[] keyword)
        {
            if (k >= code.Count || !code[k].IsWord("WITH"))
            {
                return;
            }

            for (k++; k < code.Count && code[k].Kind == TokenKind.Word; k++)
            {
                keyword[k] = true;
                k++;
                if (k + 1 < code.Count && code[k].Kind == TokenKind.Operator && code[k].Text == "=")
                {
                    if (code[k + 1].Kind == TokenKind.Word)
                    {
                        keyword[k + 1] = true;
                    }

                    k += 2;
                }
                else if (k + 1 < code.Count && code[k].Kind == TokenKind.Number && code[k + 1].Kind == TokenKind.Word)
                {
                    keyword[k + 1] = true;
                    k += 2;
                }

                if (k >= code.Count || code[k].Kind != TokenKind.Comma)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// The list of WITH ( ... ) or of table hints: a hint at the start of an item (<c>NOLOCK</c>, <c>FORCESEEK (ix (a))</c>) and an option before an
        /// equals sign (<c>FILLFACTOR = 90</c>, <c>HISTORY_TABLE = dbo.H</c>) are keywords; an index inside the parentheses of a hint is a name.
        /// </summary>
        private static void MarkOptionList(List<Token> code, int open, int close, bool[] keyword, bool[] name)
        {
            var depth = 0;
            var hintDepth = -1;
            for (var k = open + 1; k < close; k++)
            {
                var token = code[k];
                if (token.Kind == TokenKind.OpenParen)
                {
                    depth++;
                    continue;
                }

                if (token.Kind == TokenKind.CloseParen)
                {
                    depth--;
                    if (depth <= hintDepth)
                    {
                        hintDepth = -1;
                    }

                    continue;
                }

                if (token.Kind != TokenKind.Word)
                {
                    continue;
                }

                var previous = code[k - 1];
                var next = code[k + 1];
                var itemStart = previous.Kind == TokenKind.OpenParen || previous.Kind == TokenKind.Comma;
                if (itemStart && next.Kind == TokenKind.Operator && next.Text == "=")
                {
                    keyword[k] = true;
                }
                else if (depth == 0 && itemStart && ContextKeywords.IsTableHint(token.Text))
                {
                    keyword[k] = true;
                    if (next.Kind == TokenKind.OpenParen && hintDepth < 0)
                    {
                        hintDepth = depth;
                    }
                }
                else if (hintDepth >= 0 && next.Kind == TokenKind.OpenParen)
                {
                    // FORCESEEK (ix (a, b)): the index before its columns.
                    name[k] = true;
                }
            }
        }

        /// <summary>A table hint list without WITH after a table or an alias: FROM T (NOLOCK), FROM dbo.T AS t (NOLOCK, INDEX (ix)), JOIN U b (NOLOCK).</summary>
        private static bool IsHintListWithoutWith(List<Token> code, int open, int close)
        {
            if (open == 0 || code[open - 1].Kind != TokenKind.Word || Keywords.IsReserved(code[open - 1].Text) || close <= open + 1)
            {
                return false;
            }

            // Every item starts with a hint.
            var depth = 0;
            for (var k = open + 1; k < close; k++)
            {
                var token = code[k];
                if (token.Kind == TokenKind.OpenParen)
                {
                    depth++;
                }
                else if (token.Kind == TokenKind.CloseParen)
                {
                    depth--;
                }
                else if (depth == 0 && (code[k - 1].Kind == TokenKind.OpenParen || code[k - 1].Kind == TokenKind.Comma) &&
                         (token.Kind != TokenKind.Word || !ContextKeywords.IsTableHint(token.Text)))
                {
                    return false;
                }
            }

            // The word before the parenthesis is a table or an alias: FROM, JOIN, UPDATE, INTO, a comma, AS, a dot or another name come before it.
            var p = open - 2;
            if (p < 0)
            {
                return false;
            }

            var before = code[p];
            return before.Kind == TokenKind.Dot || before.Kind == TokenKind.Comma ||
                   before.IsWord("FROM") || before.IsWord("JOIN") || before.IsWord("UPDATE") || before.IsWord("INTO") || before.IsWord("AS") ||
                   (before.Kind == TokenKind.Word && !Keywords.IsReserved(before.Text) && p > 0 && code[p - 1].Kind != TokenKind.OpenParen);
        }

        private static int MatchingParen(List<Token> code, int open)
        {
            var depth = 0;
            for (var k = open; k < code.Count; k++)
            {
                if (code[k].Kind == TokenKind.OpenParen)
                {
                    depth++;
                }
                else if (code[k].Kind == TokenKind.CloseParen && --depth == 0)
                {
                    return k;
                }
            }

            return code.Count;
        }

        private static IEnumerable<List<Token>> Statements(List<Token> code)
        {
            if (code.Count == 0)
            {
                yield break;
            }

            var bounds = StatementSplitter.Split(code);
            for (var s = 0; s < bounds.Count; s++)
            {
                var end = s + 1 < bounds.Count ? bounds[s + 1] : code.Count;
                yield return code.GetRange(bounds[s], end - bounds[s]);
            }
        }

        /// <summary>The method of an xml value: <c>x.value(</c>, <c>.query(</c>, <c>.nodes(</c>, <c>.exist(</c>, <c>.modify(</c>.</summary>
        private static bool IsXmlMethod(List<Token> code, int i)
        {
            var word = code[i].Text;
            return i > 0 && code[i - 1].Kind == TokenKind.Dot && i + 1 < code.Count && code[i + 1].Kind == TokenKind.OpenParen &&
                   (word == "value" || word == "query" || word == "nodes" || word == "exist" || word == "modify");
        }

        /// <summary>A word of an SQLCMD line (<c>:setvar Name</c>) or of an SQLCMD variable (<c>$(Name)</c>).</summary>
        private static bool IsSqlCmd(string text, Token token)
        {
            if (token.Start >= 2 && text[token.Start - 1] == '(' && text[token.Start - 2] == '$')
            {
                return true;
            }

            var lineStart = token.Start;
            while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r')
            {
                lineStart--;
            }

            return text.Substring(lineStart, token.Start - lineStart).TrimStart().StartsWith(":", StringComparison.Ordinal);
        }

        private static string Apply(string text, List<Tuple<int, int, string>> edits)
        {
            if (edits.Count == 0)
            {
                return text;
            }

            var result = new StringBuilder(text);
            foreach (var edit in edits.OrderByDescending(e => e.Item1))
            {
                result.Remove(edit.Item1, edit.Item2 - edit.Item1).Insert(edit.Item1, edit.Item3);
            }

            return result.ToString();
        }
    }
}
