using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Lexing;
using SqlPrompter.Core.Sql;

namespace SqlPrompter.Core.Editing
{
    /// <summary>The kinds of names of a script that Rename Symbol changes everywhere at once (#577).</summary>
    public enum RenameSymbolKind
    {
        Variable,
        TemporaryTable,
        Alias,
        Cte,
        SqlCmdVariable,
        Transaction,
    }

    /// <summary>A name of the script and every place where it occurs.</summary>
    public sealed class RenameTarget
    {
        internal RenameTarget(RenameSymbolKind kind, string name, IReadOnlyList<StatementRange> occurrences, string scope)
        {
            Kind = kind;
            Name = name;
            Occurrences = occurrences;
            Scope = scope;
        }

        public RenameSymbolKind Kind { get; }

        /// <summary>The name as written at the caret (<c>@Id</c>, <c>#Orders</c>, <c>o</c>; the inner name of <c>$(Env)</c>).</summary>
        public string Name { get; }

        /// <summary>The places of the name, in the order of the text.</summary>
        public IReadOnlyList<StatementRange> Occurrences { get; }

        /// <summary>Where the name lives, for the dialog: "the batch", "the statement", "the script".</summary>
        public string Scope { get; }

        /// <summary>"variable @Id", "alias o", ...</summary>
        public string Description
        {
            get
            {
                switch (Kind)
                {
                    case RenameSymbolKind.Variable: return "variable " + Name;
                    case RenameSymbolKind.TemporaryTable: return "temporary table " + Name;
                    case RenameSymbolKind.Alias: return "alias " + Name;
                    case RenameSymbolKind.Cte: return "CTE " + Name;
                    case RenameSymbolKind.SqlCmdVariable: return "SQLCMD variable $(" + Name + ")";
                    default: return "transaction " + Name;
                }
            }
        }
    }

    /// <summary>
    /// Rename Symbol (#577): finds the local name at the caret (a variable or parameter, a table alias, a temporary table, a CTE, an SQLCMD variable, a named
    /// transaction) and every place of it within its scope, following the rules of T-SQL: a variable lives in its batch (up to GO), an alias in its query (a
    /// subquery that defines the same alias hides it), a CTE in its statement, a temporary table, an SQLCMD variable and a transaction name in the script.
    /// Strings and comments are never changed (except SQLCMD variables, which SQLCMD replaces inside strings too). Database objects are not renamed here.
    /// </summary>
    public static class SymbolRenamer
    {
        private static readonly Regex SqlCmdUse = new Regex(@"\$\(([A-Za-z_][A-Za-z0-9_]*)\)", RegexOptions.CultureInvariant);
        private static readonly Regex SetVar = new Regex(@"^[ \t]*:setvar[ \t]+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline);
        private static readonly Regex RegularIdentifier = new Regex(@"^[\p{L}_][\p{L}\p{Nd}_@$#]*$", RegexOptions.CultureInvariant);
        private static readonly Regex SqlCmdName = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

        private static readonly HashSet<string> TransactionVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BEGIN", "COMMIT", "ROLLBACK", "SAVE" };

        /// <summary>The symbol at the caret, or null when the caret is not on a name that can be renamed here.</summary>
        public static RenameTarget Find(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret < 0 || caret > text.Length)
            {
                return null;
            }

            var sqlcmd = FindSqlCmd(text, caret);
            if (sqlcmd != null)
            {
                return sqlcmd;
            }

            var all = Lexer.Tokenize(text);
            var token = TokenAt(all, caret);
            if (token == null)
            {
                return null;
            }

            if (token.Kind == TokenKind.Variable)
            {
                return token.Text.StartsWith("@@", StringComparison.Ordinal) || token.Text.Length < 2 ? null : FindVariable(text, all, token);
            }

            if (token.Kind == TokenKind.Word && token.Text.StartsWith("#", StringComparison.Ordinal))
            {
                return token.Text.TrimStart('#').Length == 0 ? null : FindTemporaryTable(all, token);
            }

            if (!token.IsNamePart)
            {
                return null;
            }

            var code = all.Where(t => t.Kind != TokenKind.Comment).ToList();
            var index = code.IndexOf(token);
            if (index < 0)
            {
                return null;
            }

            var transaction = FindTransaction(code, index);
            if (transaction != null)
            {
                return transaction;
            }

            if (token.Kind == TokenKind.Word && Keywords.IsReserved(token.Text))
            {
                return null;
            }

            var statement = StatementLocator.Find(text, caret);
            if (statement == null)
            {
                return null;
            }

            var first = code.FindIndex(t => t.Start >= statement.Start);
            var last = code.FindLastIndex(t => t.End <= statement.End);
            if (first < 0 || last < first)
            {
                return null;
            }

            return FindCte(code, first, last, index) ?? FindAlias(code, first, last, index);
        }

