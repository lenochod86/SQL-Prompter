using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.Shell;
using SqlPrompter.Core.Formatting;
using SqlPrompter.Core.Settings;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// The settings window (SQL Prompter > Settings): groups in a list on the left, the options of the chosen group on the right. It edits a working copy of
    /// the settings; OK and Apply write it to the settings file, Cancel drops it.
    /// </summary>
    internal sealed class SettingsWindow : Form
    {
        private readonly ListBox groups = new ListBox { Dock = DockStyle.Left, Width = 190, IntegralHeight = false, BorderStyle = BorderStyle.None };
        private readonly Panel host = new Panel { Dock = DockStyle.Fill };
        private readonly List<SettingsPage> pages = new List<SettingsPage>();
        private PrompterSettings work = SettingsService.Current.Clone();

        public SettingsWindow(string startPage = null)
        {
            Text = "SQL Prompter Settings";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = true;
            Size = new Size(960, 720);
            MinimumSize = new Size(760, 520);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 8, 8, 8) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            var apply = new Button { Text = "Apply", Width = 90 };
            var ok = new Button { Text = "OK", Width = 90 };
            apply.Click += (s, e) => Apply();
            ok.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (Apply())
                {
                    DialogResult = DialogResult.OK;
                }
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(apply);
            buttons.Controls.Add(ok);
            AcceptButton = null;
            CancelButton = cancel;

            ThreadHelper.ThrowIfNotOnUIThread();
            BuildPages();
            foreach (var page in pages)
            {
                groups.Items.Add(page.Title);
            }

            groups.SelectedIndexChanged += (s, e) => ShowGroup(groups.SelectedIndex);
            Controls.Add(host);
            Controls.Add(new Panel { Dock = DockStyle.Left, Width = 1, BackColor = SystemColors.ControlDark });
            Controls.Add(groups);
            Controls.Add(buttons);
            var start = startPage == null ? -1 : pages.FindIndex(p => string.Equals(p.Title, startPage, StringComparison.OrdinalIgnoreCase));
            groups.SelectedIndex = start >= 0 ? start : 0;
            WinFormsTheme.Apply(this);
        }

        private void ShowGroup(int index)
        {
            if (index < 0)
            {
                return;
            }

            var shown = pages[index];
            shown.EnsureLoaded();
            if (shown.Parent == null)
            {
                // Added hidden, so the theme is applied before the windows of the controls exist; on a visible page every color change laid it out and painted it again (#610).
                shown.Visible = false;
                shown.WithOneLayout(() => host.Controls.Add(shown));
            }

            foreach (var page in pages.Where(p => p != shown))
            {
                page.Visible = false;
            }

            shown.WithOneLayout(() => shown.Visible = true);
        }

        /// <summary>Shows the values of the working copy again; a group that was not shown yet reads them when it is.</summary>
        private void ReloadPages()
        {
            foreach (var page in pages.Where(p => p.IsLoaded))
            {
                page.Reload();
            }
        }

        /// <summary>Writes the working copy to the settings file. Returns false (and says why) when a page is not valid.</summary>
        private bool Apply()
        {
            // A group that was never shown has no controls, so its settings in the working copy are unchanged.
            foreach (var page in pages.Where(p => p.IsLoaded))
            {
                page.Commit();
                var problems = page.Problems().ToList();
                if (problems.Count > 0)
                {
                    groups.SelectedIndex = pages.IndexOf(page);
                    MessageBox.Show(this, "The settings of \"" + page.Title + "\" are not valid:\n- " + string.Join("\n- ", problems), "SQL Prompter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }

            SettingsService.Update(work);
            return true;
        }

        /// <summary>After an import the settings file has changed under the window; show the new values (unsaved edits are dropped).</summary>
        private void Imported()
        {
            work = SettingsService.Current.Clone();
            ReloadPages();
        }

        private static KeyValuePair<T, string> O<T>(T key, string text) => new KeyValuePair<T, string>(key, text);

        private void Add(string title, string intro, Action<SettingsPage> build) => pages.Add(new SettingsPage(title, intro, build));

        /// <summary>Lists the groups. The controls of a group are created when it is shown for the first time (#610), so opening the window costs one group only.</summary>
        private void BuildPages()
        {
            Add("Completion", "When the suggestion list appears and which keys insert the selected item.", completion =>
            {
                completion.Check("Enable suggestions", "When off, SQL Prompter stays out of the way and the built-in SSMS list is shown.",
                    () => work.Behavior.SuggestionsEnabled, v => work.Behavior.SuggestionsEnabled = v);
                completion.Check("Show suggestions after a comma", "The list opens after a comma and the space that follows it (next column, next item), except in VALUES lists, lists of literals and DECLARE.",
                    () => work.Behavior.SuggestAfterComma, v => work.Behavior.SuggestAfterComma = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Show a hint for expanding *", "While the caret is right behind a * in a select list that Tab can expand, a small note under it says \"Tab: expand columns\".",
                    () => work.Behavior.ShowStarHint, v => work.Behavior.ShowStarHint = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Show a tooltip over names", "Resting the mouse on an alias, table, view, column, variable, function or procedure says what it is (type, columns, parameters), from the loaded metadata.",
                    () => work.Behavior.ShowHover, v => work.Behavior.ShowHover = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Show descriptions from the database", "The description area also shows the MS_Description extended properties of the selected table, view, procedure or function and of its columns (read in the background, nothing is shown when there are none).",
                    () => work.Behavior.ShowDbDescriptions, v => work.Behavior.ShowDbDescriptions = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Also refresh the SSMS IntelliSense cache", "When SQL Prompter refreshes its metadata (Refresh Metadata, or a CREATE, ALTER or DROP that ran), it also runs Edit > IntelliSense > Refresh Local Cache, so the red squiggles of SSMS under new objects go away.",
                    () => work.Behavior.RefreshSsmsIntelliSense, v => work.Behavior.RefreshSsmsIntelliSense = v);
                completion.Check("Match initials and loose characters", "Besides a prefix or a part of the name the typed text may pick the capital letters or the words of a name (BKT finds BurzaKlientTyp, kt finds Burza_Klient_Typ) or its characters in order (bzkl). Exact and prefix matches stay first, loose matches last.",
                    () => work.Behavior.LooseMatching, v => work.Behavior.LooseMatching = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Rank by usage", "Items you choose more often come first in their group. The counts are kept on this computer only (%APPDATA%\\SqlPrompter\\usage.json); reset them with SQL Prompter > Reset Usage Statistics.",
                    () => work.Behavior.RankByUsage, v => work.Behavior.RankByUsage = v, () => work.Behavior.SuggestionsEnabled);
                completion.Choice("Keyword case", "The case of the keywords, built-in functions and data types that are inserted. \"Follow the formatting style\" uses the case options of the active style; \"Match what I typed\" inserts upper case, or lower case if you started typing in lower case.",
                    new[] { O(KeywordCase.FollowStyle, "Follow the formatting style"), O(KeywordCase.MatchTyped, "Match what I typed"), O(KeywordCase.Upper, "UPPER CASE"), O(KeywordCase.Lower, "lower case") },
                    () => work.Behavior.KeywordCase, v => work.Behavior.KeywordCase = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Show the column picker hint", "A line under the list that says Ctrl+Left switches to the column picker (Ctrl+Space opens the list).",
                    () => work.Behavior.ShowColumnPickerHint, v => work.Behavior.ShowColumnPickerHint = v, () => work.Behavior.SuggestionsEnabled);
                completion.Check("Run the list myself while typing (experimental)", "SQL Prompter shows and drives the list that opens while you type, the same list as Ctrl+Space, instead of the editor's completion session. Turn it off if typing misbehaves.",
                    () => work.Behavior.OwnTypingList, v => work.Behavior.OwnTypingList = v, () => work.Behavior.SuggestionsEnabled);
                completion.Button("Reset usage statistics...", () => SqlPrompterPackage.ResetUsage(this), "Forgets which suggestions you chose how often; the list goes back to its plain order.");
                completion.Heading("Size of the list");
                completion.Help("Drag the triangle in the bottom-right corner of the list to resize it; the size is kept. Here you can type it or go back to the default.");
                completion.Number("Rows", "How many suggestions are visible at once.", 4, 40, () => work.Behavior.ListRows, v => work.Behavior.ListRows = v, "rows", () => work.Behavior.SuggestionsEnabled);
                completion.Number("Width", "0 makes the list as wide as its longest item.", 0, 1600, () => work.Behavior.ListWidth, v => work.Behavior.ListWidth = v, "pixels", () => work.Behavior.SuggestionsEnabled);
                completion.Heading("Insert the selected suggestion on");
                completion.Help("Enter and Tab always insert the selected suggestion. These keys insert it too, and are then typed as usual.");
                Func<bool> on = () => work.Behavior.SuggestionsEnabled;
                completion.Check("Space", null, () => work.Behavior.CommitOnSpace, v => work.Behavior.CommitOnSpace = v, on);
                completion.Check("Dot", null, () => work.Behavior.CommitOnDot, v => work.Behavior.CommitOnDot = v, on);
                completion.Check("Comma", null, () => work.Behavior.CommitOnComma, v => work.Behavior.CommitOnComma = v, on);
                completion.Check("Parentheses", null, () => work.Behavior.CommitOnParentheses, v => work.Behavior.CommitOnParentheses = v, on);
                completion.Check("Semicolon", null, () => work.Behavior.CommitOnSemicolon, v => work.Behavior.CommitOnSemicolon = v, on);
                completion.Check("Closing bracket ]", null, () => work.Behavior.CommitOnClosingBracket, v => work.Behavior.CommitOnClosingBracket = v, on);
            });

            Add("Connections", "Which servers, databases and schemas load suggestions. On a large server, loading only what you work with saves time and memory.", connections =>
            {
                connections.Choice("Load suggestions for", "A database that is left out loads nothing: the list offers keywords and the objects of the script there, and its objects are not offered in three-part names. Its name is still offered where the server lists it.",
                    new[] { O(MetadataLoadMode.All, "All servers, databases and schemas"), O(MetadataLoadMode.OnlyThese, "Only these"), O(MetadataLoadMode.AllExceptThese, "All except these") },
                    () => work.Metadata.Mode, v => work.Metadata.Mode = v);
                connections.Table("Servers, databases and schemas", "One row per rule; * matches any text and ? one character, an empty cell matches everything. A row without a schema stands for the whole database; with a schema, only that schema is loaded (Only these) or left out (All except these). The server is the name the window is connected to.",
                    new[] { "Server", "Database", "Schema" },
                    () => work.Metadata.Rules.Select(r => new[] { r.Server, r.Database, r.Schema }),
                    rows => work.Metadata.Rules = rows.Select(r => new MetadataLoadRule { Server = r[0], Database = r[1], Schema = r[2] }).ToList(), true);
                connections.Check("Load linked servers", "Offer linked servers, their databases, tables and columns in four-part names. Off: nothing is read from linked servers.",
                    () => work.Metadata.LoadLinkedServers, v => work.Metadata.LoadLinkedServers = v);
                connections.Button("Clear cached metadata", () => { ThreadHelper.ThrowIfNotOnUIThread(); SqlPrompterPackage.ClearCachedMetadata(); }, "Frees the memory of every loaded database and linked server; each loads again when it is used. A change of the rules above does this by itself.");
            });

            Add("Aliases and qualification", "How tables and columns are inserted.", aliases =>
            {
                aliases.Heading("Aliases");
                aliases.Check("Add aliases to tables", "Inserts an alias with a table or view chosen after FROM or JOIN (OrderItems → oi).",
                    () => work.Aliases.AddAliases, v => work.Aliases.AddAliases = v);
                aliases.Check("Include AS", "Inserts \"AS oi\" instead of \"oi\".", () => work.Aliases.IncludeAs, v => work.Aliases.IncludeAs = v, () => work.Aliases.AddAliases, 1);
                aliases.Check("Capitalise generated aliases", null, () => work.Aliases.CapitaliseGeneratedAliases, v => work.Aliases.CapitaliseGeneratedAliases = v, () => work.Aliases.AddAliases, 1);
                aliases.Heading("Qualification");
                aliases.Check("Qualify objects with schema", "Inserts tables and views as schema.name.", () => work.Aliases.QualifyObjectNames, v => work.Aliases.QualifyObjectNames = v);
                aliases.Check("Qualify columns with alias", "Inserts columns as alias.column. Columns that exist in several tables of the query are always qualified.",
                    () => work.Aliases.QualifyColumnsWithAliases, v => work.Aliases.QualifyColumnsWithAliases = v);
                aliases.Table("Custom aliases", "Custom aliases take precedence over generated ones, e.g. OrderItems → oit.", new[] { "Table or view", "Alias" },
                    () => work.Aliases.CustomAliases.Select(r => new[] { r.Name, r.Alias }),
                    rows => work.Aliases.CustomAliases = rows.Select(r => new AliasRule { Name = r[0], Alias = r[1] }).ToList());
                aliases.Table("Ignored prefixes", "Prefixes dropped from a table name before the alias is generated (e.g. tbl_).", new[] { "Prefix" },
                    () => work.Aliases.IgnoredPrefixes.Select(p => new[] { p }),
                    rows => work.Aliases.IgnoredPrefixes = rows.Select(r => r[0]).ToList());
            });

            Add("Inserts and joins", "What INSERT statements, EXEC calls and JOIN conditions look like when inserted from the list.", inserts =>
            {
                inserts.Heading("INSERT");
                inserts.Choice("Column list", "Identity, computed and rowversion columns are left out.",
                    new[]
                    {
                        O(InsertColumnsMode.Automatic, "Insert the table with its column list"),
                        O(InsertColumnsMode.Item, "Offer an extra item \"table (columns)\""),
                        O(InsertColumnsMode.AfterParenthesis, "Offer the list after typing ( behind the table"),
                    },
                    () => work.Inserts.ColumnsMode, v => work.Inserts.ColumnsMode = v);
                inserts.Choice("Layout of the lists", "Used for column lists, VALUES and EXEC parameters.",
                    new[] { O(ListLayout.OneLine, "All on one line"), O(ListLayout.EachOnItsOwnLine, "Each on its own line"), O(ListLayout.FitWidth, "As many on a line as fit the editor") },
                    () => work.Inserts.Layout, v => work.Inserts.Layout = v);
                inserts.Choice("After the column list", "VALUES gets a placeholder for each column ('' for text, N'' for Unicode text, 0 for numbers, NULL for nullable columns).",
                    new[] { O(InsertValuesMode.None, "A new line only"), O(InsertValuesMode.Values, "VALUES with a placeholder per column") },
                    () => work.Inserts.ValuesMode, v => work.Inserts.ValuesMode = v);
                inserts.Heading("JOIN conditions");
                inserts.Check("New table on the left", "o.IdUser = u.IdUser instead of u.IdUser = o.IdUser (o is the table being joined).",
                    () => work.Joins.NewTableOnLeft, v => work.Joins.NewTableOnLeft = v);
                inserts.Check("Foreign keys", "Offer the condition of a foreign key (the columns it references).",
                    () => work.Joins.ForeignKeyConditions, v => work.Joins.ForeignKeyConditions = v);
                inserts.Check("Single columns of multi-column keys", "Besides the whole condition of a foreign key over several columns, offer each column pair on its own.",
                    () => work.Joins.IncludePartialKeyConditions, v => work.Joins.IncludePartialKeyConditions = v, () => work.Joins.ForeignKeyConditions, 1);
                inserts.Check("Columns with the same name", "Offer a condition for every column name that both tables have, besides the foreign keys.",
                    () => work.Joins.NameMatchedConditions, v => work.Joins.NameMatchedConditions = v);
                inserts.Check("Same name needs the same type", "A condition by column name is offered only when both columns have the same type.",
                    () => work.Joins.RequireSameTypeForNameMatches, v => work.Joins.RequireSameTypeForNameMatches = v, () => work.Joins.NameMatchedConditions, 1);
            });

            Add("Snippets", null, snippets =>
            {
                snippets.Folder("Snippet folder", "Folder with the snippet files, one JSON file per snippet as in SQL Prompt's snippet folder. Empty uses %APPDATA%\\SqlPrompter\\Snippets.",
                    () => work.Snippets.Folder, v => work.Snippets.Folder = v ?? string.Empty, SqlPrompterPackage.OpenSnippetsFolder);
                snippets.Folder("Shared snippet folders", "Folders with snippet files that are read in addition to the personal folder, separated by semicolons (a folder in a git repository or on a network share). A personal snippet with the same prefix wins. The folders are watched for changes.",
                    () => work.Snippets.SharedFolders, v => work.Snippets.SharedFolders = v ?? string.Empty);
                snippets.Button("Reset built-in snippets...", () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (Apply())
                    {
                        SqlPrompterPackage.ResetBuiltInSnippets(this);
                    }
                }, "Writes all the snippets that ship with SQL Prompter (top100, upd, merge, cp, tran and more) into the snippet folder in their original text, also those you deleted or edited. Your own snippets are not touched.");
                snippets.Button("Import snippets...", () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (Apply())
                    {
                        SqlPrompterPackage.ImportSnippets();
                    }
                }, "Imports snippets from SQL Prompt (.sqlpromptsnippet) or snippet .json files into the snippet folder. The snippet folders are watched, so the list updates by itself.");
                snippets.Button("Edit snippets...", () =>
                {
                    // The manager reads the folder of the saved settings, so a changed folder is applied first.
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (Apply())
                    {
                        SqlPrompterPackage.OpenSnippetManager();
                    }
                }, "Opens the snippet manager (the same window as SQL Prompter > Manage Snippets). The settings are applied first.");
            });

            Add("Code analysis", "Underlines suspicious code in the editor; the tooltip says what is wrong. The check runs in the background a moment after you stop typing.", analysis =>
            {
                analysis.Check("Mark problems in the editor", "A wavy line: orange for warnings, gray for hints.", () => work.Analysis.Enabled, v => work.Analysis.Enabled = v);
                Func<bool> checks = () => work.Analysis.Enabled;
                analysis.RuleCatalog(SqlPrompter.Core.Analysis.AnalysisRules.All, r => work.Analysis.IsOn(r), (r, v) => work.Analysis.SetOn(r, v), checks);
            });

            Add("Formatting", "Used by Format Document and Format Selection, and by the lists and keywords SQL Prompter inserts.", formatting =>
            {
                formatting.Info(() => "Active style: " + work.ActiveStyle.Name + "   (" + work.FormattingStyles.Count + (work.FormattingStyles.Count == 1 ? " style)" : " styles)"));
                formatting.Button("Edit formatting styles...", () =>
                {
                    // The styles window starts from the saved settings and saves them itself, so the changes of this window are applied first.
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (Apply())
                    {
                        FormattingStylesWindow.Open();
                        Imported();
                    }
                }, "Several named styles with one active, a tree of the options with a search box and a preview of a sample for every group (or of your current query).");
                formatting.Button("Import a SQL Prompt style...", () => { if (SettingsFiles.ImportFormatStyle(this)) { Imported(); } }, "Reads a style exported from SQL Prompt (.json) and adds it as a new style, which becomes the active one. The other styles are kept.");
            });

            Add("Coloring", "Colors the tab, frame and status bar of every query window by its own server and database.", coloringPage =>
            {
                var coloring = new ColoringEditor();
                coloringPage.Host(coloring, () => coloring.ShowSettings(work.Coloring), () => work.Coloring = coloring.ToSettings(), () => coloring.CurrentProblems);
            });

            Add("History and tabs", "Everything stays on this computer and is never sent anywhere.", history =>
            {
                history.Check("Keep query history", "Every executed query is written to %APPDATA%\\SqlPrompter\\history.jsonl. Open it with SQL Prompter > Query History.",
                    () => work.Behavior.KeepHistory, v => work.Behavior.KeepHistory = v);
                history.Choice("Open the query history in", "A tab in the editor area stays open next to the queries (you can dock or float it); a separate window is closed when you open something. Takes effect the next time the history is opened.",
                    new[] { O(true, "a tab"), O(false, "a separate window") },
                    () => work.Behavior.HistoryAsTab, v => work.Behavior.HistoryAsTab = v);
                history.Number("Keep history for", "History older than this is removed when SSMS starts. 0 keeps it forever.", 0, 36500,
                    () => work.Behavior.HistoryDays, v => work.Behavior.HistoryDays = v, "days", () => work.Behavior.KeepHistory);
                history.Check("Track query tabs and their versions", "The history knows which query tabs are open and which were closed, and keeps versions of their text (also of tabs that were never run), in %APPDATA%\\SqlPrompter\\tabhistory.jsonl. Needs Keep query history.",
                    () => work.Behavior.TrackTabs, v => work.Behavior.TrackTabs = v);
                history.Number("Check tabs every", "How often the open tabs are checked for a change of their text; a new version is stored once the text stayed the same for one check.", 1, 300,
                    () => work.Behavior.TabCheckSeconds, v => work.Behavior.TabCheckSeconds = v, "seconds", () => work.Behavior.KeepHistory && work.Behavior.TrackTabs);
                history.Number("Versions kept per tab", "The newest versions are kept; older ones are thinned out to one per hour and then one per day.", 2, 500,
                    () => work.Behavior.TabVersionsMax, v => work.Behavior.TabVersionsMax = v, "versions", () => work.Behavior.KeepHistory && work.Behavior.TrackTabs);
                history.Number("Closed tabs to remember", "How many closed query tabs Reopen Closed Query Tab (and the quick actions) can bring back. The list lives until SSMS ends.", 1, 200,
                    () => work.Behavior.ClosedTabsKept, v => work.Behavior.ClosedTabsKept = v, "tabs");
                history.Number("Remember a closed tab for", "A closed query tab can be reopened for this many hours. 0 keeps it until SSMS ends.", 0, 8760,
                    () => work.Behavior.ClosedTabsHours, v => work.Behavior.ClosedTabsHours = v, "hours");
                history.Check("Restore query tabs at start", "The open query tabs, with their text and connection, are saved every few seconds to %APPDATA%\\SqlPrompter\\tabs.json and opened again when SSMS starts. " +
                    "Windows authentication reconnects; a tab with a SQL login opens unconnected (passwords are never stored) with a comment naming the server and database.",
                    () => work.Behavior.RestoreTabs, v => work.Behavior.RestoreTabs = v);
                history.Check("Reconnect tabs that used a SQL login", "A restored or reopened tab that was connected with a SQL login is connected again with the live connection of the same server and login, or with the password SSMS remembered for it (*Remember Password* in the Connect dialog; read from SSMS in memory, never stored by SQL Prompter). If there is none, SSMS opens its Connect dialog with the server and login filled in once per server and login; the password is typed there and never stored by SQL Prompter. It also reconnects the tab in front that stayed disconnected when the computer resumes from sleep (silently, with a live or remembered password; no dialog). Off: such tabs open disconnected with a comment.",
                    () => work.Behavior.ReconnectSqlTabs, v => work.Behavior.ReconnectSqlTabs = v, () => work.Behavior.RestoreTabs);
                history.Check("Offer Remember Password in that Connect dialog", "The Connect dialog that SSMS opens for a restored tab without a password then has Remember Password ticked, so SSMS keeps the password you type (in its own store, not in SQL Prompter) and the next restart reconnects without a prompt. Off by default: you can also tick it yourself in the dialog. SQL Prompter never stores a password.",
                    () => work.Behavior.PrefillRememberPassword, v => work.Behavior.PrefillRememberPassword = v, () => work.Behavior.RestoreTabs && work.Behavior.ReconnectSqlTabs, 1);
            });

            Add("Warnings", "Asks for confirmation before a script runs.", warnings =>
            {
                warnings.Check("Warn about DELETE without WHERE", "Running a script with a DELETE that has no WHERE (and no TOP, and does not clear a temporary table or table variable) asks for confirmation first.",
                    () => work.Behavior.WarnDeleteWithoutWhere, v => work.Behavior.WarnDeleteWithoutWhere = v);
                warnings.Check("Warn about UPDATE without WHERE", "Running a script with an UPDATE that has no WHERE (and no TOP, and does not change a temporary table or table variable) asks for confirmation first.",
                    () => work.Behavior.WarnUpdateWithoutWhere, v => work.Behavior.WarnUpdateWithoutWhere = v);
                warnings.Check("Warn about an open transaction", "Running a script with a BEGIN TRAN that has no COMMIT or ROLLBACK in the same batch asks for confirmation first.",
                    () => work.Behavior.WarnOpenTransaction, v => work.Behavior.WarnOpenTransaction = v);
            });

            Add("Editor helpers", null, editor =>
            {
                editor.Heading("Auto-close");
                editor.Help("The closing character is inserted when you type the opening one; typing the closing one steps over it, and Backspace between an empty pair removes both. Nothing is closed inside strings, comments and bracketed names.");
                editor.Check("Single quote", "Typing ' also inserts the closing '; typing it again steps over it, and Backspace between an empty pair removes both.",
                    () => work.Behavior.AutoCloseQuote, v => work.Behavior.AutoCloseQuote = v);
                editor.Check("Parenthesis", "Typing ( also inserts the closing ); typing it again steps over it, and Backspace between an empty pair removes both.",
                    () => work.Behavior.AutoCloseParenthesis, v => work.Behavior.AutoCloseParenthesis = v);
                editor.Check("Square bracket", "Typing [ also inserts the closing ]; typing it again steps over it, and Backspace between an empty pair removes both.",
                    () => work.Behavior.AutoCloseBracket, v => work.Behavior.AutoCloseBracket = v);
                editor.Check("Block comment", "Typing /* also inserts */ (with a space in front of it) after the caret; typing */ steps over the inserted closing, and Backspace right after /* removes both.",
                    () => work.Behavior.AutoCloseBlockComment, v => work.Behavior.AutoCloseBlockComment = v);
                editor.Heading("Other helpers");
                editor.Check("Quick actions on a tap of Ctrl", "Pressing and releasing the Ctrl key on its own opens a popup at the left of the editor with the actions of the SQL Prompter menu and the snippets that fit (type to filter, Enter runs, Esc closes). Ctrl together with another key or the mouse does not open it.",
                    () => work.Behavior.QuickActionsOnCtrl, v => work.Behavior.QuickActionsOnCtrl = v);
                editor.Check("Move by parts of CamelCase names", "Ctrl+Left and Ctrl+Right stop at the parts of a CamelCase or snake_case name (Customer|Order|Id, order_|line_|id); with Shift they extend the selection by a part. At the start or the end of a name they move by words as before. Not in the suggestion list, where they switch the column picker.",
                    () => work.Behavior.CamelCaseWordMoves, v => work.Behavior.CamelCaseWordMoves = v);
                editor.Check("Highlight matching names", "Highlights the other places of the script where the name under the caret appears (compared by name, ignoring case and brackets).",
                    () => work.Behavior.HighlightMatches, v => work.Behavior.HighlightMatches = v);
                editor.Check("Highlight matching keywords of a block", "Highlights the keywords that belong together with the keyword at the caret: BEGIN and END, BEGIN TRY / END TRY with BEGIN CATCH / END CATCH, BEGIN TRAN with COMMIT or ROLLBACK, CASE with WHEN, THEN, ELSE and END, IF with ELSE, WHILE with its block. Nothing is highlighted across a GO line or in unbalanced code.",
                    () => work.Behavior.HighlightBlockKeywords, v => work.Behavior.HighlightBlockKeywords = v);
                editor.Check("Highlight matching INSERT columns and values", "In an INSERT with a column list, the caret on a column highlights its value in every VALUES row or its expression in the SELECT list, and the caret on a value highlights its column.",
                    () => work.Behavior.HighlightInsertPairs, v => work.Behavior.HighlightInsertPairs = v);
            });

            Add("Updates", "SQL Prompter can tell you when a new version is released.", updates =>
            {
                updates.Check("Check for a new version", "Once a day, a little after SSMS starts, SQL Prompter asks GitHub (api.github.com) for the latest release of the repository: one anonymous HTTPS request that sends nothing about you, your computer or your queries, " +
                    "made in the background (an error or no network is ignored). When a newer version exists a window offers to install it, remind you tomorrow or skip that version. Nothing is installed without your click. " +
                    "You can check at any time with SQL Prompter > Check for Updates.",
                    () => work.Updates.CheckForUpdates, v => work.Updates.CheckForUpdates = v);
            });

            Add("Import / Export", "Move the settings to another computer or take over the settings of SQL Prompt.", files =>
            {
                files.Button("Export settings...", () => SettingsFiles.Export(this), "Saves the settings file (SQL Prompter .json). Unsaved changes in this window are not included; press Apply first.");
                files.Button("Import settings...", () => { if (SettingsFiles.Import(this)) { Imported(); } }, "Reads a SQL Prompter .json or a SQL Prompt .settings file and applies what this extension supports. Unsaved changes in this window are dropped.");
            });
        }
    }
}
