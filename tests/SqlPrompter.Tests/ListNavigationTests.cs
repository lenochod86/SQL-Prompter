using SqlPrompter.Core.Completion;
using Xunit;

namespace SqlPrompter.Tests
{
    public class ListNavigationTests
    {
        [Theory]
        [InlineData(5, 0, -1, 4)] // Up on the first row
        [InlineData(5, 4, 1, 0)] // Down on the last row
        [InlineData(5, 2, 1, 3)]
        [InlineData(5, 2, -1, 1)]
        [InlineData(1, 0, 1, 0)]
        [InlineData(1, 0, -1, 0)]
        [InlineData(5, -1, 1, 0)] // nothing selected
        [InlineData(5, -1, -1, 4)]
        [InlineData(0, -1, 1, -1)]
        [InlineData(0, 0, -1, -1)]
        public void ArrowsWrapAround(int count, int selected, int step, int expected)
        {
            Assert.Equal(expected, ListNavigation.Step(count, selected, step));
        }

        [Theory]
        [InlineData(30, 25, 12, 29)]
        [InlineData(30, 29, 12, 29)]
        [InlineData(30, 3, -12, 0)]
        [InlineData(30, 0, -12, 0)]
        public void PageKeysDoNotWrap(int count, int selected, int step, int expected)
        {
            Assert.Equal(expected, ListNavigation.Step(count, selected, step));
        }

        [Theory]
        [InlineData(0, 1, -1, 3)] // Up below the first heading goes to the last row
        [InlineData(0, 3, 1, 1)] // Down on the last row skips the first heading
        [InlineData(2, 1, 1, 3)] // a heading in the middle
        [InlineData(3, 0, -1, 2)] // a heading at the end
        [InlineData(3, 2, 1, 0)]
        [InlineData(0, -1, 1, 1)]
        public void HeadingsAreSkipped(int heading, int selected, int step, int expected)
        {
            Assert.Equal(expected, ListNavigation.Step(4, selected, step, i => i == heading));
        }

        [Fact]
        public void OnlyHeadingsSelectNothing()
        {
            Assert.Equal(-1, ListNavigation.Step(2, -1, 1, i => true));
            Assert.Equal(-1, ListNavigation.Step(3, 1, -12, i => i < 2));
        }
    }
}
