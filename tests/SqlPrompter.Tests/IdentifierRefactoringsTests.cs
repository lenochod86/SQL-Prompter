using SqlPrompter.Core.Editing;
using SqlPrompter.Core.Formatting;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>Add Square Brackets and Apply Casing (#583).</summary>
    public sealed class IdentifierRefactoringsTests
    {
        [Theory]
        [InlineData("select id from dbo.T", "select [id] from [dbo].[T]")]
        [InlineData("SELECT o.Id, o.Name AS CustomerName FROM Shop.dbo.Orders o", "SELECT [o].[Id], [o].[Name] AS [CustomerName] FROM [Shop].[dbo].[Orders] [o]")]
        [InlineData("SELECT [Id], \"Name\" FROM [dbo].T", "SELECT [Id], \"Name\" FROM [dbo].[T]")]
        [InlineData("SELECT * FROM #tmp", "SELECT * FROM [#tmp]")]
        [InlineData("DECLARE @x int = 1; SELECT @x, @@ROWCOUNT", "DECLARE @x int = 1; SELECT @x, @@ROWCOUNT")]
        [InlineData("SELECT 'a b', N'x' -- note\r\n/* T */", "SELECT 'a b', N'x' -- note\r\n/* T */")]
        [InlineData("SELECT ISNULL(a, 0), COUNT(*), dbo.F(b) FROM T", "SELECT ISNULL([a], 0), COUNT(*), [dbo].[F]([b]) FROM [T]")]
        [InlineData("SELECT DATEADD(day, 1, d) FROM T", "SELECT DATEADD(day, 1, [d]) FROM [T]")]
        [InlineData("SELECT CAST(a AS nvarchar(max)), CONVERT(int, b) FROM T", "SELECT CAST([a] AS nvarchar(max)), CONVERT(int, [b]) FROM [T]")]
        [InlineData("SET NOCOUNT ON;", "SET NOCOUNT ON;")]
        [InlineData("SELECT x FROM T WITH (NOLOCK) OPTION (RECOMPILE)", "SELECT [x] FROM [T] WITH (NOLOCK) OPTION (RECOMPILE)")]
        [InlineData("BEGIN TRY SELECT 1 END TRY BEGIN CATCH THROW; END CATCH", "BEGIN TRY SELECT 1 END TRY BEGIN CATCH THROW; END CATCH")]
        [InlineData("SELECT ROW_NUMBER() OVER (PARTITION BY a ORDER BY b ROWS UNBOUNDED PRECEDING) FROM T", "SELECT ROW_NUMBER() OVER (PARTITION BY [a] ORDER BY [b] ROWS UNBOUNDED PRECEDING) FROM [T]")]
        [InlineData("SELECT x.value('(/a)[1]', 'int') FROM T", "SELECT [x].value('(/a)[1]', 'int') FROM [T]")]
        [InlineData(":setvar Db Test\r\nUSE $(Db);", ":setvar Db Test\r\nUSE $(Db);")]
        [InlineData("CREATE TABLE dbo.T (Id int NOT NULL, Name varchar(10))", "CREATE TABLE [dbo].[T] ([Id] int NOT NULL, [Name] varchar(10))")]
        [InlineData("SELECT 1\r\nGO\r\nSELECT 2", "SELECT 1\r\nGO\r\nSELECT 2")]
        public void IdentifiersGetBrackets(string text, string expected) =>
            Assert.Equal(expected, IdentifierRefactorings.AddBrackets(text));

        [Theory]
        [InlineData("SELECT * FROM dbo.T AS t WITH (NOLOCK, INDEX (ix))", "SELECT * FROM [dbo].[T] AS [t] WITH (NOLOCK, INDEX ([ix]))")]
        [InlineData("SELECT * FROM dbo.T t WITH (NOLOCK)", "SELECT * FROM [dbo].[T] [t] WITH (NOLOCK)")]
        [InlineData("SELECT * FROM T WITH (UPDLOCK, ROWLOCK, READPAST)", "SELECT * FROM [T] WITH (UPDLOCK, ROWLOCK, READPAST)")]
        [InlineData("SELECT * FROM T WITH (INDEX = ix, FORCESEEK)", "SELECT * FROM [T] WITH (INDEX = [ix], FORCESEEK)")]
        [InlineData("SELECT * FROM T WITH (FORCESEEK (ix (a, b)))", "SELECT * FROM [T] WITH (FORCESEEK ([ix] ([a], [b])))")]
        [InlineData("SELECT * FROM T (NOLOCK)", "SELECT * FROM [T] (NOLOCK)")]
        [InlineData("SELECT * FROM T t (NOLOCK)", "SELECT * FROM [T] [t] (NOLOCK)")]
        [InlineData("SELECT * FROM T a JOIN U b WITH (NOLOCK) ON a.Id = b.Id", "SELECT * FROM [T] [a] JOIN [U] [b] WITH (NOLOCK) ON [a].[Id] = [b].[Id]")]
        [InlineData("SELECT * FROM T a INNER JOIN U b (NOLOCK) ON a.Id = b.Id", "SELECT * FROM [T] [a] INNER JOIN [U] [b] (NOLOCK) ON [a].[Id] = [b].[Id]")]
        [InlineData("UPDATE t WITH (ROWLOCK) SET a = 1", "UPDATE [t] WITH (ROWLOCK) SET [a] = 1")]
        [InlineData("DELETE FROM T WITH (TABLOCKX) WHERE a = 1", "DELETE FROM [T] WITH (TABLOCKX) WHERE [a] = 1")]
        [InlineData("INSERT INTO T WITH (TABLOCK) (a) VALUES (1)", "INSERT INTO [T] WITH (TABLOCK) ([a]) VALUES (1)")]
        [InlineData("MERGE T WITH (HOLDLOCK) AS t USING S AS s ON t.Id = s.Id WHEN MATCHED THEN DELETE;", "MERGE [T] WITH (HOLDLOCK) AS [t] USING [S] AS [s] ON [t].[Id] = [s].[Id] WHEN MATCHED THEN DELETE;")]
        [InlineData("SELECT * FROM dbo.V WITH (NOEXPAND, READCOMMITTEDLOCK, FORCESCAN)", "SELECT * FROM [dbo].[V] WITH (NOEXPAND, READCOMMITTEDLOCK, FORCESCAN)")]
        [InlineData("INSERT INTO T WITH (KEEPIDENTITY, KEEPDEFAULTS, IGNORE_CONSTRAINTS, IGNORE_TRIGGERS) SELECT a FROM U", "INSERT INTO [T] WITH (KEEPIDENTITY, KEEPDEFAULTS, IGNORE_CONSTRAINTS, IGNORE_TRIGGERS) SELECT [a] FROM [U]")]
        [InlineData("SELECT * FROM T WITH (SPATIAL_WINDOW_MAX_CELLS = 512)", "SELECT * FROM [T] WITH (SPATIAL_WINDOW_MAX_CELLS = 512)")]
        [InlineData("SELECT * FROM T WITH (SNAPSHOT, SERIALIZABLE, REPEATABLEREAD, PAGLOCK, XLOCK, NOWAIT)", "SELECT * FROM [T] WITH (SNAPSHOT, SERIALIZABLE, REPEATABLEREAD, PAGLOCK, XLOCK, NOWAIT)")]
        [InlineData("SELECT a FROM T OPTION (MAXDOP 1, HASH JOIN, FORCE ORDER, OPTIMIZE FOR UNKNOWN)", "SELECT [a] FROM [T] OPTION (MAXDOP 1, HASH JOIN, FORCE ORDER, OPTIMIZE FOR UNKNOWN)")]
        [InlineData("SELECT a FROM T WHERE b = @p OPTION (OPTIMIZE FOR (@p = 1), USE HINT ('DISABLE_PARAMETER_SNIFFING'))", "SELECT [a] FROM [T] WHERE [b] = @p OPTION (OPTIMIZE FOR (@p = 1), USE HINT ('DISABLE_PARAMETER_SNIFFING'))")]
        [InlineData("SELECT a FROM T OPTION (MAXRECURSION 0, KEEPFIXED PLAN, LOOP JOIN, MERGE UNION, FAST 10, EXPAND VIEWS, NO_PERFORMANCE_SPOOL, QUERYTRACEON 4199)", "SELECT [a] FROM [T] OPTION (MAXRECURSION 0, KEEPFIXED PLAN, LOOP JOIN, MERGE UNION, FAST 10, EXPAND VIEWS, NO_PERFORMANCE_SPOOL, QUERYTRACEON 4199)")]
        [InlineData("SELECT a FROM T OPTION (TABLE HINT (T, NOLOCK), ORDER GROUP, CONCAT UNION, ROBUST PLAN, KEEP PLAN)", "SELECT [a] FROM [T] OPTION (TABLE HINT ([T], NOLOCK), ORDER GROUP, CONCAT UNION, ROBUST PLAN, KEEP PLAN)")]
        public void HintsGetNoBrackets(string text, string expected) =>
            Assert.Equal(expected, IdentifierRefactorings.AddBrackets(text));

        [Theory]
        [InlineData("SET TRANSACTION ISOLATION LEVEL READ COMMITTED;", "SET TRANSACTION ISOLATION LEVEL READ COMMITTED;")]
        [InlineData("SET XACT_ABORT ON; SET ANSI_NULLS OFF; SET STATISTICS IO, TIME ON;", "SET XACT_ABORT ON; SET ANSI_NULLS OFF; SET STATISTICS IO, TIME ON;")]
        [InlineData("SET DEADLOCK_PRIORITY LOW; SET LOCK_TIMEOUT 100; SET DATEFORMAT dmy;", "SET DEADLOCK_PRIORITY LOW; SET LOCK_TIMEOUT 100; SET DATEFORMAT dmy;")]
        [InlineData("SET IDENTITY_INSERT dbo.T ON;", "SET IDENTITY_INSERT [dbo].[T] ON;")]
        [InlineData("CREATE NONCLUSTERED INDEX ix ON dbo.T (a ASC, b DESC) INCLUDE (c) WHERE a > 0 WITH (FILLFACTOR = 90, ONLINE = ON, MAXDOP = 4, DATA_COMPRESSION = PAGE)", "CREATE NONCLUSTERED INDEX [ix] ON [dbo].[T] ([a] ASC, [b] DESC) INCLUDE ([c]) WHERE [a] > 0 WITH (FILLFACTOR = 90, ONLINE = ON, MAXDOP = 4, DATA_COMPRESSION = PAGE)")]
        [InlineData("SELECT a FROM T FOR XML PATH('r'), ROOT('x'), TYPE", "SELECT [a] FROM [T] FOR XML PATH('r'), ROOT('x'), TYPE")]
        [InlineData("SELECT a FROM T FOR JSON AUTO, INCLUDE_NULL_VALUES", "SELECT [a] FROM [T] FOR JSON AUTO, INCLUDE_NULL_VALUES")]
        [InlineData("DECLARE c CURSOR LOCAL FAST_FORWARD READ_ONLY FOR SELECT a FROM T", "DECLARE [c] CURSOR LOCAL FAST_FORWARD READ_ONLY FOR SELECT [a] FROM [T]")]
        [InlineData("FETCH NEXT FROM c INTO @a; CLOSE c; DEALLOCATE c;", "FETCH NEXT FROM [c] INTO @a; CLOSE [c]; DEALLOCATE [c];")]
        [InlineData("SELECT TOP (10) WITH TIES a FROM T ORDER BY a", "SELECT TOP (10) WITH TIES [a] FROM [T] ORDER BY [a]")]
        [InlineData("SELECT a FROM T ORDER BY a OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY", "SELECT [a] FROM [T] ORDER BY [a] OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY")]
        [InlineData("BEGIN TRAN; COMMIT TRAN; ROLLBACK TRANSACTION;", "BEGIN TRAN; COMMIT TRAN; ROLLBACK TRANSACTION;")]
        [InlineData("WAITFOR DELAY '00:00:01'; RAISERROR ('x', 16, 1) WITH NOWAIT;", "WAITFOR DELAY '00:00:01'; RAISERROR ('x', 16, 1) WITH NOWAIT;")]
        [InlineData("CREATE PROCEDURE dbo.P @a int = NULL OUTPUT WITH RECOMPILE, EXECUTE AS OWNER AS SELECT 1", "CREATE PROCEDURE [dbo].[P] @a int = NULL OUTPUT WITH RECOMPILE, EXECUTE AS OWNER AS SELECT 1")]
        [InlineData("CREATE OR ALTER VIEW dbo.V WITH SCHEMABINDING AS SELECT a FROM dbo.T", "CREATE OR ALTER VIEW [dbo].[V] WITH SCHEMABINDING AS SELECT [a] FROM [dbo].[T]")]
        [InlineData("SELECT a FROM T WHERE a IS NOT NULL AND b LIKE 'x%' ESCAPE '\\'", "SELECT [a] FROM [T] WHERE [a] IS NOT NULL AND [b] LIKE 'x%' ESCAPE '\\'")]
        [InlineData("SELECT a FROM T a CROSS APPLY OPENJSON(a.j) WITH (Id int '$.id') j", "SELECT [a] FROM [T] [a] CROSS APPLY OPENJSON([a].[j]) WITH ([Id] int '$.id') [j]")]
        [InlineData("TRUNCATE TABLE dbo.T; DROP TABLE IF EXISTS #t;", "TRUNCATE TABLE [dbo].[T]; DROP TABLE IF EXISTS [#t];")]
        [InlineData("SELECT a FROM T GROUP BY ROLLUP (a), CUBE (b)", "SELECT [a] FROM [T] GROUP BY ROLLUP ([a]), CUBE ([b])")]
        [InlineData("SELECT a FROM T FOR SYSTEM_TIME AS OF '2020-01-01'", "SELECT [a] FROM [T] FOR SYSTEM_TIME AS OF '2020-01-01'")]
        [InlineData("SELECT a FROM T TABLESAMPLE (10 PERCENT)", "SELECT [a] FROM [T] TABLESAMPLE (10 PERCENT)")]
        [InlineData("DBCC CHECKIDENT ('dbo.T', RESEED, 0) WITH NO_INFOMSGS;", "DBCC CHECKIDENT ('dbo.T', RESEED, 0) WITH NO_INFOMSGS;")]
        [InlineData("ALTER TABLE dbo.T ADD CONSTRAINT pk PRIMARY KEY CLUSTERED (Id) WITH (ONLINE = ON)", "ALTER TABLE [dbo].[T] ADD CONSTRAINT [pk] PRIMARY KEY CLUSTERED ([Id]) WITH (ONLINE = ON)")]
        [InlineData("ALTER TABLE dbo.T NOCHECK CONSTRAINT ALL; ALTER INDEX ALL ON dbo.T REBUILD;", "ALTER TABLE [dbo].[T] NOCHECK CONSTRAINT ALL; ALTER INDEX ALL ON [dbo].[T] REBUILD;")]
        [InlineData("SELECT a FROM T WHERE CONTAINS(b, 'x') AND a BETWEEN 1 AND 2", "SELECT [a] FROM [T] WHERE CONTAINS([b], 'x') AND [a] BETWEEN 1 AND 2")]
        [InlineData("SELECT STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a) FROM T", "SELECT STRING_AGG([a], ',') WITHIN GROUP (ORDER BY [a]) FROM [T]")]
        [InlineData("SELECT a FROM T PIVOT (SUM(v) FOR k IN ([x], [y])) p", "SELECT [a] FROM [T] PIVOT (SUM([v]) FOR [k] IN ([x], [y])) [p]")]
        [InlineData("SELECT a COLLATE Latin1_General_CI_AS FROM T", "SELECT [a] COLLATE Latin1_General_CI_AS FROM [T]")]
        [InlineData("SELECT CAST(a AS decimal(10, 2)), TRY_CONVERT(datetime2, b, 120) FROM T", "SELECT CAST([a] AS decimal(10, 2)), TRY_CONVERT(datetime2, [b], 120) FROM [T]")]
        [InlineData("SET NOCOUNT ON\r\nSELECT a FROM T", "SET NOCOUNT ON\r\nSELECT [a] FROM [T]")]
        [InlineData("INSERT INTO T (a, b) SELECT a, b FROM U", "INSERT INTO [T] ([a], [b]) SELECT [a], [b] FROM [U]")]
        [InlineData("RAISERROR ('x', 16, 1) WITH LOG\r\nSELECT Log FROM T", "RAISERROR ('x', 16, 1) WITH LOG\r\nSELECT [Log] FROM [T]")]
        [InlineData("UPDATE t SET a = 1 FROM dbo.T t\r\nSET DEADLOCK_PRIORITY LOW\r\nCREATE INDEX ix ON dbo.T (a)", "UPDATE [t] SET [a] = 1 FROM [dbo].[T] [t]\r\nSET DEADLOCK_PRIORITY LOW\r\nCREATE INDEX [ix] ON [dbo].[T] ([a])")]
        [InlineData("UPDATE T SET Low = 1, High += 2", "UPDATE [T] SET [Low] = 1, [High] += 2")]
        [InlineData("IF @x = 1 RAISERROR ('x', 16, 1) WITH NOWAIT, LOG\r\nSELECT a FROM T", "IF @x = 1 RAISERROR ('x', 16, 1) WITH NOWAIT, LOG\r\nSELECT [a] FROM [T]")]
        [InlineData("SET LANGUAGE us_english\r\nSELECT a FROM T", "SET LANGUAGE us_english\r\nSELECT [a] FROM [T]")]
        [InlineData("SELECT a FROM T INNER HASH JOIN U ON T.a = U.a LEFT LOOP JOIN V v ON v.a = U.a", "SELECT [a] FROM [T] INNER HASH JOIN [U] ON [T].[a] = [U].[a] LEFT LOOP JOIN [V] [v] ON [v].[a] = [U].[a]")]
        [InlineData("SELECT a FROM T t JOIN U u ON t.a = u.a", "SELECT [a] FROM [T] [t] JOIN [U] [u] ON [t].[a] = [u].[a]")]
        [InlineData("MERGE T USING S ON T.a = S.a WHEN MATCHED THEN DELETE OUTPUT $action;", "MERGE [T] USING [S] ON [T].[a] = [S].[a] WHEN MATCHED THEN DELETE OUTPUT $action;")]
        [InlineData("UPDATE STATISTICS dbo.T WITH FULLSCAN, NORECOMPUTE", "UPDATE STATISTICS [dbo].[T] WITH FULLSCAN, NORECOMPUTE")]
        [InlineData("CREATE STATISTICS st ON dbo.T (a) WITH SAMPLE 50 PERCENT, NORECOMPUTE", "CREATE STATISTICS [st] ON [dbo].[T] ([a]) WITH SAMPLE 50 PERCENT, NORECOMPUTE")]
        [InlineData("BACKUP DATABASE Db TO DISK = 'x.bak' WITH COMPRESSION, INIT, STATS = 10", "BACKUP DATABASE [Db] TO DISK = 'x.bak' WITH COMPRESSION, INIT, STATS = 10")]
        [InlineData("ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 4\r\nALTER DATABASE CURRENT SET RECOVERY SIMPLE\r\nSELECT a FROM T", "ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 4\r\nALTER DATABASE CURRENT SET RECOVERY SIMPLE\r\nSELECT [a] FROM [T]")]
        [InlineData("SELECT NEXT VALUE FOR dbo.Seq, a AT TIME ZONE 'UTC' FROM T", "SELECT NEXT VALUE FOR [dbo].[Seq], [a] AT TIME ZONE 'UTC' FROM [T]")]
        [InlineData("WITH cte AS (SELECT a FROM T), c2 (b) AS (SELECT b FROM U) SELECT a FROM cte", "WITH [cte] AS (SELECT [a] FROM [T]), [c2] ([b]) AS (SELECT [b] FROM [U]) SELECT [a] FROM [cte]")]
        [InlineData("SELECT a, COUNT(*) FROM T GROUP BY a WITH ROLLUP", "SELECT [a], COUNT(*) FROM [T] GROUP BY [a] WITH ROLLUP")]
        public void OtherKeywordsGetNoBrackets(string text, string expected) =>
            Assert.Equal(expected, IdentifierRefactorings.AddBrackets(text));

        [Fact]
        public void CasingChangesOnlyKeywordsFunctionsAndTypes()
        {
            var upper = new FormatStyle { KeywordCase = CaseStyle.Upper, FunctionCase = CaseStyle.Upper, DataTypeCase = CaseStyle.Lower };
            Assert.Equal(
                "SELECT id,  ISNULL(x, 0) FROM dbo.T -- select\r\nDECLARE @v int = @@ROWCOUNT; SET NOCOUNT ON;",
                IdentifierRefactorings.ApplyCasing("select id,  isnull(x, 0) from dbo.T -- select\r\ndeclare @v INT = @@rowcount; set nocount on;", upper));
        }

        [Fact]
        public void KeepLeavesTheCase()
        {
            var keep = new FormatStyle { KeywordCase = CaseStyle.Keep, FunctionCase = CaseStyle.Keep, DataTypeCase = CaseStyle.Keep };
            Assert.Equal("select Id From T", IdentifierRefactorings.ApplyCasing("select Id From T", keep));
        }

        [Fact]
        public void StringsAndIdentifiersKeepTheirCase()
        {
            var lower = new FormatStyle { KeywordCase = CaseStyle.Lower, FunctionCase = CaseStyle.Lower, DataTypeCase = CaseStyle.Lower };
            Assert.Equal("select Name, 'SELECT' from [FROM] where Id = @Id", IdentifierRefactorings.ApplyCasing("SELECT Name, 'SELECT' FROM [FROM] WHERE Id = @Id", lower));
        }
    }
}
