using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Editing;
using SqlPrompter.Core.Model;
using SqlPrompter.Core.Settings;
using SqlPrompter.Metadata;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>The rules added to fill the gaps of the catalog (#587): each alone, positive and negative cases.</summary>
    public class CatalogGapRulesTests
    {
        private static AnalysisSettings Only(string code)
        {
            var settings = new AnalysisSettings();
            foreach (var rule in AnalysisRules.All)
            {
                settings.SetOn(rule, false);
            }

            settings.SetOn(AnalysisRules.Find(code), true);
            return settings;
        }

        private static DatabaseSnapshot Shop() =>
            new DatabaseSnapshot("Shop", "dbo", new[] { "dbo", "sales" }, new DbObject[0], "v1", procedures: new[]
            {
                new DbProcedure(1, "sales", "AddOrder", new[]
                {
                    new DbParameter("@IdCustomer", "int", false, false),
                    new DbParameter("@Ordered", "date", false, true, "NULL"),
                    new DbParameter("@Note", "nvarchar(100)", false, true, "NULL"),
                    new DbParameter("@IdOrder", "int", true, false),
                }),
                new DbProcedure(2, "dbo", "Ping", new DbParameter[0]),
                new DbProcedure(3, "dbo", "ByKey", new[] { new DbParameter("@Key", "uniqueidentifier", false, false), new DbParameter("@Flag", "bit", false, true, "0") }),
            });

        private static string[] Flagged(string code, string sql, IDatabaseMetadata metadata = null) =>
            CodeAnalyzer.Analyze(sql, Only(code), metadata).Where(i => i.Code == code).Select(i => sql.Substring(i.Start, i.Length)).ToArray();

        private static void AssertFlags(string code, string sql, string expected, IDatabaseMetadata metadata = null) =>
            Assert.Equal(expected.Length == 0 ? new string[0] : expected.Split('|'), Flagged(code, sql, metadata));

        [Fact]
        public void TheNewRulesAreInTheCatalogWithTheirCategory()
        {
            Assert.Equal(RuleCategory.Execution, AnalysisRules.Find("EI004").Category);
            Assert.Equal(RuleCategory.Deprecated, AnalysisRules.Find("DEP017").Category);
            Assert.Equal(RuleCategory.Miscellaneous, AnalysisRules.Find("MI004").Category);
            Assert.Equal(RuleCategory.Performance, AnalysisRules.Find("PE009").Category);
            Assert.Equal(RuleCategory.Script, AnalysisRules.Find("SC002").Category);
            Assert.Equal(RuleCategory.Style, AnalysisRules.Find("ST016").Category);
            Assert.Equal(133, AnalysisRules.All.Count);
        }

        // EXEC arguments against the parameters of the procedure (metadata).

        [Theory]
        [InlineData("DECLARE @d date = GETDATE(); EXEC sales.AddOrder @d, @IdOrder = @d OUTPUT", "@d|@d")]
        [InlineData("DECLARE @g uniqueidentifier; EXEC sales.AddOrder @IdCustomer = @g, @IdOrder = NULL", "@g")]
        [InlineData("DECLARE @i int, @s varchar(10); EXEC sales.AddOrder @i, @s, @IdOrder = @i", "")]
        [InlineData("DECLARE @t datetime2; EXEC sales.AddOrder 1, @t, @IdOrder = NULL", "")]
        [InlineData("CREATE PROC dbo.X @x xml AS EXEC dbo.ByKey @x", "@x")]
        public void EI001VariableOfAnIncompatibleType(string sql, string expected) => AssertFlags("EI001", sql, expected, Shop());

        [Theory]
        [InlineData("EXEC sales.AddOrder 'abc', 5, @IdOrder = NULL", "'abc'|5")]
        [InlineData("EXEC sales.AddOrder '12', '2026-01-01', @IdOrder = NULL", "")]
        [InlineData("EXEC dbo.ByKey 'not-a-guid', 'true'", "'not-a-guid'")]
        [InlineData("EXEC dbo.ByKey '6F9619FF-8B86-D011-B42D-00C04FC964FF', 'x'", "'x'")]
        [InlineData("EXEC dbo.ByKey 12", "12")]
        [InlineData("EXEC sales.AddOrder -1, NULL, N'note', @IdOrder = DEFAULT", "")]
        public void EI002LiteralOfAnIncompatibleType(string sql, string expected) => AssertFlags("EI002", sql, expected, Shop());

        [Fact]
        public void EI004NamedParameterNotFound()
        {
            AssertFlags("EI004", "EXEC sales.AddOrder @IdCustomr = 1, @IdOrder = NULL", "@IdCustomr", Shop());
            AssertFlags("EI004", "EXEC sales.AddOrder @idcustomer = 1, @IdOrder = NULL", "", Shop());
            AssertFlags("EI004", "EXEC sales.Unknown @IdCustomr = 1", "", Shop());
            AssertFlags("EI004", "EXEC sales.AddOrder @IdCustomr = 1", "", null);
        }

        [Fact]
        public void EI005PositionalArgumentAfterANamedOne()
        {
            AssertFlags("EI005", "EXEC dbo.Anything @a = 1, 2, 3", "2");
            AssertFlags("EI005", "EXEC dbo.Anything 1, @b = 2", "");
            AssertFlags("EI005", "EXEC @r = dbo.Anything @a = 1, @b = 2 WITH RECOMPILE", "");
            AssertFlags("EI005", "SELECT '@a = 1, 2' -- EXEC p @a = 1, 2", "");
        }

        [Fact]
        public void EI006RequiredParameterNotPassed()
        {
            AssertFlags("EI006", "EXEC sales.AddOrder @IdOrder = NULL", "AddOrder", Shop());
            AssertFlags("EI006", "EXEC sales.AddOrder 1", "AddOrder", Shop());
            AssertFlags("EI006", "EXEC sales.AddOrder 1, @IdOrder = @x OUTPUT", "", Shop());
            AssertFlags("EI006", "EXEC Ping", "", Shop());
            Assert.Contains("@IdCustomer, @IdOrder", CodeAnalyzer.Analyze("EXEC sales.AddOrder", Only("EI006"), Shop()).Single().Message);
        }

        [Fact]
        public void EI007OutputOnAParameterThatIsNotOutput()
        {
            AssertFlags("EI007", "EXEC sales.AddOrder @IdCustomer = @c OUTPUT, @IdOrder = @o OUTPUT", "OUTPUT", Shop());
            AssertFlags("EI007", "EXEC sales.AddOrder 1, NULL, NULL, @o OUT", "", Shop());
        }

        [Fact]
        public void EI008OutputParameterPassedWithoutOutput()
        {
            AssertFlags("EI008", "EXEC sales.AddOrder 1, @IdOrder = @o", "@o", Shop());
            AssertFlags("EI008", "EXEC sales.AddOrder 1, @IdOrder = NULL", "", Shop());
            AssertFlags("EI008", "EXEC sales.AddOrder 1, @IdOrder = @o OUTPUT", "", Shop());
        }

        [Fact]
        public void EI009MoreArgumentsThanParameters()
        {
            AssertFlags("EI009", "EXEC dbo.Ping 1", "1", Shop());
            AssertFlags("EI009", "EXEC sales.AddOrder 1, NULL, NULL, NULL, 5, 6", "5", Shop());
            AssertFlags("EI009", "EXEC sales.AddOrder 1, NULL, NULL, NULL", "", Shop());
        }

        [Fact]
        public void ProceduresOfTheScriptOrAnotherDatabaseAreNotChecked()
        {
            AssertFlags("EI009", "CREATE PROC dbo.Ping @a int AS SELECT @a\nGO\nEXEC dbo.Ping 1", "", Shop());
            AssertFlags("EI009", "EXEC Other.dbo.Ping 1", "", Shop());
            AssertFlags("EI009", "EXEC Shop.dbo.Ping 1|".TrimEnd('|'), "1", Shop());
            AssertFlags("EI009", "EXEC Shop..Ping 1", "1", Shop());
            AssertFlags("EI009", "EXEC Ping 1", "1", Shop());
        }

        // Cursors.

        [Fact]
        public void EI010OpenOfAnUndefinedCursor()
        {
            AssertFlags("EI010", "OPEN c", "c");
            AssertFlags("EI010", "DECLARE c CURSOR FOR SELECT 1; OPEN c", "");
            AssertFlags("EI010", "OPEN SYMMETRIC KEY k DECRYPTION BY CERTIFICATE c; CLOSE ALL SYMMETRIC KEYS; OPEN MASTER KEY DECRYPTION BY PASSWORD = 'x'", "");
        }

        [Fact]
        public void EI022FetchFromAnUnopenedCursor()
        {
            AssertFlags("EI022", "DECLARE c CURSOR FOR SELECT a FROM t; FETCH NEXT FROM c INTO @a", "c");
            AssertFlags("EI022", "DECLARE c CURSOR FOR SELECT a FROM t; OPEN c; FETCH NEXT FROM c INTO @a", "");
            AssertFlags("EI022", "CREATE PROC p @c CURSOR VARYING OUTPUT AS FETCH NEXT FROM @c", "");
        }

        [Fact]
        public void EI014CursorWithSelectStar()
        {
            AssertFlags("EI014", "DECLARE c CURSOR LOCAL FOR SELECT * FROM t", "c");
            AssertFlags("EI014", "DECLARE c CURSOR LOCAL FOR SELECT a, b FROM t", "");
        }

        [Fact]
        public void ST004Sql92CursorDeclaration()
        {
            AssertFlags("ST004", "DECLARE c SCROLL CURSOR FOR SELECT a FROM t", "CURSOR");
            AssertFlags("ST004", "DECLARE c CURSOR FOR SELECT a FROM t FOR READ ONLY", "CURSOR");
            AssertFlags("ST004", "DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT a FROM t", "");
        }

        // Other execution rules.

        [Fact]
        public void EI017NameOfTheCurrentDatabase()
        {
            AssertFlags("EI017", "SELECT * FROM Shop.dbo.Orders", "Shop", Shop());
            AssertFlags("EI017", "USE Other; SELECT * FROM Other..Orders o JOIN Shop.dbo.Users u ON 1 = 1", "Other", Shop());
            AssertFlags("EI017", "SELECT * FROM dbo.Orders o JOIN Other.dbo.Users u ON 1 = 1", "", Shop());
            AssertFlags("EI017", "SELECT * FROM Shop.dbo.Orders", "", null);
        }

        [Fact]
        public void EI017RepairRemovesTheDatabaseName()
        {
            Assert.Equal("SELECT * FROM dbo.Orders o JOIN Users u ON 1 = 1",
                CodeFixes.Apply("SELECT * FROM Shop.dbo.Orders o JOIN Shop..Users u ON 1 = 1", Only("EI017"), Shop()));
        }

        [Fact]
        public void EI026ReferenceToAnotherDatabase()
        {
            AssertFlags("EI026", "SELECT * FROM Other.dbo.Orders; INSERT INTO Archive..Orders SELECT 1; SELECT * FROM tempdb.dbo.x", "Other|Archive", Shop());
            AssertFlags("EI026", "SELECT * FROM Shop.dbo.Orders; EXEC Other.dbo.p; SELECT o.a.b FROM dbo.t o", "", Shop());
        }

        [Fact]
        public void EI027ReferenceToALinkedServer()
        {
            AssertFlags("EI027", "SELECT * FROM Srv.Db.dbo.Orders; EXEC Srv.Db.dbo.p", "Srv|Srv");
            AssertFlags("EI027", "SELECT * FROM Db.dbo.Orders", "");
        }

        [Fact]
        public void EI019AndEI020Transactions()
        {
            AssertFlags("EI019", "BEGIN TRAN; UPDATE t SET a = 1; COMMIT", "BEGIN TRAN");
            AssertFlags("EI019", "BEGIN TRY BEGIN TRANSACTION; COMMIT END TRY BEGIN CATCH ROLLBACK END CATCH", "");
            AssertFlags("EI020", "IF @@TRANCOUNT > 0 ROLLBACK", "ROLLBACK");
            AssertFlags("EI020", "BEGIN TRAN\nGO\nROLLBACK", "ROLLBACK");
            AssertFlags("EI020", "BEGIN DISTRIBUTED TRANSACTION; ROLLBACK TRAN", "");
        }

        [Fact]
        public void EI025ExecWithoutReadingTheReturnValue()
        {
            AssertFlags("EI025", "EXEC dbo.Ping; EXEC @r = dbo.Ping; EXEC sp_who; EXEC ('SELECT 1'); EXEC @sql", "Ping");
        }

        [Fact]
        public void EI031InsertExec()
        {
            AssertFlags("EI031", "INSERT INTO #t (a) EXEC dbo.p 1", "EXEC");
            AssertFlags("EI031", "INSERT #t EXECUTE p", "EXECUTE");
            AssertFlags("EI031", "INSERT #t SELECT 1; EXEC p", "");
        }

        [Fact]
        public void EI032XpCmdshell()
        {
            AssertFlags("EI032", "EXEC master..xp_cmdshell 'dir'; EXEC xp_cmdshell 'dir'", "xp_cmdshell|xp_cmdshell");
            AssertFlags("EI032", "SELECT 'xp_cmdshell'", "");
        }

        [Fact]
        public void MI004SpExecutesqlWithoutParameters()
        {
            AssertFlags("MI004", "EXEC sp_executesql @sql", "sp_executesql");
            AssertFlags("MI004", "EXEC sys.sp_executesql N'SELECT @a', N'@a int', @a = 1", "");
        }

        // Deprecated syntax.

        [Fact]
        public void DEP004Compute()
        {
            AssertFlags("DEP004", "SELECT a, b FROM t ORDER BY a COMPUTE SUM(b) BY a", "COMPUTE");
            AssertFlags("DEP004", "CREATE TABLE t (compute varchar(10))", "");
        }

        [Fact]
        public void DEP005FastFirstRow()
        {
            AssertFlags("DEP005", "SELECT a FROM t WITH (FASTFIRSTROW)", "FASTFIRSTROW");
            AssertFlags("DEP005", "SELECT a FROM t OPTION (FAST 1)", "");
        }

        [Fact]
        public void DEP008PasswordInBackup()
        {
            AssertFlags("DEP008", "BACKUP DATABASE d TO DISK = 'x.bak' WITH PASSWORD = 'p', MEDIAPASSWORD = 'm'", "PASSWORD|MEDIAPASSWORD");
            AssertFlags("DEP008", "ALTER LOGIN l WITH PASSWORD = 'p'", "");
        }

        [Fact]
        public void DEP017OldOuterJoinOperators()
        {
            AssertFlags("DEP017", "SELECT * FROM a, b WHERE a.x *= b.y AND a.z =* b.z", "*=|=*");
            AssertFlags("DEP017", "SET @i *= 2; UPDATE t SET c *= 2 WHERE d = 1; SELECT a * = b FROM t", "");
        }

        // Performance, script and style.

        [Fact]
        public void PE009NoCountBeforeDataChanges()
        {
            AssertFlags("PE009", "CREATE PROC dbo.p AS BEGIN UPDATE t SET a = 1; SET NOCOUNT ON; END", "p");
            AssertFlags("PE009", "CREATE PROC dbo.p AS BEGIN SET NOCOUNT ON; UPDATE t SET a = 1; END", "");
            AssertFlags("PE009", "CREATE PROC dbo.p AS SELECT 1", "");
        }

        [Fact]
        public void SC001AndSC002TheEndOfTheScript()
        {
            AssertFlags("SC001", "SELECT 1\r\n", "1");
            AssertFlags("SC001", "SELECT 1\r\nGO\r\n", "");
            AssertFlags("SC001", "SELECT 1\r\nGO 5", "");
            AssertFlags("SC002", "SELECT 1 -- end", "-- end");
            AssertFlags("SC002", "SELECT 1\r\n", "");
            Assert.Equal("SELECT 1\r\nGO\r\n", CodeFixes.Apply("SELECT 1  ", Only("SC001"), null));
            Assert.Equal("SELECT 1\nSELECT 2\n", CodeFixes.Apply("SELECT 1\nSELECT 2", Only("SC002"), null));
        }

        [Fact]
        public void ST005IfAndElseWithoutBeginEnd()
        {
            AssertFlags("ST005", "IF @a = 1 SELECT 1 ELSE IF @b = 2 BEGIN SELECT 2 END ELSE PRINT 'x'", "IF|ELSE");
            AssertFlags("ST005", "IF EXISTS (SELECT 1 FROM t) BEGIN RETURN END ELSE BEGIN PRINT 1 END", "");
        }

        [Fact]
        public void ST009Goto()
        {
            AssertFlags("ST009", "GOTO done; done: PRINT 1", "GOTO");
            AssertFlags("ST009", "SELECT goto_count FROM t", "");
        }

        [Fact]
        public void ST011AndST012TemporaryTablesAndTableVariables()
        {
            AssertFlags("ST011", "CREATE TABLE #t (a int); CREATE TABLE dbo.t (a int)", "#t");
            AssertFlags("ST012", "DECLARE @t TABLE (a int); DECLARE @u AS TABLE (a int); DECLARE @i int", "@t|@u");
        }

        [Fact]
        public void ST016FunctionNameStartsWithFn()
        {
            AssertFlags("ST016", "CREATE FUNCTION dbo.fn_Total() RETURNS int AS BEGIN RETURN 1 END", "fn_Total");
            AssertFlags("ST016", "CREATE FUNCTION dbo.Total() RETURNS int AS BEGIN RETURN 1 END; SELECT dbo.fn_x()", "");
        }
    }
}
