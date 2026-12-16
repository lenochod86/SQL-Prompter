using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Editing;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>Rename Symbol (#577): the caret is marked with <c>|</c>.</summary>
    public sealed class SymbolRenamerTests
    {
        private static string Rename(string marked, string newName)
        {
            var caret = marked.IndexOf('|');
            var text = marked.Remove(caret, 1);
            var target = SymbolRenamer.Find(text, caret);
            Assert.NotNull(target);
            var error = SymbolRenamer.Validate(text, target, newName, out var normalized);
            Assert.Null(error);
            return SymbolRenamer.Apply(text, target, normalized);
        }

        private static RenameTarget Find(string marked)
        {
            var caret = marked.IndexOf('|');
            return SymbolRenamer.Find(marked.Remove(caret, 1), caret);
        }

        [Fact]
        public void AVariableIsRenamedInItsBatchOnly()
        {
            var script = "CREATE PROCEDURE dbo.P @CustomerId int AS\r\nDECLARE @x int = @Customer|Id;\r\nSELECT @CUSTOMERID;\r\nGO\r\nDECLARE @CustomerId int;";
            Assert.Equal(
                "CREATE PROCEDURE dbo.P @ClientId int AS\r\nDECLARE @x int = @ClientId;\r\nSELECT @ClientId;\r\nGO\r\nDECLARE @CustomerId int;",
                Rename(script, "ClientId"));
        }

        [Fact]
        public void StringsAndCommentsKeepTheName()
        {
            Assert.Equal(
                "DECLARE @n int; -- @x\r\nSELECT @n, '@x';",
                Rename("DECLARE @|x int; -- @x\r\nSELECT @x, '@x';", "@n"));
        }

        [Fact]
        public void AGlobalVariableIsNotRenamed()
        {
            Assert.Null(Find("SELECT @@ROW|COUNT"));
        }

        [Fact]
        public void AnAliasIsRenamedInItsStatementOnly()
        {
            var script = "SELECT o.Id, o.Total FROM dbo.Orders AS |o WHERE o.Id = 1;\r\nSELECT o.Id FROM dbo.Other AS o;";
            Assert.Equal(
                "SELECT ord.Id, ord.Total FROM dbo.Orders AS ord WHERE ord.Id = 1;\r\nSELECT o.Id FROM dbo.Other AS o;",
                Rename(script, "ord"));
        }

        [Fact]
        public void AnAliasIsFoundFromAQualifier()
        {
            Assert.Equal(
                "SELECT x.Id FROM dbo.T x JOIN dbo.U u ON u.TId = x.Id",
                Rename("SELECT t.Id FROM dbo.T t JOIN dbo.U u ON u.TId = |t.Id", "x"));
        }

        [Fact]
        public void ASubqueryThatDefinesTheSameAliasKeepsIt()
        {
            var script = "SELECT a.Id FROM dbo.A a WHERE EXISTS (SELECT 1 FROM dbo.B a WHERE a.X = 1) AND |a.Y = 2";
            Assert.Equal(
                "SELECT t.Id FROM dbo.A t WHERE EXISTS (SELECT 1 FROM dbo.B a WHERE a.X = 1) AND t.Y = 2",
                Rename(script, "t"));
        }

        [Fact]
        public void ACorrelatedSubqueryFollowsTheOuterAlias()
        {
            var script = "SELECT a.Id FROM dbo.A |a WHERE EXISTS (SELECT 1 FROM dbo.B b WHERE b.AId = a.Id)";
            Assert.Equal(
                "SELECT t.Id FROM dbo.A t WHERE EXISTS (SELECT 1 FROM dbo.B b WHERE b.AId = t.Id)",
                Rename(script, "t"));
        }

        [Fact]
        public void TheAliasAfterUpdateIsRenamed()
        {
            Assert.Equal(
                "UPDATE x SET x.Name = N'a' FROM dbo.T AS x WHERE x.Id = 1",
                Rename("UPDATE t SET t.Name = N'a' FROM dbo.T AS |t WHERE t.Id = 1", "x"));
        }

        [Fact]
        public void AColumnWithTheNameOfAnAliasStays()
        {
            Assert.Equal(
                "SELECT x.a FROM dbo.T x",
                Rename("SELECT a.a FROM dbo.T |a", "x"));
        }

        [Fact]
        public void ATemporaryTableIsRenamedInTheWholeScript()
        {
            var script = "CREATE TABLE #Orders (Id int);\r\nGO\r\nINSERT INTO #orders VALUES (1);\r\nSELECT * FROM #Or|ders; -- #Orders";
            Assert.Equal(
                "CREATE TABLE #Ord (Id int);\r\nGO\r\nINSERT INTO #Ord VALUES (1);\r\nSELECT * FROM #Ord; -- #Orders",
                Rename(script, "Ord"));
        }

        [Fact]
        public void AGlobalTemporaryTableKeepsBothHashes()
        {
            Assert.Equal("SELECT * FROM ##b; DROP TABLE ##b;", Rename("SELECT * FROM ##|a; DROP TABLE ##a;", "b"));
        }

        [Fact]
        public void ACteIsRenamedInItsStatement()
        {
            var script = "WITH c AS (SELECT 1 AS Id), d AS (SELECT Id FROM c)\r\nSELECT * FROM |c JOIN d ON d.Id = c.Id;\r\nSELECT * FROM dbo.c;";
            Assert.Equal(
                "WITH Base AS (SELECT 1 AS Id), d AS (SELECT Id FROM Base)\r\nSELECT * FROM Base JOIN d ON d.Id = Base.Id;\r\nSELECT * FROM dbo.c;",
                Rename(script, "Base"));
        }

        [Fact]
        public void AnSqlCmdVariableIsRenamedWithItsSetvar()
        {
            var script = ":setvar Env Test\r\nUSE [$(Env)];\r\nPRINT '$(E|nv)';";
            Assert.Equal(":setvar Stage Test\r\nUSE [$(Stage)];\r\nPRINT '$(Stage)';", Rename(script, "Stage"));
        }

        [Fact]
        public void ANamedTransactionIsRenamed()
        {
            var script = "BEGIN TRAN |Work;\r\nSAVE TRANSACTION Work;\r\nCOMMIT TRAN Work;";
            Assert.Equal("BEGIN TRAN Job;\r\nSAVE TRANSACTION Job;\r\nCOMMIT TRAN Job;", Rename(script, "Job"));
        }

        [Fact]
        public void ATableNameIsNotRenamed()
        {
            Assert.Null(Find("SELECT * FROM dbo.Ord|ers"));
        }

        [Fact]
        public void AKeywordIsNotRenamed()
        {
            Assert.Null(Find("SEL|ECT 1"));
        }

        [Fact]
        public void ANameThatIsNoIdentifierGetsBrackets()
        {
            Assert.Equal("SELECT [my alias].Id FROM dbo.T [my alias]", Rename("SELECT t.Id FROM dbo.T |t", "my alias"));
        }

        [Fact]
        public void ANameUsedAlreadyInTheBatchIsRefused()
        {
            var text = "DECLARE @a int, @b int; SELECT @a;";
            var target = SymbolRenamer.Find(text, text.IndexOf("@a", System.StringComparison.Ordinal) + 1);
            Assert.NotNull(SymbolRenamer.Validate(text, target, "@b", out _));
        }

        [Fact]
        public void TheSameNameIsRefused()
        {
            var text = "DECLARE @a int;";
            var target = SymbolRenamer.Find(text, 9);
            Assert.NotNull(SymbolRenamer.Validate(text, target, "a", out _));
        }

        [Theory]
        [InlineData("SELECT 1\r\nGO\r\nSELECT |2\r\nGO 5\r\nSELECT 3", "SELECT 2")]
        [InlineData("SELECT 1\r\nGO|\r\nSELECT 2", "SELECT 1")]
        [InlineData("SELECT '\r\nGO\r\n' AS x|", "SELECT '\r\nGO\r\n' AS x")]
        [InlineData("SELECT 1 /*\r\nGO\r\n*/|", "SELECT 1 /*\r\nGO\r\n*/")]
        [InlineData("SELECT 1\r\n  go -- next\r\nSELECT |2", "SELECT 2")]
        public void TheBatchAtTheCaretEndsAtGoLines(string marked, string expected)
        {
            var caret = marked.IndexOf('|');
            var text = marked.Remove(caret, 1);
            var range = BatchLocator.Trim(text, BatchLocator.Find(text, caret));
            Assert.Equal(expected, text.Substring(range.Start, range.Length));
        }
    }
}
