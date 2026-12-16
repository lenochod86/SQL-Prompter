using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Windows.Input;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlPrompter.Core.Completion;

namespace SqlPrompter.Ssms
{
    /// <summary>The suggestions for the place of the caret, built by <see cref="SqlCompletionSource.BuildForInvoke"/>.</summary>
    internal sealed class InvokedSuggestions
    {
        public InvokedSuggestions(ImmutableArray<CompletionItem> items, ITrackingSpan span, bool softSelection, ColumnPicker picker, SuggestionOptions options, SqlCompletionSource source)
        {
            Items = items;
            Span = span;
            SoftSelection = softSelection;
            Picker = picker;
            Options = options;
            Source = source;
        }

        public ImmutableArray<CompletionItem> Items { get; }

        /// <summary>The text typed so far that the chosen item replaces.</summary>
        public ITrackingSpan Span { get; }

        /// <summary>Where the user probably types a name of their own: Enter keeps what was typed, only Tab inserts the suggestion.</summary>
        public bool SoftSelection { get; }

        /// <summary>The columns of the column picker, or null where no columns are picked.</summary>
        public ColumnPicker Picker { get; }

        public SuggestionOptions Options { get; }

        public SqlCompletionSource Source { get; }
    }

    /// <summary>
    /// The suggestion list that SQL Prompter runs itself, opened by Ctrl+Space (or the menu command Show Suggestions) and by Ctrl+Left in the editor's own
    /// list where columns are picked. The editor's completion session does not work for a list that is started from outside the typing path (its source is
    /// never asked for items, #144), so this controller does what the session would: it asks our source for the items, filters them, shows them in the same
    /// popup (<see cref="SqlCompletionPresenter"/>), moves the selection with the keys and inserts the chosen item with the same commit code
    /// (<see cref="SqlCommitManager.Commit"/>). It has two modes: the normal list, and the column picker (check boxes, Space checks a column, Tab inserts
    /// the checked ones, #176). In the normal list a typed letter hands over to the editor's own session (it starts by itself on typing), so the
    /// normal list only covers the moment between the key and the first typed character; in the picker typing filters the columns.
    /// </summary>
    internal sealed class InvokedList
    {
        private readonly IWpfTextView view;
        private readonly SqlCompletionPresenter presenter;
        private readonly SqlCompletionSource source;
        private InvokedSuggestions suggestions;
        private List<CompletionItemWithHighlight> shown = new List<CompletionItemWithHighlight>();
        private int selected;
        private bool refreshing;
        private bool deleted;

        // The item that was selected when the items were replaced (a lazy load finished, #517): it stays selected when the new items still have it.
        private string keepSelected;

        /// <summary>The user has chosen an item with Up or Down since the text last changed, so a list with soft selection now commits it with Enter.</summary>
        private bool chosen;

        private bool IsSoft => suggestions.SoftSelection && !chosen && !pickerMode;

        // The column picker.
        private bool pickerMode;

        /// <summary>The category the list is narrowed to (#588); back to All when the list closes.</summary>
        private SuggestionCategory category;
        private readonly HashSet<CompletionItem> checkedItems = new HashSet<CompletionItem>();
        private readonly Dictionary<CompletionItem, PickerColumn> columnOf = new Dictionary<CompletionItem, PickerColumn>();
        private List<CompletionItem> pickerItems = new List<CompletionItem>();
        private CompletionItem nonAggregatedItem;

