using System;
using System.Collections.Generic;
using System.Linq;
using SqlPrompter.Core.Lexing;

namespace SqlPrompter.Core.Analysis
{
    /// <summary>
    /// Rules added to fill the gaps of the catalog (#587): transactions (EI019, EI020), deprecated syntax (DEP004, DEP005, DEP008, DEP017),
    /// SET NOCOUNT ON in procedures (PE009), the end of the script (SC001, SC002) and style (ST005, ST009, ST011, ST012, ST016).
    /// </summary>
    internal static partial class CatalogRules
    {
        private static void AdditionalRules(RuleContext c)
        {
            var t = c.T;
            if (c.On(CodeIssueKind.EI019) || c.On(CodeIssueKind.EI020))
            {
                Transactions(c);
            }

            for (var i = 0; i < t.Count; i++)
            {
                var token = t[i];
                if (token.Kind == TokenKind.Operator)
                {
                    if (c.On(CodeIssueKind.DEP017) && (OuterJoinOperator(c, i, "*", "=") || OuterJoinOperator(c, i, "=", "*")))
                    {
                        c.Add(CodeIssueKind.DEP017, t[i].Start, t[i + 1].End - t[i].Start, t[i].Text + t[i + 1].Text + " is the old outer join syntax that SQL Server no longer runs; use LEFT JOIN or RIGHT JOIN ... ON.");
                    }

                    continue;
                }

                if (token.Kind != TokenKind.Word)
                {
                    continue;
                }

                var statementStart = c.StatementAt(i)[0] == i;
                switch (token.Upper)
                {
                    case "COMPUTE":
                        if (c.On(CodeIssueKind.DEP004) && i + 1 < t.Count && ComputeAggregates.Contains(t[i + 1].Text) && c.IsKind(i + 2, TokenKind.OpenParen) && !c.IsKind(i - 1, TokenKind.Dot))
                        {
                            c.Add(CodeIssueKind.DEP004, token, "COMPUTE and COMPUTE BY are no longer supported; use GROUP BY with ROLLUP or a window function.");
                        }

                        break;
                    case "FASTFIRSTROW":
                        if (c.On(CodeIssueKind.DEP005) && c.Depth[i] > 0)
                        {
                            c.Add(CodeIssueKind.DEP005, token, "The FASTFIRSTROW table hint is deprecated; use OPTION (FAST 1).");
                        }

                        break;
                    case "PASSWORD":
                    case "MEDIAPASSWORD":
                        if (c.On(CodeIssueKind.DEP008) && c.IsOp(i + 1, "=") && (t[c.StatementAt(i)[0]].IsWord("BACKUP") || t[c.StatementAt(i)[0]].IsWord("RESTORE")))
                        {
                            c.Add(CodeIssueKind.DEP008, token, "The " + token.Upper + " option of BACKUP and RESTORE is deprecated and protects nothing; encrypt the backup instead.");
                        }

                        break;
                    case "GOTO":
                        if (c.On(CodeIssueKind.ST009) && statementStart)
                        {
                            c.Add(CodeIssueKind.ST009, token, "GOTO makes the flow hard to follow; use IF, WHILE, TRY ... CATCH or RETURN.");
                        }

                        break;
                    case "IF":
                        if (c.On(CodeIssueKind.ST005) && statementStart)
                        {
                            var body = BodyAfterCondition(c, i);
                            if (body >= 0 && !c.Is(body, "BEGIN"))
                            {
                                c.Add(CodeIssueKind.ST005, token, "The statement of the IF is not in BEGIN ... END: a second statement added later runs always.");
                            }
                        }

                        break;
                    case "ELSE":
                        if (c.On(CodeIssueKind.ST005) && statementStart && i + 1 < t.Count && !c.Is(i + 1, "BEGIN") && !c.Is(i + 1, "IF") && !t[i + 1].IsWord("GO"))
                        {
                            c.Add(CodeIssueKind.ST005, token, "The statement of the ELSE is not in BEGIN ... END: a second statement added later runs always.");
                        }

                        break;
                    case "CREATE":
                        if (c.On(CodeIssueKind.ST011) && statementStart && c.Is(i + 1, "TABLE") && i + 2 < t.Count && t[i + 2].Text.StartsWith("#", StringComparison.Ordinal))
                        {
                            c.Add(CodeIssueKind.ST011, t[i + 2], "Consider a table variable for a small set of rows: no recompiles and no cleanup.");
                        }

                        break;
                    case "DECLARE":
                        if (c.On(CodeIssueKind.ST012) && c.IsKind(i + 1, TokenKind.Variable) && (c.Is(i + 2, "TABLE") || (c.Is(i + 2, "AS") && c.Is(i + 3, "TABLE"))))
                        {
                            c.Add(CodeIssueKind.ST012, t[i + 1], "Consider a temporary table for many rows: it has statistics and can be indexed.");
                        }

                        break;
                }
            }

            if (c.On(CodeIssueKind.ST016))
            {
                foreach (var m in c.Modules.Where(m => m.Kind == "FUNCTION" && m.Name >= 0 && t[m.Name].IdentifierValue.StartsWith("fn_", StringComparison.OrdinalIgnoreCase)))
                {
                    c.Add(CodeIssueKind.ST016, t[m.Name], "The name " + t[m.Name].IdentifierValue + " starts with fn_, the prefix of the system functions; name the function by what it returns.");
                }
            }

            if (c.On(CodeIssueKind.PE009))
            {
                NoCountInProcedures(c);
            }

            if (c.On(CodeIssueKind.SC001) || c.On(CodeIssueKind.SC002))
            {
                ScriptEnd(c);
            }
        }

