using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlPrompter.Core.Editing;
using SqlPrompter.Metadata;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// Inline EXEC (#580): replaces the EXEC at the caret with the body of the procedure, or the call of a scalar function with its expression. The definition is
    /// read in the background; the edit is one undo step and is skipped when the call changed in the meantime.
    /// </summary>
    internal static class InlineExec
    {
        private const string ApplicationName = "SQL Prompter";

        public static void Run(ITextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (view == null)
            {
                return;
            }

            try
            {
                var snapshot = view.TextBuffer.CurrentSnapshot;
                var text = snapshot.GetText();
                var caret = view.Caret.Position.BufferPosition.Position;
                var call = ExecInliner.Find(text, caret, out var reason);
                if (call == null)
                {
                    SetStatus("SQL Prompter: " + reason);
                    return;
                }

                var connection = SsmsConnection.GetActive();
                if (connection == null || !connection.CanConnect)
                {
                    SetStatus("SQL Prompter: the window is not connected.");
                    return;
                }

                var database = call.Database ?? SqlBatch.FindUsedDatabase(snapshot, caret) ?? connection.Database;
                var target = string.IsNullOrEmpty(database) ? connection : connection.WithDatabase(database);
                var loader = new DefinitionLoader(() => SqlClientConnections.Create(target.BuildConnectionString(ApplicationName)));
                var span = snapshot.CreateTrackingSpan(call.Start, call.End - call.Start, SpanTrackingMode.EdgeExclusive);
                var original = text.Substring(call.Start, call.End - call.Start);
                SetStatus("SQL Prompter: loading " + call + "...");
#pragma warning disable VSSDK007 // fire and forget on purpose: the command must return at once
                ThreadHelper.JoinableTaskFactory.RunAsync(() => InlineAsync(view, loader, call, span, original)).Task.FileAndForget("sqlprompter/inlineexec");
#pragma warning restore VSSDK007
            }
            catch (Exception ex)
            {
                Log.Error("Inline EXEC failed", ex);
            }
        }

        private static async Task InlineAsync(ITextView view, DefinitionLoader loader, InlineCall call, ITrackingSpan span, string original)
        {
            ObjectDefinition definition = null;
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    definition = await Task.Run(() => loader.LoadAsync(null, call.Schema, call.Name, timeout.Token)).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Loading the definition of " + call + " failed", ex);
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                if (definition == null)
                {
                    SetStatus("SQL Prompter: " + call + " was not found or has no readable definition (encrypted, CLR or system object).");
                    return;
                }

                var snapshot = view.TextBuffer.CurrentSnapshot;
                var current = span.GetSpan(snapshot);
                if (current.GetText() != original)
                {
                    SetStatus("SQL Prompter: the call changed while its definition was loading; run Inline EXEC again.");
                    return;
                }

                // The positions of the call are those of the text it was found in; the text before it may have changed, so the call is found again.
                var text = snapshot.GetText();
                var again = ExecInliner.Find(text, current.Start.Position, out _);
                if (again == null || again.Start != current.Start.Position || again.End != current.End.Position)
                {
                    SetStatus("SQL Prompter: the call changed while its definition was loading; run Inline EXEC again.");
                    return;
                }

                var replacement = ExecInliner.Inline(text, again, definition.Script, out var reason);
                if (replacement == null)
                {
                    SetStatus("SQL Prompter: " + reason);
                    return;
                }

                using (var edit = view.TextBuffer.CreateEdit())
                {
                    edit.Replace(current, replacement);
                    edit.Apply();
                }

                Log.Write("Inline EXEC: " + call + " inlined (" + replacement.Length + " characters).");
                SetStatus("SQL Prompter: " + call + " inlined.");
            }
            catch (Exception ex)
            {
                Log.Error("Inline EXEC failed", ex);
            }
        }

        private static void SetStatus(string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(SVsStatusbar)) is IVsStatusbar statusBar)
            {
                statusBar.SetText(text);
            }
        }
    }
}
