using System;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlPrompter.Core.Snippets;

namespace SqlPrompter.Ssms
{
    /// <summary>Puts an expanded snippet into the editor in place of a span of text.</summary>
    internal static class SnippetInserter
    {
        /// <summary>Expands the snippet in place of the typed prefix of a completion session.</summary>
        /// <returns>True if the snippet was inserted; false leaves the buffer untouched so that the item is committed as plain text.</returns>
        public static bool TryInsert(IAsyncCompletionSession session, ITextBuffer buffer, Snippet snippet)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return TryInsert(session.TextView, session.ApplicableToSpan, buffer, snippet);
        }

        /// <summary>Expands the snippet in place of the typed prefix given as a tracking span (the editor's session or the list SQL Prompter runs itself).</summary>
        public static bool TryInsert(ITextView view, ITrackingSpan applicableToSpan, ITextBuffer buffer, Snippet snippet)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var span = applicableToSpan.GetSpan(buffer.CurrentSnapshot);
                Insert(view, span, snippet, selectedText: null);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Expanding the snippet failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Replaces <paramref name="span"/> with the expanded snippet. <paramref name="selectedText"/> is what <c>$SELECTEDTEXT$</c> stands for;
        /// null means the text of the editor selection, if any.
        /// </summary>
        public static void Insert(ITextView view, SnapshotSpan span, Snippet snippet, string selectedText)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var buffer = view.TextBuffer;
            var snapshot = span.Snapshot;
            var line = snapshot.GetLineFromPosition(span.Start.Position);
            var lineText = line.GetText();
            var indentLength = 0;
            while (indentLength < lineText.Length && (lineText[indentLength] == ' ' || lineText[indentLength] == '\t'))
            {
                indentLength++;
            }

            var selection = view.Selection;
            var connection = SsmsConnection.GetActive();
            var context = new SnippetContext
            {
                SelectedText = selectedText ?? (selection.IsEmpty ? string.Empty : selection.SelectedSpans[0].GetText()),
                User = connection != null && !string.IsNullOrEmpty(connection.UserName) ? connection.UserName : Environment.UserName,
                DatabaseName = SqlBatch.FindUsedDatabase(snapshot, span.Start.Position) ?? connection?.Database ?? string.Empty,
                ServerName = connection?.Server ?? string.Empty,
                MachineName = Environment.MachineName,
                Clipboard = ReadClipboard,
                NewLine = string.IsNullOrEmpty(line.GetLineBreakText()) ? "\r\n" : line.GetLineBreakText(),
                Indent = lineText.Substring(0, Math.Min(indentLength, span.Start.Position - line.Start.Position)),
            };
            var expanded = SnippetExpander.Expand(snippet, context);

            var start = span.Start.Position;
            buffer.Replace(span, expanded.Text);
            var current = buffer.CurrentSnapshot;
            if (expanded.SelectionStart >= 0)
            {
                view.Selection.Select(new SnapshotSpan(current, start + expanded.SelectionStart, expanded.SelectionEnd - expanded.SelectionStart), false);
                view.Caret.MoveTo(new SnapshotPoint(current, start + expanded.SelectionEnd));
            }
            else
            {
                view.Selection.Clear();
                view.Caret.MoveTo(new SnapshotPoint(current, start + expanded.CursorOffset));
            }

            if (expanded.Fields.Count > 0 && view is IWpfTextView wpfView)
            {
                SnippetSession.Start(wpfView, start, expanded);
            }

            Log.Write("Snippet \"" + snippet.Prefix + "\" expanded (" + expanded.Fields.Count + " fields).");
            if (expanded.Fields.Count == 0 && !snippet.NoSuggestions && view is IWpfTextView listView)
            {
                OpenListAfter(listView);
            }
        }

        /// <summary>
        /// The caret stands where the context has items (a table after JOIN, a column after WHERE): the list opens, the same one Ctrl+Space gives (#353). It is
        /// opened after the editor has finished the commit, so that it does not take part in it; with the automatic list switched off nothing opens.
        /// </summary>
        private static void OpenListAfter(IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (!SettingsService.Current.Behavior.SuggestionsEnabled)
                {
                    return;
                }

                var caret = view.Caret.Position.BufferPosition;
                if (!SqlBatch.TryGet(caret.Snapshot, caret.Position, out var batchStart, out var batch))
                {
                    return;
                }

                var context = SqlPrompter.Core.Analysis.ContextAnalyzer.Analyze(batch, caret.Position - batchStart);
                if (!SqlPrompter.Core.Completion.ListAfterInsertion.ShouldOpen(context))
                {
                    return;
                }

#pragma warning disable VSSDK007 // fire and forget on purpose: the list opens once the commit is over
                ThreadHelper.JoinableTaskFactory.StartOnIdle(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (!view.IsClosed && !SnippetSession.IsActive(view))
                    {
                        InvokedList.Open(view);
                    }
                }).Task.FileAndForget("SqlPrompter/ListAfterSnippet");
#pragma warning restore VSSDK007
            }
            catch (Exception ex)
            {
                Log.Error("Opening the list after a snippet failed", ex);
            }
        }

        /// <summary>The text of the clipboard for $PASTE$ (#591); empty when it holds no text or is locked by another program.</summary>
        private static string ReadClipboard()
        {
            try
            {
                return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : string.Empty;
            }
            catch (System.Runtime.InteropServices.ExternalException ex)
            {
                Log.Error("Reading the clipboard for $PASTE$ failed", ex);
                return string.Empty;
            }
        }
    }
}
