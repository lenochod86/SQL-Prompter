using System;
using System.Collections.Generic;
using SqlPrompter.Core.Settings;

namespace SqlPrompter.Core.Editing
{
    /// <summary>A command of SSMS offered in the quick actions popup (#592); the editor layer runs it by its canonical name.</summary>
    public sealed class PaletteCommand
    {
        public PaletteCommand(string name, string commandName, string description)
        {
            Name = name;
            CommandName = commandName;
            Description = description;
        }

        public string Name { get; }

        /// <summary>The canonical name of the command in SSMS, e.g. <c>Query.Execute</c>.</summary>
        public string CommandName { get; }

        public string Description { get; }
    }

    /// <summary>An on/off option of the settings that the quick actions popup switches directly (#592).</summary>
    public sealed class SettingSwitch
    {
        private readonly Func<PrompterSettings, bool> get;
        private readonly Action<PrompterSettings, bool> set;

        public SettingSwitch(string name, string page, string description, Func<PrompterSettings, bool> get, Action<PrompterSettings, bool> set)
        {
            Name = name;
            Page = page;
            Description = description;
            this.get = get;
            this.set = set;
        }

        /// <summary>The text of the option on its settings page.</summary>
        public string Name { get; }

        /// <summary>The title of the settings page the option is on.</summary>
        public string Page { get; }

        public string Description { get; }

        public bool IsOn(PrompterSettings settings) => get(settings);

        /// <summary>A copy of <paramref name="settings"/> with the option switched over.</summary>
        public PrompterSettings Toggled(PrompterSettings settings)
        {
            var copy = settings.Clone();
            set(copy, !get(copy));
            return copy;
        }

        /// <summary>The line of the popup, e.g. <c>Setting: Enable suggestions (on)</c>.</summary>
        public string Label(PrompterSettings settings) => "Setting: " + Name + (IsOn(settings) ? " (on)" : " (off)");
    }

    /// <summary>The SSMS commands, settings switches and settings pages of the quick actions popup, besides its own actions and snippets.</summary>
    public static class CommandPalette
    {
        /// <summary>Common commands of SSMS. The editor layer leaves out the ones the running SSMS does not have.</summary>
        public static IReadOnlyList<PaletteCommand> SsmsCommands { get; } = new[]
        {
            new PaletteCommand("New Query", "File.NewQuery", "SSMS: opens a new query window with the connection of the current one."),
            new PaletteCommand("Execute", "Query.Execute", "SSMS: runs the script, or the selection."),
            new PaletteCommand("Cancel Executing Query", "Query.CancelExecutingQuery", "SSMS: stops the query that runs."),
            new PaletteCommand("Parse", "Query.Parse", "SSMS: checks the syntax of the script without running it."),
            new PaletteCommand("Display Estimated Execution Plan", "Query.DisplayEstimatedExecutionPlan", "SSMS: shows the plan of the script without running it."),
            new PaletteCommand("Include Actual Execution Plan", "Query.IncludeActualExecutionPlan", "SSMS: switches the actual execution plan of the next runs on or off."),
            new PaletteCommand("Include Client Statistics", "Query.IncludeClientStatistics", "SSMS: switches the client statistics of the next runs on or off."),
            new PaletteCommand("Results To Text", "Query.ResultstoText", "SSMS: shows the results of the next runs as text."),
            new PaletteCommand("Results To Grid", "Query.ResultstoGrid", "SSMS: shows the results of the next runs in a grid."),
            new PaletteCommand("Results To File", "Query.ResultstoFile", "SSMS: writes the results of the next runs to a file."),
            new PaletteCommand("Change Connection", "Query.ChangeConnection", "SSMS: connects the query window to another server."),
            new PaletteCommand("Query Options", "Query.QueryOptions", "SSMS: the options of the query window (SET options, results)."),
            new PaletteCommand("Comment Selection", "Edit.CommentSelection", "SSMS: puts -- before the selected lines."),
            new PaletteCommand("Uncomment Selection", "Edit.UncommentSelection", "SSMS: removes -- from the selected lines."),
            new PaletteCommand("Object Explorer", "View.ObjectExplorer", "SSMS: shows Object Explorer."),
            new PaletteCommand("Registered Servers", "View.RegisteredServers", "SSMS: shows Registered Servers."),
            new PaletteCommand("Template Explorer", "View.TemplateExplorer", "SSMS: shows the templates of SSMS."),
            new PaletteCommand("Properties Window", "View.PropertiesWindow", "SSMS: shows the properties of the selected item."),
        };