        private InvokedList(IWpfTextView view, SqlCompletionPresenter presenter, SqlCompletionSource source)
        {
            this.view = view;
            this.presenter = presenter;
            this.source = source;
            // The keys come from the command handlers (InvokedListCommands: SSMS does not give the editor's WPF key events to us); the text and the
            // caret are watched here to filter again after Backspace, Delete or a caret move.
            view.TextBuffer.Changed += (s, e) =>
            {
                // A deletion (Backspace, Delete, cut, undo) can change the context, so the items are made again, not only filtered (#352).
                // Only while the list is open: a deletion before it opened (the prefix a snippet replaces) would make the first refresh ask again and
                // put the selection back on the first item (#517).
                if (IsOpen && e.Changes.Any(c => c.NewLength < c.OldLength))
                {
                    deleted = true;
                }

                chosen = false;
                LookAgain();
            };
            view.Caret.PositionChanged += (s, e) => LookAgain();
            view.LostAggregateFocus += (s, e) => Close();
            view.Closed += (s, e) => Close();
            presenter.OutsideClicked += (s, e) => Close();
            presenter.CommitRequested += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (IsOpen)
                {
                    if (pickerMode)
                    {
                        Toggle(e.Item);
                    }
                    else
                    {
                        Commit(e.Item, '\t');
                    }
                }
            };
            presenter.CompletionItemSelected += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (IsOpen)
                {
                    var index = shown.FindIndex(x => ReferenceEquals(x.CompletionItem, e.SelectedItem));
                    if (index >= 0 && !IsHeader(shown[index].CompletionItem))
                    {
                        selected = index;
                        Show();
                    }
                }
            };
        }

        internal bool IsOpen => suggestions != null;

        /// <summary>The items are made again at once (after a lazy load has finished), keeping the list, the typed text and the position of the caret (#357).</summary>
        internal void Reload()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            deleted = true;
            LookAgain();
        }

        /// <summary>The list of a view, or null when none was ever opened in it.</summary>
        internal static InvokedList Of(ITextView view) => view.Properties.TryGetProperty(typeof(InvokedList), out InvokedList list) ? list : null;

        private void LookAgain()
        {
            if (IsOpen && !refreshing)
            {
                refreshing = true;
                _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (refreshing)
                    {
                        refreshing = false;
                        Refresh();
                    }
                });
            }
        }

        /// <summary>
        /// The filter that waits for an idle moment runs now: a key that chooses an item must act on the items of the text typed so far. Typed fast,
        /// Space after <c>FROM</c> inserted the first item of the filter for <c>F</c> (a column) and Space after a snippet prefix a keyword (#187).
        /// False when the list closed.
        /// </summary>
        private bool FlushRefresh()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (refreshing)
            {
                refreshing = false;
                Refresh();
            }

            return IsOpen;
        }

        /// <summary>Opens the list at the caret of the view (does nothing where SQL Prompter has no suggestions). <paramref name="picker"/> starts in the column picker.</summary>
        public static void Open(IWpfTextView view, bool picker = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (!SettingsService.Current.Behavior.SuggestionsEnabled)
                {
                    return;
                }

                var list = view.Properties.GetOrCreateSingletonProperty(() => Create(view));
                list?.OpenAtCaret(picker);
            }
            catch (Exception ex)
            {
                Log.Error("Opening the suggestion list failed", ex);
            }
        }

        private static InvokedList Create(IWpfTextView view)
        {
            var presenter = view.Properties.GetOrCreateSingletonProperty(() => new SqlCompletionPresenter(view));
            var source = SqlCompletionSourceProvider.Current?.GetOrCreate(view) as SqlCompletionSource;
            return source == null ? null : new InvokedList(view, presenter, source);
        }

        /// <summary>
        /// Opens the list after a character was typed (the option OwnTypingList): the editor has already inserted it. The items are built off the UI
        /// thread; a result that arrives after more typing is dropped, the newer request wins.
        /// </summary>
        internal static void OpenForTyping(IWpfTextView view, char typed)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var list = view.Properties.GetOrCreateSingletonProperty(() => Create(view));
                if (list != null)
                {
                    _ = list.OpenForTypingAsync(typed);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Opening the suggestion list while typing failed", ex);
            }
        }

        private int typingRequest;
        private bool typingMode;

        // The typing request whose items are still being built off the UI thread (0 when none is).
        private int pendingRequest;

        private async System.Threading.Tasks.Task OpenForTypingAsync(char typed)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var request = ++typingRequest;
            pendingRequest = request;
            var snapshot = view.TextSnapshot;
            var caret = view.Caret.Position.BufferPosition;
            InvokedSuggestions built;
            try
            {
                built = await source.BuildForTypingAsync(caret, typed);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (pendingRequest == request)
                {
                    pendingRequest = 0;
                }
            }

            if (request != typingRequest || view.TextSnapshot != snapshot || built == null || built.Items.Length == 0)
            {
                return;
            }

            OpenTyping(built);
        }

        /// <summary>
        /// A key that chooses or moves (Space, Tab, Enter, a comma, an arrow) arrives while the items of the list that typing opens are still being built:
        /// the build is dropped and the list is opened at once on the UI thread, so that the key acts on it as if the user had waited. Without it a
        /// snippet prefix typed fast and followed by Space or Tab was not expanded (#187).
        /// </summary>
        internal void CatchUp()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (IsOpen || pendingRequest == 0)
            {
                return;
            }

            pendingRequest = 0;
            ++typingRequest;
            var built = source.BuildForInvoke(view.Caret.Position.BufferPosition);
            if (built != null && built.Items.Length > 0 && built.Span.GetSpan(view.TextSnapshot).Length > 0)
            {
                OpenTyping(built);
            }
        }

        /// <summary>Esc before the list that typing is opening has appeared: it does not appear.</summary>
        internal void CancelPending()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (pendingRequest != 0)
            {
                pendingRequest = 0;
                ++typingRequest;
            }
        }

        private void OpenTyping(InvokedSuggestions built)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Close();
            suggestions = built;
            typingMode = true;
            selected = 0;
            pickerMode = false;
            BuildPickerItems();
            Filter();
            if (shown.Count == 0)
            {
                suggestions = null;
                return;
            }

            presenter.Show();
            Show();
            // An editor's session whose list was shown before is hidden by ours now: it must not take a later Enter (#573).
            SqlCompletionPresenter.DismissStaleSession(view, SqlCompletionSourceProvider.Current?.Broker, "the list of SQL Prompter");
        }

        private void OpenAtCaret(bool picker)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Close();
            var caret = view.Caret.Position.BufferPosition;
            var built = source.BuildForInvoke(caret);
            if (built == null || built.Items.Length == 0)
            {
                return;
            }

            DismissEditorSession();
            suggestions = built;
            selected = 0;
            pickerMode = picker && built.Picker != null;
            BuildPickerItems();
            Filter();
            if (shown.Count == 0)
            {
                suggestions = null;
                return;
            }

            presenter.Show();
            Show();
        }

        /// <summary>
        /// The editor's own completion session that is still alive (the one of the snippet prefix, #517) is dismissed when our list opens. It shares the
        /// popup with our list: left alive, it showed its own items over ours, and after our list closed on a typed letter it went on filtering while
        /// the popup stayed hidden, so Enter inserted its selected (first) item that the user never saw.
        /// </summary>
        private void DismissEditorSession()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var session = SqlCompletionSourceProvider.Current?.Broker?.GetSession(view);
            if (session != null && !session.IsDismissed)
            {
                Log.Write("The editor's completion session is dismissed: the suggestion list of SQL Prompter opens.");
                session.Dismiss();
            }
        }

        /// <summary>The key that committed, for the log.</summary>
        internal static string KeyName(char typedChar)
        {
            switch (typedChar)
            {
                case '\n':
                case '\r': return "Enter";
                case '\t': return "Tab";
                case '\0': return "mouse";
                case ' ': return "Space";
                default: return "'" + typedChar + "'";
            }
        }

        /// <summary>Whether the column picker is offered at the caret of the view (the caret stands where columns are picked and they are known).</summary>
        internal static bool CanPick(IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var list = view.Properties.GetOrCreateSingletonProperty(() => Create(view));
                return list != null && list.source.BuildForInvoke(view.Caret.Position.BufferPosition)?.Picker != null;
            }
            catch (Exception ex)
            {
                Log.Error("Looking for the column picker failed", ex);
                return false;
            }
        }

        private void BuildPickerItems()
        {
            pickerItems = new List<CompletionItem>();
            columnOf.Clear();
            checkedItems.Clear();
            nonAggregatedItem = null;
            var picker = suggestions.Picker;
            if (picker == null)
            {
                return;
            }

            if (picker.Clause == ColumnClause.GroupBy && picker.NonAggregated.Count > 0)
            {
                nonAggregatedItem = suggestions.Source.PickerNonAggregated(picker.NonAggregatedText(suggestions.Options));
                pickerItems.Add(nonAggregatedItem);
            }

            var several = picker.Columns.Select(c => c.Group).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
            string group = null;
            foreach (var column in picker.Ordered(SettingsService.Current.Behavior.PickerTableOrder))
            {
                if (several && !string.Equals(group, column.Group, StringComparison.OrdinalIgnoreCase))
                {
                    group = column.Group;
                    pickerItems.Add(suggestions.Source.PickerHeader(group, column.Owner));
                }

                var item = suggestions.Source.PickerItem(column);
                columnOf[item] = column;
                pickerItems.Add(item);
            }
        }

        private static bool IsHeader(CompletionItem item) => item.Properties.ContainsProperty(SqlCompletionSource.PickerHeaderKey);

        /// <summary>The items that match the typed text, the ones that start with it first, in the order of the sort text.</summary>
        private void Filter()
        {
            var typed = TypedText();
            if (pickerMode)
            {
                FilterPicker(typed);
                return;
            }

            var loose = SettingsService.Current.Behavior.LooseMatching;
            var inCategory = SuggestionCategories.Filter(suggestions.Items, ActiveCategory(), SqlCompletionSource.CategoryOf);
            var matches = ListOrdering.Filter(inCategory, typed, i => i.FilterText, loose, SqlCompletionSource.StaysFirst);
            shown = matches.Select(i => new CompletionItemWithHighlight(i, Highlight(i, typed))).ToList();
            selected = Math.Min(selected, Math.Max(0, shown.Count - 1));
            if (keepSelected != null)
            {
                var kept = shown.FindIndex(x => x.CompletionItem.InsertText == keepSelected);
                keepSelected = null;
                if (kept >= 0)
                {
                    selected = kept;
                }
            }
        }

        /// <summary>The picker keeps the order of the sources; a heading stays while a column below it matches.</summary>
        private void FilterPicker(string typed)
        {
            var list = new List<CompletionItemWithHighlight>();
            CompletionItem header = null;
            foreach (var item in pickerItems)
            {
                if (IsHeader(item))
                {
                    header = item;
                    continue;
                }

                if (item != nonAggregatedItem && !ListOrdering.Matches(item.FilterText, typed, SettingsService.Current.Behavior.LooseMatching))
                {
                    continue;
                }

                if (header != null)
                {
                    list.Add(new CompletionItemWithHighlight(header));
                    header = null;
                }

                list.Add(new CompletionItemWithHighlight(item, Highlight(item, typed)));
            }

            shown = list;
            if (selected >= shown.Count || selected < 0 || IsHeader(shown[selected].CompletionItem))
            {
                selected = FirstSelectable();
            }
        }

        private int FirstSelectable()
        {
            var index = shown.FindIndex(x => !IsHeader(x.CompletionItem));
            return index < 0 ? 0 : index;
        }

        private static ImmutableArray<Span> Highlight(CompletionItem item, string typed)
        {
            // The characters of the name that the typed text picked (a prefix, a part, the humps or words, or just the characters in order).
            var match = typed.Length == 0 ? null : NameMatcher.Match(item.DisplayText, typed, SettingsService.Current.Behavior.LooseMatching);
            if (match == null)
            {
                return ImmutableArray<Span>.Empty;
            }

            return match.Runs().Select(run => new Span(run.Key, run.Value)).ToImmutableArray();
        }

        private string TypedText()
        {
            var span = suggestions.Span.GetSpan(view.TextSnapshot);
            return span.GetText();
        }

        private void Show()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            presenter.CheckedItems = pickerMode ? checkedItems : null;
            presenter.SetFooter(CreateFooter());
            presenter.SetCategories(pickerMode ? new SuggestionCategory[0] : OfferedCategories(), ActiveCategory(), ChooseCategory);
            presenter.Present(shown, shown, selected, IsSoft, false, null, false, suggestions.Span);
        }

        private IReadOnlyList<SuggestionCategory> OfferedCategories() => SuggestionCategories.Offered(suggestions.Items, SqlCompletionSource.CategoryOf);

        private SuggestionCategory ActiveCategory() => SuggestionCategories.Effective(OfferedCategories(), category);

        /// <summary>A category button or Ctrl+Up / Ctrl+Down: the list shows the items of the category, the first one selected.</summary>
        private void ChooseCategory(SuggestionCategory chosen)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (suggestions == null || pickerMode)
            {
                return;
            }

            category = chosen;
            selected = 0;
            Filter();
            Show();
        }

        private ListFooter CreateFooter()
        {
            var behavior = SettingsService.Current.Behavior;
            var available = suggestions.Picker != null;
            var footer = new ListFooter
            {
                PickerAvailable = available,
                PickerMode = pickerMode,
                TableOrder = behavior.PickerTableOrder,
                ShowPicker = () => { ThreadHelper.ThrowIfNotOnUIThread(); SwitchMode(true); },
                ShowAll = () => { ThreadHelper.ThrowIfNotOnUIThread(); SwitchMode(false); },
                SelectAll = SelectAll,
                TableOrderChanged = SetTableOrder,
            };
            if (pickerMode)
            {
                footer.Hint = "Space: select columns, Tab: insert selected";
            }
            else if (available && behavior.ShowColumnPickerHint)
            {
                footer.Hint = "Ctrl+Left: column picker";
                footer.HideHint = HideHint;
            }

            return footer;
        }

        private void HideHint()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var settings = SettingsService.Current.Clone();
            settings.Behavior.ShowColumnPickerHint = false;
            SettingsService.Update(settings);
            Show();
        }

        private void SetTableOrder(bool tableOrder)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var settings = SettingsService.Current.Clone();
            settings.Behavior.PickerTableOrder = tableOrder;
            SettingsService.Update(settings);
            var keep = checkedItems.Select(i => columnOf.TryGetValue(i, out var c) ? c : null).Where(c => c != null).ToList();
            var includeNonAggregated = nonAggregatedItem != null && checkedItems.Contains(nonAggregatedItem);
            BuildPickerItems();
            foreach (var pair in columnOf.Where(p => keep.Any(k => k.InsertText == p.Value.InsertText && k.Group == p.Value.Group)))
            {
                checkedItems.Add(pair.Key);
            }

            if (includeNonAggregated && nonAggregatedItem != null)
            {
                checkedItems.Add(nonAggregatedItem);
            }

            Filter();
            Show();
        }

        /// <summary>Switches between the normal list and the column picker (Ctrl+Left, Ctrl+Right and the tabs of the status bar).</summary>
        internal void SwitchMode(bool picker)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!IsOpen || picker == pickerMode || (picker && suggestions.Picker == null))
            {
                return;
            }

            pickerMode = picker;
            selected = 0;
            Filter();
            Show();
        }

        private void SelectAll()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var entry in shown.Where(x => !IsHeader(x.CompletionItem) && x.CompletionItem != nonAggregatedItem))
            {
                checkedItems.Add(entry.CompletionItem);
            }

            Show();
        }

        private void Toggle(CompletionItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (IsHeader(item))
            {
                return;
            }

            if (!checkedItems.Remove(item))
            {
                checkedItems.Add(item);
            }

            Show();
        }

        private void Close()
        {
            if (suggestions == null)
            {
                return;
            }

            suggestions = null;
            chosen = false;
            typingMode = false;
            category = SuggestionCategory.All;
            pickerMode = false;
            presenter.CheckedItems = null;
            ThreadHelper.ThrowIfNotOnUIThread();
            presenter.SetFooter(null);
            presenter.SetCategories(new SuggestionCategory[0], SuggestionCategory.All, null);
            presenter.Close();
        }

        /// <summary>A navigation or choosing key; returns true when the list used it (the editor must not).</summary>
        internal bool OnKey(Key key)
        {
            if (!IsOpen)
            {
                return false;
            }

            var handled = false;
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (!FlushRefresh())
                {
                    return false;
                }

                switch (key)
                {
                    case Key.Down: Move(1); handled = true; break;
                    case Key.Up: Move(-1); handled = true; break;
                    case Key.PageDown: Move(SqlCompletionPresenter.VisibleRows); handled = true; break;
                    case Key.PageUp: Move(-SqlCompletionPresenter.VisibleRows); handled = true; break;
                    case Key.Escape: Close(); handled = true; break;
                    case Key.Left:
                        // Ctrl+Left
                        if (suggestions.Picker != null)
                        {
                            SwitchMode(true);
                            handled = true;
                        }

                        break;
                    case Key.Right:
                        // Ctrl+Right
                        if (pickerMode)
                        {
                            SwitchMode(false);
                            handled = true;
                        }

                        break;
                    case Key.Tab:
                        if (pickerMode)
                        {
                            InsertChecked();
                            handled = true;
                        }
                        else if (shown.Count > 0)
                        {
                            Commit(shown[selected].CompletionItem, '\t');
                            handled = true;
                        }

                        break;
                    case Key.Enter:
                        if (pickerMode)
                        {
                            InsertChecked();
                            handled = true;
                        }
                        else if (IsSoft || shown.Count == 0)
                        {
                            Close();
                        }
                        else
                        {
                            Commit(shown[selected].CompletionItem, '\n');
                            handled = true;
                        }

                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Handling a key in the suggestion list failed", ex);
                Close();
            }

            return handled;
        }

        /// <summary>
        /// A typed letter: the editor inserts it and the list filters again (the typed text is part of its span); in the picker Space checks a column
        /// and letters filter. Another character ends the picking or inserts the selected item.
        /// </summary>
        internal bool OnTypedChar(char c)
        {
            if (!IsOpen)
            {
                return false;
            }

            var handled = false;
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var wordChar = char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#';
                if (!wordChar && !FlushRefresh())
                {
                    return false;
                }

                if (pickerMode)
                {
                    if (c == ' ')
                    {
                        if (shown.Count > 0 && !IsHeader(shown[selected].CompletionItem))
                        {
                            Toggle(shown[selected].CompletionItem);
                        }

                        return true;
                    }

                    if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#')
                    {
                        return false;
                    }

                    // Any other character ends the picking; it is typed as usual.
                    Close();
                    return false;
                }

                if (typingMode && wordChar)
                {
                    // The list that was opened by typing stays and filters (the editor inserts the character).
                    return false;
                }

                if (!wordChar && IsSoft && shown.Count > 0 && c == ' ' && SettingsService.Current.Behavior.CommitOnSpace)
                {
                    var softResult = SoftSpace();
                    if (softResult.HasValue)
                    {
                        return softResult.Value;
                    }
                }

                if (wordChar || IsSoft || shown.Count == 0)
                {
                    Close();
                    return false;
                }

                var result = Commit(shown[selected].CompletionItem, c);
                handled = result.Behavior.HasFlag(CommitBehavior.SuppressFurtherTypeCharCommandHandlers);
            }
            catch (Exception ex)
            {
                Log.Error("Handling a typed character in the suggestion list failed", ex);
                Close();
            }

            return handled;
        }

        /// <summary>
        /// Space in a list with soft selection (it opened where an alias may be typed). The list may have opened before the word that is typed now: when
        /// the place of the caret is no longer one for a name of the user's own (<c>FROM t AS a WH|</c>), Space inserts the selected item as in any other
        /// list. Otherwise the rules of the editor's list apply (#442): a snippet prefix typed in full expands, a keyword (or the start of one) is inserted
        /// and the space typed. Null when Space just ends the list.
        /// </summary>
        private bool? SoftSpace()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var typed = TypedText();
            if (typed.Length == 0)
            {
                return null;
            }

            var fresh = source.BuildForInvoke(view.Caret.Position.BufferPosition);
            if (fresh != null && !fresh.SoftSelection)
            {
                var result = Commit(shown[selected].CompletionItem, ' ');
                return result.Behavior.HasFlag(CommitBehavior.SuppressFurtherTypeCharCommandHandlers);
            }

            var snippet = shown.Select(x => x.CompletionItem).FirstOrDefault(i =>
                i.Properties.ContainsProperty(SqlCompletionSource.SnippetKey) &&
                (string.Equals(i.InsertText, typed, StringComparison.OrdinalIgnoreCase) || string.Equals(i.DisplayText, typed, StringComparison.OrdinalIgnoreCase)));
            if (snippet != null)
            {
                var result = Commit(snippet, ' ');
                return result.Behavior.HasFlag(CommitBehavior.SuppressFurtherTypeCharCommandHandlers);
            }

            var keyword = shown.Select(x => x.CompletionItem).FirstOrDefault(i =>
                i.Properties.TryGetProperty(SqlCompletionSource.KindKey, out SuggestionKind kind) && kind == SuggestionKind.Keyword && SoftSpaceCommit.Commits(typed, i.InsertText));
            if (keyword == null)
            {
                return null;
            }

            // The keyword in the casing of the list; the space is typed as usual so that the list of the next place opens.
            var span = suggestions.Span;
            Close();
            var buffer = view.TextBuffer;
            var target = span.GetSpan(buffer.CurrentSnapshot);
            buffer.Replace(target, keyword.InsertText);
            view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, target.Start.Position + keyword.InsertText.Length));
            return false;
        }

        private void Move(int step)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (shown.Count == 0)
            {
                return;
            }

            // In a list with soft selection the first Up or Down makes a real selection: Down the first item, Up the last (#557).
            var arrow = step == 1 || step == -1;
            var from = arrow && IsSoft ? -1 : selected;
            var index = ListNavigation.Step(shown.Count, from, step, i => IsHeader(shown[i].CompletionItem));
            if (index < 0)
            {
                return;
            }

            chosen |= arrow;
            selected = index;
            Show();
        }

        /// <summary>After Backspace, Delete or a caret move: close when the caret left the typed text, otherwise filter again.</summary>
        private void Refresh()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!IsOpen)
            {
                return;
            }

            if (deleted)
            {
                deleted = false;
                if (!pickerMode && !AskAgain())
                {
                    Close();
                    return;
                }
            }

            var span = suggestions.Span.GetSpan(view.TextSnapshot);
            var caret = view.Caret.Position.BufferPosition.Position;
            if (caret < span.Start.Position || caret > span.End.Position)
            {
                Close();
                return;
            }

            Filter();
            if (shown.Count == 0)
            {
                Close();
                return;
            }

            Show();
        }

        /// <summary>
        /// After a deletion the context at the caret is analyzed again and the items replaced when they differ from those of the open list (an
        /// unchanged context keeps the list, so it does not flicker). False when the new position has no suggestions.
        /// </summary>
        private bool AskAgain()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var fresh = source.BuildForInvoke(view.Caret.Position.BufferPosition);
            if (fresh == null || fresh.Items.Length == 0)
            {
                return false;
            }

            // The display text counts too: the row that says "Loading..." is replaced by the one that says why the load failed (#470).
            if (!fresh.Items.Select(i => i.InsertText + "\u0000" + i.DisplayText).SequenceEqual(suggestions.Items.Select(i => i.InsertText + "\u0000" + i.DisplayText)))
            {
                keepSelected = selected < shown.Count ? shown[selected].CompletionItem.InsertText : null;
                suggestions = fresh;
                selected = 0;
                BuildPickerItems();
            }

            return true;
        }

        /// <summary>Inserts the item in place of the typed text and closes the list.</summary>
        private CommitResult Commit(CompletionItem item, char typedChar)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var span = suggestions.Span;
            Close();
            // No editor's session may outlive the commit behind the text inserted now: it would replace it with its own item on the next Enter (#573).
            DismissEditorSession();
            Log.Write("The list of SQL Prompter commits '" + item.DisplayText + "' (" + KeyName(typedChar) + ").");
            var buffer = view.TextBuffer;
            var result = SqlCommitManager.Commit(view, span, buffer, item, typedChar);
            if (!result.IsHandled)
            {
                // The editor's default commit: the text of the item replaces the typed text and the caret goes behind it.
                var target = span.GetSpan(buffer.CurrentSnapshot);
                buffer.Replace(target, item.InsertText);
                view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, target.Start.Position + item.InsertText.Length));
                return new CommitResult(isHandled: true, CommitBehavior.None);
            }

            return result;
        }

        /// <summary>
        /// Inserts the checked columns (the one that is selected when none is checked) as a list laid out by the formatting style, in place of the typed
        /// text. "All non-aggregated columns" comes first and the columns it already contains are not repeated.
        /// </summary>
        private void InsertChecked()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var picker = suggestions.Picker;
            var options = suggestions.Options;
            var chosen = checkedItems.ToList();
            if (chosen.Count == 0 && shown.Count > 0 && !IsHeader(shown[selected].CompletionItem))
            {
                chosen.Add(shown[selected].CompletionItem);
            }

            var texts = new List<string>();
            if (nonAggregatedItem != null && chosen.Remove(nonAggregatedItem))
            {
                texts.AddRange(picker.NonAggregated);
            }

            var columns = chosen.Where(columnOf.ContainsKey).Select(i => columnOf[i]).ToList();
            var ordered = picker.Ordered(SettingsService.Current.Behavior.PickerTableOrder).Where(columns.Contains).Select(c => c.InsertText);
            texts.AddRange(ordered.Where(t => !texts.Contains(t, StringComparer.OrdinalIgnoreCase)));
            var span = suggestions.Span;
            Close();
            DismissEditorSession();
            if (texts.Count == 0)
            {
                return;
            }

            Log.Write("The column picker inserts " + texts.Count + " column(s).");

            var text = FormattedList.Join(texts, options.Editor.LinePrefix, options.Editor);
            var buffer = view.TextBuffer;
            var target = span.GetSpan(buffer.CurrentSnapshot);
            buffer.Replace(target, text);
            view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, target.Start.Position + text.Length));
        }
    }
}
