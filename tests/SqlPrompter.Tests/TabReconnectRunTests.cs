using SqlPrompter.Core.History;
using Xunit;

namespace SqlPrompter.Tests
{
    public class TabReconnectRunTests
    {
        private static SavedTab Tab(string server, string login = null) => new SavedTab { Server = server, Database = "Shop", Login = login };

        [Fact]
        public void ConnectionForTakesTheFirstCandidateWithAServer()
        {
            var seen = Tab("srv1");
            var restored = Tab("srv2", "app");

            Assert.Same(seen, TabReconnectRun.ConnectionFor(seen, null, restored));
            Assert.Same(restored, TabReconnectRun.ConnectionFor(null, new SavedTab(), restored));
            Assert.Null(TabReconnectRun.ConnectionFor(null, new SavedTab { Server = string.Empty }, null));
            Assert.Null(TabReconnectRun.ConnectionFor());
        }

        [Fact]
        public void ConnectedTabsAndTabsWithoutConnectionAreSkipped()
        {
            var run = new TabReconnectRun();

            Assert.Equal(TabReconnectStep.Skip, run.Decide(true, Tab("srv")));
            Assert.Equal(TabReconnectStep.Skip, run.Decide(false, null));
            Assert.Equal(TabReconnectStep.Skip, run.Decide(false, new SavedTab()));
            Assert.Equal(1, run.AlreadyConnected);
            Assert.Equal(2, run.WithoutConnection);
        }

        [Fact]
        public void AFailedServerAndLoginIsNotTriedAgain()
        {
            var run = new TabReconnectRun();
            var first = Tab("srv", "app");

            Assert.Equal(TabReconnectStep.Connect, run.Decide(false, first));
            run.Done(first, false);

            // The same server and login (any case) is given up; another login or server is still tried.
            Assert.Equal(TabReconnectStep.GivenUp, run.Decide(false, Tab("SRV", "APP")));
            Assert.Equal(TabReconnectStep.Connect, run.Decide(false, Tab("srv", "other")));
            Assert.Equal(TabReconnectStep.Connect, run.Decide(false, Tab("srv")));
            Assert.Equal(2, run.NotReconnected);
        }

        [Fact]
        public void ASuccessIsCountedAndTheLoginStaysAvailable()
        {
            var run = new TabReconnectRun();
            var tab = Tab("srv");

            Assert.Equal(TabReconnectStep.Connect, run.Decide(false, tab));
            run.Done(tab, true);

            Assert.Equal(TabReconnectStep.Connect, run.Decide(false, Tab("srv")));
            Assert.Equal(1, run.Reconnected);
        }

        [Fact]
        public void SummarySaysWhatHappened()
        {
            var run = new TabReconnectRun();
            Assert.Equal("SQL Prompter: there is no query tab to reconnect.", run.Summary());

            run.Decide(true, Tab("srv"));
            Assert.Equal("SQL Prompter: all query tabs are connected.", run.Summary());

            var a = Tab("a");
            run.Decide(false, a);
            run.Done(a, true);
            Assert.Equal("SQL Prompter: reconnected 1 tab.", run.Summary());

            var b = Tab("b");
            run.Decide(false, b);
            run.Done(b, false);
            run.Decide(false, Tab("b"));
            run.Decide(false, null);
            Assert.Equal("SQL Prompter: reconnected 1 tab; 2 could not be reconnected; 1 has no saved connection.", run.Summary());

            run.Decide(false, null);
            Assert.Equal("SQL Prompter: reconnected 1 tab; 2 could not be reconnected; 2 have no saved connection.", run.Summary());
        }
    }
}