        /// <summary>
        /// Checks the new name and completes it: a variable gets its <c>@</c>, a temporary table its <c>#</c> (or <c>##</c>), a name that is no regular identifier its
        /// brackets. Returns a message for the user when the name cannot be used, otherwise null.
        /// </summary>
        public static string Validate(string text, RenameTarget target, string newName, out string normalized)
        {
            normalized = null;
            var name = (newName ?? string.Empty).Trim();
            if (target == null)
            {
                return "There is nothing to rename at the caret.";
            }

            switch (target.Kind)
            {
                case RenameSymbolKind.Variable:
                    name = "@" + name.TrimStart('@');
                    if (name.Length < 2 || !RegularIdentifier.IsMatch(name.Substring(1)))
                    {
                        return "A variable name is @ followed by letters, digits or _.";
                    }

                    break;
                case RenameSymbolKind.TemporaryTable:
                    var hashes = target.Name.Length - target.Name.TrimStart('#').Length;
                    name = new string('#', hashes) + name.TrimStart('#');
                    if (name.Length <= hashes || !RegularIdentifier.IsMatch(name.Substring(hashes)))
                    {
                        return "A temporary table name is # followed by letters, digits or _.";
                    }

                    break;
                case RenameSymbolKind.SqlCmdVariable:
                    if (name.StartsWith("$(", StringComparison.Ordinal) && name.EndsWith(")", StringComparison.Ordinal))
                    {
                        name = name.Substring(2, name.Length - 3);
                    }

                    if (!SqlCmdName.IsMatch(name))
                    {
                        return "An SQLCMD variable name is letters, digits or _.";
                    }

                    break;
                default:
                    if (name.Length == 0)
                    {
                        return "Type a name.";
                    }

                    if (!(name.StartsWith("[", StringComparison.Ordinal) && name.EndsWith("]", StringComparison.Ordinal) && name.Length > 2) &&
                        (!RegularIdentifier.IsMatch(name) || Keywords.IsReserved(name)))
                    {
                        name = "[" + name.Replace("]", "]]") + "]";
                    }

                    break;
            }

            if (string.Equals(name, target.Name, StringComparison.Ordinal))
            {
                return "The name is the same.";
            }

            if (!string.Equals(name, target.Name, StringComparison.OrdinalIgnoreCase) && IsTaken(text, target, name))
            {
                return "The name " + name + " is already used in " + target.Scope + ".";
            }

            normalized = name;
            return null;
        }

        /// <summary>The text with every place of the symbol renamed (the new name as <see cref="Validate"/> completed it).</summary>
        public static string Apply(string text, RenameTarget target, string newName)
        {
            var result = new StringBuilder(text);
            foreach (var place in target.Occurrences.OrderByDescending(o => o.Start))
            {
                result.Remove(place.Start, place.Length).Insert(place.Start, newName);
            }

            return result.ToString();
        }

        private static bool IsTaken(string text, RenameTarget target, string name)
        {
            var scopeStart = target.Occurrences.Min(o => o.Start);
            var scopeEnd = target.Occurrences.Max(o => o.End);
            var tokens = Lexer.Tokenize(text);
            switch (target.Kind)
            {
                case RenameSymbolKind.Variable:
                    var batch = BatchLocator.Find(text, scopeStart);
                    return tokens.Any(t => t.Kind == TokenKind.Variable && t.Start >= batch.Start && t.End <= batch.End && string.Equals(t.Text, name, StringComparison.OrdinalIgnoreCase));
                case RenameSymbolKind.TemporaryTable:
                    return tokens.Any(t => t.Kind == TokenKind.Word && string.Equals(t.Text, name, StringComparison.OrdinalIgnoreCase));
                case RenameSymbolKind.Alias:
                case RenameSymbolKind.Cte:
                    var plain = name.StartsWith("[", StringComparison.Ordinal) ? name.Substring(1, name.Length - 2).Replace("]]", "]") : name;
                    return tokens.Any(t => t.IsNamePart && t.Start >= scopeStart && t.End <= scopeEnd && string.Equals(t.IdentifierValue, plain, StringComparison.OrdinalIgnoreCase) &&
                                           IsQualifierOrDefinition(tokens, t));
                default:
                    return false;
            }
        }

