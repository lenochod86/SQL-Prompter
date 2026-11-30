using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Settings;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>A rule stops at the end of its statement, also when the statements are not terminated with a semicolon (#556).</summary>
    public class AnalysisStatementEndTests
    {
        private static CodeIssue[] Issues(CodeIssueKind kind, string sql)
        {
            var settings = new AnalysisSettings();
            foreach (var rule in AnalysisRules.All)
            {
                settings.SetOn(rule, rule.Kind == kind);
            }

            return CodeAnalyzer.Analyze(sql, settings, TestSupport.SampleDatabase()).Where(i => i.Kind == kind).ToArray();
        }

        private static string[] Flagged(CodeIssueKind kind, string sql) => Issues(kind, sql).Select(i => sql.Substring(i.Start, i.Length)).ToArray();

        [Theory]
        [InlineData("\n\n")]
        [InlineData(";\n")]
        [InlineData("\nGO\n")]
        public void OrderByConstantIsReportedInEveryStatement(string between)
        {
            var sql = "SELECT *\nFROM dbo.TableA AS a\nORDER BY 1 DESC" + between + "SELECT *\nFROM dbo.TableB AS b\nORDER BY 1 DESC";

            Assert.Equal(new[] { "1", "1" }, Flagged(CodeIssueKind.BP002, sql));
        }

        [Fact]
        public void JoinWithoutOnIgnoresTheOnOfTheNextStatement()
        {
            Assert.Equal(new[] { "JOIN" }, Flagged(CodeIssueKind.JoinWithoutOn, "SELECT a.x FROM a JOIN b\nSET NOCOUNT ON"));
        }

        [Fact]
        public void EqualsNullDoesNotCarryTheConditionIntoTheNextStatement()
        {
            Assert.Empty(Flagged(CodeIssueKind.EqualsNull, "SELECT a FROM t WHERE a = 1\nEXEC dbo.p @x = NULL"));
        }

        [Fact]
        public void SelectStarWithoutFromIsReportedBeforeTheNextStatement()
        {
            Assert.Equal(new[] { "*" }, Flagged(CodeIssueKind.SelectStar, "SELECT t.*\nDECLARE @a int"));
        }

        [Fact]
        public void TopFixStaysInItsStatement()
        {
            const string sql = "SELECT TOP (1) a FROM t\nDROP TABLE #x";
            var issue = Assert.Single(Issues(CodeIssueKind.TopWithoutOrderBy, sql));

            Assert.True(issue.Fix == null || issue.Fix.Start <= sql.IndexOf("\nDROP", System.StringComparison.Ordinal));
        }

        [Fact]
        public void OldStyleJoinIgnoresTheCommasOfTheNextStatement()
        {
            Assert.Empty(Flagged(CodeIssueKind.OldStyleJoin, "SELECT a FROM t\nEXEC dbo.p 1, 2"));
        }

        [Fact]
        public void OldStyleJoinRepairStaysInItsStatement()
        {
            const string sql = "SELECT a.x FROM a, b WHERE a.id = b.id\nDROP TABLE #x";
            var issue = Assert.Single(Issues(CodeIssueKind.OldStyleJoin, sql));

            Assert.NotNull(issue.Fix);
            Assert.True(issue.Fix.Start + issue.Fix.Length <= sql.IndexOf("\nDROP", System.StringComparison.Ordinal));
        }

        [Fact]
        public void MetadataRulesSeeTheSourcesOfAStatementBeforeAnotherOne()
        {
            Assert.Contains("Name", Flagged(CodeIssueKind.MI003, "SELECT Name FROM Users u JOIN Orders o ON u.Id = o.UserId\nDROP TABLE #x"));
        }

        [Fact]
        public void MergeJoinHintDoesNotEndTheStatement()
        {
            Assert.Empty(Flagged(CodeIssueKind.TopWithoutOrderBy, "SELECT TOP (1) a.x FROM a INNER MERGE JOIN b ON a.x = b.x ORDER BY a.x"));
        }
    }
}
