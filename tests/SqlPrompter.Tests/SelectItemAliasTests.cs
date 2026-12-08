using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Completion;
using Xunit;
using static SqlPrompter.Tests.TestSupport;

namespace SqlPrompter.Tests
{
    /// <summary>#568: a word typed as the alias of a select-list column offers no columns, functions or snippets.</summary>
    public class SelectItemAliasTests
    {
        [Theory]
        [InlineData("SELECT ss.colA AliasA, ss.colB AliasB, ss.colC AliasC|, * FROM dbo.Users ss")]
        [InlineData("SELECT ss.colA AliasA, ss.colB AliasB, ss.colC AliasC|, *")]
        [InlineData("SELECT u.Name Nm| FROM dbo.Users u")]
        [InlineData("SELECT u.Name Nm|\nFROM dbo.Users u")]
        [InlineData("SELECT UPPER(u.Name) Nm|, u.Id FROM dbo.Users u")]
        [InlineData("SELECT u.Id + 1 Nx|, u.Name FROM dbo.Users u")]
        [InlineData("SELECT 'x' Lit|, u.Name FROM dbo.Users u")]
        [InlineData("SELECT 1 One|, u.Name FROM dbo.Users u")]
        [InlineData("SELECT CASE WHEN u.Id = 1 THEN 'a' END Kind|, u.Name FROM dbo.Users u")]
        [InlineData("SELECT u.Name Nm| INTO #t FROM dbo.Users u")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Id IN (SELECT o.UserId Uid| FROM dbo.Orders o)")]
        [InlineData("SELECT x.a FROM (SELECT o.UserId Uid|, o.Total FROM dbo.Orders o) x")]
        [InlineData("SELECT u.Name AS Nm|, u.Id FROM dbo.Users u")]
        [InlineData("SELECT u.Name AS Nm|")]
        public void AliasInTheMiddleOfTheSelectListIsAName(string sql)
        {
            Assert.Equal(ContextKind.Name, Analyze(sql).Kind);
        }

        [Theory]
        [InlineData("SELECT u.Name Nm|")]
        [InlineData("SELECT UPPER(u.Name) Nm|")]
        [InlineData("SELECT u.Id + 1 Nx|")]
        [InlineData("SELECT 'x' Lit|")]
        [InlineData("SELECT 1 One|")]
        [InlineData("SELECT u.Name Nm|\n\nSELECT 2")]
        public void AliasAtTheEndOfTheSelectListOffersOnlyKeywords(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.True(context.OnlyExpectedKeywords);
            Assert.True(context.SoftSelection);
        }

        [Fact]
        public void AliasAtTheEndOffersNoColumns()
        {
            var context = Analyze("SELECT u.Name Na| FROM dbo.Users u WHERE 1 = 1 AND u.Id > 0 ORDER BY 1");
            var names = SuggestionBuilder.Build(context, SampleDatabase()).Select(s => s.DisplayText).ToList();

            Assert.DoesNotContain("Name", names);
        }

        [Fact]
        public void FromCanStillBeTypedAfterTheLastItem()
        {
            var context = Analyze("SELECT u.Name FR|");
            var names = SuggestionBuilder.Build(context, SampleDatabase()).Select(s => s.DisplayText).ToList();

            Assert.Contains("FROM", names);
            Assert.DoesNotContain("Name", names);
        }

        [Fact]
        public void OverCanStillBeTypedAfterARankingFunction()
        {
            var context = Analyze("SELECT ROW_NUMBER() OV|");
            var names = SuggestionBuilder.Build(context, SampleDatabase()).Select(s => s.DisplayText).ToList();

            Assert.Contains(names, n => n.StartsWith("OVER"));
        }

        [Theory]
        [InlineData("SELECT |")]
        [InlineData("SELECT Na|")]
        [InlineData("SELECT u.Id, Na| FROM dbo.Users u")]
        [InlineData("SELECT u.Id,\n    Na| FROM dbo.Users u")]
        [InlineData("SELECT TOP 10 Na| FROM dbo.Users u")]
        [InlineData("SELECT TOP (10) Na| FROM dbo.Users u")]
        [InlineData("SELECT TOP 10 WITH TIES Na| FROM dbo.Users u ORDER BY u.Id")]
        [InlineData("SELECT DISTINCT Na| FROM dbo.Users u")]
        [InlineData("SELECT CASE WHEN u.Id = 1 THEN u.Name EL| END FROM dbo.Users u")]
        [InlineData("SELECT u.Id + Na| FROM dbo.Users u")]
        [InlineData("SELECT u.Na| FROM dbo.Users u")]
        public void ExpressionPositionsStillOfferColumns(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.False(context.OnlyExpectedKeywords);
        }
    }
}
