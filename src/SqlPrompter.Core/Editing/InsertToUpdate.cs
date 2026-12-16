using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SqlPrompter.Core.Lexing;
using SqlPrompter.Core.Model;

namespace SqlPrompter.Core.Editing
{
    /// <summary>
    /// INSERT To UPDATE (#581): turns <c>INSERT ... VALUES</c> into one <c>UPDATE ... SET col = value WHERE key = value</c> per row. The primary key comes from
    /// the metadata; without a known key the WHERE is <c>1 = 0</c> with a TODO comment, so the statement changes nothing until it is edited.
    /// </summary>
    public static class InsertToUpdate
    {
        private static readonly Regex RegularIdentifier = new Regex(@"^[\p{L}_][\p{L}\p{Nd}_@$#]*$", RegexOptions.CultureInvariant);

        /// <summary>
        /// The text with the INSERT statements of the range converted: the statement at the caret when the range is empty, otherwise every INSERT that overlaps
        /// it. <paramref name="format"/> (may be null) formats each generated statement. The text is returned unchanged, with a reason, when nothing was converted.
        /// </summary>
        public static string Convert(string text, int start, int end, IDatabaseMetadata metadata, Func<string, string> format, out int count, out string reason)
        {
            count = 0;
            reason = "Put the caret on an INSERT ... VALUES statement.";
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            var code = Lexer.Tokenize(text).Where(t => t.Kind != TokenKind.Comment).ToList();
            if (code.Count == 0)
            {
                return text;
            }

            var bounds = Analysis.StatementSplitter.Split(code);
            var edits = new List<Tuple<int, int, string>>();
            string firstReason = null;
            for (var s = 0; s < bounds.Count; s++)
            {
                var first = bounds[s];
                var last = (s + 1 < bounds.Count ? bounds[s + 1] : code.Count) - 1;
                var statementStart = code[first].Start;
                var statementEnd = code[last].End;
                var inRange = start == end
                    ? statementStart <= start && (start <= statementEnd || s + 1 == bounds.Count || code[bounds[s + 1]].Start > start)
                    : statementStart < end && statementEnd > start;
                if (!inRange || !code[first].IsWord("INSERT"))
                {
                    continue;
                }

                var replacement = ConvertStatement(text, code, first, last, metadata, format, out var rows, out var why);
                if (replacement == null)
                {
                    firstReason = firstReason ?? why;
                    continue;
                }

                edits.Add(Tuple.Create(statementStart, statementEnd, replacement));
                count += rows;
            }

            if (edits.Count == 0)
            {
                reason = firstReason ?? reason;
                return text;
            }

            reason = null;
            var result = new StringBuilder(text);
            foreach (var edit in edits.OrderByDescending(e => e.Item1))
            {
                result.Remove(edit.Item1, edit.Item2 - edit.Item1).Insert(edit.Item1, edit.Item3);
            }

            return result.ToString();
        }

