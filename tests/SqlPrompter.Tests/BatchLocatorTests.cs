using SqlPrompter.Core.Analysis;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>The batch that Run Batch At Caret runs (#584). The caret is marked with |.</summary>
    public sealed class BatchLocatorTests
    {
        [Theory]
        [InlineData("SELECT 1\r\nGO\r\nSELECT |2\r\nSELECT 3\r\nGO\r\nSELECT 4", "SELECT 2\r\nSELECT 3")]
        [InlineData("SELECT 1\r\nGO\r\nSELECT 2\r\nGO\r\nSELECT |4", "SELECT 4")]
        [InlineData("SELECT |1\r\nGO\r\nSELECT 2", "SELECT 1")]
        [InlineData("SELECT 1\r\nG|O\r\nSELECT 2", "SELECT 1")]
        [InlineData("SELECT 1\r\nGO|\r\nSELECT 2", "SELECT 1")]
        [InlineData("SELECT 1\r\nGO 5\r\nSELECT |2", "SELECT 2")]
        [InlineData("SELECT 1\r\nGO -- done\r\nSELECT |2", "SELECT 2")]
        [InlineData("SELECT 'a\r\nGO\r\n|b'\r\nGO\r\nSELECT 2", "SELECT 'a\r\nGO\r\nb'")]
        [InlineData("/*\r\nGO\r\n*/ SELECT |1\r\nGO", "/*\r\nGO\r\n*/ SELECT 1")]
        [InlineData("SELECT go|_on FROM T", "SELECT go_on FROM T")]
        public void TheBatchAtTheCaretIsFound(string marked, string expected)
        {
            var caret = marked.IndexOf('|');
            var text = marked.Remove(caret, 1);
            var range = BatchLocator.FindToRun(text, caret);
            Assert.Equal(expected, text.Substring(range.Start, range.Length));
        }

        [Theory]
        [InlineData("SELECT 1\r\nGO\r\n|\r\nGO\r\nSELECT 2")]
        [InlineData("|")]
        public void AnEmptyBatchHasNothingToRun(string marked)
        {
            var caret = marked.IndexOf('|');
            Assert.Null(BatchLocator.FindToRun(marked.Remove(caret, 1), caret));
        }
    }
}
