using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Lexing;
using SqlPrompter.Core.Sql;

namespace SqlPrompter.Core.Editing
{
    /// <summary>An argument of an EXEC or of a function call.</summary>
    public sealed class InlineArgument
    {
        internal InlineArgument(string parameter, string value, bool isOutput)
        {
            Parameter = parameter;
            Value = value;
            IsOutput = isOutput;
        }

        /// <summary>The parameter of a named argument (<c>@Id</c>); null for a positional one.</summary>
        public string Parameter { get; }

        /// <summary>The value as written; null for <c>DEFAULT</c>.</summary>
        public string Value { get; }

        public bool IsOutput { get; }
    }

    /// <summary>The EXEC statement or the scalar function call that Inline EXEC replaces.</summary>
    public sealed class InlineCall
    {
        internal InlineCall(bool isFunction, int start, int end, IReadOnlyList<string> nameParts, IReadOnlyList<InlineArgument> arguments, string returnVariable, string indent)
        {
            IsFunction = isFunction;
            Start = start;
            End = end;
            NameParts = nameParts;
            Arguments = arguments;
            ReturnVariable = returnVariable;
            Indent = indent;
        }

        public bool IsFunction { get; }

        /// <summary>The text that is replaced: the EXEC statement (with its semicolon) or the function call.</summary>
        public int Start { get; }

        public int End { get; }

        /// <summary>The parts of the name as written, without brackets; an empty part for <c>db..proc</c>.</summary>
        public IReadOnlyList<string> NameParts { get; }

        public string Name => NameParts[NameParts.Count - 1];

        /// <summary>The schema, or null when the name has none.</summary>
        public string Schema => NameParts.Count >= 2 && NameParts[NameParts.Count - 2].Length > 0 ? NameParts[NameParts.Count - 2] : null;

        /// <summary>The database, or null when the name has none.</summary>
        public string Database => NameParts.Count >= 3 && NameParts[NameParts.Count - 3].Length > 0 ? NameParts[NameParts.Count - 3] : null;

        public IReadOnlyList<InlineArgument> Arguments { get; }

        /// <summary>The variable of <c>EXEC @rc = proc</c>; null without one.</summary>
        public string ReturnVariable { get; }

        /// <summary>The white space in front of the EXEC on its line, for the lines that replace it.</summary>
        public string Indent { get; }

        public override string ToString() => string.Join(".", NameParts);
    }

    /// <summary>A parameter of a procedure or function as its definition declares it.</summary>
    public sealed class ModuleParameter
    {
        internal ModuleParameter(string name, string type, string defaultValue, bool isOutput, bool isReadOnly)
        {
            Name = name;
            Type = type;
            Default = defaultValue;
            IsOutput = isOutput;
            IsReadOnly = isReadOnly;
        }

        public string Name { get; }

        public string Type { get; }

        public string Default { get; }

        public bool IsOutput { get; }

        public bool IsReadOnly { get; }
    }

    /// <summary>
    /// Inline EXEC (#580): replaces <c>EXEC proc args</c> with the body of the procedure, its parameters declared as variables with the passed values or the
    /// defaults, or the call of a scalar function whose body is one <c>RETURN</c> with that expression. <c>RETURN</c> in the procedure becomes a <c>GOTO</c>
    /// to a label after the body (with the value assigned to the variable of <c>EXEC @rc =</c>), an OUTPUT argument takes the place of its parameter, and a
    /// variable of the body that the batch of the call uses already gets a new name.
    /// </summary>
    public static class ExecInliner
    {
        private static readonly HashSet<string> ExpressionKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CASE", "WHEN", "THEN", "NULL", "NOT", "AND", "OR", "IS", "IN", "LIKE", "BETWEEN", "EXISTS", "COLLATE",
        };