        private static bool IsQualifierOrDefinition(IReadOnlyList<Token> tokens, Token token)
        {
            var code = tokens.Where(t => t.Kind != TokenKind.Comment).ToList();
            var i = code.IndexOf(token);
            return i + 1 < code.Count && code[i + 1].Kind == TokenKind.Dot;
        }

        private static Token TokenAt(IReadOnlyList<Token> tokens, int caret)
        {
            Token touching = null;
            foreach (var token in tokens)
            {
                if (token.Start <= caret && caret < token.End)
                {
                    return token;
                }

                if (token.End == caret && (token.Kind == TokenKind.Word || token.Kind == TokenKind.Variable || token.Kind == TokenKind.QuotedIdentifier))
                {
                    touching = token;
                }
            }

            return touching;
        }

        private static RenameTarget FindSqlCmd(string text, int caret)
        {
            foreach (Match match in SqlCmdUse.Matches(text))
            {
                if (caret < match.Index || caret > match.Index + match.Length)
                {
                    continue;
                }

                var name = match.Groups[1].Value;
                var places = SqlCmdUse.Matches(text).Cast<Match>().Select(m => m.Groups[1])
                    .Concat(SetVar.Matches(text).Cast<Match>().Select(m => m.Groups[1]))
                    .Where(g => string.Equals(g.Value, name, StringComparison.OrdinalIgnoreCase))
                    .Select(g => new StatementRange(g.Index, g.Length))
                    .OrderBy(r => r.Start)
                    .ToList();
                return new RenameTarget(RenameSymbolKind.SqlCmdVariable, name, places, "the script");
            }

            var setvar = SetVar.Matches(text).Cast<Match>().FirstOrDefault(m => caret >= m.Groups[1].Index && caret <= m.Groups[1].Index + m.Groups[1].Length);
            if (setvar == null)
            {
                return null;
            }

            var declared = setvar.Groups[1].Value;
            var all = SqlCmdUse.Matches(text).Cast<Match>().Select(m => m.Groups[1])
                .Concat(SetVar.Matches(text).Cast<Match>().Select(m => m.Groups[1]))
                .Where(g => string.Equals(g.Value, declared, StringComparison.OrdinalIgnoreCase))
                .Select(g => new StatementRange(g.Index, g.Length))
                .OrderBy(r => r.Start)
                .ToList();
            return new RenameTarget(RenameSymbolKind.SqlCmdVariable, declared, all, "the script");
        }

        private static RenameTarget FindVariable(string text, IReadOnlyList<Token> tokens, Token token)
        {
            var batch = BatchLocator.Find(text, token.Start);
            var places = tokens
                .Where(t => t.Kind == TokenKind.Variable && t.Start >= batch.Start && t.End <= batch.End && string.Equals(t.Text, token.Text, StringComparison.OrdinalIgnoreCase))
                .Select(t => new StatementRange(t.Start, t.Text.Length))
                .ToList();
            return new RenameTarget(RenameSymbolKind.Variable, token.Text, places, "the batch");
        }

        private static RenameTarget FindTemporaryTable(IReadOnlyList<Token> tokens, Token token)
        {
            var places = tokens
                .Where(t => t.Kind == TokenKind.Word && string.Equals(t.Text, token.Text, StringComparison.OrdinalIgnoreCase))
                .Select(t => new StatementRange(t.Start, t.Text.Length))
                .ToList();
            return new RenameTarget(RenameSymbolKind.TemporaryTable, token.Text, places, "the script");
        }

