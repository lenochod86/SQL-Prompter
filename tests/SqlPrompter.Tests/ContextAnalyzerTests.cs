using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Completion;
using Xunit;
using static SqlPrompter.Tests.TestSupport;

namespace SqlPrompter.Tests
{
    public class ContextAnalyzerTests
    {
        [Theory]
        [InlineData("SELECT * FROM |")]
        [InlineData("SELECT * FROM Us|")]
        [InlineData("SELECT * FROM dbo.Users u JOIN |")]
        [InlineData("SELECT * FROM dbo.Users u LEFT OUTER JOIN Or|")]
        [InlineData("SELECT * FROM dbo.Users u, |")]
        [InlineData("UPDATE |")]
        [InlineData("INSERT INTO |")]
        [InlineData("DELETE FROM |")]
        [InlineData("MERGE INTO |")]
        [InlineData("TRUNCATE TABLE |")]
        [InlineData("SELECT * FROM a CROSS APPLY |")]
        [InlineData("SELECT 1\nSELECT * FROM |")]
        [InlineData("CREATE PROCEDURE dbo.P @a int AS\nBEGIN\n    SELECT *\n    FROM |\nEND")]
        [InlineData("CREATE PROCEDURE dbo.P @a int AS\nBEGIN\n    SELECT *\n    FROM |")]
        [InlineData("SELECT * FROM |\nSELECT 2;")]
        [InlineData("CREATE PROCEDURE dbo.P AS\nSELECT * FROM |")]
        [InlineData("CREATE PROCEDURE dbo.P\n@a int\nAS\nBEGIN\nSELECT * FROM |")]
        public void ObjectNamePositions(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.ObjectName, context.Kind);
            Assert.Empty(context.Qualifier);
        }

        [Fact]
        public void ObjectNameWithSchema()
        {
            var context = Analyze("SELECT * FROM sales.Cu|");

            Assert.Equal(ContextKind.ObjectName, context.Kind);
            Assert.Equal(new[] { "sales" }, context.Qualifier);
            Assert.Equal("Cu", context.TypedPrefix);
        }

        [Fact]
        public void ThreePartNameOfAnUnknownDatabaseOffersNothing()
        {
            // The qualifier keeps the database part; without such a database the list is empty.
            var context = Analyze("SELECT * FROM other.dbo.|");

            Assert.Equal(ContextKind.ObjectName, context.Kind);
            Assert.Equal(new[] { "other", "dbo" }, context.Qualifier);
            Assert.Empty(SuggestionBuilder.Build(context, SampleDatabase()));
        }

        [Fact]
        public void DeleteAndInsertOfferTheirKeyword()
        {
            Assert.Contains("FROM", Analyze("DELETE |").PreferredKeywords);
            Assert.Contains("INTO", Analyze("INSERT |").PreferredKeywords);
        }

        [Fact]
        public void ColumnOfAliasBeforeFrom()
        {
            var context = Analyze("SELECT u.| FROM dbo.Users u");

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.NotNull(context.QualifiedSource);
            Assert.Equal(new[] { "dbo", "Users" }, context.QualifiedSource.NameParts);
            Assert.Equal("u", context.QualifiedSource.Alias);
        }

        [Fact]
        public void ColumnOfAliasInJoinCondition()
        {
            var context = Analyze("SELECT * FROM dbo.Users AS u INNER JOIN dbo.Orders o ON o.UserId = u.|");

            Assert.Equal("Users", context.QualifiedSource.ObjectName);
        }

        [Fact]
        public void ColumnOfTableWithoutAlias()
        {
            var context = Analyze("SELECT * FROM dbo.Users WHERE Users.N|");

            Assert.Equal("Users", context.QualifiedSource.ObjectName);
            Assert.Equal("N", context.TypedPrefix);
        }

        [Fact]
        public void ColumnOfSchemaQualifiedTable()
        {
            var context = Analyze("SELECT sales.Customers.| FROM sales.Customers");

            Assert.Equal("Customers", context.QualifiedSource.ObjectName);
        }

        [Fact]
        public void UnknownQualifierOffersNothing()
        {
            Assert.Equal(ContextKind.Name, Analyze("SELECT x.| FROM dbo.Users u").Kind);
        }