        private static readonly HashSet<string> BlockBeginNot = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TRAN", "TRANSACTION", "DISTRIBUTED", "DIALOG", "CONVERSATION",
        };

        /// <summary>The EXEC statement or the scalar function call at the caret; null with a reason when there is none.</summary>
        public static InlineCall Find(string text, int caret, out string reason)
        {
            reason = "Put the caret on an EXEC statement or on the call of a scalar function.";
            if (string.IsNullOrEmpty(text) || caret < 0 || caret > text.Length)
            {
                return null;
            }

            var code = Lexer.Tokenize(text).Where(t => t.Kind != TokenKind.Comment).ToList();
            var function = FindFunctionCall(text, code, caret, ref reason);
            if (function != null || reason != "Put the caret on an EXEC statement or on the call of a scalar function.")
            {
                return function;
            }

            var statement = StatementLocator.Find(text, caret);
            if (statement == null)
            {
                return null;
            }

            var first = code.FindIndex(t => t.Start >= statement.Start);
            var last = code.FindLastIndex(t => t.End <= statement.End);
            if (first < 0 || last < first || !(code[first].IsWord("EXEC") || code[first].IsWord("EXECUTE")))
            {
                return null;
            }

            var i = first + 1;
            string returnVariable = null;
            if (i + 1 <= last && code[i].Kind == TokenKind.Variable && IsEquals(code[i + 1]))
            {
                returnVariable = code[i].Text;
                i += 2;
            }

            if (i > last || !code[i].IsNamePart)
            {
                reason = "Dynamic SQL and a procedure named by a variable cannot be inlined.";
                return null;
            }

            var parts = ReadName(code, ref i, last);
            if (parts.Count > 3)
            {
                reason = "A procedure on a linked server cannot be inlined.";
                return null;
            }

            var end = last;
            if (code[end].Kind == TokenKind.Semicolon)
            {
                end--;
            }

            for (var w = i; w <= end; w++)
            {
                if (code[w].IsWord("WITH"))
                {
                    end = w - 1;
                    break;
                }
            }

            var arguments = new List<InlineArgument>();
            foreach (var range in SplitArguments(code, i, end))
            {
                var a = range.Key;
                var b = range.Value;
                string parameter = null;
                if (b - a >= 2 && code[a].Kind == TokenKind.Variable && IsEquals(code[a + 1]))
                {
                    parameter = code[a].Text;
                    a += 2;
                }

                var output = false;
                if (b >= a && (code[b].IsWord("OUTPUT") || code[b].IsWord("OUT")))
                {
                    output = true;
                    b--;
                }

                if (b < a)
                {
                    reason = "An argument of the EXEC has no value.";
                    return null;
                }

                var value = a == b && code[a].IsWord("DEFAULT") ? null : text.Substring(code[a].Start, code[b].End - code[a].Start);
                arguments.Add(new InlineArgument(parameter, value, output));
            }

            reason = null;
            return new InlineCall(false, code[first].Start, code[last].End, parts, arguments, returnVariable, IndentAt(text, code[first].Start));
        }

        /// <summary>
        /// The text that replaces the call, built from the definition of the module (as <c>sys.sql_modules</c> stores it, or CREATE OR ALTER); null with a reason
        /// when it cannot be inlined.
        /// </summary>
        public static string Inline(string text, InlineCall call, string definition, out string reason)
        {
            reason = null;
            if (call == null)
            {
                reason = "There is no call at the caret.";
                return null;
            }

            if (string.IsNullOrWhiteSpace(definition))
            {
                reason = call + " has no readable definition (it may be encrypted, a CLR or a system object).";
                return null;
            }

            var tokens = Lexer.Tokenize(definition).Where(t => t.Kind != TokenKind.Comment).ToList();
            var i = tokens.FindIndex(t => t.IsWord("CREATE") || t.IsWord("ALTER"));
            if (i < 0)
            {
                reason = "The definition of " + call + " does not start with CREATE.";
                return null;
            }

            i++;
            if (i + 1 < tokens.Count && tokens[i].IsWord("OR") && tokens[i + 1].IsWord("ALTER"))
            {
                i += 2;
            }

            var isProcedure = i < tokens.Count && (tokens[i].IsWord("PROC") || tokens[i].IsWord("PROCEDURE"));
            var isFunction = i < tokens.Count && tokens[i].IsWord("FUNCTION");
            if (call.IsFunction ? !isFunction : !isProcedure)
            {
                reason = call + " is not a " + (call.IsFunction ? "function" : "procedure") + ".";
                return null;
            }

            i++;
            ReadName(tokens, ref i, tokens.Count - 1);
            if (i + 1 < tokens.Count && tokens[i].Kind == TokenKind.Semicolon && tokens[i + 1].Kind == TokenKind.Number)
            {
                i += 2;
            }

            var parameters = ReadParameters(definition, tokens, ref i);
            if (parameters == null)
            {
                reason = "The parameters of " + call + " could not be read.";
                return null;
            }

            var values = Bind(call, parameters, out reason);
            if (values == null)
            {
                return null;
            }

            return call.IsFunction
                ? InlineFunction(definition, tokens, i, call, parameters, values, out reason)
                : InlineProcedure(text, definition, tokens, i, call, parameters, values, out reason);
        }

        private static string InlineFunction(string definition, List<Token> tokens, int i, InlineCall call, List<ModuleParameter> parameters, List<string> values, out string reason)
        {
            reason = null;
            var returns = tokens.FindIndex(i, t => t.IsWord("RETURNS"));
            if (returns < 0 || returns + 1 >= tokens.Count || tokens[returns + 1].IsWord("TABLE") || tokens[returns + 1].Kind == TokenKind.Variable)
            {
                reason = call + " is not a scalar function.";
                return null;
            }

            var begin = -1;
            for (var j = returns + 1; j + 1 < tokens.Count; j++)
            {
                if (tokens[j].IsWord("AS") && tokens[j + 1].IsWord("BEGIN") && !(tokens[j - 1].IsWord("EXECUTE") || tokens[j - 1].IsWord("EXEC")))
                {
                    begin = j + 1;
                    break;
                }
            }

            var last = tokens.Count - 1;
            while (last > begin && tokens[last].Kind == TokenKind.Semicolon)
            {
                last--;
            }

            if (begin < 0 || !tokens[last].IsWord("END") || begin + 1 >= last || !tokens[begin + 1].IsWord("RETURN"))
            {
                reason = "Only a scalar function whose body is one RETURN can be inlined.";
                return null;
            }

            var exprEnd = ExpressionEnd(tokens, begin + 2, last - 1);
            var rest = exprEnd + 1;
            while (rest < last && tokens[rest].Kind == TokenKind.Semicolon)
            {
                rest++;
            }

            if (exprEnd < begin + 2 || rest != last)
            {
                reason = "Only a scalar function whose body is one RETURN can be inlined.";
                return null;
            }

            var start = tokens[begin + 2].Start;
            var expression = new StringBuilder(definition.Substring(start, tokens[exprEnd].End - start));
            var byName = parameters.Select((p, n) => new { p.Name, Value = values[n] }).ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var token in tokens.Skip(begin + 2).Take(exprEnd - begin - 1).Where(t => t.Kind == TokenKind.Variable).Reverse())
            {
                if (byName.TryGetValue(token.Text, out var value))
                {
                    expression.Remove(token.Start - start, token.Text.Length).Insert(token.Start - start, IsSimple(value) ? value : "(" + value + ")");
                }
            }

            var result = expression.ToString().Trim();
            return IsWrapped(result) ? result : "(" + result + ")";
        }

        private static string InlineProcedure(string text, string definition, List<Token> tokens, int i, InlineCall call, List<ModuleParameter> parameters, List<string> values, out string reason)
        {
            reason = null;
            var bodyStart = -1;
            for (var j = i; j < tokens.Count; j++)
            {
                if (tokens[j].IsWord("AS") && !(tokens[j - 1].IsWord("EXECUTE") || tokens[j - 1].IsWord("EXEC")))
                {
                    bodyStart = tokens[j].End;
                    break;
                }
            }

            if (bodyStart < 0)
            {
                reason = "The body of " + call + " could not be found.";
                return null;
            }

            var body = WithoutOuterBlock(definition.Substring(bodyStart));
            var batch = BatchLocator.Find(text, call.Start);
            var taken = new HashSet<string>(
                Lexer.Tokenize(text).Where(t => t.Kind == TokenKind.Variable && !t.Text.StartsWith("@@", StringComparison.Ordinal) && t.Start >= batch.Start && t.End <= batch.End && (t.End <= call.Start || t.Start >= call.End)).Select(t => t.Text),
                StringComparer.OrdinalIgnoreCase);
            var bodyTokens = Lexer.Tokenize(body);
            var bodyVariables = new HashSet<string>(bodyTokens.Where(t => t.Kind == TokenKind.Variable && !t.Text.StartsWith("@@", StringComparison.Ordinal)).Select(t => t.Text), StringComparer.OrdinalIgnoreCase);

            // A variable passed as OUTPUT (or as a table-valued parameter) takes the place of the parameter; the others are declared.
            var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var declared = new List<KeyValuePair<ModuleParameter, string>>();
            var copiedBack = new List<KeyValuePair<string, string>>();
            for (var n = 0; n < parameters.Count; n++)
            {
                var parameter = parameters[n];
                var value = values[n];
                var argument = ArgumentOf(call, parameters, n);
                var isVariable = value != null && IsSingleVariable(value);
                if (isVariable && (parameter.IsReadOnly || (parameter.IsOutput && argument != null && argument.IsOutput)))
                {
                    if (string.Equals(value, parameter.Name, StringComparison.OrdinalIgnoreCase) || !bodyVariables.Contains(value))
                    {
                        renames[parameter.Name] = value;
                        continue;
                    }

                    if (parameter.IsOutput)
                    {
                        copiedBack.Add(new KeyValuePair<string, string>(value, parameter.Name));
                    }
                }

                declared.Add(new KeyValuePair<ModuleParameter, string>(parameter, value));
            }

            var used = new HashSet<string>(taken.Concat(bodyVariables).Concat(renames.Values), StringComparer.OrdinalIgnoreCase);
            foreach (var variable in bodyVariables.Concat(declared.Select(d => d.Key.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (!renames.ContainsKey(variable) && taken.Contains(variable))
                {
                    var number = 2;
                    while (used.Contains(variable + number))
                    {
                        number++;
                    }

                    renames[variable] = variable + number;
                    used.Add(variable + number);
                }
            }

            string Renamed(string name) => renames.TryGetValue(name, out var to) ? to : name;

            var label = "InlineEnd_" + new string(call.Name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            var labelNumber = 1;
            while (text.IndexOf(label + (labelNumber == 1 ? string.Empty : labelNumber.ToString()) + ":", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                labelNumber++;
            }

            label += labelNumber == 1 ? string.Empty : labelNumber.ToString();
            var needsLabel = false;
            var bodyText = RewriteBody(body, bodyTokens, Renamed, call.ReturnVariable, label, ref needsLabel);

            const string nl = "\r\n";
            var lines = new List<string> { "-- Inlined: EXEC " + call + Describe(call) };
            foreach (var d in declared)
            {
                lines.Add("DECLARE " + Renamed(d.Key.Name) + " " + d.Key.Type + (d.Value != null && !d.Key.IsReadOnly ? " = " + d.Value : string.Empty) + ";");
            }

            if (call.ReturnVariable != null)
            {
                lines.Add("SET " + call.ReturnVariable + " = 0;");
            }

            lines.AddRange(SplitLines(Dedent(bodyText)));
            if (needsLabel)
            {
                lines.Add(label + ":");
            }

            foreach (var back in copiedBack)
            {
                lines.Add("SET " + back.Key + " = " + Renamed(back.Value) + ";");
            }

            lines.Add("-- End of inlined " + call);
            return string.Join(nl, lines.Select((l, n) => n == 0 || l.Length == 0 ? l : call.Indent + l));
        }

        private static string Describe(InlineCall call)
        {
            var arguments = call.Arguments.Select(a => (a.Parameter != null ? a.Parameter + " = " : string.Empty) + (a.Value ?? "DEFAULT") + (a.IsOutput ? " OUTPUT" : string.Empty));
            var text = string.Join(", ", arguments).Replace("\r", " ").Replace("\n", " ");
            return text.Length == 0 ? string.Empty : " " + (text.Length > 200 ? text.Substring(0, 200) + "..." : text);
        }

        /// <summary>Renames the variables and turns each RETURN into a GOTO to the label after the body (a RETURN at the very end is dropped).</summary>
        private static string RewriteBody(string body, IReadOnlyList<Token> all, Func<string, string> renamed, string returnVariable, string label, ref bool needsLabel)
        {
            var code = all.Where(t => t.Kind != TokenKind.Comment).ToList();
            var edits = new List<Tuple<int, int, string>>();
            foreach (var token in code.Where(t => t.Kind == TokenKind.Variable))
            {
                var to = renamed(token.Text);
                if (!string.Equals(to, token.Text, StringComparison.Ordinal))
                {
                    edits.Add(Tuple.Create(token.Start, token.End, to));
                }
            }

            var lastCode = code.Count - 1;
            while (lastCode >= 0 && code[lastCode].Kind == TokenKind.Semicolon)
            {
                lastCode--;
            }

            for (var i = 0; i < code.Count; i++)
            {
                if (!code[i].IsWord("RETURN"))
                {
                    continue;
                }

                var exprEnd = ExpressionEnd(code, i + 1, code.Count - 1);
                var hasValue = exprEnd > i;
                var end = hasValue ? code[exprEnd].End : code[i].End;
                string expression = null;
                if (hasValue)
                {
                    var sb = new StringBuilder(body.Substring(code[i + 1].Start, end - code[i + 1].Start));
                    foreach (var v in code.Skip(i + 1).Take(exprEnd - i).Where(t => t.Kind == TokenKind.Variable).Reverse())
                    {
                        sb.Remove(v.Start - code[i + 1].Start, v.Text.Length).Insert(v.Start - code[i + 1].Start, renamed(v.Text));
                    }

                    expression = sb.ToString();
                }

                edits.RemoveAll(e => e.Item1 >= code[i].Start && e.Item2 <= end);
                var atEnd = Math.Max(i, exprEnd) == lastCode;
                string replacement;
                if (atEnd)
                {
                    replacement = returnVariable != null && hasValue ? "SET " + returnVariable + " = " + expression : string.Empty;
                }
                else
                {
                    needsLabel = true;
                    replacement = returnVariable != null && hasValue ? "BEGIN SET " + returnVariable + " = " + expression + "; GOTO " + label + "; END" : "GOTO " + label;
                }

                if (replacement.Length == 0 && Math.Max(i, exprEnd) + 1 < code.Count && code[Math.Max(i, exprEnd) + 1].Kind == TokenKind.Semicolon)
                {
                    end = code[Math.Max(i, exprEnd) + 1].End;
                }

                edits.Add(Tuple.Create(code[i].Start, end, replacement));
                i = Math.Max(i, exprEnd);
            }

            var result = new StringBuilder(body);
            foreach (var edit in edits.OrderByDescending(e => e.Item1))
            {
                result.Remove(edit.Item1, edit.Item2 - edit.Item1).Insert(edit.Item1, edit.Item3);
            }

            return result.ToString().TrimEnd();
        }

        /// <summary>The last token of the expression that starts at <paramref name="i"/>; <c>i - 1</c> when there is none (a statement or the end follows).</summary>
        private static int ExpressionEnd(IReadOnlyList<Token> tokens, int i, int last)
        {
            var depth = 0;
            var cases = 0;
            var end = i - 1;
            for (var j = i; j <= last; j++)
            {
                var token = tokens[j];
                if (token.Kind == TokenKind.OpenParen)
                {
                    depth++;
                }
                else if (token.Kind == TokenKind.CloseParen)
                {
                    if (depth == 0)
                    {
                        break;
                    }

                    depth--;
                }
                else if (depth == 0 && token.Kind == TokenKind.Semicolon)
                {
                    break;
                }
                else if (depth == 0 && token.Kind == TokenKind.Word)
                {
                    if (token.IsWord("CASE"))
                    {
                        cases++;
                    }
                    else if (cases > 0 && (token.IsWord("ELSE") || token.IsWord("END")))
                    {
                        if (token.IsWord("END"))
                        {
                            cases--;
                        }
                    }
                    else if (Keywords.IsReserved(token.Text) && !ExpressionKeywords.Contains(token.Text) && !(j + 1 <= last && tokens[j + 1].Kind == TokenKind.OpenParen))
                    {
                        break;
                    }
                    else if (j > i && cases == 0 && IsOperand(tokens[j - 1]) && !ExpressionKeywords.Contains(token.Text) && !Keywords.IsReserved(token.Text))
                    {
                        // Two operands in a row: a new statement (a label or a procedure call without EXEC) starts.
                        break;
                    }
                }

                end = j;
            }

            return end;
        }

        private static bool IsOperand(Token token) =>
            token.Kind == TokenKind.Number || token.Kind == TokenKind.String || token.Kind == TokenKind.Variable || token.Kind == TokenKind.CloseParen ||
            token.Kind == TokenKind.QuotedIdentifier || (token.Kind == TokenKind.Word && !Keywords.IsReserved(token.Text));

        /// <summary>The body without the BEGIN ... END that wraps all of it.</summary>
        private static string WithoutOuterBlock(string body)
        {
            var tokens = Lexer.Tokenize(body).Where(t => t.Kind != TokenKind.Comment).ToList();
            var last = tokens.Count - 1;
            while (last >= 0 && tokens[last].Kind == TokenKind.Semicolon)
            {
                last--;
            }

            if (last < 1 || !tokens[0].IsWord("BEGIN") || (tokens.Count > 1 && tokens[1].Kind == TokenKind.Word && (BlockBeginNot.Contains(tokens[1].Text) || tokens[1].IsWord("TRY") || tokens[1].IsWord("CATCH"))) || !tokens[last].IsWord("END"))
            {
                return body.Trim('\r', '\n');
            }

            var depth = 0;
            for (var i = 0; i <= last; i++)
            {
                var token = tokens[i];
                if (token.IsWord("BEGIN") && !(i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Word && BlockBeginNot.Contains(tokens[i + 1].Text)) || token.IsWord("CASE"))
                {
                    depth++;
                }
                else if (token.IsWord("END"))
                {
                    depth--;
                    if (depth == 0 && i != last)
                    {
                        return body.Trim('\r', '\n');
                    }
                }
            }

            var inner = body.Substring(tokens[0].End, tokens[last].Start - tokens[0].End);
            var firstBreak = inner.IndexOf('\n');
            if (firstBreak >= 0 && inner.Substring(0, firstBreak).Trim().Length == 0)
            {
                inner = inner.Substring(firstBreak + 1);
            }

            return inner.TrimEnd(' ', '\t', '\r', '\n');
        }

        private static IEnumerable<string> SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd());

        private static string Dedent(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            while (lines.Length > 0 && lines[0].Trim().Length == 0)
            {
                lines = lines.Skip(1).ToArray();
            }

            var indents = lines.Where(l => l.Trim().Length > 0).Select(l => l.Replace("\t", "    ").TakeWhile(c => c == ' ').Count()).ToList();
            var cut = indents.Count == 0 ? 0 : indents.Min();
            return string.Join("\n", lines.Select(l => RemoveIndent(l.Replace("\t", "    "), cut)));
        }

        private static string RemoveIndent(string line, int cut) => line.Length >= cut && line.Substring(0, cut).Trim().Length == 0 ? line.Substring(cut) : line.TrimStart();

        private static InlineArgument ArgumentOf(InlineCall call, List<ModuleParameter> parameters, int index)
        {
            var named = call.Arguments.FirstOrDefault(a => a.Parameter != null && string.Equals(a.Parameter, parameters[index].Name, StringComparison.OrdinalIgnoreCase));
            if (named != null)
            {
                return named;
            }

            return index < call.Arguments.Count && call.Arguments[index].Parameter == null ? call.Arguments[index] : null;
        }

        /// <summary>The value of each parameter (null for a table-valued parameter without an argument); null with a reason when the call does not fit.</summary>
        private static List<string> Bind(InlineCall call, List<ModuleParameter> parameters, out string reason)
        {
            reason = null;
            var values = new string[parameters.Count];
            var set = new bool[parameters.Count];
            var position = 0;
            foreach (var argument in call.Arguments)
            {
                int index;
                if (argument.Parameter == null)
                {
                    index = position++;
                    if (index >= parameters.Count)
                    {
                        reason = "The call passes more arguments than " + call + " has parameters.";
                        return null;
                    }
                }
                else
                {
                    index = parameters.FindIndex(p => string.Equals(p.Name, argument.Parameter, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        reason = call + " has no parameter " + argument.Parameter + ".";
                        return null;
                    }
                }

                values[index] = argument.Value ?? parameters[index].Default;
                set[index] = argument.Value != null || parameters[index].Default != null || parameters[index].IsReadOnly;
                if (!set[index] && !call.IsFunction)
                {
                    reason = "The call passes DEFAULT to " + parameters[index].Name + ", which has no default.";
                    return null;
                }
            }

            for (var n = 0; n < parameters.Count; n++)
            {
                if (set[n])
                {
                    continue;
                }

                if (parameters[n].Default != null)
                {
                    values[n] = parameters[n].Default;
                }
                else if (!parameters[n].IsReadOnly)
                {
                    reason = "The call does not pass " + parameters[n].Name + ", which has no default.";
                    return null;
                }
            }

            return values.ToList();
        }

        private static List<ModuleParameter> ReadParameters(string definition, List<Token> tokens, ref int i)
        {
            var result = new List<ModuleParameter>();
            var wrapped = i < tokens.Count && tokens[i].Kind == TokenKind.OpenParen;
            if (wrapped)
            {
                i++;
            }

            while (i < tokens.Count && tokens[i].Kind == TokenKind.Variable)
            {
                var name = tokens[i].Text;
                i++;
                if (i < tokens.Count && tokens[i].IsWord("AS"))
                {
                    i++;
                }

                var typeStart = i;
                var depth = 0;
                while (i < tokens.Count)
                {
                    var t = tokens[i];
                    if (t.Kind == TokenKind.OpenParen)
                    {
                        depth++;
                    }
                    else if (t.Kind == TokenKind.CloseParen)
                    {
                        if (depth == 0)
                        {
                            break;
                        }

                        depth--;
                    }
                    else if (depth == 0 && (t.Kind == TokenKind.Comma || IsEquals(t) || t.IsWord("OUT") || t.IsWord("OUTPUT") || t.IsWord("READONLY") || t.IsWord("AS") ||
                                            t.IsWord("WITH") || t.IsWord("FOR") || t.IsWord("RETURNS") || t.IsWord("NULL") || t.IsWord("NOT")))
                    {
                        break;
                    }

                    i++;
                }

                if (i == typeStart)
                {
                    return null;
                }

                var type = definition.Substring(tokens[typeStart].Start, tokens[i - 1].End - tokens[typeStart].Start);
                string defaultValue = null;
                var isOutput = false;
                var isReadOnly = false;
                while (i < tokens.Count)
                {
                    var t = tokens[i];
                    if (t.IsWord("NULL") || t.IsWord("NOT"))
                    {
                        i++;
                    }
                    else if (IsEquals(t))
                    {
                        var start = ++i;
                        depth = 0;
                        while (i < tokens.Count)
                        {
                            var d = tokens[i];
                            if (d.Kind == TokenKind.OpenParen)
                            {
                                depth++;
                            }
                            else if (d.Kind == TokenKind.CloseParen)
                            {
                                if (depth == 0)
                                {
                                    break;
                                }

                                depth--;
                            }
                            else if (depth == 0 && (d.Kind == TokenKind.Comma || d.IsWord("OUT") || d.IsWord("OUTPUT") || d.IsWord("READONLY") || d.IsWord("AS") || d.IsWord("WITH") || d.IsWord("FOR") || d.IsWord("RETURNS")))
                            {
                                break;
                            }

                            i++;
                        }

                        if (i == start)
                        {
                            return null;
                        }

                        defaultValue = definition.Substring(tokens[start].Start, tokens[i - 1].End - tokens[start].Start);
                    }
                    else if (t.IsWord("OUT") || t.IsWord("OUTPUT"))
                    {
                        isOutput = true;
                        i++;
                    }
                    else if (t.IsWord("READONLY"))
                    {
                        isReadOnly = true;
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                result.Add(new ModuleParameter(name, type, defaultValue, isOutput, isReadOnly));
                if (i < tokens.Count && tokens[i].Kind == TokenKind.Comma)
                {
                    i++;
                }
            }

            if (wrapped)
            {
                if (i >= tokens.Count || tokens[i].Kind != TokenKind.CloseParen)
                {
                    return null;
                }

                i++;
            }

            return result;
        }

        /// <summary>A call <c>schema.function(args)</c> at the caret (the caret on its name); null with the reason unchanged when the caret is not on one.</summary>
        private static InlineCall FindFunctionCall(string text, List<Token> code, int caret, ref string reason)
        {
            var at = code.FindIndex(t => t.Start <= caret && caret <= t.End && t.IsNamePart);
            if (at < 0)
            {
                return null;
            }

            var first = at;
            while (first >= 2 && code[first - 1].Kind == TokenKind.Dot && (code[first - 2].IsNamePart || code[first - 2].Kind == TokenKind.Dot))
            {
                first -= code[first - 2].Kind == TokenKind.Dot ? 1 : 2;
            }

            if (!code[first].IsNamePart)
            {
                first++;
            }

            var i = first;
            var parts = ReadName(code, ref i, code.Count - 1);
            if (parts.Count < 2 || i >= code.Count || code[i].Kind != TokenKind.OpenParen || (first > 0 && (code[first - 1].IsWord("EXEC") || code[first - 1].IsWord("EXECUTE"))))
            {
                return null;
            }

            if (first > 0 && (code[first - 1].IsWord("FROM") || code[first - 1].IsWord("JOIN") || code[first - 1].IsWord("APPLY") || code[first - 1].IsWord("FUNCTION") || code[first - 1].IsWord("TABLE")))
            {
                reason = "Only a scalar function can be inlined.";
                return null;
            }

            if (parts.Count > 3)
            {
                reason = "A function on a linked server cannot be inlined.";
                return null;
            }

            var close = Close(code, i);
            if (close < 0)
            {
                reason = "The call of the function is not complete.";
                return null;
            }

            var arguments = SplitArguments(code, i + 1, close - 1)
                .Select(r => new InlineArgument(null, r.Key == r.Value && code[r.Key].IsWord("DEFAULT") ? null : text.Substring(code[r.Key].Start, code[r.Value].End - code[r.Key].Start), false))
                .ToList();
            reason = null;
            return new InlineCall(true, code[first].Start, code[close].End, parts, arguments, null, IndentAt(text, code[first].Start));
        }

        private static List<string> ReadName(List<Token> tokens, ref int i, int last)
        {
            var parts = new List<string>();
            var expectPart = true;
            while (i <= last)
            {
                if (expectPart && tokens[i].IsNamePart)
                {
                    parts.Add(tokens[i].IdentifierValue);
                    expectPart = false;
                    i++;
                }
                else if (tokens[i].Kind == TokenKind.Dot)
                {
                    if (expectPart)
                    {
                        parts.Add(string.Empty);
                    }

                    expectPart = true;
                    i++;
                }
                else
                {
                    break;
                }
            }

            return parts;
        }

        private static IEnumerable<KeyValuePair<int, int>> SplitArguments(List<Token> tokens, int first, int last)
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

        private static int Close(List<Token> tokens, int open)
        {
            var depth = 0;
            for (var i = open; i < tokens.Count; i++)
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

        private static bool IsEquals(Token token) => token.Kind == TokenKind.Operator && token.Text == "=";

        private static bool IsSingleVariable(string value)
        {
            var tokens = Lexer.Tokenize(value);
            return tokens.Count == 1 && tokens[0].Kind == TokenKind.Variable;
        }

        private static bool IsSimple(string value)
        {
            var tokens = Lexer.Tokenize(value).Where(t => t.Kind != TokenKind.Comment).ToList();
            return tokens.Count == 1 || tokens.All(t => t.IsNamePart || t.Kind == TokenKind.Dot);
        }

        private static bool IsWrapped(string expression)
        {
            var tokens = Lexer.Tokenize(expression).Where(t => t.Kind != TokenKind.Comment).ToList();
            return tokens.Count > 1 && tokens[0].Kind == TokenKind.OpenParen && Close(tokens, 0) == tokens.Count - 1;
        }

        private static string IndentAt(string text, int position)
        {
            var start = position;
            while (start > 0 && text[start - 1] != '\n' && text[start - 1] != '\r')
            {
                start--;
            }

            var indent = text.Substring(start, position - start);
            return indent.Trim().Length == 0 ? indent : new string(indent.TakeWhile(char.IsWhiteSpace).ToArray());
        }
    }
}