        /// <summary>The name after BEGIN / COMMIT / ROLLBACK / SAVE TRAN[SACTION].</summary>
        private static RenameTarget FindTransaction(List<Token> code, int index)
        {
            if (!IsTransactionName(code, index))
            {
                return null;
            }

            var name = code[index].IdentifierValue;
            var places = new List<StatementRange>();
            for (var i = 0; i < code.Count; i++)
            {
                if (IsTransactionName(code, i) && string.Equals(code[i].IdentifierValue, name, StringComparison.OrdinalIgnoreCase))
                {
                    places.Add(new StatementRange(code[i].Start, code[i].Text.Length));
                }
            }

            return new RenameTarget(RenameSymbolKind.Transaction, code[index].Text, places, "the script");
        }

        private static bool IsTransactionName(List<Token> code, int i) =>
            i >= 2 && code[i].IsNamePart && (code[i - 1].IsWord("TRAN") || code[i - 1].IsWord("TRANSACTION")) &&
            code[i - 2].Kind == TokenKind.Word && TransactionVerbs.Contains(code[i - 2].Text) && !code[i].IsWord("WITH");

        /// <summary>A CTE name of a WITH statement: the definitions after WITH and the uses in the statement (not after a dot, so a column or schema of the same name stays).</summary>
        private static RenameTarget FindCte(List<Token> code, int first, int last, int index)
        {
            var start = first;
            if (code[start].Kind == TokenKind.Semicolon)
            {
                start++;
            }

            if (start > last || !code[start].IsWord("WITH"))
            {
                return null;
            }

            var names = new List<int>();
            var i = start + 1;
            while (i <= last && code[i].IsNamePart)
            {
                names.Add(i);
                i++;
                if (i <= last && code[i].Kind == TokenKind.OpenParen)
                {
                    i = Close(code, i, last) + 1;
                }

                if (i > last || !code[i].IsWord("AS") || i + 1 > last || code[i + 1].Kind != TokenKind.OpenParen)
                {
                    break;
                }

                i = Close(code, i + 1, last) + 1;
                if (i <= 0 || i > last || code[i].Kind != TokenKind.Comma)
                {
                    break;
                }

                i++;
            }

            var name = code[index].IdentifierValue;
            if (!names.Any(n => string.Equals(code[n].IdentifierValue, name, StringComparison.OrdinalIgnoreCase)) || (index > 0 && code[index - 1].Kind == TokenKind.Dot))
            {
                return null;
            }

            var places = new List<StatementRange>();
            for (var j = first; j <= last; j++)
            {
                if (code[j].IsNamePart && string.Equals(code[j].IdentifierValue, name, StringComparison.OrdinalIgnoreCase) && !(j > 0 && code[j - 1].Kind == TokenKind.Dot))
                {
                    places.Add(new StatementRange(code[j].Start, code[j].Text.Length));
                }
            }

            return new RenameTarget(RenameSymbolKind.Cte, code[index].Text, places, "the statement");
        }

