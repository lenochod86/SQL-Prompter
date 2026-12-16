using System;
using Microsoft.VisualStudio.Text;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// Our own completion list (research #61). Each row shows the kind icon, the name with the typed text in bold,
    /// a detail (column type) after it and the suffix (alias, schema) on the right.
    /// Only <see cref="SqlCompletionPresenter.VisibleRows"/> rows exist, whatever the number of items, so thousands of items stay cheap.
    /// </summary>
    [Export(typeof(ICompletionPresenterProvider))]
    [Name("SqlPrompter.Presenter")]
    [ContentType(SqlContentType.Name)]
    [Order(Before = "default")]
    internal sealed class SqlCompletionPresenterProvider : ICompletionPresenterProvider
    {
        public CompletionPresenterOptions Options { get; } = new CompletionPresenterOptions(SqlCompletionPresenter.VisibleRows);

        public ICompletionPresenter GetOrCreate(ITextView textView) =>
            textView.Properties.GetOrCreateSingletonProperty(() => new SqlCompletionPresenter((IWpfTextView)textView));
    }

    /// <summary>
    /// The status bar of the list when SQL Prompter runs the list itself (<see cref="InvokedList"/>): the tabs Column Picker and All Suggestions, in the
    /// picker the Select All button and the table order check box, and a hint. The editor's own session has no footer.
    /// </summary>
    internal sealed class ListFooter
    {
        /// <summary>True while the column picker is shown, false for the normal list.</summary>
        public bool PickerMode { get; set; }

        /// <summary>The tab Column Picker is available (the caret is where columns are picked).</summary>
        public bool PickerAvailable { get; set; }

        public string Hint { get; set; }

        public bool TableOrder { get; set; }

        public Action ShowPicker { get; set; }

        public Action ShowAll { get; set; }

        public Action SelectAll { get; set; }

        public Action HideHint { get; set; }

        public Action<bool> TableOrderChanged { get; set; }
    }

    internal sealed class SqlCompletionPresenter : ICompletionPresenter
    {
        public const int VisibleRows = 12;

        private const double RowHeight = 22;
        private const double GripHeight = 14;
        private const double FooterHeight = 24;
        private const double CategoryHeight = 24;
        private const int MinRows = 4;
        private const int MaxRows = 40;
        private const double MinWidth = 300;
        private const double MaxWidth = 1600;

        /// <summary>Icons are drawn for this background so that they get the colors of the current theme.</summary>
        private static Color BackgroundColor
        {
            get
            {
                var c = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
                return Color.FromArgb(c.A, c.R, c.G, c.B);
            }
        }
        private const double MinListWidth = 420;
        private const double MaxListWidth = 1000;
        private const double DescriptionWidth = 380;
        private const double DefinitionWidth = 640;
        private const int DefinitionLines = 28;

        private readonly IWpfTextView view;
        private readonly Popup popup;
        private readonly Popup descriptionPopup;
        private readonly TextBlock descriptionText;
        private readonly TextBlock definitionText;
        private readonly Grid definitionHeader = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 4, 2) };
        private readonly TextBlock definitionName = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        private DefinitionRef definitionReference;
        private SqlPrompter.Core.Model.ObjectSummary definitionSummary;
        private bool showingSummary;
        private readonly StackPanel definitionTabs = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 4, 4) };
        private readonly Grid summaryGrid = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 8, 6) };
        private Button scriptTab;
        private Button summaryTab;
        private string definitionScript;
        private CompletionItem definitionItem;
        private CompletionItem dbDescriptionItem;
        private string dbDescription;
        private SqlPrompter.Metadata.ObjectDescriptions dbDescriptions;
        private DispatcherTimer definitionTimer;
        private readonly StackPanel rowPanel = new StackPanel();
        private readonly ScrollBar scrollBar;
        private readonly List<Row> rows = new List<Row>();
        private object lastItemList;
        private IReadOnlyList<CompletionItemWithHighlight> items = new CompletionItemWithHighlight[0];
        private int offset;
        private int selected = -1;
        private bool soft;
        private bool updatingScrollBar;
        private Row suggestionRow;
        private bool showSuggestion;
        private bool suggestionSelected;
        private CompletionItem suggestionItem;
        private double listWidth = MinListWidth;
        private double caretLeft;
        private double placementZoom = 1;
        private int visibleRows = VisibleRows;
        private ITrackingSpan lastSpan;
        private int chosenRows = VisibleRows;
        private double widthSetting;
        private double dragRows;
        private double dragWidth;
        private readonly Grid listGrid;
        private readonly StackPanel footerPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(4, 1, 20, 1), Visibility = Visibility.Collapsed };
        private ListFooter footer;
        private readonly StackPanel categoryPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 20, 1), Visibility = Visibility.Collapsed };
        private IReadOnlyList<SqlPrompter.Core.Completion.SuggestionCategory> categoriesOffered = new SqlPrompter.Core.Completion.SuggestionCategory[0];
        private SqlPrompter.Core.Completion.SuggestionCategory categoryActive;
        private Action<SqlPrompter.Core.Completion.SuggestionCategory> chooseCategory;

        /// <summary>The items shown with a check box (the column picker); null for a normal list.</summary>
        public HashSet<CompletionItem> CheckedItems { get; set; }

        public SqlCompletionPresenter(IWpfTextView view)
        {
            this.view = view;
            suggestionRow = new Row(this) { IsSuggestion = true };
            suggestionRow.Root.Visibility = Visibility.Collapsed;
            rowPanel.Children.Add(suggestionRow.Root);
            for (var i = 0; i < MaxRows; i++)
            {
                var row = new Row(this);
                rows.Add(row);
                rowPanel.Children.Add(row.Root);
            }

            ReadSizeSettings();
            kindBrushes = null;
            scrollBar = new ScrollBar { Orientation = Orientation.Vertical, Width = 14, Visibility = Visibility.Collapsed, Focusable = false };
            scrollBar.ValueChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (!updatingScrollBar)
                {
                    offset = (int)Math.Round(scrollBar.Value);
                    Render();
                }
            };

            var grid = new Grid { Width = listWidth, Focusable = false };
            listGrid = grid;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = GripHeight });
            var bottomPanel = new StackPanel { Orientation = Orientation.Vertical };
            bottomPanel.Children.Add(categoryPanel);
            bottomPanel.Children.Add(footerPanel);
            Grid.SetRow(bottomPanel, 1);
            grid.Children.Add(bottomPanel);
            Grid.SetColumn(rowPanel, 0);
            Grid.SetColumn(scrollBar, 1);
            grid.Children.Add(rowPanel);
            grid.Children.Add(scrollBar);
            var grip = CreateGrip();
            Grid.SetRow(grip, 1);
            Grid.SetColumnSpan(grip, 2);
            grid.Children.Add(grip);
            grid.PreviewMouseWheel += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Scroll(e.Delta > 0 ? -3 : 3);
                e.Handled = true;
            };

            popup = CreatePopup(grid);
            PopupWindows.Attach(popup, () => view.VisualElement);
            descriptionText = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = DescriptionWidth, Margin = new Thickness(8, 6, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
            descriptionText.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            definitionText = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(8, 0, 8, 6),
                MaxWidth = DefinitionWidth,
                Visibility = Visibility.Collapsed,
            };
            definitionText.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            definitionName.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            definitionHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            definitionHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            definitionHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var copyButton = HeaderButton("Copy", "Copy the whole script", CopyDefinition);
            var pinButton = HeaderButton("Pin", "Keep the definition in a window of its own", PinDefinition);
            Grid.SetColumn(copyButton, 1);
            Grid.SetColumn(pinButton, 2);
            definitionHeader.Children.Add(definitionName);
            definitionHeader.Children.Add(copyButton);
            definitionHeader.Children.Add(pinButton);
            var detailPanel = new StackPanel();
            detailPanel.Children.Add(descriptionText);
            scriptTab = TabButton("Script", () => SelectTab(false));
            summaryTab = TabButton("Summary", () => SelectTab(true));
            definitionTabs.Children.Add(scriptTab);
            definitionTabs.Children.Add(summaryTab);
            detailPanel.Children.Add(definitionHeader);
            detailPanel.Children.Add(definitionTabs);
            detailPanel.Children.Add(definitionText);
            detailPanel.Children.Add(summaryGrid);
            descriptionPopup = CreatePopup(detailPanel);
            PopupWindows.Attach(descriptionPopup, () => view.VisualElement);
            // The description changes its width with the selected item: it may have to change sides (#564).
            ((FrameworkElement)descriptionPopup.Child).SizeChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (popup.IsOpen)
                {
                    PlaceSideways();
                }
            };
        }

        public event EventHandler<CompletionFilterChangedEventArgs> FiltersChanged;

