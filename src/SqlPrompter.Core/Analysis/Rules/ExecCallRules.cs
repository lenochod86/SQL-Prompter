using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SqlPrompter.Core.Lexing;
using SqlPrompter.Core.Model;

namespace SqlPrompter.Core.Analysis
{
    /// <summary>
    /// The rules about EXEC calls and references to other databases (#587): the arguments of a procedure checked against its parameters
    /// in the metadata (EI001, EI002, EI004 ... EI009), EXEC without the return value (EI025), INSERT ... EXEC (EI031), xp_cmdshell
    /// (EI032), sp_executesql without parameters (MI004) and three- and four-part names (EI017, EI026, EI027).
    /// </summary>
    internal static partial class CatalogRules
    {
        /// <summary>One argument of an EXEC call: the optional <c>@name =</c>, the tokens of the value and OUTPUT.</summary>
        private sealed class ExecArgument
        {
            public int First;
            public int Name = -1;
            public int ValueFrom;
            public int ValueTo;
            public int Output = -1;
        }

        private static void ExecCalls(RuleContext c)
        {
            var t = c.T;
            var argumentRules = new[]
            {
                CodeIssueKind.EI001, CodeIssueKind.EI002, CodeIssueKind.EI004, CodeIssueKind.EI005, CodeIssueKind.EI006, CodeIssueKind.EI007, CodeIssueKind.EI008, CodeIssueKind.EI009,
                CodeIssueKind.EI025, CodeIssueKind.EI031, CodeIssueKind.EI032, CodeIssueKind.MI004,
            };
            if (argumentRules.Any(c.On))
            {
                for (var i = 0; i < t.Count; i++)
                {
                    if ((t[i].IsWord("EXEC") || t[i].IsWord("EXECUTE")) && !c.IsKind(i + 1, TokenKind.OpenParen))
                    {
                        ExecCall(c, i);
                    }
                }
            }

            if (c.On(CodeIssueKind.EI017) || c.On(CodeIssueKind.EI026) || c.On(CodeIssueKind.EI027))
            {
                MultiPartNames(c);
            }
        }

        private static void ExecCall(RuleContext c, int exec)
        {
            var t = c.T;
            var statement = c.StatementAt(exec);
            var j = exec + 1;
            var capturesResult = false;
            if (c.IsKind(j, TokenKind.Variable) && c.IsOp(j + 1, "="))
            {
                capturesResult = true;
                j += 2;
            }

            // EXEC @procedureName, EXEC ('...'), EXECUTE AS and GRANT EXECUTE ON are not calls of a named procedure.
            if (j >= t.Count || !t[j].IsNamePart || (t[j].Kind == TokenKind.Word && Sql.Keywords.IsReserved(t[j].Text)))
            {
                return;
            }

            // The name tokens; the empty part of db..proc is -1.
            var names = new List<int>();
            var k = j;
            while (k < statement[1] && t[k].IsNamePart)
            {
                names.Add(k);
                k++;
                if (!c.IsKind(k, TokenKind.Dot))
                {
                    break;
                }

                k++;
                while (c.IsKind(k, TokenKind.Dot))
                {
                    names.Add(-1);
                    k++;
                }
            }

            if (names.Count == 0 || names[names.Count - 1] < 0)
            {
                return;
            }

            var nameToken = t[names[names.Count - 1]];
            var procedure = nameToken.IdentifierValue;
            var arguments = Arguments(c, k, statement[1], c.Depth[exec]);
            var isStatement = statement[0] == exec;
            var insertExec = !isStatement && t[statement[0]].IsWord("INSERT");

            if (c.On(CodeIssueKind.EI032) && procedure.Equals("xp_cmdshell", StringComparison.OrdinalIgnoreCase))
            {
                c.Add(CodeIssueKind.EI032, nameToken, "xp_cmdshell runs operating system commands with the rights of the SQL Server service; it is a security risk.");
            }

            if (c.On(CodeIssueKind.MI004) && procedure.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase) && arguments.Count == 1)
            {
                c.Add(CodeIssueKind.MI004, nameToken, "sp_executesql without parameters: put the values in @params instead of building them into the text, so the plan is reused and nothing can be injected.");
            }