        /// <summary>
        /// A table alias: defined after FROM, JOIN, APPLY, USING or MERGE [INTO], used as the qualifier of columns (<c>a.Id</c>) and after UPDATE or DELETE. It
        /// lives in the query that defines it, nested subqueries included, unless such a subquery defines the same alias for itself.
        /// </summary>
        private static RenameTarget FindAlias(List<Token> code, int first, int last, int index)
        {
            var name = code[index].IdentifierValue;
            if (index > first && code[index - 1].Kind == TokenKind.Dot)
            {
                return null;
            }

            var definitions = new List<int>();
            for (var i = first; i <= last; i++)
            {
                var token = code[i];
                if (token.IsWord("FROM") || token.IsWord("JOIN") || token.IsWord("APPLY") || token.IsWord("USING"))
                {
                    TableAliases(code, i + 1, last, token.IsWord("FROM"), definitions);
                }
                else if (token.IsWord("MERGE"))
                {
                    TableAliases(code, i + 1 <= last && code[i + 1].IsWord("INTO") ? i + 2 : i + 1, last, false, definitions);
                }
            }

            var same = definitions.Where(d => string.Equals(code[d].IdentifierValue, name, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            if (same.Count == 0)
            {
                return null;
            }

            var scopes = same.ToDictionary(d => d, d => ScopeOf(code, first, last, d));
            var chosen = same.Contains(index) ? index : Innermost(scopes, index);
            if (chosen < 0)
            {
                return null;
            }

            var places = new List<StatementRange>();
            var scope = scopes[chosen];
            for (var i = scope.Key; i <= scope.Value; i++)
            {
                var token = code[i];
                if (!token.IsNamePart || !string.Equals(token.IdentifierValue, name, StringComparison.OrdinalIgnoreCase) || (i > first && code[i - 1].Kind == TokenKind.Dot))
                {
                    continue;
                }

                var use = i == chosen || (i + 1 <= last && code[i + 1].Kind == TokenKind.Dot) ||
                          (i > first && (code[i - 1].IsWord("UPDATE") || code[i - 1].IsWord("DELETE") || (code[i - 1].IsWord("FROM") && i - 2 >= first && code[i - 2].IsWord("DELETE"))));
                if (use && Innermost(scopes, i) == chosen)
                {
                    places.Add(new StatementRange(token.Start, token.Text.Length));
                }
            }

            return new RenameTarget(RenameSymbolKind.Alias, code[chosen].Text, places, "the statement");
        }

        /// <summary>The definition whose scope holds the token and is the innermost; -1 when none does.</summary>
        private static int Innermost(Dictionary<int, KeyValuePair<int, int>> scopes, int token)
        {
            var best = -1;
            var bestSize = int.MaxValue;
            foreach (var pair in scopes)
            {
                var scope = pair.Value;
                if (token >= scope.Key && token <= scope.Value && scope.Value - scope.Key < bestSize)
                {
                    best = pair.Key;
                    bestSize = scope.Value - scope.Key;
                }
            }

            return best;
        }

        /// <summary>The token range of the query that defines the alias: the parentheses around it, or the whole statement.</summary>
        private static KeyValuePair<int, int> ScopeOf(List<Token> code, int first, int last, int definition)
        {
            var opens = new Stack<int>();
            for (var i = first; i < definition; i++)
            {
                if (code[i].Kind == TokenKind.OpenParen)
                {
                    opens.Push(i);
                }
                else if (code[i].Kind == TokenKind.CloseParen && opens.Count > 0)
                {
                    opens.Pop();
                }
            }

            if (opens.Count == 0)
            {
                return new KeyValuePair<int, int>(first, last);
            }

            var open = opens.Peek();
            var close = Close(code, open, last);
            return new KeyValuePair<int, int>(open, close < 0 ? last : close);
        }

        /// <summary>The aliases of the table sources that start at <paramref name="i"/> (a list of them after FROM), with or without AS.</summary>
        private static void TableAliases(List<Token> tokens, int i, int last, bool allowList, List<int> aliases)
        {
            while (i <= last)
            {
                if (tokens[i].Kind == TokenKind.OpenParen)
                {
                    var close = Close(tokens, i, last);
                    if (close < 0)
                    {
                        return;
                    }

                    i = close + 1;
                }
                else if ((tokens[i].IsNamePart && !(tokens[i].Kind == TokenKind.Word && Keywords.IsReserved(tokens[i].Text))) || tokens[i].Kind == TokenKind.Variable)
                {
                    i++;
                    while (i + 1 <= last && tokens[i].Kind == TokenKind.Dot && (tokens[i + 1].IsNamePart || tokens[i + 1].Kind == TokenKind.Dot))
                    {
                        i += tokens[i + 1].Kind == TokenKind.Dot ? 1 : 2;
                    }

                    if (i <= last && tokens[i].Kind == TokenKind.OpenParen)
                    {
                        var close = Close(tokens, i, last);
                        if (close < 0)
                        {
                            return;
                        }

                        i = close + 1;
                    }
                }
                else
                {
                    return;
                }

                if (i + 1 <= last && tokens[i].IsWord("AS") && tokens[i + 1].IsIdentifier)
                {
                    aliases.Add(i + 1);
                    i += 2;
                }
                else if (i <= last && tokens[i].IsIdentifier && !Keywords.CannotBeAlias(tokens[i].Text))
                {
                    aliases.Add(i);
                    i++;
                }

                if (allowList && i + 1 <= last && tokens[i].Kind == TokenKind.Comma)
                {
                    i++;
                    continue;
                }

                return;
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
    }
}
