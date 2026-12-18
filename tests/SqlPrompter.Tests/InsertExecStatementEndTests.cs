using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Lexing;
using SqlPrompter.Core.Model;
using SqlPrompter.Core.Settings;
using SqlPrompter.Metadata;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>INSERT ... EXEC and INSERT ... VALUES end before the next statement also without a semicolon (#604).</summary>
    public class InsertExecStatementEndTests
    {
        private static readonly string[] NextStatements =
        {
            "SELECT @IdA = IdA FROM @Copy", "SET @IdA = 1", "IF @IdA = 1 PRINT 'x'", "INSERT INTO @Copy (IdA) VALUES (1)", "UPDATE dbo.T SET a = 1",
            "DELETE FROM dbo.T", "EXEC dbo.Ping", "DECLARE @x int", "RETURN", "PRINT 'x'",
        };

        public static TheoryData<string, string> Pairs()
        {
            var data = new TheoryData<string, string>();
            foreach (var first in new[] { "INSERT INTO @Copy (IdA, IdB)\nEXEC sales.AddOrder @IdCustomer = @Id", "EXEC sales.AddOrder @IdCustomer = @Id",
                                          "INSERT INTO @Copy (IdA, IdB) VALUES (1, 2), (3, 4)" })
            {
                foreach (var next in NextStatements)
                {
                    data.Add(first, next);
                }
            }

            return data;
        }

        private static string[] Statements(string sql)
        {
            var tokens = Lexer.Tokenize(sql).Where(t => t.Kind != TokenKind.Comment).ToList();
            var bounds = StatementSplitter.Split(tokens);
            return bounds.Select((b, k) =>
            {
                var end = k + 1 < bounds.Count ? tokens[bounds[k + 1] - 1].End : tokens[tokens.Count - 1].End;
                return sql.Substring(tokens[b].Start, end - tokens[b].Start);
            }).ToArray();
        }

        [Theory]
        [MemberData(nameof(Pairs))]
        public void TheNextStatementStartsAfterTheSource(string first, string next)
        {
            var statements = Statements(first + "\n\n" + next);

            Assert.Equal(first, statements[0]);
            Assert.StartsWith(next.Split(' ')[0] + " ", statements[1] + " ", System.StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("INSERT INTO @Copy (IdA, IdB)\nSELECT a, b FROM dbo.T")]
        [InlineData("INSERT INTO @Copy (IdA, IdB)\nEXEC sales.AddOrder @IdCustomer = 1")]
        [InlineData("INSERT @Copy EXEC ('SELECT 1, 2')")]
        [InlineData("INSERT INTO @Copy (IdA, IdB) VALUES (1, 2), (3, 4)")]
        [InlineData("INSERT INTO @Copy (IdA, IdB)\nSELECT a, b FROM dbo.T UNION ALL SELECT c, d FROM dbo.U")]
        [InlineData("INSERT INTO @Copy DEFAULT VALUES")]
        public void AnInsertWithItsSourceIsOneStatement(string sql) =>
            Assert.Equal(new[] { sql }, Statements(sql));

        [Fact]
        public void TheSelectAfterInsertExecIsNotReadAsArguments()
        {
            const string sql = "DECLARE @Copy TABLE (IdA INT, IdB INT)\nDECLARE @Id int, @IdA int, @IdB int\nINSERT INTO @Copy (IdA, IdB)\nEXEC sales.AddOrder @IdCustomer = @Id\n\n" +
                               "SELECT @IdA = IdA\n     , @IdB = IdB\nFROM @Copy";
            var shop = new DatabaseSnapshot("Shop", "dbo", new[] { "dbo", "sales" }, new DbObject[0], "v1", procedures: new[]
            {
                new DbProcedure(1, "sales", "AddOrder", new[] { new DbParameter("@IdCustomer", "int", false, false) }),
            });
            var settings = new AnalysisSettings();
            var codes = new[] { "EI001", "EI004", "EI005", "EI009" };
            foreach (var rule in AnalysisRules.All)
            {
                settings.SetOn(rule, codes.Contains(rule.Code));
            }

            Assert.DoesNotContain(CodeAnalyzer.Analyze(sql, settings, shop), i => codes.Contains(i.Code));
            Assert.Single(CodeAnalyzer.Analyze(sql.Replace("@IdCustomer = @Id", "@IdCustomr = @Id"), settings, shop), i => i.Code == "EI004");
        }
    }
}
