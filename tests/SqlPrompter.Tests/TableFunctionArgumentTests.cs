using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Completion;
using SqlPrompter.Core.Model;
using SqlPrompter.Core.Snippets;
using SqlPrompter.Metadata;
using Xunit;
using static SqlPrompter.Tests.TestSupport;

namespace SqlPrompter.Tests
{
    /// <summary>The arguments of a table-valued function in FROM, JOIN and APPLY see the sources before the function (#605).</summary>
    public class TableFunctionArgumentTests
    {
        [Theory]
        [InlineData("SELECT * FROM (VALUES (1, 'a')) AS v(id, name) CROSS APPLY dbo.fn(na|)")]
        [InlineData("SELECT * FROM (VALUES (1, 'a')) AS v(id, name) OUTER APPLY dbo.fn(na|)")]
        [InlineData("SELECT * FROM (VALUES (1, 'a')) AS v(id, name) CROSS APPLY dbo.fn(1, na|)")]
        [InlineData("SELECT * FROM (VALUES (1, 'a')) AS v(id, name) CROSS APPLY dbo.fn(na|) AS f")]
        [InlineData("SELECT *\nFROM (\nVALUES\n('Bank A', 'Product A,Product B'),\n('Bank B', 'Product C')\n) AS v(id, name)\nCROSS APPLY dbo.SplitBySpaces(na|)")]
        public void TheValuesColumnsAreSeenInTheArguments(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Null(context.QualifiedSource);
            var source = Assert.Single(context.Sources, s => s.Alias == "v");
            Assert.Equal(new[] { "id", "name" }, source.ColumnNames);
        }

        [Theory]
        [InlineData("SELECT * FROM (VALUES (1, 'a')) AS v(id, name) CROSS APPLY dbo.fn(v.|)")]
        [InlineData("SELECT * FROM (VALUES (1, 'a')) AS v(id, name) OUTER APPLY dbo.fn(v.na|)")]
        public void AQualifiedValuesColumnIsSeenInTheArguments(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal("v", context.QualifiedSource.Alias);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users a CROSS APPLY dbo.fn(|)", "a")]
        [InlineData("SELECT * FROM dbo.Users a OUTER APPLY dbo.fn(|)", "a")]
        [InlineData("SELECT * FROM dbo.Users a CROSS APPLY dbo.fn(a.Id, |)", "a")]
        [InlineData("SELECT * FROM dbo.Users a JOIN dbo.Orders o ON o.UserId = a.Id CROSS APPLY dbo.fn(|) f", "a,o")]
        public void TheSourcesBeforeApplyAreSeen(string sql, string aliases)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal(aliases.Split(','), context.Sources.Select(s => s.Alias).ToArray());
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.fn(|)")]
        [InlineData("SELECT * FROM dbo.Users a JOIN dbo.fn(|) f ON f.Id = a.Id")]
        [InlineData("SELECT * FROM dbo.Users a LEFT JOIN dbo.fn(1, |) f ON f.Id = a.Id")]
        [InlineData("SELECT * FROM dbo.Users a, dbo.fn(|) f")]
        public void FromAndJoinArgumentsDoNotSeeTheSourcesOfTheirFrom(string sql)
        {
            // SQL Server binds the arguments of a function in FROM or JOIN without the other sources of the same FROM: only APPLY sees them.
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Empty(context.Sources);
        }

        [Fact]
        public void ACorrelatedFunctionSeesTheOuterQuery()
        {
            var context = Analyze("SELECT * FROM dbo.Users a WHERE EXISTS (SELECT 1 FROM dbo.Orders o JOIN dbo.fn(|) f ON f.Id = o.Id)");

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal(new[] { "a" }, context.Sources.Select(s => s.Alias).ToArray());
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users a WITH (|)")]
        [InlineData("SELECT * FROM dbo.Users a CROSS APPLY dbo.fn(a.Id) f WITH (|)")]
        public void TableHintsStayHints(string sql)
        {
            var context = Analyze(sql);

            Assert.NotEqual(ContextKind.Expression, context.Kind);
            Assert.Contains("NOLOCK", context.PreferredKeywords);
        }

        [Fact]
        public void TheColumnIsOfferedFirstAndNoProcedures()
        {
            const string sql = "SELECT * FROM (VALUES (1, 'a')) AS v(id, name) CROSS APPLY dbo.fn(na|)";
            var database = new DatabaseSnapshot("Shop", "dbo", new[] { "dbo" }, SampleDatabase().Objects, "v1", procedures: new[] { new DbProcedure(1, "dbo", "AddName", new DbParameter[0]) });
            var options = SuggestionOptions.Default.WithSnippets(new[] { Snippet.Create("CreateName", "Create stored procedure", "CREATE PROCEDURE ") });
            var suggestions = SuggestionBuilder.Build(Analyze(sql), database, ScriptModel.Build(sql.Replace("|", string.Empty), sql.IndexOf('|')), options);

            var shown = ListOrdering.Filter(ListOrdering.Sort(suggestions, s => s.SortText), "na", s => s.FilterText, staysFirst: s => s.StaysFirst);

            Assert.Equal("name", shown[0].DisplayText);
            Assert.Equal(SuggestionKind.Column, shown[0].Kind);
            Assert.DoesNotContain(suggestions, s => s.Kind == SuggestionKind.Procedure || s.Kind == SuggestionKind.Snippet);
        }
    }
}