#pragma warning disable CS0067 // never raised: the session closes the list itself
        public event EventHandler<CompletionClosedEventArgs> CompletionClosed;
#pragma warning restore CS0067

        public event EventHandler<CompletionItemSelectedEventArgs> CompletionItemSelected;

        public event EventHandler<CompletionItemEventArgs> CommitRequested;

        public void Open(IAsyncCompletionSession session, CompletionPresentationViewModel presentation)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ReadSizeSettings();
            kindBrushes = null;
            ownerSession = session;
            session.Properties[ShownKey] = true;
            Update(session, presentation);
            popup.IsOpen = true;
            descriptionPopup.IsOpen = descriptionText.Text.Length > 0;
            StartOutsideWatch();
        }

        public void Update(IAsyncCompletionSession session, CompletionPresentationViewModel presentation)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            CheckedItems = null;
            SetFooter(SessionFooter(session));
            SessionCategories(presentation.Filters);
            Present(presentation.ItemList, presentation.ItemList, presentation.SelectedItemIndex, presentation.UseSoftSelection,
                presentation.DisplaySuggestionItem && presentation.SuggestionItem != null, presentation.SuggestionItem, presentation.SelectSuggestionItem, presentation.ApplicableToSpan);
        }

        /// <summary>
        /// Shows the list in the popup (opens it when it is closed). Used by the editor's completion session (through <see cref="Update"/>) and by the list
        /// that SQL Prompter runs itself (<see cref="InvokedList"/>); the popup does not care who drives it. <paramref name="listKey"/> identifies the
        /// list: while it stays the same object only the selection moves, a new one resets the scroll position and the width.
        /// </summary>
        public void Present(IEnumerable<CompletionItemWithHighlight> list, object listKey, int selectedIndex, bool useSoftSelection, bool displaySuggestionItem,
            CompletionItem suggestion, bool suggestionIsSelected, ITrackingSpan applicableToSpan)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            soft = useSoftSelection;
            if (!ReferenceEquals(lastItemList, listKey))
            {
                lastItemList = listKey;
                items = list.ToList();
                listWidth = widthSetting > 0 ? widthSetting : MeasureWidth(items);
                listGrid.Width = listWidth;
                offset = 0;
                scrollBar.Visibility = items.Count > visibleRows ? Visibility.Visible : Visibility.Collapsed;
                updatingScrollBar = true;
                scrollBar.Minimum = 0;
                scrollBar.Maximum = Math.Max(0, items.Count - visibleRows);
                scrollBar.ViewportSize = visibleRows;
                scrollBar.LargeChange = visibleRows;
                scrollBar.SmallChange = 1;
                updatingScrollBar = false;
            }

            showSuggestion = displaySuggestionItem && suggestion != null;
            suggestionSelected = showSuggestion && suggestionIsSelected;
            selected = suggestionSelected ? -1 : selectedIndex;
            suggestionItem = suggestion;
            EnsureSelectedVisible();
            Render();
            lastSpan = applicableToSpan;
            Position(applicableToSpan);
            if (popup.IsOpen)
            {
                descriptionPopup.IsOpen = descriptionText.Text.Length > 0;
            }
        }

        /// <summary>The status bar of the editor's own list: where columns are picked, the tabs and the hint that lead to the column picker.</summary>
        private ListFooter SessionFooter(IAsyncCompletionSession session)
        {
            if (!session.Properties.TryGetProperty(SqlCompletionSource.PickerAvailableKey, out bool available) || !available)
            {
                return null;
            }

            var shownHint = SettingsService.Current.Behavior.ShowColumnPickerHint;
            return new ListFooter
            {
                PickerAvailable = true,
                Hint = shownHint ? "Ctrl+Left: column picker" : null,
                HideHint = shownHint ? new Action(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    var settings = SettingsService.Current.Clone();
                    settings.Behavior.ShowColumnPickerHint = false;
                    SettingsService.Update(settings);
                    SetFooter(SessionFooter(session));
                }) : null,
                ShowPicker = () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (InvokedList.CanPick(view))
                    {
                        session.Dismiss();
                        InvokedList.Open(view, picker: true);
                    }
                },
                ShowAll = () => { },
            };
        }

        /// <summary>Sets what the status bar shows (null for none) and draws it.</summary>
        public void SetFooter(ListFooter value)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            footer = value;
            footerPanel.Children.Clear();
            footerPanel.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            if (value == null)
            {
                return;
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            footerPanel.Children.Add(row);
            if (value.PickerAvailable)
            {
                row.Children.Add(FooterButton("Column Picker", value.PickerMode, () => value.ShowPicker?.Invoke()));
                row.Children.Add(FooterButton("All Suggestions", !value.PickerMode, () => value.ShowAll?.Invoke()));
            }

            if (value.PickerMode)
            {
                row.Children.Add(FooterButton("Select All", false, () => value.SelectAll?.Invoke()));
                var order = new CheckBox { Content = "List in table order", IsChecked = value.TableOrder, Focusable = false, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                order.SetResourceReference(Control.ForegroundProperty, VsBrushes.ToolWindowTextKey);
                order.Click += (s, e) => value.TableOrderChanged?.Invoke(order.IsChecked == true);
                row.Children.Add(order);
            }

            if (!string.IsNullOrEmpty(value.Hint))
            {
                var hintRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                var hint = new TextBlock { Text = value.Hint, FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
                hint.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
                hintRow.Children.Add(hint);
                if (value.HideHint != null)
                {
                    hintRow.Children.Add(FooterButton("x", false, () => value.HideHint()));
                }

                footerPanel.Children.Add(hintRow);
            }
        }

        private static Button FooterButton(string text, bool active, Action click)
        {
            var button = new Button { Content = text, Focusable = false, FontSize = 11, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 0), FontWeight = active ? FontWeights.Bold : FontWeights.Normal };
            button.Click += (s, e) => click();
            return button;
        }

        /// <summary>
        /// Up (-1) or Down (1) in the list of the editor's completion session where the editor would not move: from the first row to the last and back (#557).
        /// The suggestion item, when shown, is the first row. False when the key is left to the editor (a move inside the list, no session).
        /// </summary>
        public bool WrapSelection(int step)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!popup.IsOpen || ownerSession == null || ownerSession.IsDismissed || items.Count == 0)
            {
                return false;
            }

            // With soft selection the editor's Down makes the shown item the selected one; Up goes to the last.
            if (soft && step > 0)
            {
                return false;
            }

            var first = showSuggestion ? 1 : 0;
            var count = items.Count + first;
            var current = soft ? -1 : suggestionSelected ? 0 : selected < 0 ? -1 : selected + first;
            var target = SqlPrompter.Core.Completion.ListNavigation.Step(count, current, step);
            var inside = current >= 0 && target == current + step;
            if (target < 0 || inside)
            {
                return false;
            }

            var isSuggestion = target < first;
            CompletionItemSelected?.Invoke(this, new CompletionItemSelectedEventArgs(isSuggestion ? suggestionItem : items[target - first].CompletionItem, suggestionItemSelected: isSuggestion));
            return true;
        }

        /// <summary>True while the popup is shown.</summary>
        public bool IsOpen => popup.IsOpen;

        /// <summary>Set on an editor's session once its list has been shown.</summary>
        private const string ShownKey = "SqlPrompter.ListShown";

        /// <summary>
        /// Dismisses the editor's completion session of the view when it is a stale one: its list was shown and is no longer on the screen (the popup was
        /// closed, or the list SQL Prompter runs itself took it over). A key that commits (Enter, Tab) must not reach it: it would insert its selected item,
        /// the first one, over the text inserted just before (#573). True when a session was dismissed.
        /// </summary>
        internal static bool DismissStaleSession(ITextView view, IAsyncCompletionBroker broker, string key)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var session = broker?.GetSession(view);
            if (session == null)
            {
                return false;
            }

            var wasShown = session.Properties.TryGetProperty(ShownKey, out bool shown) && shown;
            var shownNow = view.Properties.TryGetProperty(typeof(SqlCompletionPresenter), out SqlCompletionPresenter presenter) &&
                presenter.popup.IsOpen && ReferenceEquals(presenter.ownerSession, session);
            if (!SqlPrompter.Core.Completion.EnterCommitRule.IsStaleSession(session.IsDismissed, wasShown, shownNow))
            {
                return false;
            }

            Log.Write("A stale completion session of the editor (its list is not shown) is dismissed before " + key + " reaches it.");
            session.Dismiss();
            return true;
        }

        /// <summary>Opens the popup for a list given with <see cref="Present"/> (the editor's session opens it through <see cref="Open"/>).</summary>
        /// <summary>The editor colors of the classes a suggestion can take (index = <see cref="SqlPrompter.Core.Snippets.SnippetHighlighter"/> class), read again each time the list opens (#418).</summary>
        private Brush[] kindBrushes;

        private Brush KindBrush(int editorClass)
        {
            if (kindBrushes == null)
            {
                var palette = EditorColors.ByKind();
                kindBrushes = new Brush[palette.Length];
                for (var i = 0; i < palette.Length; i++)
                {
                    var brush = new SolidColorBrush(palette[i]);
                    brush.Freeze();
                    kindBrushes[i] = brush;
                }
            }

            return editorClass < kindBrushes.Length ? kindBrushes[editorClass] : null;
        }

        public void Show()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ReadSizeSettings();
            kindBrushes = null;
            ownerSession = null;
            popup.IsOpen = true;
            descriptionPopup.IsOpen = descriptionText.Text.Length > 0;
            StartOutsideWatch();
        }

        /// <summary>Raised when a click outside the list (and its side popups) or leaving SSMS closes it; the owner of the list drops its own state.</summary>
        public event EventHandler OutsideClicked;

        /// <summary>The editor's completion session that shows the list (null for the list SQL Prompter runs itself).</summary>
        private IAsyncCompletionSession ownerSession;

        private DispatcherTimer outsideTimer;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out System.Drawing.Point point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        /// <summary>
        /// The popups never take the activation (StaysOpen), so WPF does not close them on a click elsewhere. The mouse buttons are therefore polled
        /// (the click itself is not touched: the caret still moves, the tab still switches) and the list closes when a button goes down outside the
        /// list and its side popups, or when another application becomes the foreground window (Alt+Tab, minimize).
        /// </summary>
        private void StartOutsideWatch()
        {
            if (outsideTimer != null)
            {
                return;
            }

            var wasDown = true;
            outsideTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
            outsideTimer.Tick += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (!popup.IsOpen)
                {
                    StopOutsideWatch();
                    return;
                }

                var outside = false;
                var down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
                if (down && !wasDown && GetCursorPos(out var cursor))
                {
                    outside = !Contains(popup, cursor) && !(descriptionPopup.IsOpen && Contains(descriptionPopup, cursor));
                }

                wasDown = down;
                // The query tab was switched, opened or closed: the editor of this list is not on the screen or has lost the keyboard focus (#520). The list never takes the focus itself.
                if (!outside && (!view.VisualElement.IsVisible || !view.HasAggregateFocus))
                {
                    outside = true;
                }

                if (!outside)
                {
                    var foreground = GetForegroundWindow();
                    if (foreground != IntPtr.Zero && GetWindowThreadProcessId(foreground, out var process) != 0 && process != (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
                    {
                        outside = true;
                    }
                }

                if (outside)
                {
                    Log.Write("The suggestion list closes: a click outside it, another application in front or its editor is not visible.");
                    var session = ownerSession;
                    Close();
                    OutsideClicked?.Invoke(this, EventArgs.Empty);
                    if (session != null && !session.IsDismissed)
                    {
                        session.Dismiss();
                    }
                }
            };
            outsideTimer.Start();
        }

        private void StopOutsideWatch()
        {
            outsideTimer?.Stop();
            outsideTimer = null;
        }

        /// <summary>True when the screen point (device pixels) is inside the popup's content.</summary>
        private static bool Contains(Popup target, System.Drawing.Point cursor)
        {
            if (!(target.Child is FrameworkElement child) || !child.IsVisible || PresentationSource.FromVisual(child) == null)
            {
                return false;
            }

            var topLeft = child.PointToScreen(new Point(0, 0));
            var toDevice = PresentationSource.FromVisual(child).CompositionTarget.TransformToDevice;
            var size = toDevice.Transform(new Point(child.ActualWidth, child.ActualHeight));
            return cursor.X >= topLeft.X && cursor.X <= topLeft.X + size.X && cursor.Y >= topLeft.Y && cursor.Y <= topLeft.Y + size.Y;
        }

        public void Close()
        {
            StopOutsideWatch();
            definitionTimer?.Stop();
            definitionItem = null;
            popup.IsOpen = false;
            descriptionPopup.IsOpen = false;
        }

        /// <summary>The category buttons of the editor's own list: one for each filter the item manager offers, and All (no filter selected).</summary>
        private void SessionCategories(System.Collections.Immutable.ImmutableArray<CompletionFilterWithState> filters)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var offered = filters.Select(f => SqlCompletionSource.CategoryOf(f.Filter)).Where(c => c.HasValue).Select(c => c.Value).ToList();
            if (offered.Count > 0)
            {
                offered.Insert(0, SqlPrompter.Core.Completion.SuggestionCategory.All);
            }

            var active = filters.Where(f => f.IsSelected).Select(f => SqlCompletionSource.CategoryOf(f.Filter)).FirstOrDefault(c => c.HasValue) ?? SqlPrompter.Core.Completion.SuggestionCategory.All;
            SetCategories(offered, active, chosen =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var changed = System.Collections.Immutable.ImmutableArray.Create(filters.Select(f => f.WithSelected(SqlCompletionSource.CategoryOf(f.Filter) == chosen)).ToArray());
                FiltersChanged?.Invoke(this, new CompletionFilterChangedEventArgs(changed));
            });
        }

        /// <summary>
        /// Shows the category buttons under the list (#588): <paramref name="offered"/> is empty for none, <paramref name="choose"/> is called with the category
        /// clicked or reached by Ctrl+Up / Ctrl+Down. Used by the editor's list and by the list SQL Prompter runs itself.
        /// </summary>
        public void SetCategories(IReadOnlyList<SqlPrompter.Core.Completion.SuggestionCategory> offered, SqlPrompter.Core.Completion.SuggestionCategory active, Action<SqlPrompter.Core.Completion.SuggestionCategory> choose)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            chooseCategory = choose;
            var same = offered.SequenceEqual(categoriesOffered) && active == categoryActive && categoryPanel.Children.Count > 0;
            categoriesOffered = offered.ToList();
            categoryActive = active;
            categoryPanel.Visibility = offered.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (same)
            {
                return;
            }

            categoryPanel.Children.Clear();
            foreach (var category in offered)
            {
                categoryPanel.Children.Add(CategoryButton(category, category == active));
            }
        }

        /// <summary>Ctrl+Down (1) or Ctrl+Up (-1): the next or the previous category of the shown list. False when the list shows no categories.</summary>
        public bool CycleCategory(int step)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!popup.IsOpen || categoriesOffered.Count == 0 || chooseCategory == null)
            {
                return false;
            }

            chooseCategory(SqlPrompter.Core.Completion.SuggestionCategories.Next(categoriesOffered, categoryActive, step));
            return true;
        }

        private FrameworkElement CategoryButton(SqlPrompter.Core.Completion.SuggestionCategory category, bool active)
        {
            var name = SqlPrompter.Core.Completion.SuggestionCategories.Name(category);
            FrameworkElement content;
            if (category == SqlPrompter.Core.Completion.SuggestionCategory.All)
            {
                var text = new TextBlock { Text = name, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
                text.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
                content = text;
            }
            else
            {
                var icon = SqlCompletionSource.CategoryFilters[category].Image.ImageId;
                var image = new CrispImage { Width = 16, Height = 16, Moniker = new ImageMoniker { Guid = icon.Guid, Id = icon.Id } };
                ImageThemingUtilities.SetImageBackgroundColor(image, BackgroundColor);
                content = image;
            }

            var button = new Border
            {
                Child = content,
                Height = 20,
                MinWidth = 22,
                Padding = new Thickness(2, 1, 2, 1),
                Margin = new Thickness(0, 0, 2, 0),
                BorderThickness = new Thickness(1),
                ToolTip = name + (active ? " (shown)" : string.Empty) + " - Ctrl+Up / Ctrl+Down: previous / next category",
                Cursor = Cursors.Hand,
            };
            void Look(bool over)
            {
                var accent = Row.Rgb(VSColorTheme.GetThemedColor(EnvironmentColors.SystemHighlightColorKey));
                var back = Row.Rgb(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey));
                var text = Row.Rgb(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey));
                button.Background = active || over
                    ? Row.Solid(SqlPrompter.Core.Completion.RowTint.Background(accent, back, text, active ? SqlPrompter.Core.Completion.RowTint.SelectedRatio : SqlPrompter.Core.Completion.RowTint.HoverRatio))
                    : Brushes.Transparent;
                button.BorderBrush = active ? Row.Solid(SqlPrompter.Core.Completion.RowTint.Blend(accent, back, 0.6)) : Brushes.Transparent;
            }

            Look(false);
            button.MouseEnter += (s, e) => Look(true);
            button.MouseLeave += (s, e) => Look(false);
            button.MouseLeftButtonDown += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                e.Handled = true;
                chooseCategory?.Invoke(category);
            };
            return button;
        }

        public void Dispose() => Close();

        private static Popup CreatePopup(UIElement content)
        {
            var border = new Border { BorderThickness = new Thickness(1), Child = content, Focusable = false };
            border.SetResourceReference(Border.BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
            border.SetResourceReference(Border.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            return new Popup { Child = border, AllowsTransparency = false, StaysOpen = true, Focusable = false, Placement = PlacementMode.Relative };
        }

        /// <summary>Width that fits the longest row (estimated from the text lengths), within limits.</summary>
        private static double MeasureWidth(IReadOnlyList<CompletionItemWithHighlight> list)
        {
            double widest = 0;
            foreach (var entry in list)
            {
                var item = entry.CompletionItem;
                item.Properties.TryGetProperty(SqlCompletionSource.DetailKey, out string detail);
                var width = 7.2 * (item.DisplayText.Length + (detail?.Length ?? 0) + 1) + 24 + 6.2 * (item.Suffix?.Length ?? 0);
                widest = Math.Max(widest, width);
            }

            return Math.Max(MinListWidth, Math.Min(MaxListWidth, widest + 70));
        }

        /// <summary>Reads the size the user chose (rows, width; 0 = follows the items) so that a change in the settings window applies to the next list.</summary>
        private void ReadSizeSettings()
        {
            var behavior = SettingsService.Current.Behavior;
            visibleRows = Math.Max(MinRows, Math.Min(MaxRows, behavior.ListRows));
            chosenRows = visibleRows;
            widthSetting = behavior.ListWidth > 0 ? Math.Max(MinWidth, Math.Min(MaxWidth, behavior.ListWidth)) : 0;
            lastItemList = null;
        }

        /// <summary>The grip in the bottom-right corner: dragging changes the number of rows and the width; the size is kept in the settings.</summary>
        private FrameworkElement CreateGrip()
        {
            var thumb = new System.Windows.Controls.Primitives.Thumb
            {
                Cursor = System.Windows.Input.Cursors.SizeNWSE,
                Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Width = 16,
                Height = GripHeight,
                ToolTip = "Drag to resize the list",
                Template = GripTemplate(),
            };
            thumb.DragStarted += (s, e) =>
            {
                dragRows = visibleRows;
                dragWidth = listWidth;
            };
            thumb.DragDelta += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                dragRows += e.VerticalChange / RowHeight;
                dragWidth += e.HorizontalChange;
                visibleRows = Math.Max(MinRows, Math.Min(MaxRows, (int)Math.Round(dragRows)));
                chosenRows = visibleRows;
                widthSetting = Math.Max(MinWidth, Math.Min(MaxWidth, dragWidth));
                listWidth = widthSetting;
                listGrid.Width = listWidth;
                ApplyRows();
                // The list may be above the caret line: keep it off the line (its bottom edge stays) and within the room (#519).
                if (lastSpan != null)
                {
                    Position(lastSpan);
                }
            };
            thumb.DragCompleted += (s, e) =>
            {
                var settings = SettingsService.Current.Clone();
                settings.Behavior.ListRows = visibleRows;
                settings.Behavior.ListWidth = (int)Math.Round(widthSetting);
                SettingsService.Update(settings);
                // The editor keeps the focus: the thumb is not focusable and the popup is not activated.
            };
            return thumb;
        }

        private static ControlTemplate GripTemplate()
        {
            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            var triangle = new FrameworkElementFactory(typeof(System.Windows.Shapes.Polygon));
            triangle.SetValue(System.Windows.Shapes.Polygon.PointsProperty, new PointCollection { new Point(14, 3), new Point(14, 13), new Point(4, 13) });
            triangle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, VsBrushes.ToolWindowBorderKey);
            root.AppendChild(triangle);
            return new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)) { VisualTree = root };
        }

        /// <summary>The number of rows changed while the list is open: scrollbar, offset and the rows shown follow.</summary>
        private void ApplyRows()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            scrollBar.Visibility = items.Count > visibleRows ? Visibility.Visible : Visibility.Collapsed;
            updatingScrollBar = true;
            scrollBar.Maximum = Math.Max(0, items.Count - visibleRows);
            scrollBar.ViewportSize = visibleRows;
            scrollBar.LargeChange = visibleRows;
            updatingScrollBar = false;
            EnsureSelectedVisible();
            Render();
            PlaceSideways();
        }

        /// <summary>
        /// Places the list and the description beside it horizontally (#564): the description right of the list, or left of it when it does not fit
        /// on the screen, never over the list. The offsets are divided by the zoom, which WPF applies to them again.
        /// </summary>
        private void PlaceSideways()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var side = descriptionPopup.Child as FrameworkElement;
            var sideWidth = side != null && side.ActualWidth > 0 ? side.ActualWidth : DescriptionWidth + 18;
            ScreenArea(out var areaLeft, out var areaRight);
            SqlPrompter.Core.Editing.PopupPlacement.PlaceHorizontal(caretLeft, listWidth + 2, sideWidth, 2, areaLeft, areaRight, out var listLeft, out var sideLeft);
            popup.HorizontalOffset = SqlPrompter.Core.Editing.PopupPlacement.ZoomedOffset(listLeft, placementZoom);
            descriptionPopup.HorizontalOffset = SqlPrompter.Core.Editing.PopupPlacement.ZoomedOffset(sideLeft, placementZoom);
        }

        /// <summary>The left and right edge of the work area of the monitor with the caret, in the units of the editor control relative to its left edge.</summary>
        private void ScreenArea(out double left, out double right)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            left = -1e6;
            right = 1e6;
            try
            {
                var element = view.VisualElement;
                var source = PresentationSource.FromVisual(element);
                if (source?.CompositionTarget == null)
                {
                    return;
                }

                var toDevice = source.CompositionTarget.TransformToDevice.M11;
                var origin = element.PointToScreen(new Point(0, 0));
                var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(origin.X + caretLeft * toDevice), (int)origin.Y)).WorkingArea;
                left = (area.Left - origin.X) / toDevice;
                right = (area.Right - origin.X) / toDevice;
            }
            catch (Exception ex)
            {
                Log.Error("Reading the screen area of the list failed", ex);
            }
        }
        private void Scroll(int delta)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            offset = Math.Max(0, Math.Min(Math.Max(0, items.Count - visibleRows), offset + delta));
            Render();
        }

        private void EnsureSelectedVisible()
        {
            if (selected >= 0)
            {
                if (selected < offset)
                {
                    offset = selected;
                }
                else if (selected >= offset + visibleRows)
                {
                    offset = selected - visibleRows + 1;
                }
            }

            offset = Math.Max(0, Math.Min(Math.Max(0, items.Count - visibleRows), offset));
        }

        private void Render()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (showSuggestion)
            {
                suggestionRow.BindSuggestion(new CompletionItemWithHighlight(suggestionItem), suggestionSelected);
            }
            else
            {
                suggestionRow.Root.Visibility = Visibility.Collapsed;
            }

            for (var i = 0; i < rows.Count; i++)
            {
                var index = offset + i;
                if (i < visibleRows && index < items.Count)
                {
                    rows[i].Bind(items[index], index == selected, soft);
                }
                else
                {
                    rows[i].Root.Visibility = Visibility.Collapsed;
                }
            }

            updatingScrollBar = true;
            scrollBar.Value = offset;
            updatingScrollBar = false;

            string description = null;
            if (selected >= 0 && selected < items.Count)
            {
                items[selected].CompletionItem.Properties.TryGetProperty(SqlCompletionSource.DescriptionPropertyKey, out description);
            }

            descriptionText.Text = description ?? string.Empty;
            if (dbDescription != null && selected >= 0 && selected < items.Count && ReferenceEquals(items[selected].CompletionItem, dbDescriptionItem))
            {
                descriptionText.Text += (descriptionText.Text.Length > 0 ? "\n\n" : string.Empty) + dbDescription;
            }

            UpdateDefinition(selected >= 0 && selected < items.Count ? items[selected].CompletionItem : null);
        }

        /// <summary>
        /// Shows the script of the selected object under its description: at once when it was loaded lately, otherwise after a short
        /// pause (so that moving through the list does not ask the database for every item) and in the background.
        /// </summary>
        private void UpdateDefinition(CompletionItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (ReferenceEquals(item, definitionItem))
            {
                return;
            }

            definitionItem = item;
            definitionTimer?.Stop();
            ShowDefinition(null);
            if (item != null && item.Properties.TryGetProperty(SqlCompletionSource.ColumnKey, out ColumnRef columnRef))
            {
                RequestColumnDescription(item, columnRef);
                return;
            }

            if (item == null || !item.Properties.TryGetProperty(SqlCompletionSource.DefinitionKey, out DefinitionRef reference))
            {
                return;
            }

            definitionReference = reference;
            RequestDescription(item, reference);

            if (DefinitionPreview.TryGetCached(reference, out var cached))
            {
                ShowDefinition(cached);
                return;
            }

            definitionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            definitionTimer.Tick += (s, e) =>
            {
                definitionTimer.Stop();
                if (ReferenceEquals(definitionItem, item))
                {
                    DefinitionPreview.Request(reference, script =>
                    {
                        if (ReferenceEquals(definitionItem, item))
                        {
                            ShowDefinition(script);
                        }
                    });
                }
            };
            definitionTimer.Start();
        }

        /// <summary>The descriptions of the database (MS_Description) are added under the description of the item when they arrive (#206).</summary>
        private void RequestDescription(CompletionItem item, DefinitionRef reference)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            dbDescription = null;
            dbDescriptions = null;
            dbDescriptionItem = item;
            if (!SettingsService.Current.Behavior.ShowDbDescriptions)
            {
                return;
            }

            DescriptionPreview.RequestAll(reference, descriptions =>
            {
                if (descriptions == null || !ReferenceEquals(definitionItem, item) || !ReferenceEquals(dbDescriptionItem, item))
                {
                    return;
                }

                dbDescriptions = descriptions;
                var text = SqlPrompter.Core.Completion.DescriptionText.Format(descriptions.ObjectDescription, descriptions.Columns);
                if (!string.IsNullOrEmpty(text))
                {
                    dbDescription = text;
                    descriptionText.Text += (descriptionText.Text.Length > 0 ? "\n\n" : string.Empty) + text;
                    descriptionPopup.IsOpen = popup.IsOpen;
                }

                // The Summary tab gets a Description column.
                if (definitionSummary != null)
                {
                    definitionSummary = definitionSummary.WithDescriptions(descriptions.Columns);
                    if (showingSummary)
                    {
                        FillSummary(summaryGrid, definitionSummary);
                    }
                }
            });
        }

        /// <summary>The description of a column (MS_Description) is added under the description of the item when it arrives (#206).</summary>
        private void RequestColumnDescription(CompletionItem item, ColumnRef column)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            dbDescription = null;
            dbDescriptionItem = item;
            if (!SettingsService.Current.Behavior.ShowDbDescriptions)
            {
                return;
            }

            DescriptionPreview.RequestColumn(column, text =>
            {
                if (string.IsNullOrEmpty(text) || !ReferenceEquals(definitionItem, item) || !ReferenceEquals(dbDescriptionItem, item))
                {
                    return;
                }

                dbDescription = text;
                descriptionText.Text += (descriptionText.Text.Length > 0 ? "\n\n" : string.Empty) + text;
                descriptionPopup.IsOpen = popup.IsOpen;
            });
        }

        private void ShowDefinition(string script)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            definitionScript = script;
            if (string.IsNullOrWhiteSpace(script))
            {
                definitionText.Inlines.Clear();
                definitionText.Visibility = Visibility.Collapsed;
                definitionHeader.Visibility = Visibility.Collapsed;
                definitionTabs.Visibility = Visibility.Collapsed;
                summaryGrid.Visibility = Visibility.Collapsed;
                definitionSummary = null;
                return;
            }

            var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n');
            var shown = lines.Take(DefinitionLines).Select(l => l.Length > 110 ? l.Substring(0, 110) + "..." : l);
            var text = string.Join("\n", shown) + (lines.Length > DefinitionLines ? "\n..." : string.Empty);
            FillColored(definitionText, text);
            definitionName.Inlines.Clear();
            if (definitionReference != null)
            {
                if (!string.IsNullOrEmpty(definitionReference.Schema))
                {
                    definitionName.Inlines.Add(new System.Windows.Documents.Run(definitionReference.Schema + ".") { Foreground = DimBrush() });
                }

                definitionName.Inlines.Add(new System.Windows.Documents.Run(definitionReference.Name));
            }

            definitionSummary = BuildSummary();
            if (definitionSummary != null && dbDescriptions != null && ReferenceEquals(definitionItem, dbDescriptionItem))
            {
                definitionSummary = definitionSummary.WithDescriptions(dbDescriptions.Columns);
            }

            definitionTabs.Visibility = definitionSummary != null ? Visibility.Visible : Visibility.Collapsed;
            definitionHeader.Visibility = Visibility.Visible;
            SelectTab(false);
            descriptionPopup.IsOpen = popup.IsOpen;
        }

        /// <summary>The columns or parameters of the object from the metadata that is loaded (null when there are none).</summary>
        private SqlPrompter.Core.Model.ObjectSummary BuildSummary()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (definitionReference == null)
                {
                    return null;
                }

                var cache = MetadataService.Current?.CacheForActiveWindow(out _, definitionReference.Database);
                return SqlPrompter.Core.Model.ObjectSummary.For(cache?.Current, definitionReference.Schema, definitionReference.Name);
            }
            catch (Exception ex)
            {
                Log.Error("Building the summary failed", ex);
                return null;
            }
        }

        private void SelectTab(bool summary)
        {
            showingSummary = summary && definitionSummary != null;
            definitionText.Visibility = showingSummary ? Visibility.Collapsed : (string.IsNullOrWhiteSpace(definitionScript) ? Visibility.Collapsed : Visibility.Visible);
            summaryGrid.Visibility = showingSummary ? Visibility.Visible : Visibility.Collapsed;
            scriptTab.FontWeight = showingSummary ? FontWeights.Normal : FontWeights.Bold;
            summaryTab.FontWeight = showingSummary ? FontWeights.Bold : FontWeights.Normal;
            if (showingSummary)
            {
                FillSummary(summaryGrid, definitionSummary);
            }
        }

        /// <summary>The summary as a small table: a header row, then a row per column or parameter.</summary>
        private static void FillSummary(Grid grid, SqlPrompter.Core.Model.ObjectSummary summary)
        {
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            for (var c = 0; c < summary.Headers.Count; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto, MinWidth = c == 0 ? 160 : 0 });
            }

            for (var r = -1; r < summary.Rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var c = 0; c < summary.Headers.Count; c++)
                {
                    var cell = new TextBlock
                    {
                        Text = r < 0 ? summary.Headers[c] : summary.Rows[r][c],
                        Margin = new Thickness(4, 2, 16, 2),
                        FontWeight = r < 0 ? FontWeights.SemiBold : FontWeights.Normal,
                        FontSize = 12,
                    };
                    cell.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
                    Grid.SetRow(cell, r + 1);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
            }
        }

        private static Button TabButton(string text, Action click)
        {
            var button = new Button { Content = text, Focusable = false, Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(0, 0, 4, 0), FontSize = 11 };
            button.Click += (s, e) => click();
            return button;
        }

        internal static Brush DimBrush()
        {
            var dark = BackgroundColor.R + BackgroundColor.G + BackgroundColor.B < 384;
            var brush = new SolidColorBrush(dark ? Color.FromRgb(0xB0, 0xB0, 0xB0) : Color.FromRgb(0x70, 0x70, 0x70));
            brush.Freeze();
            return brush;
        }

        /// <summary>The script colored as SQL (keywords, strings, comments, variables) for the light or the dark theme.</summary>
        internal static void FillColored(TextBlock block, string text)
        {
            text = SqlPrompter.Core.Editing.TabExpander.Expand(text, EditorTabSize.Current());
            var palette = EditorColors.ByKind();
            var colors = new Color?[palette.Length];
            for (var c = 1; c < palette.Length; c++)
            {
                colors[c] = palette[c];
            }

            var kinds = SqlPrompter.Core.Snippets.SnippetHighlighter.Classify(text);
            block.Inlines.Clear();
            var i = 0;
            while (i < text.Length)
            {
                var kind = Math.Min(kinds[i], colors.Length - 1);
                var j = i;
                while (j < text.Length && Math.Min(kinds[j], colors.Length - 1) == kind)
                {
                    j++;
                }

                var run = new System.Windows.Documents.Run(text.Substring(i, j - i));
                if (colors[kind].HasValue)
                {
                    run.Foreground = new SolidColorBrush(colors[kind].Value);
                }

                block.Inlines.Add(run);
                i = j;
            }
        }

        internal static Button HeaderButton(string text, string tip, Action click)
        {
            var button = new Button { Content = text, ToolTip = tip, Focusable = false, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(4, 0, 0, 0), FontSize = 11 };
            button.Click += (s, e) => click();
            return button;
        }

        private void CopyDefinition()
        {
            try
            {
                if (showingSummary && definitionSummary != null)
                {
                    Clipboard.SetText(definitionSummary.ToText());
                }
                else if (!string.IsNullOrEmpty(definitionScript))
                {
                    Clipboard.SetText(definitionScript);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Copying the definition failed", ex);
            }
        }

        /// <summary>Opens the definition in a window that stays when the list closes.</summary>
        private void PinDefinition()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(definitionScript))
            {
                return;
            }

            var title = definitionReference == null ? "Definition" : (string.IsNullOrEmpty(definitionReference.Schema) ? string.Empty : definitionReference.Schema + ".") + definitionReference.Name;
            DefinitionWindow.Open(title, definitionScript, definitionSummary, showingSummary);
        }

        private void Position(ITrackingSpan applicableToSpan)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var span = applicableToSpan.GetSpan(view.TextSnapshot);
                var line = view.GetTextViewLineContainingBufferPosition(span.Start);
                var bounds = line.GetCharacterBounds(span.Start);
                // The bounds are in the unzoomed units of the text view; the placement is computed in the units of the editor control (scaled, #501)
                // because the list has its real size, and the offsets are divided by the zoom again, which WPF applies to them (#567).
                var zoom = view.ZoomLevel / 100.0;
                var fixedHeight = (showSuggestion ? RowHeight : 0) + (categoryPanel.Visibility == Visibility.Visible ? CategoryHeight : 0) + (footer == null ? GripHeight : FooterHeight + (string.IsNullOrEmpty(footer.Hint) ? 0 : 20)) + 2;
                var left = (bounds.Left - view.ViewportLeft) * zoom;
                var lineTop = (bounds.Top - view.ViewportTop) * zoom;
                var lineBottom = (bounds.Bottom - view.ViewportTop) * zoom;
                var areaHeight = view.ViewportHeight * zoom;
                var wantedRows = Math.Min(items.Count, chosenRows);
                var wantedHeight = wantedRows * RowHeight + fixedHeight;
                var minHeight = Math.Min(wantedRows, MinRows) * RowHeight + fixedHeight;
                SqlPrompter.Core.Editing.PopupPlacement.PlaceVertical(lineTop, lineBottom, wantedHeight, minHeight, 2, 0, areaHeight, out var top, out var fitHeight);

                // Fewer rows (it scrolls) when the list does not fit on either side; the remembered height is only a maximum.
                var rows = Math.Max(1, Math.Min(chosenRows, (int)Math.Floor((fitHeight - fixedHeight) / RowHeight)));
                if (rows != visibleRows && (rows < chosenRows || visibleRows != chosenRows))
                {
                    visibleRows = rows;
                    ApplyRows();
                    var shownHeight = Math.Min(items.Count, visibleRows) * RowHeight + fixedHeight;
                    SqlPrompter.Core.Editing.PopupPlacement.PlaceVertical(lineTop, lineBottom, shownHeight, shownHeight, 2, 0, areaHeight, out top, out fitHeight);
                }

                popup.PlacementTarget = view.VisualElement;
                popup.VerticalOffset = SqlPrompter.Core.Editing.PopupPlacement.ZoomedOffset(top, zoom);
                descriptionPopup.PlacementTarget = view.VisualElement;
                descriptionPopup.VerticalOffset = SqlPrompter.Core.Editing.PopupPlacement.ZoomedOffset(top, zoom);
                caretLeft = left;
                placementZoom = zoom;
                PlaceSideways();
            }
            catch (Exception ex)
            {
                Log.Error("Positioning the presenter failed", ex);
            }
        }

        private void OnRowClicked(Row row, int clickCount)
        {
            var item = row.Item?.CompletionItem;
            var isSuggestion = row.IsSuggestion;
            if (item == null)
            {
                return;
            }

            if (clickCount >= 2)
            {
                CommitRequested?.Invoke(this, new CompletionItemEventArgs(item));
            }
            else
            {
                CompletionItemSelected?.Invoke(this, new CompletionItemSelectedEventArgs(item, suggestionItemSelected: isSuggestion));
            }
        }

        /// <summary>One reusable row of the list.</summary>
        private sealed class Row
        {
            private readonly CrispImage icon;
            private readonly TextBlock name;
            private readonly CrispImage keyIcon;
            private readonly InlineUIContainer keyContainer;
            private readonly TextBlock suffix;
            private readonly SqlCompletionPresenter owner;
            private readonly Border outline = new Border { BorderThickness = new Thickness(1), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            private readonly Border accentBar = new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            private bool selectedNow;
            private readonly TextBlock check = new TextBlock { Width = 16, Height = 16, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 14, Visibility = Visibility.Collapsed };

            public Row(SqlCompletionPresenter owner)
            {
                this.owner = owner;
                Root = new Grid { Height = RowHeight, Background = Brushes.Transparent, Focusable = false };
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                icon = new CrispImage { Width = 16, Height = 16, Margin = new Thickness(6, 0, 6, 0) };
                Grid.SetColumn(icon, 0);
                Root.Children.Add(icon);
                Grid.SetColumn(check, 0);
                Root.Children.Add(check);
                Grid.SetColumnSpan(outline, 4);
                Grid.SetColumnSpan(accentBar, 4);
                Root.Children.Add(outline);
                Root.Children.Add(accentBar);

                name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                name.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
                Grid.SetColumn(name, 1);
                Root.Children.Add(name);

                keyIcon = new CrispImage { Width = 16, Height = 16, Margin = new Thickness(4, 0, 0, 0) };
                keyContainer = new InlineUIContainer(keyIcon) { BaselineAlignment = BaselineAlignment.Center };
                ImageThemingUtilities.SetImageBackgroundColor(icon, BackgroundColor);
                ImageThemingUtilities.SetImageBackgroundColor(keyIcon, BackgroundColor);

                suffix = new TextBlock { Margin = new Thickness(16, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6, FontSize = 11 };
                suffix.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
                Grid.SetColumn(suffix, 3);
                Root.Children.Add(suffix);

                Root.MouseEnter += (s, e) => ApplyHover(true);
                Root.MouseLeave += (s, e) => ApplyHover(false);
                Root.MouseLeftButtonDown += (s, e) =>
                {
                    owner.OnRowClicked(this, e.ClickCount);
                    e.Handled = true;
                };
            }

            public Grid Root { get; }

            public bool IsSuggestion { get; set; }

            public CompletionItemWithHighlight? Item { get; private set; }

            /// <summary>The "suggestion item": what the user typed, shown as the first row; Enter keeps it instead of inserting a suggestion.</summary>
            public void BindSuggestion(CompletionItemWithHighlight entry, bool isSelected)
            {
                Item = entry;
                Root.Visibility = Visibility.Visible;
                check.Visibility = Visibility.Collapsed;
                icon.Visibility = Visibility.Hidden;
                name.Inlines.Clear();
                name.Inlines.Add(new Run(entry.CompletionItem.DisplayText) { FontStyle = FontStyles.Italic });
                suffix.Text = string.Empty;
                SetTextColor();
                SetLook(isSelected ? Look.Selected : Look.None);
            }

            public void Bind(CompletionItemWithHighlight entry, bool isSelected, bool isSoft)
            {
                Item = entry;
                var item = entry.CompletionItem;
                // Rows live as long as the presenter, so the icon theme is set again each time (#488: a theme switch in an open tab).
                var back = BackgroundColor;
                ImageThemingUtilities.SetImageBackgroundColor(icon, back);
                ImageThemingUtilities.SetImageBackgroundColor(keyIcon, back);
                Root.Visibility = Visibility.Visible;
                if (item.Properties.TryGetProperty(SqlCompletionSource.PickerHeaderKey, out string heading))
                {
                    // A heading of the column picker: the source of the columns that follow.
                    icon.Visibility = Visibility.Collapsed;
                    check.Visibility = Visibility.Collapsed;
                    name.Inlines.Clear();
                    name.Inlines.Add(new Run(heading) { FontWeight = FontWeights.Bold });
                    suffix.Text = item.Suffix;
                    SetTextColor();
                    SetLook(Look.None);
                    return;
                }

                var checks = owner.CheckedItems != null;
                icon.Visibility = checks ? Visibility.Collapsed : Visibility.Visible;
                check.Visibility = checks ? Visibility.Visible : Visibility.Collapsed;
                check.Text = checks && owner.CheckedItems.Contains(item) ? "[x]" : "[ ]";
                check.FontSize = 11;
                check.Width = 22;
                if (!checks)
                {
                    icon.Moniker = new ImageMoniker { Guid = item.Icon.ImageId.Guid, Id = item.Icon.ImageId.Id };
                }

                name.Inlines.Clear();
                AddHighlighted(name, item.DisplayText, entry.HighlightedSpans);
                if (item.Properties.TryGetProperty(SqlCompletionSource.DetailKey, out string detail))
                {
                    var run = new Run(" " + detail) { FontSize = 11 };
                    run.SetResourceReference(TextElement.ForegroundProperty, VsBrushes.ControlLinkTextKey);
                    name.Inlines.Add(run);
                }

                if (item.Properties.TryGetProperty(SqlCompletionSource.KeyKey, out SqlPrompter.Core.Completion.KeyKind key))
                {
                    keyIcon.Moniker = key == SqlPrompter.Core.Completion.KeyKind.Primary ? KnownMonikers.Key : KnownMonikers.ForeignKey;
                    name.Inlines.Add(keyContainer);
                }
                suffix.Text = item.Suffix;
                SetTextColor();
                if (item.Properties.TryGetProperty(SqlCompletionSource.KindKey, out SqlPrompter.Core.Completion.SuggestionKind kind))
                {
                    var editorClass = SqlPrompter.Core.Completion.SuggestionColors.ClassOf(kind);
                    var colored = editorClass.HasValue ? owner.KindBrush(editorClass.Value) : null;
                    if (colored != null)
                    {
                        name.Foreground = colored;
                    }
                }
                SetLook(isSelected ? (isSoft ? Look.Soft : Look.Selected) : Look.None);
            }

            private enum Look
            {
                None,
                Hover,
                Soft,
                Selected,
            }

            private Look look;

            internal static int Rgb(System.Drawing.Color c)
            {
                return (c.R << 16) | (c.G << 8) | c.B;
            }

            internal static SolidColorBrush Solid(int rgb)
            {
                var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                brush.Freeze();
                return brush;
            }

            /// <summary>
            /// A light row (#475): the accent of the theme blended into the background of the list, so the icon and the text keep their own colors on it.
            /// A hard (typed or arrow-selected) row also gets an outline and an accent bar; a soft one only a weaker tint; the hovered one the weakest tint.
            /// </summary>
            private void SetLook(Look value)
            {
                look = value;
                selectedNow = value == Look.Selected || value == Look.Soft;
                if (value == Look.None)
                {
                    Root.ClearValue(Panel.BackgroundProperty);
                    Root.Background = Brushes.Transparent;
                    outline.Visibility = Visibility.Collapsed;
                    accentBar.Visibility = Visibility.Collapsed;
                    return;
                }

                var accent = Rgb(VSColorTheme.GetThemedColor(EnvironmentColors.SystemHighlightColorKey));
                var back = Rgb(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey));
                var text = Rgb(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey));
                var ratio = value == Look.Selected ? SqlPrompter.Core.Completion.RowTint.SelectedRatio
                    : value == Look.Soft ? SqlPrompter.Core.Completion.RowTint.SoftRatio
                    : SqlPrompter.Core.Completion.RowTint.HoverRatio;
                Root.Background = Solid(SqlPrompter.Core.Completion.RowTint.Background(accent, back, text, ratio));
                var hard = value == Look.Selected;
                outline.Visibility = hard ? Visibility.Visible : Visibility.Collapsed;
                accentBar.Visibility = hard ? Visibility.Visible : Visibility.Collapsed;
                if (hard)
                {
                    outline.BorderBrush = Solid(SqlPrompter.Core.Completion.RowTint.Blend(accent, back, 0.6));
                    accentBar.Background = Solid(accent);
                }
            }

            private void ApplyHover(bool over)
            {
                if (Item == null || selectedNow)
                {
                    return;
                }

                if (over && Item.Value.CompletionItem.Properties.TryGetProperty(SqlCompletionSource.PickerHeaderKey, out string _))
                {
                    return;
                }

                SetLook(over ? Look.Hover : Look.None);
                selectedNow = false;
            }

            /// <summary>The text keeps its own color on every row, also the selected one (#475); rows are reused, so it is always set.</summary>
            private void SetTextColor()
            {
                var key = VsBrushes.ToolWindowTextKey;
                name.SetResourceReference(TextBlock.ForegroundProperty, key);
                suffix.SetResourceReference(TextBlock.ForegroundProperty, key);
                check.SetResourceReference(TextBlock.ForegroundProperty, key);
            }

            private static void AddHighlighted(TextBlock block, string text, System.Collections.Immutable.ImmutableArray<Microsoft.VisualStudio.Text.Span> spans)
            {
                var position = 0;
                foreach (var span in spans.OrderBy(s => s.Start))
                {
                    if (span.Start < position || span.End > text.Length)
                    {
                        continue;
                    }

                    if (span.Start > position)
                    {
                        block.Inlines.Add(new Run(text.Substring(position, span.Start - position)));
                    }

                    block.Inlines.Add(new Run(text.Substring(span.Start, span.Length)) { FontWeight = FontWeights.Bold });
                    position = span.End;
                }

                if (position < text.Length)
                {
                    block.Inlines.Add(new Run(text.Substring(position)));
                }
            }
        }
    }
}
