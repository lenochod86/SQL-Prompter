using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SqlPrompter.Core.Lexing;

namespace SqlPrompter.Core.Navigation
{
    /// <summary>A module or synonym of the database that refers to something that does not exist (#582).</summary>
    public sealed class InvalidObject
    {
        public InvalidObject(string schema, string name, string typeCode)
        {
            Schema = schema;
            Name = name;
            TypeCode = (typeCode ?? string.Empty).Trim();
        }

        public string Schema { get; }

        public string Name { get; }

        /// <summary>sys.objects type: P, V, FN, IF, TF, TR, SN ...</summary>
        public string TypeCode { get; }

        /// <summary>What is missing: "dbo.Orders", "column Old", ...</summary>
        public List<string> Problems { get; } = new List<string>();

        public string FullName => Schema + "." + Name;

        public string KindText => InvalidObjects.KindText(TypeCode);
    }

    /// <summary>The rules that decide what Find Invalid Objects reports.</summary>
    public static class InvalidObjects
    {
        private static readonly Regex InvalidColumn = new Regex(@"Invalid column name '(?<name>[^']*)'", RegexOptions.CultureInvariant);
        private static readonly Regex InvalidObjectName = new Regex(@"Invalid object name '(?<name>[^']*)'", RegexOptions.CultureInvariant);

        /// <summary>The text for the type of an object.</summary>
        public static string KindText(string typeCode)
        {
            switch ((typeCode ?? string.Empty).Trim())
            {
                case "P": return "procedure";
                case "V": return "view";
                case "FN": return "scalar function";
                case "IF": return "inline table function";
                case "TF": return "table function";
                case "TR": return "trigger";
                case "SN": return "synonym";
                default: return "object";
            }
        }

        /// <summary>
        /// What an error of <c>sys.dm_sql_referenced_entities</c> on a module says is missing; null when it says nothing new (error 2020 only repeats that a
        /// referenced object does not exist, which the unresolved dependencies already report).
        /// </summary>
        public static string ProblemOfError(int number, string message)
        {
            if (number == 2020)
            {
                return null;
            }

            message = message ?? string.Empty;
            var column = InvalidColumn.Match(message);
            if (column.Success)
            {
                return "column " + column.Groups["name"].Value;
            }

            var name = InvalidObjectName.Match(message);
            if (name.Success)
            {
                return name.Groups["name"].Value;
            }

            var firstLine = message.Split('\n')[0].Trim();
            return firstLine.Length == 0 ? "error " + number : firstLine;
        }

        /// <summary>The name of an unresolved reference as it is reported: database.schema.name with the parts that are known.</summary>
        public static string ReferenceText(string database, string schema, string name)
        {
            var parts = new[] { database, schema, name }.Where(p => !string.IsNullOrEmpty(p));
            return string.Join(".", parts);
        }

        /// <summary>
        /// Whether a one-part name that SQL Server records as an unresolved reference of the module is really a name of the module itself: a CTE, a table
        /// alias (e.g. the target of <c>UPDATE t ... FROM dbo.T AS t</c>), a temporary table or a table variable. Such names are not reported.
        /// </summary>
        public static bool IsLocalName(string definition, string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return true;
            }

            if (name.StartsWith("#", StringComparison.Ordinal) || name.StartsWith("@", StringComparison.Ordinal))
            {
                return true;
            }

            if (string.IsNullOrEmpty(definition))
            {
                return false;
            }

            var code = Lexer.Tokenize(definition).Where(t => t.Kind != TokenKind.Comment).ToList();
            for (var i = 0; i < code.Count; i++)
            {
                if (!code[i].IsNamePart || !string.Equals(code[i].IdentifierValue, name, StringComparison.OrdinalIgnoreCase) || (i > 0 && code[i - 1].Kind == TokenKind.Dot))
                {
                    continue;
                }

                var previous = i > 0 ? code[i - 1] : null;
                var next = i + 1 < code.Count ? code[i + 1] : null;

                // A CTE: WITH name [(columns)] AS ( / , name AS (.
                if (previous != null && (previous.IsWord("WITH") || previous.Kind == TokenKind.Comma) && next != null &&
                    (next.IsWord("AS") || next.Kind == TokenKind.OpenParen) && IsCteDefinition(code, i))
                {
                    return true;
                }

                // An alias: FROM dbo.T AS name / FROM dbo.T name / JOIN (...) name.
                if (previous != null && previous.IsWord("AS") && i >= 2 && (code[i - 2].IsNamePart || code[i - 2].Kind == TokenKind.CloseParen) && !(next != null && next.Kind == TokenKind.OpenParen))
                {
                    return true;
                }

                if (previous != null && (previous.IsNamePart || previous.Kind == TokenKind.CloseParen) && i >= 2 && IsTableSourceEnd(code, i - 1))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The token before the alias ends a table source of a FROM, JOIN, APPLY, UPDATE or MERGE clause.</summary>
        private static bool IsTableSourceEnd(List<Token> code, int end)
        {
            var i = end;
            if (code[i].Kind == TokenKind.CloseParen)
            {
                var depth = 0;
                for (; i >= 0; i--)
                {
                    if (code[i].Kind == TokenKind.CloseParen)
                    {
                        depth++;
                    }
                    else if (code[i].Kind == TokenKind.OpenParen && --depth == 0)
                    {
                        break;
                    }
                }

                i--;
                if (i >= 0 && code[i].IsNamePart && !(code[i].Kind == TokenKind.Word && Sql.Keywords.IsReserved(code[i].Text)))
                {
                    // A table-valued function: dbo.F(...) name.
                    i = NameStart(code, i) - 1;
                }

                return i >= 0 && IsTableSourceKeyword(code[i]);
            }

            if (code[i].Kind == TokenKind.Word && Sql.Keywords.IsReserved(code[i].Text))
            {
                return false;
            }

            i = NameStart(code, i) - 1;
            return i >= 0 && IsTableSourceKeyword(code[i]);
        }

        private static int NameStart(List<Token> code, int i)
        {
            while (i >= 2 && code[i - 1].Kind == TokenKind.Dot && (code[i - 2].IsNamePart || code[i - 2].Kind == TokenKind.Dot))
            {
                i -= code[i - 2].Kind == TokenKind.Dot ? 1 : 2;
            }

            return i;
        }

        private static bool IsTableSourceKeyword(Token token) =>
            token.IsWord("FROM") || token.IsWord("JOIN") || token.IsWord("APPLY") || token.IsWord("UPDATE") || token.IsWord("INTO") || token.IsWord("USING") || token.Kind == TokenKind.Comma;

        private static bool IsCteDefinition(List<Token> code, int i)
        {
            var j = i + 1;
            if (code[j].Kind == TokenKind.OpenParen)
            {
                var depth = 0;
                for (; j < code.Count; j++)
                {
                    if (code[j].Kind == TokenKind.OpenParen)
                    {
                        depth++;
                    }
                    else if (code[j].Kind == TokenKind.CloseParen && --depth == 0)
                    {
                        break;
                    }
                }

                j++;
            }

            return j + 1 < code.Count && code[j].IsWord("AS") && code[j + 1].Kind == TokenKind.OpenParen;
        }

        /// <summary>The list as text for the clipboard: one line per object with its kind and what is missing.</summary>
        public static string ToText(IEnumerable<InvalidObject> objects) =>
            string.Join("\r\n", objects.Select(o => o.FullName + "\t" + o.KindText + "\t" + string.Join(", ", o.Problems))) + "\r\n";
    }
}