        private static string ConvertStatement(string text, List<Token> code, int first, int last, IDatabaseMetadata metadata, Func<string, string> format, out int rows, out string reason)
        {
            rows = 0;
            reason = null;
            var i = first + 1;
            if (i <= last && code[i].IsWord("INTO"))
            {
                i++;
            }

            var targetStart = i;
            var parts = new List<string>();
            if (i <= last && code[i].Kind == TokenKind.Variable)
            {
                parts.Add(code[i].Text);
                i++;
            }
            else
            {
                var expectPart = true;
                while (i <= last && ((expectPart && code[i].IsNamePart) || code[i].Kind == TokenKind.Dot))
                {
                    if (code[i].Kind == TokenKind.Dot)
                    {
                        if (expectPart)
                        {
                            parts.Add(string.Empty);
                        }

                        expectPart = true;
                    }
                    else
                    {
                        parts.Add(code[i].IdentifierValue);
                        expectPart = false;
                    }

                    i++;
                }
            }

            if (parts.Count == 0)
            {
                reason = "The target of the INSERT is not a table name.";
                return null;
            }

            var target = text.Substring(code[targetStart].Start, code[i - 1].End - code[targetStart].Start);
            if (i <= last && code[i].IsWord("WITH") && i + 1 <= last && code[i + 1].Kind == TokenKind.OpenParen)
            {
                i = Close(code, i + 1, last) + 1;
                if (i <= 0)
                {
                    return null;
                }
            }

            var table = FindTable(parts, metadata);
            List<string> columns;
            if (i <= last && code[i].Kind == TokenKind.OpenParen)
            {
                var close = Close(code, i, last);
                if (close < 0)
                {
                    reason = "The column list of the INSERT is not complete.";
                    return null;
                }

                columns = Split(code, i + 1, close - 1).Select(r => text.Substring(code[r.Key].Start, code[r.Value].End - code[r.Key].Start)).ToList();
                i = close + 1;
            }
            else
            {
                var known = table == null ? null : metadata.GetColumns(table);
                if (known == null)
                {
                    reason = "The INSERT has no column list and the columns of " + target + " are not known.";
                    return null;
                }

                columns = known.Where(c => c.IsInsertable).Select(c => Quote(c.Name)).ToList();
            }

            if (i > last || !code[i].IsWord("VALUES"))
            {
                reason = "Only INSERT ... VALUES can be turned into UPDATE.";
                return null;
            }

            i++;
            var valueRows = new List<List<string>>();
            while (i <= last && code[i].Kind == TokenKind.OpenParen)
            {
                var close = Close(code, i, last);
                if (close < 0)
                {
                    reason = "A row of the VALUES is not complete.";
                    return null;
                }

                var values = Split(code, i + 1, close - 1).Select(r => text.Substring(code[r.Key].Start, code[r.Value].End - code[r.Key].Start)).ToList();
                if (values.Count != columns.Count)
                {
                    reason = "A row of the VALUES has " + values.Count + " values for " + columns.Count + " columns.";
                    return null;
                }

                valueRows.Add(values);
                i = close + 1;
                if (i <= last && code[i].Kind == TokenKind.Comma)
                {
                    i++;
                }
            }

            if (valueRows.Count == 0 || (i <= last && code[i].Kind != TokenKind.Semicolon))
            {
                reason = "Only INSERT ... VALUES can be turned into UPDATE.";
                return null;
            }

            var key = table == null ? new List<string>() : metadata.GetPrimaryKey(table)?.ToList() ?? new List<string>();
            var keyIndexes = key.Select(k => columns.FindIndex(c => string.Equals(Unquote(c), k, StringComparison.OrdinalIgnoreCase))).ToList();
            var hasKey = key.Count > 0 && keyIndexes.All(k => k >= 0);
            if (hasKey && keyIndexes.Count == columns.Count)
            {
                reason = "Every column of the INSERT is in the primary key; there is nothing to update.";
                return null;
            }

            var indent = IndentAt(text, code[first].Start);
            var statements = new List<string>();
            foreach (var values in valueRows)
            {
                var set = new List<string>();
                for (var c = 0; c < columns.Count; c++)
                {
                    if (!hasKey || !keyIndexes.Contains(c))
                    {
                        set.Add(columns[c] + " = " + values[c]);
                    }
                }

                var where = hasKey
                    ? string.Join(" AND ", keyIndexes.Select(k => columns[k] + (values[k].Trim().Equals("NULL", StringComparison.OrdinalIgnoreCase) ? " IS NULL" : " = " + values[k])))
                    : "1 = 0 /* TODO: the key of the row; the primary key of " + target + " is not known */";
                var statement = "UPDATE " + target + "\r\nSET " + string.Join(",\r\n    ", set) + "\r\nWHERE " + where + ";";
                if (format != null)
                {
                    var formatted = format(statement);
                    if (!string.IsNullOrWhiteSpace(formatted))
                    {
                        statement = formatted.TrimEnd();
                    }
                }

                statements.Add(statement);
            }

            rows = statements.Count;
            var joined = string.Join("\r\n", statements);
            return string.Join("\r\n", joined.Replace("\r\n", "\n").Split('\n').Select((l, n) => n == 0 || l.Length == 0 ? l : indent + l));
        }

        private static DbObject FindTable(List<string> parts, IDatabaseMetadata metadata)
        {
            if (metadata == null || parts.Count > 3 || parts[parts.Count - 1].StartsWith("#", StringComparison.Ordinal) || parts[parts.Count - 1].StartsWith("@", StringComparison.Ordinal))
            {
                return null;
            }

            if (parts.Count == 3 && parts[0].Length > 0 && !string.Equals(parts[0], metadata.DatabaseName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var schema = parts.Count >= 2 && parts[parts.Count - 2].Length > 0 ? parts[parts.Count - 2] : null;
            return metadata.FindObject(schema, parts[parts.Count - 1]);
        }

        private static IEnumerable<KeyValuePair<int, int>> Split(List<Token> tokens, int first, int last)
        {
            var depth = 0;
            var start = first;
            for (var i = first; i <= last; i++)
            {
                if (tokens[i].Kind == TokenKind.OpenParen)
                {
                    depth++;
                }
                else if (tokens[i].Kind == TokenKind.CloseParen)
                {
                    depth--;
                }
                else if (depth == 0 && tokens[i].Kind == TokenKind.Comma)
                {
                    yield return new KeyValuePair<int, int>(start, i - 1);
                    start = i + 1;
                }
            }

            if (start <= last)
            {
                yield return new KeyValuePair<int, int>(start, last);
            }
        }

        private static int Close(List<Token> tokens, int open, int last)
        {
            var depth = 0;
            for (var i = open; i <= last; i++)
            {
                if (tokens[i].Kind == TokenKind.OpenParen)
                {
                    depth++;
                }
                else if (tokens[i].Kind == TokenKind.CloseParen && --depth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        private static string Unquote(string name)
        {
            name = name.Trim();
            return name.StartsWith("[", StringComparison.Ordinal) && name.EndsWith("]", StringComparison.Ordinal)
                ? name.Substring(1, name.Length - 2).Replace("]]", "]")
                : name.StartsWith("\"", StringComparison.Ordinal) && name.EndsWith("\"", StringComparison.Ordinal) && name.Length > 1 ? name.Substring(1, name.Length - 2) : name;
        }

        private static string Quote(string name) => RegularIdentifier.IsMatch(name) && !Sql.Keywords.IsReserved(name) ? name : "[" + name.Replace("]", "]]") + "]";

        private static string IndentAt(string text, int position)
        {
            var start = position;
            while (start > 0 && text[start - 1] != '\n' && text[start - 1] != '\r')
            {
                start--;
            }

            return new string(text.Substring(start, position - start).TakeWhile(char.IsWhiteSpace).ToArray());
        }
    }
}
