using SqlPrompter.Core.Editing;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>Inline EXEC (#580): the caret is marked with <c>|</c>.</summary>
    public sealed class ExecInlinerTests
    {
        private const string GetOrders =
            "CREATE PROCEDURE dbo.GetOrders\r\n    @CustomerId int,\r\n    @Status varchar(10) = 'open'\r\nAS\r\nBEGIN\r\n    SET NOCOUNT ON;\r\n    SELECT * FROM dbo.Orders WHERE CustomerId = @CustomerId AND Status = @Status;\r\nEND\r\n";

        private static string Inline(string marked, string definition)
        {
            var caret = marked.IndexOf('|');
            var text = marked.Remove(caret, 1);
            var call = ExecInliner.Find(text, caret, out var reason);
            Assert.True(call != null, reason);
            var replacement = ExecInliner.Inline(text, call, definition, out reason);
            Assert.True(replacement != null, reason);
            return text.Substring(0, call.Start) + replacement + text.Substring(call.End);
        }

        private static string Refused(string marked, string definition)
        {
            var caret = marked.IndexOf('|');
            var text = marked.Remove(caret, 1);
            var call = ExecInliner.Find(text, caret, out var reason);
            if (call == null)
            {
                return reason;
            }

            Assert.Null(ExecInliner.Inline(text, call, definition, out reason));
            return reason;
        }

        [Fact]
        public void TheParametersBecomeVariablesAndTheBodyReplacesTheCall()
        {
            Assert.Equal(
                "-- Inlined: EXEC dbo.GetOrders @CustomerId = 5\r\n" +
                "DECLARE @CustomerId int = 5;\r\n" +
                "DECLARE @Status varchar(10) = 'open';\r\n" +
                "SET NOCOUNT ON;\r\n" +
                "SELECT * FROM dbo.Orders WHERE CustomerId = @CustomerId AND Status = @Status;\r\n" +
                "-- End of inlined dbo.GetOrders\r\nSELECT 1;",
                Inline("EXEC dbo.Get|Orders @CustomerId = 5;\r\nSELECT 1;", GetOrders));
        }

        [Fact]
        public void PositionalArgumentsAndDefaultAreBound()
        {
            var result = Inline("EXECUTE dbo.GetOrders 7, DEFAULT|", GetOrders);
            Assert.Contains("DECLARE @CustomerId int = 7;", result);
            Assert.Contains("DECLARE @Status varchar(10) = 'open';", result);
        }

        [Fact]
        public void TheIndentOfTheExecIsKept()
        {
            var result = Inline("IF 1 = 1\r\nBEGIN\r\n    EXEC dbo.GetOrders| 1, 'x';\r\nEND", GetOrders);
            Assert.Contains("\r\n    DECLARE @Status varchar(10) = 'x';\r\n    SET NOCOUNT ON;", result);
            Assert.EndsWith("    -- End of inlined dbo.GetOrders\r\nEND", result);
        }

        [Fact]
        public void AnOutputArgumentTakesThePlaceOfTheParameter()
        {
            const string definition = "CREATE PROC dbo.CountOrders @CustomerId int, @Count int OUTPUT AS\r\nSELECT @Count = COUNT(*) FROM dbo.Orders WHERE CustomerId = @CustomerId;";
            var result = Inline("DECLARE @n int;\r\nEXEC dbo.CountOrders| 3, @n OUTPUT;\r\nSELECT @n;", definition);
            Assert.Contains("SELECT @n = COUNT(*) FROM dbo.Orders WHERE CustomerId = @CustomerId;", result);
            Assert.DoesNotContain("DECLARE @Count", result);
        }

        [Fact]
        public void AVariableTheBatchUsesAlreadyGetsANewName()
        {
            var result = Inline("DECLARE @CustomerId int = 9;\r\nEXEC dbo.GetOrders @CustomerId = @CustomerId|;", GetOrders);
            Assert.Contains("DECLARE @CustomerId2 int = @CustomerId;", result);
            Assert.Contains("WHERE CustomerId = @CustomerId2 AND", result);
        }

        [Fact]
        public void AReturnInTheMiddleBecomesAGotoAndTheReturnValueIsAssigned()
        {
            const string definition = "CREATE PROCEDURE dbo.Check @Id int AS\r\nIF @Id IS NULL\r\n    RETURN 1;\r\nSELECT @Id;\r\nRETURN 0;";
            var result = Inline("DECLARE @rc int;\r\nEXEC @rc = dbo.Check| 5;", definition);
            Assert.Contains("SET @rc = 0;", result);
            Assert.Contains("IF @Id IS NULL\r\n    BEGIN SET @rc = 1; GOTO InlineEnd_Check; END;", result);
            Assert.Contains("SELECT @Id;\r\nSET @rc = 0;\r\nInlineEnd_Check:\r\n", result);
        }

        [Fact]
        public void AReturnWithoutAValueBecomesAGoto()
        {
            const string definition = "CREATE PROCEDURE dbo.P AS\r\nBEGIN\r\n    IF 1 = 0 RETURN\r\n    SELECT 1;\r\n    RETURN;\r\nEND";
            var result = Inline("EXEC dbo.P|", definition);
            Assert.Contains("IF 1 = 0 GOTO InlineEnd_P\r\nSELECT 1;\r\nInlineEnd_P:", result);
        }

        [Fact]
        public void AMissingParameterWithoutDefaultIsRefused()
        {
            Assert.Contains("@CustomerId", Refused("EXEC dbo.GetOrders|", GetOrders));
        }

        [Fact]
        public void AnUnknownParameterIsRefused()
        {
            Assert.Contains("@Nope", Refused("EXEC dbo.GetOrders| @Nope = 1", GetOrders));
        }

        [Fact]
        public void AnEncryptedProcedureIsRefused()
        {
            Assert.Contains("no readable definition", Refused("EXEC dbo.GetOrders| 1", null));
        }

        [Fact]
        public void ALinkedServerCallIsRefused()
        {
            Assert.Contains("linked server", Refused("EXEC Srv.Db.dbo.GetOrders| 1", GetOrders));
        }

        [Fact]
        public void DynamicSqlIsRefused()
        {
            Assert.Contains("Dynamic SQL", Refused("EXEC (@s|ql)", GetOrders));
        }

        [Fact]
        public void TheNameOfTheCallIsRead()
        {
            var call = ExecInliner.Find("EXEC [Shop]..[Get Orders] 1", 6, out _);
            Assert.Equal("Shop", call.Database);
            Assert.Null(call.Schema);
            Assert.Equal("Get Orders", call.Name);
        }

        [Fact]
        public void AScalarFunctionCallBecomesItsExpression()
        {
            const string definition = "CREATE FUNCTION dbo.AddTax (@Amount decimal(10,2), @Rate decimal(5,2) = 0.21)\r\nRETURNS decimal(10,2)\r\nAS\r\nBEGIN\r\n    RETURN @Amount * (1 + @Rate);\r\nEND";
            Assert.Equal(
                "SELECT (o.Total * (1 + 0.21)) AS Gross FROM dbo.Orders AS o",
                Inline("SELECT dbo.Add|Tax(o.Total, DEFAULT) AS Gross FROM dbo.Orders AS o", definition));
            Assert.Equal("SELECT ((1 + 2) * (1 + 0.1))", Inline("SELECT dbo.AddTax|(1 + 2, 0.1)", definition));
        }

        [Fact]
        public void AFunctionWithMoreStatementsIsRefused()
        {
            const string definition = "CREATE FUNCTION dbo.F (@a int) RETURNS int AS BEGIN DECLARE @b int = @a; RETURN @b; END";
            Assert.Contains("one RETURN", Refused("SELECT dbo.F|(1)", definition));
        }

        [Fact]
        public void ATableValuedFunctionIsRefused()
        {
            Assert.Contains("scalar", Refused("SELECT * FROM dbo.Tv|f(1)", "CREATE FUNCTION dbo.Tvf (@a int) RETURNS TABLE AS RETURN SELECT @a AS a"));
        }

        [Fact]
        public void TheCaretOutsideACallIsRefused()
        {
            Assert.Contains("EXEC", Refused("SELECT| 1", GetOrders));
        }
    }
}
