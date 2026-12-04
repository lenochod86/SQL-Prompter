using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlPrompter.Core.History
{
    /// <summary>
    /// One run of the command <i>Reconnect Tabs</i> (#561): which connection a disconnected query tab gets, which tabs are not tried again (a server
    /// that could not be reached, a login whose Connect dialog was cancelled) and what the status bar says at the end. The SSMS layer goes through
    /// the tabs, asks this class and connects the windows.
    /// </summary>
    public sealed class TabReconnectRun
    {
        private readonly HashSet<string> givenUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public int AlreadyConnected { get; private set; }

        public int Reconnected { get; private set; }

        public int NotReconnected { get; private set; }

        public int WithoutConnection { get; private set; }

        /// <summary>
        /// The connection to use for a tab: the first candidate that has a server, in the order given (the connection the tab was last seen with in this
        /// run, the one its window still holds, the one it was restored for). Null when none has one.
        /// </summary>
        public static SavedTab ConnectionFor(params SavedTab[] candidates) =>
            candidates?.FirstOrDefault(candidate => candidate != null && candidate.IsConnected);

        /// <summary>Server and login, the unit that is tried once per run.</summary>
        public static string KeyOf(SavedTab tab) => ((tab?.Server ?? string.Empty) + "|" + (tab?.Login ?? string.Empty)).ToUpperInvariant();

        /// <summary>
        /// Decides what to do with one tab: <see cref="TabReconnectStep.Skip"/> for a connected tab or one without a connection (both counted),
        /// <see cref="TabReconnectStep.GivenUp"/> when an earlier tab of the same server and login failed in this run (counted as not reconnected),
        /// otherwise <see cref="TabReconnectStep.Connect"/>.
        /// </summary>
        public TabReconnectStep Decide(bool connected, SavedTab connection)
        {
            if (connected)
            {
                AlreadyConnected++;
                return TabReconnectStep.Skip;
            }

            if (connection == null || !connection.IsConnected)
            {
                WithoutConnection++;
                return TabReconnectStep.Skip;
            }

            if (givenUp.Contains(KeyOf(connection)))
            {
                NotReconnected++;
                return TabReconnectStep.GivenUp;
            }

            return TabReconnectStep.Connect;
        }

        /// <summary>The result of a <see cref="TabReconnectStep.Connect"/>: a failure gives up the server and login for the rest of the run.</summary>
        public void Done(SavedTab connection, bool connected)
        {
            if (connected)
            {
                Reconnected++;
                return;
            }

            NotReconnected++;
            givenUp.Add(KeyOf(connection));
        }

        /// <summary>The text for the status bar.</summary>
        public string Summary()
        {
            if (Reconnected == 0 && NotReconnected == 0 && WithoutConnection == 0)
            {
                return AlreadyConnected == 0 ? "SQL Prompter: there is no query tab to reconnect." : "SQL Prompter: all query tabs are connected.";
            }

            var parts = new List<string> { "reconnected " + Tabs(Reconnected) };
            if (NotReconnected > 0)
            {
                parts.Add(NotReconnected + " could not be reconnected");
            }

            if (WithoutConnection > 0)
            {
                parts.Add(WithoutConnection + (WithoutConnection == 1 ? " has" : " have") + " no saved connection");
            }

            return "SQL Prompter: " + string.Join("; ", parts) + ".";
        }

        private static string Tabs(int count) => count + (count == 1 ? " tab" : " tabs");
    }

    public enum TabReconnectStep
    {
        /// <summary>Nothing to do: the tab is connected or has no saved connection.</summary>
        Skip,

        /// <summary>The tab is not tried: its server and login failed earlier in this run.</summary>
        GivenUp,

        /// <summary>Connect the tab with its saved connection.</summary>
        Connect,
    }
}