        /// <summary>The on/off options that the popup switches without opening the settings window.</summary>
        public static IReadOnlyList<SettingSwitch> Switches { get; } = new[]
        {
            new SettingSwitch("Enable suggestions", "Completion", "When off, the built-in SSMS list is shown.", s => s.Behavior.SuggestionsEnabled, (s, v) => s.Behavior.SuggestionsEnabled = v),
            new SettingSwitch("Match initials and loose characters", "Completion", "BKT finds BurzaKlientTyp.", s => s.Behavior.LooseMatching, (s, v) => s.Behavior.LooseMatching = v),
            new SettingSwitch("Rank by usage", "Completion", "Items you choose more often come first.", s => s.Behavior.RankByUsage, (s, v) => s.Behavior.RankByUsage = v),
            new SettingSwitch("Show a tooltip over names", "Completion", "Resting the mouse on a name says what it is.", s => s.Behavior.ShowHover, (s, v) => s.Behavior.ShowHover = v),
            new SettingSwitch("Show descriptions from the database", "Completion", "MS_Description of the selected object in the list.", s => s.Behavior.ShowDbDescriptions, (s, v) => s.Behavior.ShowDbDescriptions = v),
            new SettingSwitch("Also refresh the SSMS IntelliSense cache", "Completion", "Refresh Metadata also runs Refresh Local Cache of SSMS.", s => s.Behavior.RefreshSsmsIntelliSense, (s, v) => s.Behavior.RefreshSsmsIntelliSense = v),
            new SettingSwitch("Load linked servers", "Connections", "Linked servers in four-part names.", s => s.Metadata.LoadLinkedServers, (s, v) => s.Metadata.LoadLinkedServers = v),
            new SettingSwitch("Add aliases to tables", "Aliases and qualification", "An alias with a table chosen after FROM or JOIN.", s => s.Aliases.AddAliases, (s, v) => s.Aliases.AddAliases = v),
            new SettingSwitch("Qualify objects with schema", "Aliases and qualification", "Tables and views as schema.name.", s => s.Aliases.QualifyObjectNames, (s, v) => s.Aliases.QualifyObjectNames = v),
            new SettingSwitch("Mark problems in the editor", "Code analysis", "The wavy lines of the code analysis.", s => s.Analysis.Enabled, (s, v) => s.Analysis.Enabled = v),
            new SettingSwitch("Color query windows", "Coloring", "The tab, frame and status bar by server and database.", s => s.Coloring.Enabled, (s, v) => s.Coloring.Enabled = v),
            new SettingSwitch("Keep query history", "History and tabs", "Every executed query is written to the history.", s => s.Behavior.KeepHistory, (s, v) => s.Behavior.KeepHistory = v),
            new SettingSwitch("Restore query tabs at start", "History and tabs", "The open query tabs come back when SSMS starts.", s => s.Behavior.RestoreTabs, (s, v) => s.Behavior.RestoreTabs = v),
            new SettingSwitch("Warn about DELETE without WHERE", "Warnings", "Asks before such a script runs.", s => s.Behavior.WarnDeleteWithoutWhere, (s, v) => s.Behavior.WarnDeleteWithoutWhere = v),
            new SettingSwitch("Warn about UPDATE without WHERE", "Warnings", "Asks before such a script runs.", s => s.Behavior.WarnUpdateWithoutWhere, (s, v) => s.Behavior.WarnUpdateWithoutWhere = v),
            new SettingSwitch("Warn about an open transaction", "Warnings", "Asks before a script with BEGIN TRAN and no COMMIT runs.", s => s.Behavior.WarnOpenTransaction, (s, v) => s.Behavior.WarnOpenTransaction = v),
            new SettingSwitch("Move by parts of CamelCase names", "Editor helpers", "Ctrl+Left and Ctrl+Right stop at Customer|Order|Id.", s => s.Behavior.CamelCaseWordMoves, (s, v) => s.Behavior.CamelCaseWordMoves = v),
            new SettingSwitch("Highlight matching names", "Editor helpers", "The other places of the name under the caret.", s => s.Behavior.HighlightMatches, (s, v) => s.Behavior.HighlightMatches = v),
            new SettingSwitch("Highlight matching keywords of a block", "Editor helpers", "BEGIN and END, CASE and END and more.", s => s.Behavior.HighlightBlockKeywords, (s, v) => s.Behavior.HighlightBlockKeywords = v),
            new SettingSwitch("Check for a new version", "Updates", "Once a day, asks GitHub for the latest release.", s => s.Updates.CheckForUpdates, (s, v) => s.Updates.CheckForUpdates = v),
        };

        /// <summary>The pages of the settings window, opened at that page from the popup.</summary>
        public static IReadOnlyList<string> SettingsPages { get; } = new[]
        {
            "Completion", "Connections", "Aliases and qualification", "Inserts and joins", "Snippets", "Code analysis", "Formatting", "Coloring",
            "History and tabs", "Warnings", "Editor helpers", "Updates", "Import / Export",
        };
    }
}
