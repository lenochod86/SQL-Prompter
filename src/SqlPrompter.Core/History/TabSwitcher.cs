using System;
using System.Linq;

namespace SqlPrompter.Core.History
{
    /// <summary>The lines of Go To Tab (#593): what an open query tab is called and what describes it.</summary>
    public static class TabSwitcher
    {
        /// <summary>The name of the tab: its own name, else the file name of its document.</summary>
        public static string Title(SavedTab tab, string document)
        {
            if (!string.IsNullOrWhiteSpace(tab?.Name))
            {
                return tab.Name;
            }

            var file = string.IsNullOrEmpty(document) ? tab?.File : document;
            // Split on both separators: the names come from Windows, the tests also run on Linux.
            return string.IsNullOrEmpty(file) ? "(query)" : file.Substring(file.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }

        /// <summary>server / database · the first line of the text that is not empty, shortened.</summary>
        public static string Description(SavedTab tab)
        {
            var connection = string.IsNullOrEmpty(tab?.Server) ? "(not connected)" : tab.Server + (string.IsNullOrEmpty(tab.Database) ? string.Empty : " / " + tab.Database);
            var first = (tab?.Text ?? string.Empty).Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            if (first == null)
            {
                return connection;
            }

            if (first.Length > 80)
            {
                first = first.Substring(0, 79) + "…";
            }

            return connection + "  ·  " + first;
        }
    }
}
