using System;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlPrompter.Core.Editing;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// Rename Symbol (#577, F2): asks for the new name of the variable, alias, temporary table, CTE, SQLCMD variable or transaction at the caret and changes
    /// every place of it in one edit (one Ctrl+Z). The places and the scope come from <see cref="SymbolRenamer"/>.
    /// </summary>
    internal static class RenameSymbol
    {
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
                var target = SymbolRenamer.Find(text, caret);
                if (target == null)
                {
                    SetStatus("SQL Prompter: put the caret on a variable, alias, temporary table, CTE, SQLCMD variable or transaction name to rename it.");
                    return;
                }

                var current = target.Name;
                var label = "New name of the " + target.Description + " (" + target.Occurrences.Count + " place" + (target.Occurrences.Count == 1 ? string.Empty : "s") + " in " + target.Scope + "):";
                while (true)
                {
                    var window = new TextPromptWindow("Rename symbol", label, current);
                    ActiveEditor.SetOwner(window);
                    if (window.ShowDialog() != true)
                    {
                        return;
                    }

                    var error = SymbolRenamer.Validate(text, target, window.Value, out var name);
                    if (error == null)
                    {
                        if (view.TextBuffer.CurrentSnapshot != snapshot)
                        {
                            SetStatus("SQL Prompter: the script changed; rename again.");
                            return;
                        }

                        using (var edit = view.TextBuffer.CreateEdit())
                        {
                            foreach (var place in target.Occurrences)
                            {
                                edit.Replace(new Span(place.Start, place.Length), name);
                            }

                            edit.Apply();
                        }

                        Log.Write("Renamed the " + target.Description + " to " + name + " in " + target.Occurrences.Count + " places.");
                        SetStatus("SQL Prompter: renamed " + target.Description + " to " + name + " (" + target.Occurrences.Count + " places).");
                        return;
                    }

                    if (error == "The name is the same.")
                    {
                        return;
                    }

                    current = window.Value;
                    label = error + " New name of the " + target.Description + ":";
                }
            }
            catch (Exception ex)
            {
                Log.Error("Renaming the symbol failed", ex);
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