            if (c.On(CodeIssueKind.EI031) && insertExec)
            {
                c.Add(CodeIssueKind.EI031, t[exec], "INSERT ... EXEC cannot be nested and breaks when the result set of the procedure changes.");
            }

            if (c.On(CodeIssueKind.EI025) && isStatement && !capturesResult && !IsSystemProcedureName(procedure))
            {
                c.Add(CodeIssueKind.EI025, nameToken, "The return value of " + procedure + " is not read; write EXEC @result = " + procedure + " and check it.");
            }

            if (c.On(CodeIssueKind.EI005))
            {
                var named = false;
                foreach (var argument in arguments)
                {
                    if (argument.Name >= 0)
                    {
                        named = true;
                    }
                    else if (named)
                    {
                        c.Add(CodeIssueKind.EI005, t[argument.First], "An argument without a name after a named one: SQL Server refuses the call; name this argument too.");
                        break;
                    }
                }
            }

            var found = FindProcedure(c, names, exec);
            if (found != null)
            {
                CheckArguments(c, found, nameToken, arguments, exec);
            }
        }

        private static bool IsSystemProcedureName(string name) =>
            name.StartsWith("sp_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("xp_", StringComparison.OrdinalIgnoreCase);

        /// <summary>The arguments from <paramref name="from"/> to the end of the statement (or WITH RECOMPILE / RESULT SETS), split at the commas of the depth of the EXEC.</summary>
        private static List<ExecArgument> Arguments(RuleContext c, int from, int end, int depth)
        {
            var t = c.T;
            var result = new List<ExecArgument>();
            var start = from;
            for (var i = from; i <= end; i++)
            {
                var stop = i == end || (c.Depth[i] == depth && (t[i].Kind == TokenKind.Semicolon || (c.Is(i, "WITH") && (c.Is(i + 1, "RECOMPILE") || c.Is(i + 1, "RESULT")))));
                if (!stop && !(c.Depth[i] == depth && c.IsKind(i, TokenKind.Comma)))
                {
                    continue;
                }

                if (i > start)
                {
                    var argument = new ExecArgument { First = start, ValueFrom = start, ValueTo = i };
                    if (t[start].Kind == TokenKind.Variable && c.IsOp(start + 1, "=") && start + 2 <= i)
                    {
                        argument.Name = start;
                        argument.ValueFrom = start + 2;
                    }

                    if (argument.ValueTo - 1 > argument.ValueFrom && (c.Is(argument.ValueTo - 1, "OUTPUT") || c.Is(argument.ValueTo - 1, "OUT")))
                    {
                        argument.Output = argument.ValueTo - 1;
                        argument.ValueTo--;
                    }

                    result.Add(argument);
                }

                if (stop)
                {
                    break;
                }

                start = i + 1;
            }

            return result;
        }

        /// <summary>The procedure of the metadata that the name calls; null when it is unknown, in another database or created by the script itself.</summary>
        private static DbProcedure FindProcedure(RuleContext c, List<int> names, int at)
        {
            var metadata = c.Metadata;
            if (metadata == null || metadata.Procedures == null || metadata.Procedures.Count == 0 || names.Count > 3)
            {
                return null;
            }

            string Part(int index) => index >= 0 ? c.T[index].IdentifierValue : null;
            var name = Part(names[names.Count - 1]);
            var schema = names.Count >= 2 ? Part(names[names.Count - 2]) : null;
            if (names.Count == 3)
            {
                var database = Part(names[0]);
                if (database == null || !string.Equals(database, CurrentDatabase(c, at), StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }

            // A procedure that the script creates or alters may differ from the one in the database.
            if (c.Modules.Any(m => m.Kind == "PROC" && m.Name >= 0 && string.Equals(c.T[m.Name].IdentifierValue, name, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            bool Matches(DbProcedure p, string s) => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Schema, s, StringComparison.OrdinalIgnoreCase);
            if (schema != null)
            {
                return metadata.Procedures.FirstOrDefault(p => Matches(p, schema));
            }

            return metadata.Procedures.FirstOrDefault(p => Matches(p, metadata.DefaultSchema ?? "dbo")) ?? metadata.Procedures.FirstOrDefault(p => Matches(p, "dbo"));
        }

        /// <summary>The database the token runs in: the last USE before it, else the database of the metadata; null when unknown.</summary>
        private static string CurrentDatabase(RuleContext c, int at)
        {
            for (var i = Math.Min(at, c.T.Count) - 1; i >= 0; i--)
            {
                if (c.Is(i, "USE") && c.IsStatementStart(i) && i + 1 < c.T.Count && c.T[i + 1].IsNamePart)
                {
                    return c.T[i + 1].IdentifierValue;
                }
            }

            return string.IsNullOrEmpty(c.Metadata?.DatabaseName) ? null : c.Metadata.DatabaseName;
        }

        private static void CheckArguments(RuleContext c, DbProcedure procedure, Token nameToken, List<ExecArgument> arguments, int exec)
        {
            var t = c.T;
            var parameters = procedure.Parameters;
            var passed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var types = (c.On(CodeIssueKind.EI001) ? VariableTypes(c, exec) : null) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tooMany = false;
            for (var a = 0; a < arguments.Count; a++)
            {
                var argument = arguments[a];
                DbParameter parameter;
                if (argument.Name >= 0)
                {
                    var name = t[argument.Name].Text;
                    parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (parameter == null)
                    {
                        if (c.On(CodeIssueKind.EI004))
                        {
                            c.Add(CodeIssueKind.EI004, t[argument.Name], procedure.Schema + "." + procedure.Name + " has no parameter " + name + ".");
                        }

                        continue;
                    }
                }
                else if (a < parameters.Count)
                {
                    parameter = parameters[a];
                }
                else
                {
                    if (c.On(CodeIssueKind.EI009) && !tooMany)
                    {
                        c.Add(CodeIssueKind.EI009, t[argument.First], procedure.Schema + "." + procedure.Name + " has " + parameters.Count + " parameter" + (parameters.Count == 1 ? string.Empty : "s") + "; this argument is one too many.");
                    }

                    tooMany = true;
                    continue;
                }

                passed.Add(parameter.Name);
                if (argument.Output >= 0 && !parameter.IsOutput && c.On(CodeIssueKind.EI007))
                {
                    c.Add(CodeIssueKind.EI007, t[argument.Output], parameter.Name + " is not an OUTPUT parameter; SQL Server refuses the call.");
                }

                var single = argument.ValueTo - argument.ValueFrom == 1 ? t[argument.ValueFrom] : null;
                if (argument.Output < 0 && parameter.IsOutput && single != null && single.Kind == TokenKind.Variable && c.On(CodeIssueKind.EI008))
                {
                    c.Add(CodeIssueKind.EI008, single, parameter.Name + " is an OUTPUT parameter, but the variable is passed without OUTPUT: it does not receive the value.");
                }

                var parameterFamily = TypeFamily(parameter.TypeName);
                if (parameterFamily == null)
                {
                    continue;
                }

                if (single != null && single.Kind == TokenKind.Variable && c.On(CodeIssueKind.EI001) && types.TryGetValue(single.Text, out var variableType) &&
                    Clash(TypeFamily(variableType), parameterFamily))
                {
                    c.Add(CodeIssueKind.EI001, single, single.Text + " is " + variableType + ", which does not convert to " + parameter.TypeName + " of " + parameter.Name + ".");
                }
                else if (c.On(CodeIssueKind.EI002) && LiteralClash(c, argument, parameterFamily, parameter.TypeName, out var literal))
                {
                    c.Add(CodeIssueKind.EI002, literal, "The value does not convert to " + parameter.TypeName + " of " + parameter.Name + ".");
                }
            }

            if (c.On(CodeIssueKind.EI006))
            {
                var missing = parameters.Where(p => !p.HasDefault && !passed.Contains(p.Name)).Select(p => p.Name).ToList();
                if (missing.Count > 0 && !tooMany)
                {
                    c.Add(CodeIssueKind.EI006, nameToken, procedure.Schema + "." + procedure.Name + " needs " + string.Join(", ", missing) + ", which " + (missing.Count == 1 ? "has" : "have") + " no default value.");
                }
            }
        }

        /// <summary>The declared types of the variables and parameters of the batch the token is in (DECLARE @v type, @p type in a header).</summary>
        private static Dictionary<string, string> VariableTypes(RuleContext c, int at)
        {
            var t = c.T;
            var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var end = c.BatchEnd(at);
            for (var i = c.BatchStart(at); i < end; i++)
            {
                if (t[i].Kind != TokenKind.Variable || types.ContainsKey(t[i].Text))
                {
                    continue;
                }

                var k = c.Is(i + 1, "AS") ? i + 2 : i + 1;
                var declared = c.Is(i - 1, "DECLARE") || c.IsKind(i - 1, TokenKind.Comma) || c.IsKind(i - 1, TokenKind.OpenParen) || c.Is(i - 1, "PROC") || c.Is(i - 1, "PROCEDURE") ||
                    (i > 0 && t[i - 1].IsNamePart && c.Depth[i] == 0 && c.ModuleAt(i) != null);
                if (declared && k < end && t[k].Kind == TokenKind.Word && TypeFamily(t[k].Text) != null && !c.IsKind(k + 1, TokenKind.Dot))
                {
                    types[t[i].Text] = t[k].Text.ToLowerInvariant();
                }
            }

            return types;
        }

        /// <summary>The group of types that convert into each other (null: a string, binary or another type that converts to almost anything, or unknown).</summary>
        private static string TypeFamily(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
            {
                return null;
            }

            var open = typeName.IndexOf('(');
            var name = (open >= 0 ? typeName.Substring(0, open) : typeName).Trim().Trim('[', ']').ToLowerInvariant();
            switch (name)
            {
                case "int":
                case "bigint":
                case "smallint":
                case "tinyint":
                case "bit":
                case "decimal":
                case "numeric":
                case "float":
                case "real":
                case "money":
                case "smallmoney":
                    return "number";
                case "date":
                    return "date";
                case "datetime2":
                case "datetimeoffset":
                    return "datetime2";
                case "time":
                    return "time";
                case "uniqueidentifier":
                    return "guid";
                case "xml":
                    return "xml";
                default:
                    return null;
            }
        }

        /// <summary>Whether a value of one group cannot be converted to the other at all (the conversion table of SQL Server: "Operand type clash").</summary>
        private static bool Clash(string a, string b)
        {
            if (a == null || b == null || a == b)
            {
                return false;
            }

            if ((a == "date" && b == "datetime2") || (a == "datetime2" && b == "date") || (a == "time" && b == "datetime2") || (a == "datetime2" && b == "time"))
            {
                return false;
            }

            return true;
        }

        private static bool LiteralClash(RuleContext c, ExecArgument argument, string family, string typeName, out Token literal)
        {
            var t = c.T;
            literal = null;
            var from = argument.ValueFrom;
            if (argument.ValueTo - from == 2 && (c.IsOp(from, "-") || c.IsOp(from, "+")) && t[from + 1].Kind == TokenKind.Number)
            {
                from++;
            }

            if (argument.ValueTo - from != 1)
            {
                return false;
            }

            var token = t[from];
            if (token.Kind == TokenKind.Number)
            {
                // A number converts to every number and, as a date, to datetime and smalldatetime only.
                if (family != "number")
                {
                    literal = token;
                    return true;
                }

                return false;
            }

            if (token.Kind != TokenKind.String || token.IsUnterminated)
            {
                return false;
            }

            var text = token.Text;
            var quote = text.IndexOf('\'');
            var value = quote >= 0 && text.Length >= quote + 2 ? text.Substring(quote + 1, text.Length - quote - 2).Replace("''", "'").Trim() : text;
            if (family == "number")
            {
                var lower = typeName.Trim().ToLowerInvariant();
                if (lower == "bit" && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                var number = value.StartsWith("$", StringComparison.Ordinal) && (lower == "money" || lower == "smallmoney") ? value.Substring(1) : value;
                if (value.Length > 0 && !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    literal = token;
                    return true;
                }
            }
            else if (family == "guid" && value.Length > 0 && !Guid.TryParse(value.Trim('{', '}'), out _))
            {
                literal = token;
                return true;
            }

            return false;
        }

        private static readonly HashSet<string> ObjectReferenceWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FROM", "JOIN", "INTO", "UPDATE", "MERGE", "DELETE", "TABLE", "REFERENCES", "USING", "EXEC", "EXECUTE",
        };

        /// <summary>Three-part names in the current database (EI017) or another one (EI026), four-part names over a linked server (EI027).</summary>
        private static void MultiPartNames(RuleContext c)
        {
            var t = c.T;
            for (var i = 1; i < t.Count; i++)
            {
                if (!ObjectReferenceWords.Contains(t[i - 1].Text) || t[i - 1].Kind != TokenKind.Word || !t[i].IsNamePart || c.IsKind(i + 1, TokenKind.OpenParen))
                {
                    continue;
                }

                // The name: parts and dots up to the first token that is neither (db..table has an empty part).
                var k = i;
                var dots = 0;
                while (k + 1 < t.Count && (c.IsKind(k + 1, TokenKind.Dot) || (c.IsKind(k, TokenKind.Dot) && t[k + 1].IsNamePart)))
                {
                    if (c.IsKind(k + 1, TokenKind.Dot))
                    {
                        dots++;
                    }

                    k++;
                }

                if (!t[k].IsNamePart)
                {
                    continue;
                }

                var exec = t[i - 1].IsWord("EXEC") || t[i - 1].IsWord("EXECUTE");
                if (dots == 3 && c.On(CodeIssueKind.EI027))
                {
                    c.Add(CodeIssueKind.EI027, t[i], "A four-part name runs the query on the linked server " + t[i].IdentifierValue + "; it depends on that server and is slow to join.");
                }
                else if (dots == 2)
                {
                    var database = t[i].IdentifierValue;
                    var current = CurrentDatabase(c, i);
                    if (current == null)
                    {
                        continue;
                    }

                    if (string.Equals(database, current, StringComparison.OrdinalIgnoreCase))
                    {
                        if (c.On(CodeIssueKind.EI017))
                        {
                            // db.schema.name loses db.; db..name loses db.. as well (both mean the default schema of the current database).
                            var cut = c.IsKind(i + 2, TokenKind.Dot) ? t[i + 2].End - t[i].Start : t[i + 1].End - t[i].Start;
                            c.Add(CodeIssueKind.EI017, t[i], "The name of the current database " + database + " is written into the reference; the script breaks when the database is renamed or copied.",
                                new CodeFix(t[i].Start, cut, string.Empty));
                        }
                    }
                    else if (!exec && !database.Equals("tempdb", StringComparison.OrdinalIgnoreCase) && c.On(CodeIssueKind.EI026))
                    {
                        c.Add(CodeIssueKind.EI026, t[i], "A reference to the database " + database + ": the script depends on it; a synonym keeps the name in one place.");
                    }
                }

                i = k;
            }
        }
    }
}
