using System;
using System.Collections.Generic;
using SqlPrompter.Core.Lexing;

namespace SqlPrompter.Core.Analysis
{
    /// <summary>
    /// The batches of a script: the text between <c>GO</c> lines. A <c>GO</c> line holds only <c>GO</c>, optionally a count and a line comment; a <c>GO</c>
    /// inside a string or a comment is no separator (the lexer reads those as one token).
    /// </summary>
    public static class BatchLocator
    {
        /// <summary>The batches from the start of the first line after a GO line to the end of the last line before the next one (GO lines excluded).</summary>
        public static IReadOnlyList<StatementRange> Batches(string text)
        {
            var result = new List<StatementRange>();
            if (text == null)
            {
                return result;
            }

            var start = 0;
            foreach (var go in GoLines(text))
            {
                result.Add(new StatementRange(start, Math.Max(0, go.Start - start)));
                start = go.End;
            }

            result.Add(new StatementRange(start, text.Length - start));
            return result;
        }

        /// <summary>
        /// The batch the caret is in, without the GO lines around it. A caret on a GO line belongs to the batch above it. The range keeps the line breaks
        /// of the batch; <see cref="Trim"/> narrows it to its text.
        /// </summary>
        public static StatementRange Find(string text, int caret)
        {
            if (text == null)
            {
                return null;
            }

            caret = Math.Max(0, Math.Min(caret, text.Length));
            var start = 0;
            foreach (var go in GoLines(text))
            {
                if (caret < go.Start)
                {
                    return new StatementRange(start, go.Start - start);
                }

                if (caret < go.End || go.End == text.Length)
                {
                    // On the GO line itself (or at the end of it): the batch above.
                    return new StatementRange(start, Math.Max(0, go.Start - start));
                }

                start = go.End;
            }

            return new StatementRange(start, text.Length - start);
        }

        /// <summary>The text of the batch at the caret to run (#584): <see cref="Find"/> without the white space around it; null for an empty batch.</summary>
        public static StatementRange FindToRun(string text, int caret) => Trim(text, Find(text, caret));

        /// <summary>The range without the white space at its ends; null when nothing but white space is left.</summary>
        public static StatementRange Trim(string text, StatementRange range)
        {
            if (text == null || range == null)
            {
                return null;
            }

            var start = range.Start;
            var end = range.End;
            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            return end > start ? new StatementRange(start, end - start) : null;
        }

        /// <summary>The GO lines of the text: from the start of the line to the start of the next one (its line break included).</summary>
        public static IReadOnlyList<StatementRange> GoLines(string text)
        {
            var result = new List<StatementRange>();
            if (string.IsNullOrEmpty(text))
            {
                return result;
            }

            var tokens = Lexer.Tokenize(text);
            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (!token.IsWord("GO"))
                {
                    continue;
                }

                var lineStart = token.Start;
                while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r')
                {
                    lineStart--;
                }

                if (text.Substring(lineStart, token.Start - lineStart).Trim().Length != 0)
                {
                    continue;
                }

                // After GO: a count, a line comment, nothing else on the line.
                var j = i + 1;
                var ok = true;
                for (; j < tokens.Count && !NewLineBetween(text, token.End, tokens[j].Start); j++)
                {
                    var next = tokens[j];
                    if (!(next.Kind == TokenKind.Number && j == i + 1) && !next.IsLineComment)
                    {
                        ok = false;
                        break;
                    }

                    if (NewLineBetween(text, next.Start, next.End))
                    {
                        break;
                    }
                }

                if (!ok)
                {
                    continue;
                }

                var lineEnd = token.End;
                while (lineEnd < text.Length && text[lineEnd] != '\n' && text[lineEnd] != '\r')
                {
                    lineEnd++;
                }

                if (lineEnd < text.Length && text[lineEnd] == '\r')
                {
                    lineEnd++;
                }

                if (lineEnd < text.Length && text[lineEnd] == '\n')
                {
                    lineEnd++;
                }

                result.Add(new StatementRange(lineStart, lineEnd - lineStart));
            }

            return result;
        }

        private static bool NewLineBetween(string text, int from, int to)
        {
            for (var i = from; i < to && i < text.Length; i++)
            {
                if (text[i] == '\n' || text[i] == '\r')
                {
                    return true;
                }
            }

            return false;
        }
    }
}
