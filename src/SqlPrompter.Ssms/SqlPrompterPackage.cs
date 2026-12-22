using System;
using System.Linq;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace SqlPrompter.Ssms
{
    /// <summary>Commands of the SQL Prompter menu. Completion itself runs through MEF.</summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    // The second parameter is the menu version. Bump it after every .vsct change, otherwise SSMS uses cached menus.
    [ProvideMenuResource("Menus.ctmenu", 67)]
    [ProvideOptionPage(typeof(OptionsLauncherPage), "SQL Prompter", "General", 0, 0, true)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideToolWindow(typeof(HistoryToolWindowPane), Style = VsDockStyle.MDI, Transient = true)]
    // The code analysis issues dock under the editor like the Output window (#586).
    [ProvideToolWindow(typeof(CodeIssuesToolWindowPane), Style = VsDockStyle.Tabbed, Window = "34e76e81-ee4a-11d0-ae2e-00a0c90fffc3", Orientation = ToolWindowOrientation.Bottom)]
    public sealed class SqlPrompterPackage : AsyncPackage
    {
        public const string PackageGuidString = "a3a4db19-c58e-4eac-8a84-ba61357b9b01";
        public static readonly Guid CommandSet = new Guid("15e19ce9-b3c9-47dd-97f9-49fe13869730");
        public const int RefreshMetadataId = 0x0100;
        public const int OpenLogId = 0x0101;
        public const int CheckForUpdatesId = 0x0138;
        public const int HelpId = 0x0139;
        public const int AboutId = 0x013A;
        public const int SettingsId = 0x011F;
        public const int FormattingStylesId = 0x0120;
        public const int EditEnvironmentsId = 0x0134;
        public const int ShowSuggestionsId = 0x0121;
        public const int PickerLeftId = 0x0122;
        public const int PickerRightId = 0x0123;
        public const int FormatDocumentId = 0x011A;
        public const int FormatSelectionId = 0x011B;
        public const int UnformatSelectionId = 0x0136;
        public const int AddNPrefixId = 0x011C;
        public const int AddAsId = 0x011D;
        public const int RemoveAsId = 0x011E;
        public const int SurroundWithSnippetId = 0x0107;
        public const int NewSnippetFromSelectionId = 0x0108;
        public const int ManageSnippetsId = 0x0109;
        public const int GoToDefinitionId = 0x010B;
        public const int LocateInObjectExplorerId = 0x0133;
        public const int RunStatementId = 0x010C;
        public const int RunStatementsUpToCaretId = 0x0135;
        public const int ParameterInfoId = 0x010D;
        public const int AddCommasId = 0x010F;
        public const int AddQuotesAndCommasId = 0x0110;
        public const int QueryHistoryId = 0x0111;
        public const int QueryHistoryToolbarId = 0x0131;
        public const int ScriptGridAsInsertId = 0x0112;
        public const int RemoveBracketsId = 0x0113;
        public const int InsertSemicolonsId = 0x0114;
        public const int RemoveUnusedVariablesId = 0x0115;
        public const int ExpandStarsId = 0x0116;
        public const int QualifyNamesId = 0x0117;
        public const int ScriptSummaryId = 0x0118;
        public const int FixCodeIssuesId = 0x0124;
        public const int PreviewAsSelectId = 0x0125;
        public const int DryRunId = 0x0126;
        public const int QuickOpenId = 0x012D;
        public const int FindInCodeId = 0x012E;
        public const int ShowDependenciesId = 0x012F;
        public const int ReopenClosedTabId = 0x0130;
        public const int RenameQueryTabId = 0x0132;
        public const int ReconnectTabsId = 0x013C;
        public const int OpenGridInExcelId = 0x0137;
        public const int CopyGridAsInListId = 0x0127;
        public const int CopyGridAsValuesId = 0x0128;
        public const int CopyGridAsJsonId = 0x0129;
        public const int CopyGridAsCsvId = 0x012A;
        public const int CopyGridAsMarkdownId = 0x012B;
        public const int RenameSymbolId = 0x013D;
        public const int InlineExecId = 0x013E;
        public const int InsertToUpdateId = 0x013F;
        public const int FindInvalidObjectsId = 0x0140;
        public const int AddBracketsId = 0x0141;
        public const int ApplyCasingId = 0x0142;
        public const int RunBatchAtCaretId = 0x0143;
        public const int ShowCodeIssuesId = 0x0144;
        public const int CategoryPreviousId = 0x0145;
        public const int CategoryNextId = 0x0146;
        public const int ClearCachedMetadataId = 0x0147;
        public const int GoToTabId = 0x0148;
        public const int WordPartLeftExtendId = 0x0149;
        public const int WordPartRightExtendId = 0x014A;

        /// <summary>Kept so that its DTE events stay subscribed.</summary>
        private SchemaChangeWatcher schemaChangeWatcher;
        private ExecutionHooks executionHooks;
        private TabSessionService tabSession;

        private static SqlPrompterPackage instance;

        /// <summary>Shows the Code Analysis Issues tool window (#586), created at the first use; it follows the active SQL editor itself.</summary>
        internal static void ShowCodeIssues()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var pane = instance?.FindToolWindow(typeof(CodeIssuesToolWindowPane), 0, true);
                if (pane?.Frame is Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame frame)
                {
                    Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(frame.Show());
                }
            }
            catch (Exception ex)
            {
                Log.Error("Showing the Code Analysis Issues window failed", ex);
            }
        }

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            instance = this;
            Log.Write("SQL Prompter " + (UpdateService.CurrentVersion()?.ToString() ?? typeof(SqlPrompterPackage).Assembly.GetName().Version.ToString()) + " loaded.");
            SnippetService.Start();
            UsageService.Start();
            HistoryService.Start();
            UpdateService.Start();
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            TabColoring.Start();
            HideSsmsTabColor.Register();
            DefaultKeyBindings.Apply();
            GridContextMenu.Install();
            GridCommands.CleanTemporaryExcelFiles();
            ToolbarVisibility.ShowOnce();
            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                MenuState.Add(commands, CommandSet, RefreshMetadataId, SqlPrompter.Core.Editing.MenuCommandKind.RefreshMetadata, () => RefreshMetadata());
                commands.AddCommand(new MenuCommand((s, e) => ClearCachedMetadata(), new CommandID(CommandSet, ClearCachedMetadataId)));
                commands.AddCommand(new MenuCommand((s, e) => GoToTab(), new CommandID(CommandSet, GoToTabId)));
                commands.AddCommand(new MenuCommand((s, e) => OpenLog(), new CommandID(CommandSet, OpenLogId)));
                commands.AddCommand(new MenuCommand((s, e) => UpdateService.CheckNow(), new CommandID(CommandSet, CheckForUpdatesId)));
                commands.AddCommand(new MenuCommand((s, e) => HelpLauncher.Open(), new CommandID(CommandSet, HelpId)));
                commands.AddCommand(new MenuCommand((s, e) => AboutWindow.Open(), new CommandID(CommandSet, AboutId)));
                commands.AddCommand(new MenuCommand((s, e) => OpenSettings(), new CommandID(CommandSet, SettingsId)));
                commands.AddCommand(new MenuCommand((s, e) => FormattingStylesWindow.Open(), new CommandID(CommandSet, FormattingStylesId)));
                FormattingStylesMenu.Register(commands, CommandSet);
                TabColorMenu.Register(commands, CommandSet, EditEnvironmentsId);
                MenuState.Add(commands, CommandSet, ShowSuggestionsId, SqlPrompter.Core.Editing.MenuCommandKind.ShowSuggestions, () => ShowSuggestions());
                commands.AddCommand(new MenuCommand((s, e) => PickerKey(left: true), new CommandID(CommandSet, PickerLeftId)));
                commands.AddCommand(new MenuCommand((s, e) => PickerKey(left: false), new CommandID(CommandSet, PickerRightId)));
                commands.AddCommand(new MenuCommand((s, e) => ExtendByWordPart(left: true), new CommandID(CommandSet, WordPartLeftExtendId)));
                commands.AddCommand(new MenuCommand((s, e) => ExtendByWordPart(left: false), new CommandID(CommandSet, WordPartRightExtendId)));
                commands.AddCommand(new MenuCommand((s, e) => CategoryKey(-1), new CommandID(CommandSet, CategoryPreviousId)));
                commands.AddCommand(new MenuCommand((s, e) => CategoryKey(1), new CommandID(CommandSet, CategoryNextId)));
                MenuState.Add(commands, CommandSet, SurroundWithSnippetId, SqlPrompter.Core.Editing.MenuCommandKind.SurroundWithSnippet, () => SurroundSelection());
                MenuState.Add(commands, CommandSet, NewSnippetFromSelectionId, SqlPrompter.Core.Editing.MenuCommandKind.NewSnippetFromSelection, () => NewSnippetFromSelection());
                commands.AddCommand(new MenuCommand((s, e) => ManageSnippets(), new CommandID(CommandSet, ManageSnippetsId)));
                MenuState.Add(commands, CommandSet, GoToDefinitionId, SqlPrompter.Core.Editing.MenuCommandKind.GoToDefinition, () => GoToDefinitionHandler.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, LocateInObjectExplorerId, SqlPrompter.Core.Editing.MenuCommandKind.LocateInObjectExplorer, () => LocateInObjectExplorer.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, AddCommasId, SqlPrompter.Core.Editing.MenuCommandKind.AddCommas, () => LineCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.LineTools.AddCommas, "commas"));
                MenuState.Add(commands, CommandSet, AddQuotesAndCommasId, SqlPrompter.Core.Editing.MenuCommandKind.AddQuotesAndCommas, () => LineCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.LineTools.AddQuotesAndCommas, "quotes and commas"));
                commands.AddCommand(new MenuCommand((s, e) => OpenQueryHistory(), new CommandID(CommandSet, QueryHistoryId)));
                commands.AddCommand(new MenuCommand((s, e) => OpenQueryHistory(), new CommandID(CommandSet, QueryHistoryToolbarId)));
                MenuState.Add(commands, CommandSet, ScriptGridAsInsertId, SqlPrompter.Core.Editing.MenuCommandKind.ScriptGridAsTempTable, () => GridCommands.ScriptSelectionAsInsert());
                MenuState.Add(commands, CommandSet, RemoveBracketsId, SqlPrompter.Core.Editing.MenuCommandKind.RemoveBrackets, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.Refactorings.RemoveBrackets, "square brackets removed"));
                MenuState.Add(commands, CommandSet, InsertSemicolonsId, SqlPrompter.Core.Editing.MenuCommandKind.InsertSemicolons, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.Refactorings.InsertSemicolons, "semicolons inserted"));
                MenuState.Add(commands, CommandSet, RemoveUnusedVariablesId, SqlPrompter.Core.Editing.MenuCommandKind.RemoveUnusedVariables, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.Refactorings.RemoveUnusedVariables, "unused variables removed"));
                MenuState.Add(commands, CommandSet, FixCodeIssuesId, SqlPrompter.Core.Editing.MenuCommandKind.FixCodeIssues, () => RefactorCommands.Run(ActiveEditor.GetView(), text => SqlPrompter.Core.Editing.CodeFixes.Apply(text, SettingsService.Current.Analysis, MetadataService.Current?.MetadataForScript(text)), "code analysis issues fixed"));
                MenuState.Add(commands, CommandSet, PreviewAsSelectId, SqlPrompter.Core.Editing.MenuCommandKind.PreviewAsSelect, () => PreviewStatement.AsSelect(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, DryRunId, SqlPrompter.Core.Editing.MenuCommandKind.DryRun, () => PreviewStatement.DryRun(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, QuickOpenId, SqlPrompter.Core.Editing.MenuCommandKind.QuickOpen, () => { var view = ActiveEditor.GetView(); if (view != null) { QuickActionsPopup.ShowObjects(view); } });
                MenuState.Add(commands, CommandSet, FindInCodeId, SqlPrompter.Core.Editing.MenuCommandKind.FindInCode, () => FindInCode.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, ShowDependenciesId, SqlPrompter.Core.Editing.MenuCommandKind.ShowDependencies, () => ShowDependencies.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, ReopenClosedTabId, SqlPrompter.Core.Editing.MenuCommandKind.ReopenClosedTab, () => tabSession?.ReopenClosedTab());
                MenuState.Add(commands, CommandSet, RenameQueryTabId, SqlPrompter.Core.Editing.MenuCommandKind.RenameQueryTab, () => tabSession?.RenameActiveTab());
                commands.AddCommand(new MenuCommand((s, e) => tabSession?.ReconnectTabs(), new CommandID(CommandSet, ReconnectTabsId)));
                // An IN list holds the values of one column: the command is off while the selection of the grid covers several (#446). Decided every time a menu opens.
                MenuState.Add(commands, CommandSet, CopyGridAsInListId, SqlPrompter.Core.Editing.MenuCommandKind.CopyGridAsInList, () => GridCommands.CopyAs(t => SqlPrompter.Core.Editing.GridFormats.AsInList(t), "an IN list"));
                MenuState.Add(commands, CommandSet, OpenGridInExcelId, SqlPrompter.Core.Editing.MenuCommandKind.OpenGridInExcel, () => GridCommands.OpenInExcel());
                MenuState.Add(commands, CommandSet, CopyGridAsValuesId, SqlPrompter.Core.Editing.MenuCommandKind.CopyGridAs, () => GridCommands.CopyAs(t => SqlPrompter.Core.Editing.GridFormats.AsValues(t), "VALUES"));
                MenuState.Add(commands, CommandSet, CopyGridAsJsonId, SqlPrompter.Core.Editing.MenuCommandKind.CopyGridAs, () => GridCommands.CopyAs(t => SqlPrompter.Core.Editing.GridFormats.AsJson(t), "JSON"));
                MenuState.Add(commands, CommandSet, CopyGridAsCsvId, SqlPrompter.Core.Editing.MenuCommandKind.CopyGridAs, () => GridCommands.CopyAs(t => SqlPrompter.Core.Editing.GridFormats.AsCsv(t), "CSV"));
                MenuState.Add(commands, CommandSet, CopyGridAsMarkdownId, SqlPrompter.Core.Editing.MenuCommandKind.CopyGridAs, () => GridCommands.CopyAs(t => SqlPrompter.Core.Editing.GridFormats.AsMarkdown(t), "a Markdown table"));
                MenuState.Add(commands, CommandSet, ExpandStarsId, SqlPrompter.Core.Editing.MenuCommandKind.ExpandStars, () => RefactorCommands.ExpandStars(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, QualifyNamesId, SqlPrompter.Core.Editing.MenuCommandKind.QualifyNames, () => RefactorCommands.QualifyNames(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, FormatDocumentId, SqlPrompter.Core.Editing.MenuCommandKind.FormatDocument, () => RefactorCommands.FormatScript(ActiveEditor.GetView(), true));
                MenuState.Add(commands, CommandSet, FormatSelectionId, SqlPrompter.Core.Editing.MenuCommandKind.FormatSelection, () => RefactorCommands.FormatScript(ActiveEditor.GetView(), false));
                MenuState.Add(commands, CommandSet, UnformatSelectionId, SqlPrompter.Core.Editing.MenuCommandKind.UnformatSelection, () => RefactorCommands.UnformatSelection(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, AddNPrefixId, SqlPrompter.Core.Editing.MenuCommandKind.AddNPrefix, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.AliasRefactorings.AddNPrefix, "N prefix added to strings"));
                MenuState.Add(commands, CommandSet, AddAsId, SqlPrompter.Core.Editing.MenuCommandKind.AddAs, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.AliasRefactorings.AddAs, "AS added to aliases"));
                MenuState.Add(commands, CommandSet, RemoveAsId, SqlPrompter.Core.Editing.MenuCommandKind.RemoveAs, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.AliasRefactorings.RemoveAs, "AS removed from aliases"));
                MenuState.Add(commands, CommandSet, RenameSymbolId, SqlPrompter.Core.Editing.MenuCommandKind.RenameSymbol, () => RenameSymbol.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, InlineExecId, SqlPrompter.Core.Editing.MenuCommandKind.InlineExec, () => InlineExec.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, InsertToUpdateId, SqlPrompter.Core.Editing.MenuCommandKind.InsertToUpdate, () => RefactorCommands.InsertToUpdate(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, FindInvalidObjectsId, SqlPrompter.Core.Editing.MenuCommandKind.FindInvalidObjects, () => FindInvalidObjects.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, AddBracketsId, SqlPrompter.Core.Editing.MenuCommandKind.AddBrackets, () => RefactorCommands.Run(ActiveEditor.GetView(), SqlPrompter.Core.Editing.IdentifierRefactorings.AddBrackets, "square brackets added"));
                MenuState.Add(commands, CommandSet, ApplyCasingId, SqlPrompter.Core.Editing.MenuCommandKind.ApplyCasing, () => RefactorCommands.Run(ActiveEditor.GetView(), text => SqlPrompter.Core.Editing.IdentifierRefactorings.ApplyCasing(text, SettingsService.Current.Formatting), "casing applied"));
                MenuState.Add(commands, CommandSet, ScriptSummaryId, SqlPrompter.Core.Editing.MenuCommandKind.ScriptSummary, () => RefactorCommands.ShowSummary(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, RunStatementId, SqlPrompter.Core.Editing.MenuCommandKind.RunStatement, () => RunStatement.Run(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, RunStatementsUpToCaretId, SqlPrompter.Core.Editing.MenuCommandKind.RunStatementsUpToCaret, () => RunStatement.RunUpToCaret(ActiveEditor.GetView()));
                MenuState.Add(commands, CommandSet, RunBatchAtCaretId, SqlPrompter.Core.Editing.MenuCommandKind.RunBatchAtCaret, () => RunStatement.RunBatch(ActiveEditor.GetView()));
                commands.AddCommand(new MenuCommand((s, e) => ShowCodeIssues(), new CommandID(CommandSet, ShowCodeIssuesId)));
                MenuState.Add(commands, CommandSet, ParameterInfoId, SqlPrompter.Core.Editing.MenuCommandKind.ParameterInfo, () => { if (ActiveEditor.GetView() is Microsoft.VisualStudio.Text.Editor.IWpfTextView view) { ParameterInfoPopup.Show(view); } });
            }

            try
            {
                if (await GetServiceAsync(typeof(EnvDTE.DTE)) is EnvDTE.DTE dte)
                {
                    var report = SsmsCompatibility.Run(dte);
                    if (SsmsCompatibility.Has(SqlPrompter.Core.Compatibility.SsmsFeature.ExecuteHook))
                    {
                        schemaChangeWatcher = SchemaChangeWatcher.Start(dte);
                        executionHooks = ExecutionHooks.Start(dte);
                    }

                    TabHistoryService.Start(dte);
                    tabSession = TabSessionService.Start(dte);
                    SsmsCompatibility.TellOnce(this, report);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Starting the schema change watcher failed", ex);
            }
        }

        /// <summary>Frees the memory of every loaded database and linked server (#590); they load again when used. Also a button on the settings page Connections.</summary>
        /// <summary>Go To Tab (#593): the open query tabs in the quick actions popup; Enter activates one.</summary>
        internal static void GoToTab()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var session = instance?.tabSession;
            var view = ActiveEditor.GetLastView();
            if (session == null || view == null)
            {
                RefreshNow.SetStatus("SQL Prompter: Go To Tab needs an open query window.");
                return;
            }

            var items = session.OpenTabs().Select(t => Tuple.Create<string, string, Action>(SqlPrompter.Core.History.TabSwitcher.Title(t.Value, t.Key), SqlPrompter.Core.History.TabSwitcher.Description(t.Value), () =>
            {
                // After the popup has closed and given the focus back to its editor; activating at once loses to that focus.
                _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (!session.ActivateDocument(t.Key))
                    {
                        RefreshNow.SetStatus("SQL Prompter: the tab is no longer open.");
                    }
                });
            })).ToList();
            QuickActionsPopup.ShowItems(view, items, "Go to tab: type a part of the name, server, database or text; Enter switches, Esc closes");
        }

        internal static void ClearCachedMetadata()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            MetadataService.Current?.ClearAll();
            RefreshNow.SetStatus("SQL Prompter: cached metadata cleared; each database loads again when it is used.");
        }

        private static void RefreshMetadata()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            RefreshNow.Run();
        }

        private sealed class MainWindowOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle => System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
        }

        internal static void OpenSettings(string page = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                using (var window = new SettingsWindow(page))
                {
                    // Posted behind the first paint, so the time is what the user waits (#610).
                    window.Shown += (s, e) => window.BeginInvoke(new Action(() => Log.Write("Settings window opened in " + watch.ElapsedMilliseconds + " ms.")));
                    window.ShowDialog(new MainWindowOwner());
                }
            }
            catch (Exception ex)
            {
                Log.Error("Opening the settings window failed", ex);
            }
        }

        private void SurroundSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var view = ActiveEditor.GetView();
                if (view == null || view.Selection.IsEmpty)
                {
                    ShowMessage("Select the text to wrap first.");
                    return;
                }

                var candidates = SnippetService.Snippets.Where(SqlPrompter.Core.Snippets.SnippetText.UsesSelection).ToList();
                if (candidates.Count == 0)
                {
                    ShowMessage("No snippet wraps a selection. Use $SELECTEDTEXT$ in the body of a snippet, e.g. ISNULL($SELECTEDTEXT$, 0).");
                    return;
                }

                var picker = new SnippetPickerWindow("Surround selection with snippet", candidates);
                ActiveEditor.SetOwner(picker);
                if (picker.ShowDialog() == true && picker.Chosen != null)
                {
                    var span = view.Selection.SelectedSpans[0];
                    SnippetInserter.Insert(view, span, picker.Chosen, span.GetText());
                    view.VisualElement.Focus();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Surrounding the selection failed", ex);
                ShowMessage("Surrounding the selection failed: " + ex.Message);
            }
        }

        private void NewSnippetFromSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var view = ActiveEditor.GetView();
                var selected = view != null && !view.Selection.IsEmpty ? view.Selection.SelectedSpans[0].GetText() : string.Empty;
                var draft = SqlPrompter.Core.Snippets.Snippet.Create(string.Empty, string.Empty, SqlPrompter.Core.Snippets.SnippetText.BodyFromSelection(selected));
                var window = new SnippetManagerWindow(new SqlPrompter.Core.Snippets.SnippetStore(SnippetService.Folder), draft);
                ActiveEditor.SetOwner(window);
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                Log.Error("Creating a snippet from the selection failed", ex);
                ShowMessage("Creating the snippet failed: " + ex.Message);
            }
        }

        private void OpenQueryHistory()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (SettingsService.Current.Behavior.HistoryAsTab && ShowHistoryTab())
                {
                    return;
                }

                var window = new HistoryWindow();
                ActiveEditor.SetOwner(window);
                window.ShowDialog();
                if (window.Chosen != null)
                {
                    OpenHistoryEntry(window.Chosen, window.MakeSnippet);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Opening the query history failed", ex);
                ShowMessage("Opening the query history failed: " + ex.Message);
            }
        }

        /// <summary>
        /// The history as a tab of the editor area (#385): the one tool window of the package is created or activated, with the entries as they are now.
        /// False when SSMS could not show it, then the window opens instead.
        /// </summary>
        private bool ShowHistoryTab()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var pane = FindToolWindow(typeof(HistoryToolWindowPane), 0, true) as HistoryToolWindowPane;
                var frame = pane?.Frame as Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame;
                if (frame == null)
                {
                    return false;
                }

                // An open tab is read again every time the history is opened, also when it is behind another tab (IsVisible is false then): the tab
                // showed the entries of the time it was created.
                if (pane.JustCreated)
                {
                    pane.JustCreated = false;
                }
                else
                {
                    pane.Refresh();
                }

                Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(frame.Show());
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Showing the history as a tab failed", ex);
                return false;
            }
        }

        /// <summary>
        /// What choosing an entry of the history does (the window and the tab call it): a run becomes a snippet, or the entry is opened in its tab, its file or a
        /// new tab, and continues its tab record (#375, #372, #327, #331).
        /// </summary>
        internal static void OpenHistoryEntry(SqlPrompter.Core.History.HistoryEntry chosen, bool makeSnippet)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var before = (GetGlobalService(typeof(EnvDTE.DTE)) as EnvDTE.DTE)?.ActiveDocument?.FullName;
                if (makeSnippet)
                {
                    var draft = SqlPrompter.Core.Snippets.Snippet.Create(string.Empty, string.Empty, SqlPrompter.Core.Snippets.SnippetText.BodyFromSelection(chosen.Text));
                    var manager = new SnippetManagerWindow(new SqlPrompter.Core.Snippets.SnippetStore(SnippetService.Folder), draft);
                    ActiveEditor.SetOwner(manager);
                    manager.ShowDialog();
                }
                else if (TouchEntry(chosen) && GoToTabOfEntry(chosen))
                {
                    // The entry is of a tab that is open: that tab is in front (#375), no second tab and no second record.
                }
                else if (OpenFileOfEntry(chosen))
                {
                    // The file of the tab was opened (#372).
                    BindOpenedWindow(chosen, before);
                }
                else if (!string.IsNullOrEmpty(chosen.Server) && !string.IsNullOrEmpty(chosen.Login) &&
                    !string.Equals(chosen.Server, SsmsConnection.GetActiveOfWindow()?.Server, StringComparison.OrdinalIgnoreCase))
                {
                    // Another server than the active window, with a SQL login: opened like a restored tab (live or remembered password, SSMS's Connect dialog otherwise).
                    if (!OpenWithoutActiveConnection(chosen))
                    {
                        ShowMessage("The query could not be opened in a new tab (see the log).");
                    }
                    else
                    {
                        BindOpenedWindow(chosen, before);
                    }
                }
                else if (!SsmsConnection.OpenNewWindow(chosen.Database, chosen.Text, chosen.Server, chosen.Login) && !OpenWithoutActiveConnection(chosen))
                {
                    ShowMessage("The query could not be opened in a new tab (see the log).");
                }
                else
                {
                    BindOpenedWindow(chosen, before);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Opening the query history failed", ex);
                ShowMessage("Opening the query history failed: " + ex.Message);
            }
        }
        /// <summary>An entry that is opened from the history comes first in the list afterwards (below the pinned ones, #378). Always true.</summary>
        private static bool TouchEntry(SqlPrompter.Core.History.HistoryEntry chosen)
        {
            HistoryService.Touch(chosen.Id);
            return true;
        }

        /// <summary>
        /// An entry of a tab that is open right now (the Open tabs view) goes to that tab (#375) instead of opening a copy. False when the tab is not open (any more),
        /// then the entry is opened as before. An older version of a tab is always opened as text.
        /// </summary>
        private static bool GoToTabOfEntry(SqlPrompter.Core.History.HistoryEntry chosen)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return !chosen.FromOlderVersion && !chosen.ClosedAtUtc.HasValue && !string.IsNullOrEmpty(chosen.Key) &&
                TabSessionService.Current != null && TabSessionService.Current.ActivateDocument(chosen.Key);
        }

        /// <summary>
        /// The window that was opened from the entry continues the tab record of the entry (#375): the history keeps one entry, and the window gets the name of the
        /// record as its caption. Nothing is bound when no new window came to the front (the user cancelled).
        /// </summary>
        private static void BindOpenedWindow(SqlPrompter.Core.History.HistoryEntry chosen, string documentBefore)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var document = (GetGlobalService(typeof(EnvDTE.DTE)) as EnvDTE.DTE)?.ActiveDocument?.FullName;
                if (string.IsNullOrEmpty(document) || (string.Equals(document, documentBefore, StringComparison.OrdinalIgnoreCase) && !string.Equals(document, chosen.File, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                // The new tab gets the name the tab had (the record of the entry, or the name recorded with the run); never a temporary ~vs name (#511).
                var name = SqlPrompter.Core.History.HistoryTabName.ForReopening(TabHistoryService.Bind(chosen, document)) ?? SqlPrompter.Core.History.HistoryTabName.ForReopening(chosen.Tab);
                if (name != null)
                {
                    TabSessionService.Current?.AdoptName(document, name);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Continuing the tab of a history entry failed", ex);
            }
        }

        /// <summary>
        /// An entry of a tab that was a file opens the file again (#372): the file when it still has the text of the entry, the file or the text (the user
        /// chooses, the file is the default) when the file changed since; a file that is gone is announced in the status bar and the text opens as before.
        /// An older version of a tab always opens as text. False when the entry is to be opened as text in a new tab.
        /// </summary>
        private static bool OpenFileOfEntry(SqlPrompter.Core.History.HistoryEntry chosen)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(chosen.File) || chosen.FromOlderVersion)
            {
                return false;
            }

            string fileText = null;
            try
            {
                fileText = System.IO.File.Exists(chosen.File) ? System.IO.File.ReadAllText(chosen.File) : null;
            }
            catch (Exception ex)
            {
                Log.Error("Reading the file of a history entry failed", ex);
            }

            var action = SqlPrompter.Core.History.HistoryFile.Decide(chosen.File, fileText, chosen.Text);
            if (action == SqlPrompter.Core.History.HistoryOpenAction.FileMissingOpenText)
            {
                SetStatus("SQL Prompter: the file " + chosen.File + " of this entry is gone; its text is opened in a new tab.");
                return false;
            }

            if (action == SqlPrompter.Core.History.HistoryOpenAction.OpenFileOrText)
            {
                var answer = System.Windows.Forms.MessageBox.Show(
                    "The file " + chosen.File + " has changed since this entry was recorded.\n\nYes: open the file\nNo: open the text of the history entry in a new tab",
                    "SQL Prompter", System.Windows.Forms.MessageBoxButtons.YesNoCancel, System.Windows.Forms.MessageBoxIcon.Question, System.Windows.Forms.MessageBoxDefaultButton.Button1);
                if (answer == System.Windows.Forms.DialogResult.Cancel)
                {
                    return true;
                }

                if (answer == System.Windows.Forms.DialogResult.No)
                {
                    return false;
                }
            }

            var tab = new SqlPrompter.Core.History.SavedTab { File = chosen.File, Server = chosen.Server, Database = chosen.Database, Login = chosen.Login };
            if (TabSessionService.Current == null || !TabSessionService.Current.OpenFileTab(tab))
            {
                SetStatus("SQL Prompter: the file " + chosen.File + " could not be opened; its text is opened in a new tab.");
                return false;
            }

            return true;
        }

        private static void SetStatus(string message)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (GetGlobalService(typeof(Microsoft.VisualStudio.Shell.Interop.SVsStatusbar)) is Microsoft.VisualStudio.Shell.Interop.IVsStatusbar statusBar)
            {
                statusBar.SetText(message);
            }
        }

        /// <summary>
        /// No window is connected to copy the connection from (#327): the query is opened in a new tab with the server, database and login it had,
        /// connected like a restored tab (a live connection of the same login, Windows authentication, or SSMS's own Connect dialog filled in); when
        /// even that is not possible a new query tab is requested from SSMS, which asks for a connection itself, and the text is put into it.
        /// </summary>
        private static bool OpenWithoutActiveConnection(SqlPrompter.Core.History.HistoryEntry chosen)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var tab = new SqlPrompter.Core.History.SavedTab { Text = chosen.Text, Server = chosen.Server, Database = chosen.Database, Login = chosen.Login };
            if (!string.IsNullOrEmpty(chosen.Server) && SsmsConnection.OpenSavedTab(tab, out _))
            {
                return true;
            }

            try
            {
                return SsmsConnection.OpenNewQueryWithText(chosen.Text);
            }
            catch (Exception ex)
            {
                Log.Error("Opening a new query tab for the history entry failed", ex);
                return false;
            }
        }

        private void ManageSnippets()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenSnippetManager();
        }

        /// <summary>Opens the snippet manager (the menu command, the settings window and the Options page use it); the snippets reload when it closes.</summary>
        internal static void OpenSnippetManager()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var window = new SnippetManagerWindow(new SqlPrompter.Core.Snippets.SnippetStore(SnippetService.Folder), null);
                ActiveEditor.SetOwner(window);
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                Log.Error("Opening the snippet manager failed", ex);
                System.Windows.Forms.MessageBox.Show("Opening the snippet manager failed: " + ex.Message, "SQL Prompter");
            }
        }

        private static void ShowMessage(string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.ShowMessageBox(
                ServiceProvider.GlobalProvider, text, "SQL Prompter", Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_INFO,
                Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_OK,
                Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }

        /// <summary>Imports snippet files into the snippet folder (a button of the snippet manager).</summary>
        internal static void ImportSnippets()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                using (var dialog = new System.Windows.Forms.OpenFileDialog
                {
                    Title = "Import snippets (SQL Prompt .sqlpromptsnippet or snippet .json files)",
                    Filter = "Snippet files (*.sqlpromptsnippet;*.json)|*.sqlpromptsnippet;*.json|All files (*.*)|*.*",
                    Multiselect = true,
                })
                {
                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    {
                        return;
                    }

                    var store = new SqlPrompter.Core.Snippets.SnippetStore(SnippetService.Folder);
                    bool? replaceAnswer = null;
                    var result = store.Import(
                        dialog.FileNames,
                        prefix => (replaceAnswer ?? (replaceAnswer = AskYesNo("A snippet with the prefix \"" + prefix + "\" exists already (there may be more). Replace snippets with the same prefix?"))).Value);
                    var text = result.Imported + " snippets imported into " + store.Folder + (result.Replaced > 0 ? " (" + result.Replaced + " replaced)" : string.Empty) +
                        (result.Skipped > 0 ? ", " + result.Skipped + " skipped because their prefix exists" : string.Empty) + ".";
                    if (result.Errors.Count > 0)
                    {
                        text += "\n\nNot imported:\n- " + string.Join("\n- ", result.Errors);
                    }

                    SnippetService.Reload();
                    System.Windows.Forms.MessageBox.Show(text, "SQL Prompter", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Importing the snippets failed", ex);
                System.Windows.Forms.MessageBox.Show("Importing the snippets failed: " + ex.Message, "SQL Prompter");
            }
        }

        /// <summary>Opens the snippet folder in Explorer.</summary>
        internal static void OpenSnippetsFolder() => OpenSnippetsFolder(null);

        /// <summary>Opens the snippet folder; <paramref name="configured"/> is the folder as typed in the settings (empty or null: the folder of the saved settings).</summary>
        internal static void OpenSnippetsFolder(string configured)
        {
            try
            {
                var folder = string.IsNullOrWhiteSpace(configured) ? (configured == null ? SnippetService.Folder : SnippetService.DefaultFolder) : Environment.ExpandEnvironmentVariables(configured.Trim());
                System.IO.Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex)
            {
                Log.Error("Opening the snippet folder failed", ex);
            }
        }

        /// <summary>Writes the built-in snippets over the snippet folder after a confirmation (default No), then reloads the snippets (#417).</summary>
        internal static void ResetBuiltInSnippets(System.Windows.Forms.IWin32Window owner)
        {
            if (System.Windows.Forms.MessageBox.Show(owner,
                    "This writes all the built-in snippets into the snippet folder in their original text.\r\n\r\n" +
                    "Built-in snippets you deleted come back, and those you edited are restored: your changes to them will be lost. " +
                    "A snippet of yours with the prefix of a built-in one is replaced too. Your other snippets are not touched.\r\n\r\nContinue?",
                    "SQL Prompter", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Warning,
                    System.Windows.Forms.MessageBoxDefaultButton.Button2) != System.Windows.Forms.DialogResult.Yes)
            {
                return;
            }

            try
            {
                var store = new SqlPrompter.Core.Snippets.SnippetStore(SnippetService.Folder);
                var result = new SqlPrompter.Core.Snippets.BuiltInInstaller(store).ResetAll();
                SnippetService.Reload();
                Log.Write("Snippets: reset the built-in snippets in " + store.Folder + " (" + result.Restored + " restored, " + result.Added + " added).");
                System.Windows.Forms.MessageBox.Show(owner, result.Restored + " built-in snippets restored and " + result.Added + " added in " + store.Folder + ".", "SQL Prompter");
            }
            catch (Exception ex)
            {
                Log.Error("Resetting the built-in snippets failed", ex);
                System.Windows.Forms.MessageBox.Show(owner, "Resetting the built-in snippets failed: " + ex.Message, "SQL Prompter", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            }
        }

        /// <summary>Forgets which suggestions the user chose how often (a button of the settings window).</summary>
        internal static void ResetUsage(System.Windows.Forms.IWin32Window owner)
        {
            if (System.Windows.Forms.MessageBox.Show(owner, "Forget which suggestions you chose how often? The list goes back to its plain order.", "SQL Prompter",
                    System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question, System.Windows.Forms.MessageBoxDefaultButton.Button2) == System.Windows.Forms.DialogResult.Yes)
            {
                UsageService.Reset();
            }
        }

        private static bool AskYesNo(string text) =>
            System.Windows.Forms.MessageBox.Show(text, "SQL Prompter", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question, System.Windows.Forms.MessageBoxDefaultButton.Button2) == System.Windows.Forms.DialogResult.Yes;
        /// <summary>
        /// Opens the suggestion list at the caret (Ctrl+Space). The key (Edit.CompleteWord) does not reach the command handlers of the SQL editor and a
        /// session started from outside never asks our source for items (#144), so Ctrl+Space is bound to this command and the list is run by
        /// <see cref="InvokedList"/>, which uses the same source, presenter and commit code.
        /// </summary>
        private void ShowSuggestions()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (ActiveEditor.GetView() is Microsoft.VisualStudio.Text.Editor.IWpfTextView view)
            {
                InvokedList.Open(view);
            }
        }
        /// <summary>
        /// Ctrl+Left / Ctrl+Right: Ctrl+Left switches the list to the column picker (our own list, or the editor's list where columns are picked, which is
        /// replaced by ours), Ctrl+Right back to all suggestions. The SDK has no command arguments for these keys, so they are bound to hidden commands;
        /// where no list is involved the command does what the key did before (Edit.WordPrevious, Edit.WordNext).
        /// </summary>
        private void PickerKey(bool left)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (ActiveEditor.GetView() is Microsoft.VisualStudio.Text.Editor.IWpfTextView view)
                {
                    var list = InvokedList.Of(view);
                    if (list != null && list.IsOpen)
                    {
                        if (list.OnKey(left ? System.Windows.Input.Key.Left : System.Windows.Input.Key.Right))
                        {
                            return;
                        }
                    }
                    else if (left)
                    {
                        var components = (Microsoft.VisualStudio.ComponentModelHost.IComponentModel)GetGlobalService(typeof(Microsoft.VisualStudio.ComponentModelHost.SComponentModel));
                        var broker = components.GetService<Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.IAsyncCompletionBroker>();
                        var session = broker.GetSession(view);
                        if (session != null && InvokedList.CanPick(view))
                        {
                            session.Dismiss();
                            InvokedList.Open(view, picker: true);
                            return;
                        }
                    }
                }

                if (MoveByWordPart(left, extend: false))
                {
                    return;
                }

                if (SsmsCompatibility.Has(SqlPrompter.Core.Compatibility.SsmsFeature.WordKeys))
                {
                    var dte = (EnvDTE.DTE)GetGlobalService(typeof(EnvDTE.DTE));
                    dte.ExecuteCommand(left ? "Edit.WordPrevious" : "Edit.WordNext");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Switching the suggestion list failed", ex);
            }
        }


        /// <summary>Ctrl+Shift+Left / Ctrl+Shift+Right (#597): extend the selection by a part of a CamelCase name, else by a word as before.</summary>
        private void ExtendByWordPart(bool left)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (MoveByWordPart(left, extend: true))
                {
                    return;
                }

                var dte = (EnvDTE.DTE)GetGlobalService(typeof(EnvDTE.DTE));
                dte.ExecuteCommand(left ? "Edit.WordPreviousExtend" : "Edit.WordNextExtend");
            }
            catch (Exception ex)
            {
                Log.Error("Extending the selection by a word failed", ex);
            }
        }

        /// <summary>Moves the caret to the next or previous part of the name at the caret when the option is on (#597); false when it does not apply.</summary>
        private static bool MoveByWordPart(bool left, bool extend)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!SettingsService.Current.Behavior.CamelCaseWordMoves || !(ActiveEditor.GetView() is Microsoft.VisualStudio.Text.Editor.IWpfTextView view))
            {
                return false;
            }

            var caret = view.Caret.Position.BufferPosition;
            var line = caret.GetContainingLine();
            var column = caret.Position - line.Start.Position;
            var text = line.GetText();
            var target = left ? SqlPrompter.Core.Editing.WordParts.Previous(text, column) : SqlPrompter.Core.Editing.WordParts.Next(text, column);
            if (target == null)
            {
                return false;
            }

            var point = new Microsoft.VisualStudio.Text.SnapshotPoint(caret.Snapshot, line.Start.Position + target.Value);
            if (extend)
            {
                var anchor = view.Selection.IsEmpty ? new Microsoft.VisualStudio.Text.VirtualSnapshotPoint(caret) : view.Selection.AnchorPoint;
                view.Selection.Select(anchor, new Microsoft.VisualStudio.Text.VirtualSnapshotPoint(point));
            }
            else
            {
                view.Selection.Clear();
            }

            view.Caret.MoveTo(point);
            view.Caret.EnsureVisible();
            return true;
        }

        /// <summary>
        /// Ctrl+Up / Ctrl+Down: the previous or the next category of the shown suggestion list (#588). Where no list with categories is shown the command
        /// does what the key did before (Edit.ScrollLineUp, Edit.ScrollLineDown).
        /// </summary>
        private void CategoryKey(int step)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (ActiveEditor.GetView() is Microsoft.VisualStudio.Text.Editor.IWpfTextView view &&
                    view.Properties.TryGetProperty(typeof(SqlCompletionPresenter), out SqlCompletionPresenter presenter) && presenter.CycleCategory(step))
                {
                    return;
                }

                var dte = (EnvDTE.DTE)GetGlobalService(typeof(EnvDTE.DTE));
                dte.ExecuteCommand(step < 0 ? "Edit.ScrollLineUp" : "Edit.ScrollLineDown");
            }
            catch (Exception ex)
            {
                Log.Error("Switching the suggestion category failed", ex);
            }
        }

        private void OpenLog()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                VsShellUtilities.OpenDocument(this, Log.FilePath);
            }
            catch (Exception ex)
            {
                Log.Error("Opening the log failed", ex);
            }
        }
    }
}