        /// <summary><c>*=</c> or <c>=*</c> as two touching operators in a condition (not the compound assignment <c>SET @a *= 2</c>).</summary>
        private static bool OuterJoinOperator(RuleContext c, int i, string first, string second)
        {
            if (!c.IsOp(i, first) || !c.IsOp(i + 1, second) || !c.Touches(i, i + 1))
            {
                return false;
            }

            // In WHERE or HAVING of the same statement and depth, not after SET.
            var start = c.StatementAt(i)[0];
            for (var k = i - 1; k >= start; k--)
            {
                if (c.Depth[k] != c.Depth[i])
                {
                    continue;
                }

                if (c.Is(k, "WHERE") || c.Is(k, "HAVING"))
                {
                    return true;
                }

                if (c.Is(k, "SET") || c.Is(k, "SELECT"))
                {
                    return false;
                }
            }

            return false;
        }

        /// <summary>The first token of the statement that an IF runs (after its condition), or -1.</summary>
        private static int BodyAfterCondition(RuleContext c, int ifToken)
        {
            var statement = c.StatementAt(ifToken);
            return statement[1] < c.T.Count && !c.T[statement[1]].IsWord("GO") && c.Depth[statement[1]] == c.Depth[ifToken] ? statement[1] : -1;
        }

        /// <summary>BEGIN TRANSACTION without any ROLLBACK in its batch (EI019) and ROLLBACK without any BEGIN TRANSACTION (EI020).</summary>
        private static void Transactions(RuleContext c)
        {
            var t = c.T;
            var begins = new List<int>();
            var rollbacks = new List<int>();
            for (var i = 0; i < t.Count; i++)
            {
                if (c.Is(i, "BEGIN") && (c.Is(i + 1, "TRAN") || c.Is(i + 1, "TRANSACTION") || (c.Is(i + 1, "DISTRIBUTED") && (c.Is(i + 2, "TRAN") || c.Is(i + 2, "TRANSACTION")))))
                {
                    begins.Add(i);
                }
                else if (c.Is(i, "ROLLBACK") && c.IsStatementStart(i))
                {
                    rollbacks.Add(i);
                }
            }

            int Batch(int i) => c.BatchStart(i);
            if (c.On(CodeIssueKind.EI019))
            {
                foreach (var b in begins.Where(b => !rollbacks.Any(r => Batch(r) == Batch(b))))
                {
                    c.Add(CodeIssueKind.EI019, t[b].Start, t[b + 1].End - t[b].Start, "BEGIN TRANSACTION without a ROLLBACK in the batch: an error leaves the transaction open; roll back in a CATCH block.");
                }
            }

            if (c.On(CodeIssueKind.EI020))
            {
                foreach (var r in rollbacks.Where(r => !begins.Any(b => Batch(b) == Batch(r))))
                {
                    c.Add(CodeIssueKind.EI020, t[r], "ROLLBACK without a BEGIN TRANSACTION in the batch fails when no transaction is open; check @@TRANCOUNT first.");
                }
            }
        }

        private static readonly HashSet<string> ComputeAggregates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SUM", "AVG", "COUNT", "MAX", "MIN", "STDEV", "STDEVP", "VAR", "VARP" };

        private static readonly HashSet<string> ChangeStatements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "INSERT", "UPDATE", "DELETE", "MERGE" };

        /// <summary>A procedure whose first INSERT, UPDATE, DELETE or MERGE comes before SET NOCOUNT ON (PE009).</summary>
        private static void NoCountInProcedures(RuleContext c)
        {
            var t = c.T;
            foreach (var m in c.Modules.Where(m => m.Kind == "PROC" && m.Body >= 0 && m.Name >= 0))
            {
                for (var i = m.Body; i < m.End; i++)
                {
                    if (c.Is(i, "SET") && c.Is(i + 1, "NOCOUNT") && c.Is(i + 2, "ON"))
                    {
                        break;
                    }

                    if (t[i].Kind == TokenKind.Word && ChangeStatements.Contains(t[i].Text) && c.IsStatementStart(i))
                    {
                        c.Add(CodeIssueKind.PE009, t[m.Name], "The procedure changes data before SET NOCOUNT ON: every statement sends a row count to the client; start the body with SET NOCOUNT ON.");
                        break;
                    }
                }
            }
        }

        /// <summary>The script does not end with GO (SC001) or with a line break (SC002).</summary>
        private static void ScriptEnd(RuleContext c)
        {
            var script = c.Script;
            var last = c.AllTokens.Count > 0 ? c.AllTokens[c.AllTokens.Count - 1] : null;
            if (last == null || string.IsNullOrWhiteSpace(script))
            {
                return;
            }

            var newline = script.Contains("\r\n") || !script.Contains("\n") ? "\r\n" : "\n";
            var endsWithBreak = script.EndsWith("\n", StringComparison.Ordinal) || script.EndsWith("\r", StringComparison.Ordinal);
            var lastCode = c.T.Count > 0 ? c.T[c.T.Count - 1] : null;
            if (c.On(CodeIssueKind.SC001) && lastCode != null && !lastCode.IsWord("GO") && !(c.T.Count >= 2 && c.T[c.T.Count - 2].IsWord("GO") && lastCode.Kind == TokenKind.Number))
            {
                var trimmed = script.TrimEnd();
                c.Add(CodeIssueKind.SC001, lastCode, "The script does not end with GO: a script appended to it would join its last batch.",
                    new CodeFix(trimmed.Length, script.Length - trimmed.Length, newline + "GO" + newline));
            }

            if (c.On(CodeIssueKind.SC002) && !endsWithBreak)
            {
                c.Add(CodeIssueKind.SC002, last, "The script does not end with a line break.", new CodeFix(script.Length, 0, newline));
            }
        }
    }
}
