using SqlPrompter.Core.Navigation;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>Find Invalid Objects (#582): what is reported.</summary>
    public sealed class InvalidObjectsTests
    {
        [Theory]
        [InlineData(207, "Invalid column name 'Old'.", "column Old")]
        [InlineData(208, "Invalid object name 'dbo.Gone'.", "dbo.Gone")]
        [InlineData(2020, "The dependencies reported for entity ... might not include references to all columns.", null)]
        [InlineData(4104, "The multi-part identifier \"x.y\" could not be bound.", "The multi-part identifier \"x.y\" could not be bound.")]
        public void AnErrorOfTheModuleSaysWhatIsMissing(int number, string message, string expected) =>
            Assert.Equal(expected, InvalidObjects.ProblemOfError(number, message));

        [Theory]
        [InlineData("CREATE PROC p AS WITH c AS (SELECT 1 AS x) SELECT x FROM c", "c")]
        [InlineData("CREATE PROC p AS WITH a AS (SELECT 1 AS x), c (y) AS (SELECT 2) SELECT * FROM c", "c")]
        [InlineData("CREATE PROC p AS UPDATE t SET Name = 1 FROM dbo.T AS t", "t")]
        [InlineData("CREATE PROC p AS UPDATE t SET Name = 1 FROM dbo.T t WHERE t.Id = 1", "t")]
        [InlineData("CREATE PROC p AS DELETE x FROM dbo.A a JOIN (SELECT 1 AS Id) x ON x.Id = a.Id", "x")]
        [InlineData("CREATE PROC p AS SELECT * FROM #tmp", "#tmp")]
        public void NamesOfTheModuleItselfAreNotReported(string definition, string name) =>
            Assert.True(InvalidObjects.IsLocalName(definition, name));

        [Theory]
        [InlineData("CREATE PROC p AS SELECT * FROM dbo.Orders o JOIN Gone g ON g.Id = o.Id", "Gone")]
        [InlineData("CREATE PROC p AS SELECT * FROM Gone", "Gone")]
        [InlineData("CREATE PROC p AS EXEC Gone", "Gone")]
        [InlineData("CREATE PROC p AS SELECT x FROM dbo.T AS Gone2 -- Gone", "Gone")]
        public void AMissingObjectIsReported(string definition, string name) =>
            Assert.False(InvalidObjects.IsLocalName(definition, name));

        [Fact]
        public void TheListIsCopiedAsText()
        {
            var item = new InvalidObject("dbo", "P", "P");
            item.Problems.Add("dbo.Gone");
            item.Problems.Add("column Old");
            Assert.Equal("dbo.P\tprocedure\tdbo.Gone, column Old\r\n", InvalidObjects.ToText(new[] { item }));
        }

        [Fact]
        public void TheReferenceHasTheKnownParts() =>
            Assert.Equal("Other.dbo.T", InvalidObjects.ReferenceText("Other", "dbo", "T"));
    }
}