        [Fact]
        public void UnqualifiedExpressionSeesAllSourcesOfTheBlock()
        {
            var context = Analyze("SELECT | FROM dbo.Users u JOIN dbo.Orders o ON o.UserId = u.Id");

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal(new[] { "u", "o" }, context.Sources.Select(s => s.Alias).ToArray());
            Assert.Null(context.QualifiedSource);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users u WHERE |")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Id = 1 AND |")]
        [InlineData("SELECT * FROM dbo.Users u ORDER BY |")]
        [InlineData("SELECT * FROM dbo.Users u GROUP BY |")]
        [InlineData("SELECT Name, COUNT(*) FROM dbo.Users u GROUP BY Name HAVING |")]
        [InlineData("SELECT a, | FROM dbo.Users u")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Id IN (1, |)")]
        [InlineData("SELECT COUNT(|) FROM dbo.Users u")]
        [InlineData("UPDATE dbo.Users SET |")]
        public void ExpressionPositions(string sql)
        {
            Assert.Equal(ContextKind.Expression, Analyze(sql).Kind);
        }

        [Fact]
        public void UpdateTargetIsSource()
        {
            var context = Analyze("UPDATE dbo.Users SET Name = 'x' WHERE |");

            Assert.Equal("Users", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void UpdateAliasIsNotExtraSource()
        {
            var context = Analyze("UPDATE u SET u.| FROM dbo.Users u");

            Assert.Equal("Users", Assert.Single(context.Sources).ObjectName);
            Assert.Equal("Users", context.QualifiedSource.ObjectName);
        }

        [Fact]
        public void SubqueryInWhereSeesOuterSources()
        {
            var context = Analyze("SELECT * FROM dbo.Users u WHERE EXISTS (SELECT 1 FROM dbo.Orders o WHERE o.UserId = |)");

            Assert.Equal(new[] { ("o", 0), ("u", 1) }, context.Sources.Select(s => (s.Alias, s.ScopeLevel)).ToArray());
        }

        [Fact]
        public void CorrelatedQualifierResolvesToOuterSource()
        {
            var context = Analyze("SELECT * FROM dbo.Users u WHERE EXISTS (SELECT 1 FROM dbo.Orders o WHERE o.UserId = u.|)");

            Assert.Equal("Users", context.QualifiedSource.ObjectName);
        }

        [Fact]
        public void DerivedTableDoesNotSeeOuterSources()
        {
            var context = Analyze("SELECT * FROM dbo.Users u JOIN (SELECT | FROM dbo.Orders) o ON o.UserId = u.Id");

            Assert.Equal("Orders", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void OuterQuerySeesDerivedTableAlias()
        {
            var context = Analyze("SELECT | FROM (SELECT Id FROM dbo.Orders) AS d JOIN dbo.Users u ON u.Id = d.Id");

            Assert.Equal(new[] { TableSourceKind.Derived, TableSourceKind.Object }, context.Sources.Select(s => s.Kind).ToArray());
            Assert.Equal("d", context.Sources[0].Alias);
        }

        [Fact]
        public void UnionBlocksHaveOwnSources()
        {
            var context = Analyze("SELECT Id FROM dbo.Users UNION ALL SELECT | FROM dbo.Orders");

            Assert.Equal("Orders", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void CteBodyDoesNotSeeMainQuery()
        {
            var context = Analyze("WITH c AS (SELECT | FROM dbo.Orders) SELECT * FROM c JOIN dbo.Users u ON 1 = 1");

            Assert.Equal("Orders", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void TempTablesAndVariablesAreRecognized()
        {
            var context = Analyze("SELECT | FROM #tmp t JOIN @list l ON 1 = 1");

            Assert.Equal(new[] { TableSourceKind.TempTable, TableSourceKind.Variable }, context.Sources.Select(s => s.Kind).ToArray());
        }

        [Fact]
        public void StatementsWithoutSemicolonAreSeparated()
        {
            var context = Analyze("SELECT * FROM dbo.Orders\nSELECT | FROM dbo.Users");

            Assert.Equal("Users", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void InsertSelectIsOneStatement()
        {
            var context = Analyze("INSERT INTO dbo.Orders (Id) SELECT | FROM dbo.Users");

            Assert.Equal("Users", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void CaseEndDoesNotSplitStatement()
        {
            var context = Analyze("SELECT CASE WHEN 1 = 1 THEN 1 ELSE 0 END, | FROM dbo.Users");

            Assert.Equal("Users", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void ProcedureBodyIsSeparateStatement()
        {
            var context = Analyze("CREATE PROCEDURE dbo.p @id int AS SELECT | FROM dbo.Users WHERE Id = @id");

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal("Users", Assert.Single(context.Sources).ObjectName);
        }

        [Fact]
        public void TableHintIsNotAlias()
        {
            var context = Analyze("SELECT | FROM dbo.Users WITH (NOLOCK) JOIN dbo.Orders o WITH (NOLOCK) ON 1 = 1");

            Assert.Equal(new string[] { null, "o" }, context.Sources.Select(s => s.Alias).ToArray());
        }

        [Fact]
        public void QuotedNamesAndAliases()
        {
            var context = Analyze("SELECT d.| FROM [dbo].[Order Details] AS [d]");

            Assert.Equal(new[] { "dbo", "Order Details" }, context.QualifiedSource.NameParts);
        }

        [Fact]
        public void StatementStartOffersStatementKeywords()
        {
            var context = Analyze("SEL|");

            Assert.Equal(ContextKind.Keyword, context.Kind);
            Assert.Contains("SELECT", context.PreferredKeywords);
        }

        [Fact]
        public void AfterSemicolonIsStatementStart()
        {
            Assert.Contains("SELECT", Analyze("SELECT 1; |").PreferredKeywords);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users |")]
        [InlineData("SELECT * FROM dbo.Users w|")]
        [InlineData("SELECT * FROM Users |")]
        [InlineData("SELECT *\nFROM dbo.Users w|")]
        public void AfterTableSourceOffersKeywordsWithSoftSelection(string sql)
        {
            // An alias of the user's own may follow: Enter keeps what was typed.
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Keyword, context.Kind);
            Assert.Contains("WHERE", context.PreferredKeywords);
            Assert.True(context.SoftSelection);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users u |")]
        [InlineData("SELECT * FROM dbo.Users u W|")]
        [InlineData("SELECT * FROM dbo.Users AS u W|")]
        [InlineData("SELECT * FROM dbo.Users [u] W|")]
        [InlineData("SELECT * FROM (SELECT 1 AS x) d |")]
        [InlineData("SELECT * FROM dbo.Users AS ce\nwhe|")]
        [InlineData("SELECT * FROM dbo.Users\nWHE|")]
        public void AfterTableSourceWithAliasOrOnANewLineSelectionIsFirm(string sql)
        {
            // #560: a second alias cannot follow, and an alias is not written at the start of a line, so Enter inserts the keyword.
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Keyword, context.Kind);
            Assert.Contains("WHERE", context.PreferredKeywords);
            Assert.False(context.SoftSelection);
        }

        [Theory]
        [InlineData("SELECT 1\nEX|")]
        [InlineData("SELECT 1\n    EX|")]
        [InlineData("SELECT 1\r\nEX|")]
        [InlineData("SELECT * FROM dbo.Users\nEX|")]
        [InlineData("SELECT * FROM dbo.Users u\nEX|")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Id = 1\nEX|")]
        [InlineData("EXEC dbo.P\nEX|")]
        [InlineData("BEGIN\nEX|")]
        [InlineData("INSERT INTO dbo.Users (IdUser)\nVAL|")]
        [InlineData("SELECT 1\n|")]
        public void WordAtTheStartOfALineHasFirmSelection(string sql)
        {
            // #560: EX + Ctrl+Space + Enter on a new line after a statement without a semicolon added a line instead of inserting EXEC.
            Assert.False(Analyze(sql).SoftSelection);
        }

        [Theory]
        [InlineData("SELECT 1 EX|")]
        [InlineData("SELECT Name | FROM dbo.Users")]
        [InlineData("EXEC dbo.P EX|")]
        public void WordAfterAnOperandOnTheSameLineKeepsSoftSelection(string sql) => Assert.True(Analyze(sql).SoftSelection);

        [Theory]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name IS |")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name is |")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name IS N|")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name IS\n|")]
        [InlineData("SELECT * FROM dbo.Users u JOIN dbo.T t ON t.a IS |")]
        [InlineData("SELECT * FROM dbo.Users u GROUP BY u.a HAVING u.a IS |")]
        [InlineData("SELECT CASE WHEN u.a IS | THEN 1 END FROM dbo.Users u")]
        [InlineData("IF @x IS |")]
        public void AfterIsOffersNullAndNotNull(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(new[] { "NULL", "NOT NULL" }, context.PreferredKeywords);
            Assert.True(context.OnlyExpectedKeywords);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name IS NOT |")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name is not N|")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name IS NOT\n|")]
        [InlineData("SELECT CASE WHEN u.a IS NOT | THEN 1 END FROM dbo.Users u")]
        public void AfterIsNotOffersNull(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(new[] { "NULL" }, context.PreferredKeywords);
            Assert.True(context.OnlyExpectedKeywords);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users u ORDER |", "BY")]
        [InlineData("SELECT * FROM dbo.Users u GROUP |", "BY")]
        [InlineData("SELECT * FROM dbo.Users u WHERE u.Name NOT |", "IN,LIKE,BETWEEN")]
        public void AfterTheFirstWordOfATwoWordConstructTheSecondIsOffered(string sql, string expected)
        {
            var context = Analyze(sql);

            Assert.Equal(expected.Split(','), context.PreferredKeywords);
            Assert.True(context.OnlyExpectedKeywords);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users u LEFT |")]
        [InlineData("SELECT * FROM dbo.Users u INNER |")]
        public void AfterAJoinModifierJoinIsOffered(string sql) => Assert.Contains("JOIN", Analyze(sql).PreferredKeywords);

        [Fact]
        public void AfterJoinConditionTheNextClauseIsSoftlySelectedToo()
        {
            var context = Analyze("SELECT * FROM dbo.Users AS ce\nJOIN dbo.T t ON t.a = ce.a WHE|");

            Assert.True(context.SoftSelection);
        }

        [Fact]
        public void AfterJoinConditionTheNextClauseOnANewLineIsFirm()
        {
            // #560: at the start of a line no alias is expected.
            Assert.False(Analyze("SELECT * FROM dbo.Users AS ce\nJOIN dbo.T t ON t.a = ce.a\nWHE|").SoftSelection);
        }

        [Fact]
        public void AfterJoinModifierOffersJoin()
        {
            var context = Analyze("SELECT * FROM dbo.Users u LEFT |");

            Assert.Equal(ContextKind.Keyword, context.Kind);
            Assert.Contains("JOIN", context.PreferredKeywords);
        }

        [Fact]
        public void AfterOperandSelectionIsSoft()
        {
            Assert.True(Analyze("SELECT Name | FROM dbo.Users").SoftSelection);
            Assert.False(Analyze("SELECT Name, | FROM dbo.Users").SoftSelection);
        }

        [Theory]
        [InlineData("SELECT '|' FROM dbo.Users")]
        [InlineData("SELECT 'abc|")]
        [InlineData("-- SELECT * FROM |")]
        [InlineData("/* SELECT * FROM | */")]
        [InlineData("SELECT 12|")]
        public void NoCompletion(string sql)
        {
            Assert.Equal(ContextKind.None, Analyze(sql).Kind);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Users AS |")]
        [InlineData("SELECT Name AS | FROM dbo.Users")]
        [InlineData("SELECT * FROM dbo.Users WHERE #t|")]
        [InlineData("SELECT * INTO #t|")]
        [InlineData("DECLARE @|")]
        [InlineData("DECLARE @a int, @|")]
        [InlineData("@|")]
        [InlineData("SELECT @t.|")]
        public void NewOrUnknownNameOffersEmptyList(string sql)
        {
            Assert.Equal(ContextKind.Name, Analyze(sql).Kind);
        }

        [Theory]
        [InlineData("SELECT @|")]
        [InlineData("SELECT @va|")]
        [InlineData("SELECT * FROM dbo.Users WHERE Id = @|")]
        [InlineData("SET @x = @|")]
        [InlineData("EXEC dbo.p @a = @|")]
        [InlineData("SELECT * FROM dbo.Users WHERE Id IN (SELECT @|")]
        public void VariablePositions(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Variable, context.Kind);
            Assert.StartsWith("@", context.TypedPrefix);
        }

        [Theory]
        [InlineData("SELECT * FROM #t|")]
        [InlineData("SELECT * FROM dbo.Users u JOIN #|")]
        [InlineData("SELECT * FROM @t|")]
        [InlineData("INSERT INTO #|")]
        public void TempTableAndTableVariableNamesAreObjectNames(string sql)
        {
            Assert.Equal(ContextKind.ObjectName, Analyze(sql).Kind);
        }

        [Fact]
        public void TableVariableColumnsAreQualifiedSource()
        {
            var context = Analyze("DECLARE @t TABLE (a int)\nSELECT t.| FROM @t t");

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal(TableSourceKind.Variable, context.QualifiedSource.Kind);

            var unaliased = Analyze("DECLARE @t TABLE (a int)\nSELECT @t.| FROM @t");
            Assert.Equal(ContextKind.Expression, unaliased.Kind);
            Assert.Equal("@t", unaliased.QualifiedSource.ReferenceName);
        }

        [Fact]
        public void DerivedTableRemembersItsBodyAndColumnNames()
        {
            var sql = "SELECT d.| FROM (SELECT 1 AS x) AS d (p, q)";
            var context = Analyze(sql);
            var source = context.QualifiedSource;

            Assert.Equal(TableSourceKind.Derived, source.Kind);
            Assert.Equal("SELECT 1 AS x", sql.Replace("|", string.Empty).Substring(source.BodyStart, source.BodyEnd - source.BodyStart));
            Assert.Equal(new[] { "p", "q" }, source.ColumnNames);
        }

        [Theory]
        [InlineData("SELECT CAST(Id AS |) FROM dbo.Users")]
        [InlineData("SELECT TRY_CAST(Id AS nv|) FROM dbo.Users")]
        [InlineData("DECLARE @x |")]
        [InlineData("DECLARE @a int, @b |")]
        public void DataTypePositions(string sql)
        {
            Assert.Equal(ContextKind.DataType, Analyze(sql).Kind);
        }

        [Theory]
        [InlineData("INSERT INTO dbo.Users VALUES (|")]
        [InlineData("SET @x = |")]
        public void UnknownPositionsFallBackToKeywords(string sql)
        {
            var context = Analyze(sql);

            Assert.Equal(ContextKind.Fallback, context.Kind);
            Assert.True(context.SoftSelection);
        }

        [Fact]
        public void ReplaceSpanCoversWholeWord()
        {
            var context = Analyze("SELECT * FROM Us|ers");

            Assert.Equal(14, context.ReplaceStart);
            Assert.Equal(5, context.ReplaceLength);
            Assert.Equal("Us", context.TypedPrefix);
        }

        [Fact]
        public void BracketStartForcesQuotedInsert()
        {
            var context = Analyze("SELECT * FROM [Us|");

            Assert.True(context.QuoteIdentifiers);
            Assert.Equal("Us", context.TypedPrefix);
        }

        [Fact]
        public void CaretRightAfterOperatorIsExpression()
        {
            Assert.Equal(ContextKind.Expression, Analyze("SELECT * FROM dbo.Users WHERE Id =|").Kind);
        }

        [Fact]
        public void MergeSourcesAndSetClause()
        {
            var context = Analyze("MERGE dbo.Users AS t USING dbo.Orders AS s ON t.Id = s.UserId WHEN MATCHED THEN UPDATE SET t.Name = s.|;");

            Assert.Equal(ContextKind.Expression, context.Kind);
            Assert.Equal("Orders", context.QualifiedSource.ObjectName);
            Assert.Equal(new[] { "t", "s" }, context.Sources.Select(s => s.Alias).ToArray());
        }
    }
}
