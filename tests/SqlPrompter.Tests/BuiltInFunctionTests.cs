using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Completion;
using SqlPrompter.Core.Navigation;
using SqlPrompter.Core.Sql;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>Parameter info, tooltips and date parts of the built-in functions (#585). The caret is marked with |.</summary>
    public sealed class BuiltInFunctionTests
    {
        private static ParameterInfo Info(string marked)
        {
            var caret = marked.IndexOf('|');
            return ParameterInfoFinder.Find(marked.Remove(caret, 1), caret, null);
        }

        [Fact]
        public void TheCatalogFindsAFunctionInAnyCase()
        {
            var function = BuiltInFunctionCatalog.Find("dateadd");
            Assert.Equal("DATEADD(datepart, number, date)", function.Signature);
            Assert.Equal("https://learn.microsoft.com/sql/t-sql/functions/dateadd-transact-sql", function.DocumentationUrl);
            Assert.Null(BuiltInFunctionCatalog.Find("fnTax"));
            Assert.Equal("https://learn.microsoft.com/sql/t-sql/functions/cast-and-convert-transact-sql", BuiltInFunctionCatalog.Find("CONVERT").DocumentationUrl);
            Assert.Equal("SQL Server 2017 and later", BuiltInFunctionCatalog.Find("STRING_AGG").VersionText);
        }

        [Theory]
        [InlineData("SELECT DATEADD(|", 0)]
        [InlineData("SELECT DATEADD(day, |", 1)]
        [InlineData("SELECT DATEADD(day, 1, |", 2)]
        [InlineData("SELECT dateadd(day, ISNULL(@n, 0), |", 2)]
        [InlineData("SELECT DATEADD(day, 1, d, |", -1)]
        public void DateAddShowsTheCurrentParameter(string marked, int current)
        {
            var info = Info(marked);
            Assert.Equal("DATEADD", info.Name);
            Assert.Equal(new[] { "datepart", "number", "date" }, info.Parameters);
            Assert.Equal(current, info.Current);
            Assert.Equal("the type of date", info.Returns);
            Assert.NotNull(info.Description);
        }

        [Fact]
        public void TheInnerCallWins()
        {
            var info = Info("SELECT DATEADD(day, ISNULL(|");
            Assert.Equal("ISNULL", info.Name);
            Assert.Equal(0, info.Current);
        }

        [Fact]
        public void AVariadicFunctionStaysOnItsLastParameter()
        {
            var info = Info("SELECT CONCAT(a, b, c, d|");
            Assert.Equal("...", info.Parameters[info.Current]);
            Assert.Contains("SQL Server 2012 and later", info.Description);
        }

        [Theory]
        [InlineData("SELECT GETDATE(|")]
        [InlineData("SELECT x.value(|")]
        [InlineData("DECLARE @c CHAR(|")]
        [InlineData("CREATE TABLE T (Code CHAR(|")]
        [InlineData("SELECT 'DATEADD(|'")]
        public void NoInfoWhereThereIsNoBuiltInCallWithParameters(string marked) => Assert.Null(Info(marked));

        [Fact]
        public void TheTooltipOfAFunctionShowsItsSignatureAndDescription()
        {
            const string batch = "SELECT ISNULL(a, 0) FROM T";
            var hover = HoverInfo.At(batch, batch.IndexOf("NULL(", System.StringComparison.Ordinal), null);
            Assert.Equal("ISNULL", batch.Substring(hover.Start, hover.Length));
            Assert.StartsWith("Built-in function ISNULL(check_expression, replacement_value)\n", hover.Text);
            Assert.Contains("Returns replacement_value when check_expression is NULL.", hover.Text);
            Assert.Equal("https://learn.microsoft.com/sql/t-sql/functions/isnull-transact-sql", hover.DocumentationUrl);
            Assert.Equal(1, hover.LinesInSsms);
        }

        [Theory]
        [InlineData("SELECT x.value('a', 'int') FROM T", "value")]
        [InlineData("DECLARE @c CHAR(1)", "CHAR")]
        [InlineData("SELECT LEFT FROM T", "LEFT")]
        public void NoFunctionTooltipWithoutACall(string batch, string word) =>
            Assert.Null(HoverInfo.At(batch, batch.IndexOf(word, System.StringComparison.Ordinal) + 1, null));

        [Theory]
        [InlineData("SELECT DATEADD(|")]
        [InlineData("SELECT DATEDIFF(m|")]
        [InlineData("SELECT DATEPART(|, d) FROM T")]
        [InlineData("SELECT DATETRUNC(|")]
        public void TheFirstArgumentOfADateFunctionOffersTheDateParts(string marked)
        {
            var context = Analyze(marked);
            Assert.Equal(ContextKind.Keyword, context.Kind);
            Assert.True(context.OnlyExpectedKeywords);
            Assert.Contains("month", context.PreferredKeywords);
            Assert.Contains("day", context.PreferredKeywords);
        }

        [Fact]
        public void DatePartAlsoOffersIsoWeek()
        {
            Assert.Contains("iso_week", Analyze("SELECT DATEPART(|").PreferredKeywords);
            Assert.DoesNotContain("iso_week", Analyze("SELECT DATEADD(|").PreferredKeywords);
        }

        [Fact]
        public void TheSecondArgumentIsAnExpression() =>
            Assert.Equal(ContextKind.Expression, Analyze("SELECT DATEADD(day, |) FROM T").Kind);

        private static CaretContext Analyze(string marked)
        {
            var caret = marked.IndexOf('|');
            return ContextAnalyzer.Analyze(marked.Remove(caret, 1), caret);
        }
    }
}
