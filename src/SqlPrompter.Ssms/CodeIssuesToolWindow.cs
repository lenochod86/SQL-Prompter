using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlPrompter.Core.Analysis;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// The issues of the code analysis of the active SQL editor as a list (#586): a dockable tool window that follows the editor that was active
    /// last and refreshes when the background analysis of that editor finishes. Enter or a double click selects the issue in the editor.
    /// </summary>
    [Guid("5b0f3c2e-8a51-4c7d-9e0a-6f2d1b4c8e71")]
    public sealed class CodeIssuesToolWindowPane : ToolWindowPane
    {
        public CodeIssuesToolWindowPane()
            : base(null)
        {
            Caption = "Code Analysis Issues";
            ThreadHelper.ThrowIfNotOnUIThread();
            Content = new CodeIssuesView();
        }
    }

    internal sealed class CodeIssuesView : Grid
    {
        private static readonly Brush WarningBrush = Freeze(Color.FromRgb(0xE8, 0x9B, 0x2D));
        private static readonly Brush HintBrush = Freeze(Color.FromRgb(0x8A, 0x96, 0xA8));

        private readonly TextBlock summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        private readonly TextBox filter = SnippetUi.Box(false);
        private readonly ListView list = new ListView();
        private readonly TextBox details = SnippetUi.Box(true);
        private readonly Button fixButton;
        private readonly DispatcherTimer follow;
        private IWpfTextView view;
        private Squiggles squiggles;
        private IReadOnlyList<IssueRow> rows = new IssueRow[0];
        private ITextSnapshot snapshot;
        private IssueGrouping grouping = IssueGrouping.None;

        public CodeIssuesView()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Margin = new Thickness(6);
            SetResourceReference(BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
            SnippetUi.Theme(list);
            list.SetResourceReference(Control.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            summary.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            if (TryFindResource(VsResourceKeys.ScrollBarStyleKey) is Style scrollBars)
            {
                Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = scrollBars;
            }

            list.ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(RowTemplate);
            list.ItemContainerStyle = (Style)System.Windows.Markup.XamlReader.Parse(RowStyle);
            list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(GroupTemplate) });
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.SelectionChanged += (s, e) => ShowDetails();
            list.MouseDoubleClick += (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListViewItem)
                {
                    Jump();
                }
            };
            list.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Jump();
                    e.Handled = true;
                }
            };

            filter.Margin = new Thickness(0, 4, 0, 6);
            System.Windows.Automation.AutomationProperties.SetName(filter, "Filter the issues");
            filter.ToolTip = "Type words to filter by rule code, rule name or message.";
            filter.TextChanged += (s, e) => Fill();
            filter.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && list.Items.Count > 0)
                {
                    list.SelectedIndex = Math.Max(0, list.SelectedIndex);
                    (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListViewItem)?.Focus();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    if (list.SelectedIndex < 0 && list.Items.Count > 0)
                    {
                        list.SelectedIndex = 0;
                    }

                    Jump();
                    e.Handled = true;
                }
            };

            details.IsReadOnly = true;
            details.TextWrapping = TextWrapping.Wrap;
            details.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            details.FontFamily = SystemFonts.MessageFontFamily;
            details.Margin = new Thickness(0, 0, 0, 6);
            System.Windows.Automation.AutomationProperties.SetName(details, "Details of the issue");

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var top = new DockPanel { LastChildFill = true };
            var groups = new StackPanel { Orientation = Orientation.Horizontal };
            groups.Children.Add(Text("Group by:"));
            groups.Children.Add(GroupButton("None", IssueGrouping.None, true));
            groups.Children.Add(GroupButton("Rule", IssueGrouping.Rule, false));
            groups.Children.Add(GroupButton("Severity", IssueGrouping.Severity, false));
            DockPanel.SetDock(groups, Dock.Right);
            top.Children.Add(groups);
            top.Children.Add(summary);
            Children.Add(top);
            var filterLine = new DockPanel { LastChildFill = true };
            var filterLabel = Text("Filter:");
            DockPanel.SetDock(filterLabel, Dock.Left);
            filterLine.Children.Add(filterLabel);
            filterLine.Children.Add(filter);
            SetRow(filterLine, 1);
            Children.Add(filterLine);

            var middle = new Grid();
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star), MinWidth = 150 });
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            middle.Children.Add(list);
            var splitter = new GridSplitter
            {
                Width = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
            };
            Grid.SetColumn(splitter, 1);
            middle.Children.Add(splitter);
            var side = new DockPanel { LastChildFill = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(SnippetUi.Button("Go To", Jump));
            fixButton = SnippetUi.Button("Apply Fix", ApplyFix);
            fixButton.IsEnabled = false;
            buttons.Children.Add(fixButton);
            DockPanel.SetDock(buttons, Dock.Bottom);
            side.Children.Add(buttons);
            side.Children.Add(details);
            Grid.SetColumn(side, 2);
            middle.Children.Add(side);
            SetRow(middle, 2);
            Children.Add(middle);

            // The window follows the editor that was active last; a check twice a second is cheap and also notices a closed editor.
            follow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            follow.Tick += (s, e) => Follow();
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible)
                {
                    Follow();
                    follow.Start();
                }
                else
                {
                    follow.Stop();
                }
            };
            Follow();
        }

        private static Brush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static TextBlock Text(string text)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            block.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            return block;
        }

        private RadioButton GroupButton(string text, IssueGrouping target, bool isChecked)
        {
            var label = new TextBlock { Text = text, Margin = new Thickness(8, 2, 8, 2) };
            label.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            var button = new RadioButton
            {
                GroupName = "CodeIssuesGrouping",
                Content = label,
                IsChecked = isChecked,
                Focusable = false,
                Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(GroupButtonTemplate),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, "Group by " + text);
            button.Checked += (s, e) =>
            {
                grouping = target;
                Fill();
            };
            return button;
        }

        private void Follow()
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var active = ActiveEditor.GetLastView();
                if (active != null && active.IsClosed)
                {
                    active = null;
                }

                if (active == null && view != null && !view.IsClosed)
                {
                    // Another kind of window is active (Object Explorer, a grid): the list keeps the editor it shows.
                    return;
                }

                if (active == view)
                {
                    return;
                }

                if (squiggles != null)
                {
                    squiggles.IssuesChanged -= OnIssuesChanged;
                }

                view = active;
                squiggles = Squiggles.Of(view);
                if (squiggles != null)
                {
                    squiggles.IssuesChanged += OnIssuesChanged;
                }

                Load();
            }
            catch (Exception ex)
            {
                Log.Error("Following the active editor in the Code Analysis Issues window failed", ex);
            }
        }

        private void OnIssuesChanged(object sender, EventArgs e) => Load();

        private void Load()
        {
            if (squiggles == null || view == null || view.IsClosed)
            {
                rows = new IssueRow[0];
                snapshot = null;
                Fill(view == null || view.IsClosed ? "No SQL editor is open." : "The active editor is not a SQL editor.");
                return;
            }

            snapshot = squiggles.Snapshot;
            rows = snapshot == null ? new IssueRow[0] : CodeIssueList.Rows(snapshot.GetText(), squiggles.Issues);
            Fill(snapshot != null && !SettingsService.Current.Analysis.Enabled ? "Code analysis is turned off in the settings." : null);
        }

        private void Fill() => Fill(null);

        private void Fill(string message)
        {
            var selected = (list.SelectedItem as Row)?.Issue.Issue;
            var shown = CodeIssueList.Filter(rows, filter.Text);
            summary.Text = message ?? CodeIssueList.Summary(rows, shown);
            var items = new List<Row>();
            foreach (var group in CodeIssueList.Group(shown, grouping))
            {
                items.AddRange(group.Rows.Select(r => new Row(r, group.Heading)));
            }

            var collection = new ListCollectionView(items);
            if (grouping != IssueGrouping.None)
            {
                collection.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Group)));
            }

            list.ItemsSource = collection;
            var again = items.FirstOrDefault(r => r.Issue.Issue == selected);
            if (again != null)
            {
                list.SelectedItem = again;
            }

            ShowDetails();
        }

        private void ShowDetails()
        {
            var row = list.SelectedItem as Row;
            details.Text = row == null ? string.Empty : CodeIssueList.Details(row.Issue);
            fixButton.IsEnabled = row?.Issue.HasFix == true;
        }

        private SnapshotSpan? SpanOf(int start, int length)
        {
            if (view == null || view.IsClosed || snapshot == null || start + length > snapshot.Length)
            {
                return null;
            }

            return new SnapshotSpan(snapshot, start, length).TranslateTo(view.TextBuffer.CurrentSnapshot, SpanTrackingMode.EdgeExclusive);
        }

        private void Jump()
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (!(list.SelectedItem is Row row) || !(SpanOf(row.Issue.Issue.Start, row.Issue.Issue.Length) is SnapshotSpan span))
                {
                    return;
                }

                var target = view;
                Activate(target);
                target.Selection.Select(span, false);
                target.Caret.MoveTo(span.End);
                target.ViewScroller.EnsureSpanVisible(span, EnsureSpanVisibleOptions.AlwaysCenter);
                target.VisualElement.Focus();
            }
            catch (Exception ex)
            {
                Log.Error("Going to the code analysis issue failed", ex);
            }
        }

        private void ApplyFix()
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var fix = (list.SelectedItem as Row)?.Issue.Issue.Fix;
                if (fix == null || !(SpanOf(fix.Start, fix.Length) is SnapshotSpan span))
                {
                    return;
                }

                // One edit: one Undo. The analysis runs again after the change and the list follows.
                view.TextBuffer.Replace(span, fix.Replacement);
            }
            catch (Exception ex)
            {
                Log.Error("Applying the fix of the code analysis issue failed", ex);
            }
        }

        /// <summary>Brings the document window of the text view to the front, so the selection is seen and typing goes there.</summary>
        private static void Activate(IWpfTextView target)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var model = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
            var adapter = model?.GetService<IVsEditorAdaptersFactoryService>()?.GetViewAdapter(target);
            if (adapter == null || !(Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell shell) ||
                shell.GetDocumentWindowEnum(out var frames) != Microsoft.VisualStudio.VSConstants.S_OK || frames == null)
            {
                return;
            }

            var one = new IVsWindowFrame[1];
            while (frames.Next(1, one, out var fetched) == Microsoft.VisualStudio.VSConstants.S_OK && fetched == 1)
            {
                if (VsShellUtilities.GetTextView(one[0]) == adapter)
                {
                    one[0].Show();
                    return;
                }
            }
        }

        /// <summary>A row of the list as the template binds it.</summary>
        private sealed class Row
        {
            public Row(IssueRow issue, string group)
            {
                Issue = issue;
                Group = group;
            }

            public IssueRow Issue { get; }

            public string Group { get; }

            public string Glyph => Issue.Severity == CodeIssueSeverity.Warning ? "" : "";

            public Brush GlyphBrush => Issue.Severity == CodeIssueSeverity.Warning ? WarningBrush : HintBrush;

            public string SeverityName => Issue.Severity == CodeIssueSeverity.Warning ? "Warning" : "Hint";

            public string Code => Issue.Code;

            public string Message => Issue.Message;

            public string Place => "Ln " + Issue.Line + ", Col " + Issue.Column;

            public override string ToString() => Code + " " + Message + " " + Place;
        }

        private const string RowStyle =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListViewItem'>" +
            "<Setter Property='HorizontalContentAlignment' Value='Stretch'/><Setter Property='Padding' Value='2,1,2,1'/></Style>";

        private const string RowTemplate =
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<Grid ToolTip='{Binding Message}'>" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width='22'/><ColumnDefinition Width='64'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
            "<TextBlock Grid.Column='0' Text='{Binding Glyph}' Foreground='{Binding GlyphBrush}' ToolTip='{Binding SeverityName}' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='13' VerticalAlignment='Center'/>" +
            "<TextBlock Grid.Column='1' Text='{Binding Code}' VerticalAlignment='Center'/>" +
            "<TextBlock Grid.Column='2' Text='{Binding Message}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'/>" +
            "<TextBlock Grid.Column='3' Text='{Binding Place}' Opacity='0.7' Margin='8,0,2,0' VerticalAlignment='Center'/>" +
            "</Grid></DataTemplate>";

        private const string GroupTemplate =
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<TextBlock Text='{Binding Name}' FontWeight='SemiBold' Margin='2,6,0,2'/></DataTemplate>";

        private const string GroupButtonTemplate =
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='RadioButton'>" +
            "<Border x:Name='frame' Margin='2,0,0,0' BorderThickness='1' CornerRadius='3' BorderBrush='Transparent' Background='Transparent'>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='frame' Property='Background' Value='#22808080'/></Trigger>" +
            "<Trigger Property='IsChecked' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#3794FF'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>";
    }
}
