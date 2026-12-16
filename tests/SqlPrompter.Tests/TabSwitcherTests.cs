using SqlPrompter.Core.Editing;
using SqlPrompter.Core.History;
using Xunit;

namespace SqlPrompter.Tests
{
    public class TabSwitcherTests
    {
        [Fact]
        public void TheTitleIsTheOwnNameOrTheFileName()
        {
            Assert.Equal("Orders report", TabSwitcher.Title(new SavedTab { Name = "Orders report" }, @"C:\x\SQLQuery3.sql"));
            Assert.Equal("SQLQuery3.sql", TabSwitcher.Title(new SavedTab(), @"C:\x\SQLQuery3.sql"));
        }

        [Fact]
        public void TheDescriptionHasTheConnectionAndTheFirstLine()
        {
            var tab = new SavedTab { Server = "srv", Database = "Shop", Text = "\r\n  \r\n  SELECT * FROM dbo.Orders\r\nWHERE 1 = 1" };
            Assert.Equal("srv / Shop  ·  SELECT * FROM dbo.Orders", TabSwitcher.Description(tab));
            Assert.Equal("(not connected)", TabSwitcher.Description(new SavedTab { Text = "" }));
        }

        [Fact]
        public void TypingThePartOfTheDatabaseFindsTheTab()
        {
            var tab = new SavedTab { Server = "srv", Database = "SalesArchive", Text = "SELECT 1" };
            Assert.True(QuickActionCatalog.Matches(TabSwitcher.Title(tab, "SQLQuery1.sql"), TabSwitcher.Description(tab), "archive"));
            Assert.False(QuickActionCatalog.Matches(TabSwitcher.Title(tab, "SQLQuery1.sql"), TabSwitcher.Description(tab), "inventory"));
        }
    }
}
