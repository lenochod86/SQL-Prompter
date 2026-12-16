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
