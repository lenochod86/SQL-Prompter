using System.Linq;
using SqlPrompter.Core.Analysis;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>The rows, groups, filter and summary of the Code Analysis Issues window (#586).</summary>
    public sealed class CodeIssueListTests
    {
        private const string Script = "SELECT * FROM T\r\nWHERE a = NULL;\r\nDELETE FROM T;\r\nSELECT * FROM U;\r\nSELECT TOP 5 b FROM T;";

        private static CodeIssue[] Issues()
        {
            CodeIssue At(CodeIssueKind kind, CodeIssueSeverity severity, string find, int occurrence, string message, CodeFix fix = null)
            {
                var start = -1;
                for (var i = 0; i < occurrence; i++)
                {
                    start = Script.IndexOf(find, start + 1, System.StringComparison.Ordinal);
                }

                return new CodeIssue(kind, severity, start, find.Length, message, fix);
            }

            // Not in the order of the script on purpose.
            return new[]
            {
                At(CodeIssueKind.TopWithoutOrderBy, CodeIssueSeverity.Warning, "TOP 5", 1, "TOP without ORDER BY returns arbitrary rows."),
                At(CodeIssueKind.SelectStar, CodeIssueSeverity.Hint, "*", 1, "SELECT * returns every column."),
                At(CodeIssueKind.EqualsNull, CodeIssueSeverity.Warning, "= NULL", 1, "Use IS NULL.", new CodeFix(0, 0, "IS NULL")),
                At(CodeIssueKind.BP017, CodeIssueSeverity.Warning, "DELETE", 1, "DELETE without WHERE removes every row."),
                At(CodeIssueKind.SelectStar, CodeIssueSeverity.Hint, "*", 2, "SELECT * returns every column."),
            };
        }

        [Fact]
        public void FiveIssuesAreFiveRowsInTheOrderOfTheScript()
        {
            var rows = CodeIssueList.Rows(Script, Issues());
            Assert.Equal(5, rows.Count);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, rows.Select(r => r.Line));
            Assert.Equal(new[] { "BP005", "BP011", "BP017", "BP005", "BP006" }, rows.Select(r => r.Code));
            Assert.Equal(8, rows[0].Column);
            Assert.Equal(9, rows[1].Column);
            Assert.True(rows[1].HasFix);
            Assert.False(rows[0].HasFix);
        }

        [Fact]
        public void GroupingByRuleShowsTheCounts()
        {
            var groups = CodeIssueList.Group(CodeIssueList.Rows(Script, Issues()), IssueGrouping.Rule);
            Assert.Equal(new[] { "BP005 Asterisk in the select list (2)", "BP006 TOP without ORDER BY (1)", "BP011 NULL literal in a comparison or expression (1)", "BP017 DELETE without WHERE or JOIN (1)" },
                groups.Select(g => g.Heading));
            Assert.Equal(new[] { 1, 4 }, groups[0].Rows.Select(r => r.Line));
        }

        [Fact]
        public void GroupingBySeverityPutsWarningsFirst()
        {
            var groups = CodeIssueList.Group(CodeIssueList.Rows(Script, Issues()), IssueGrouping.Severity);
            Assert.Equal(new[] { "Warnings (3)", "Hints (2)" }, groups.Select(g => g.Heading));
        }

        [Fact]
        public void WithoutGroupingThereIsOneGroupWithoutAHeading()
        {
            var groups = CodeIssueList.Group(CodeIssueList.Rows(Script, Issues()), IssueGrouping.None);
            Assert.Single(groups);
            Assert.Null(groups[0].Heading);
            Assert.Equal(5, groups[0].Rows.Count);
        }

        [Theory]
        [InlineData("", 5)]
        [InlineData("bp005", 2)]
        [InlineData("asterisk", 2)]
        [InlineData("every row", 1)]
        [InlineData("null use", 1)]
        [InlineData("nothing", 0)]
        public void TheFilterMatchesCodeTitleAndMessage(string filter, int count) =>
            Assert.Equal(count, CodeIssueList.Filter(CodeIssueList.Rows(Script, Issues()), filter).Count);

        [Fact]
        public void TheSummaryCountsWarningsAndHints()
        {
            var rows = CodeIssueList.Rows(Script, Issues());
            Assert.Equal("5 issues: 3 warnings, 2 hints", CodeIssueList.Summary(rows, rows));
            Assert.Equal("5 issues: 3 warnings, 2 hints (2 shown)", CodeIssueList.Summary(rows, CodeIssueList.Filter(rows, "BP005")));
            Assert.Equal("No issues", CodeIssueList.Summary(CodeIssueList.Rows(Script, new CodeIssue[0]), null));
            Assert.Equal("1 issue: 1 warning, 0 hints", CodeIssueList.Summary(rows.Where(r => r.Code == "BP017").ToList(), null));
        }

        [Fact]
        public void TheDetailsTellTheRuleAndTheFix()
        {
            var rows = CodeIssueList.Rows(Script, Issues());
            var details = CodeIssueList.Details(rows[1]);
            Assert.StartsWith("BP011 NULL literal in a comparison or expression\nBest practice, warning\n\nUse IS NULL.", details);
            Assert.Contains("Why it matters: ", details);
            Assert.EndsWith("A quick fix exists: Apply Fix repairs this place.", details);
            Assert.EndsWith("No quick fix: change the code by hand.", CodeIssueList.Details(rows[0]));
        }

        [Fact]
        public void LinesCountLoneCarriageReturnsAndLineFeeds() =>
            Assert.Equal(new[] { 3 }, CodeIssueList.Rows("a\rb\nc", new[] { new CodeIssue(CodeIssueKind.SelectStar, CodeIssueSeverity.Hint, 4, 1, "x") }).Select(r => r.Line));
    }
}
