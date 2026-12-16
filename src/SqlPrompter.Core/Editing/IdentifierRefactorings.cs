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
            var edits = new List<Tuple<int, int, string>>();
            for (var i = 0; i < code.Count; i++)
            {
                var token = code[i];
                if (token.Kind != TokenKind.Word || keywordLike[i] || IsSqlCmd(text, token))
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
                if (next != null && next.Kind == TokenKind.OpenParen && !qualified)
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
