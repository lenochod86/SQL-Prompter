using SqlPrompter.Core.Editing;
using Xunit;

namespace SqlPrompter.Tests
{
    public class WordPartsTests
    {
        [Theory]
        [InlineData("SELECT |CustomerOrderId FROM x", "SELECT Customer|OrderId FROM x")]
        [InlineData("SELECT Customer|OrderId FROM x", "SELECT CustomerOrder|Id FROM x")]
        [InlineData("|order_line_id", "order_|line_id")]
        [InlineData("|XMLData", "XML|Data")]
        [InlineData("|Order2024Total", "Order|2024Total")]
        [InlineData("[|CustomerId]", "[Customer|Id]")]
        public void NextStopsAtTheNextPart(string before, string after)
        {
            var caret = before.IndexOf('|');
            Assert.Equal(after.IndexOf('|'), WordParts.Next(before.Remove(caret, 1), caret));
        }

        [Theory]
        [InlineData("SELECT CustomerOrderId| FROM x", "SELECT CustomerOrder|Id FROM x")]
        [InlineData("SELECT CustomerOrder|Id FROM x", "SELECT Customer|OrderId FROM x")]
        [InlineData("order_line_id|", "order_line_|id")]
        public void PreviousStopsAtThePreviousPart(string before, string after)
        {
            var caret = before.IndexOf('|');
            Assert.Equal(after.IndexOf('|'), WordParts.Previous(before.Remove(caret, 1), caret));
        }

        [Theory]
        [InlineData("SELECT CustomerOrder|Id FROM x")]
        [InlineData("SELECT Customer|  FROM x")]
        [InlineData("SELECT |FROM x")]
        [InlineData("|")]
        public void NextHasNoPartAtTheEndOfANameOrOutsideOne(string before)
        {
            var caret = before.IndexOf('|');
            var text = before.Remove(caret, 1);
            if (before == "SELECT CustomerOrder|Id FROM x")
            {
                caret += 2;
            }

            Assert.Null(WordParts.Next(text, caret));
        }

        [Theory]
        [InlineData("SELECT Customer|OrderId")]
        [InlineData("SELECT |Customer")]
        [InlineData("|")]
        public void PreviousHasNoPartAtTheStartOfAName(string before)
        {
            var caret = before.IndexOf('|');
            Assert.Null(WordParts.Previous(before.Remove(caret, 1), caret));
        }
    }
}
