using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using SqlPrompter.Core.Navigation;
using SqlPrompter.Metadata;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// Find Invalid Objects (#582): checks the modules and synonyms of the database of the window in the background (read-only) and lists those that refer to
    /// missing objects or columns in the popup. Enter opens an object; the first items script all of them as ALTER in one window or copy the list.
    /// </summary>
    internal static class FindInvalidObjects
    {
        private const string ApplicationName = "SQL Prompter";
        private static int running;

        public static void Run(IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (view == null)
            {
                return;
            }

            try
            {
                var connection = SsmsConnection.GetActive();
                if (connection == null || !connection.CanConnect)
                {
                    Tell("SQL Prompter: the window is not connected.");
                    return;
                }

                if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
                {
                    Tell("SQL Prompter: Find Invalid Objects is already running.");
                    return;
                }

                var database = SqlBatch.FindUsedDatabase(view.TextBuffer.CurrentSnapshot, view.Caret.Position.BufferPosition.Position) ?? connection.Database;
                var target = string.IsNullOrEmpty(database) ? connection : connection.WithDatabase(database);
                var loader = new InvalidObjectLoader(() => SqlClientConnections.Create(target.BuildConnectionString(ApplicationName)));
                var definitions = new DefinitionLoader(() => SqlClientConnections.Create(target.BuildConnectionString(ApplicationName)));
                Tell("SQL Prompter: looking for invalid objects in " + database + "...");
#pragma warning disable VSSDK007 // fire and forget on purpose
                ThreadHelper.JoinableTaskFactory.RunAsync(() => FindAsync(view, loader, definitions, database)).Task.FileAndForget("sqlprompter/invalidobjects");
#pragma warning restore VSSDK007
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref running, 0);
                Log.Error("Find invalid objects failed", ex);
            }
        }

        private static async Task FindAsync(IWpfTextView view, InvalidObjectLoader loader, DefinitionLoader definitions, string database)
        {
            IReadOnlyList<InvalidObject> result = null;
            var started = DateTime.UtcNow;
            try
            {
                var lastReport = 0;
                var progress = new Progress(p =>
                {
                    if (p.Item1 - lastReport < 25 && p.Item1 != p.Item2)
                    {
                        return;
                    }

                    lastReport = p.Item1;
#pragma warning disable VSSDK007 // the status bar is updated on the UI thread
                    ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                    {
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        Tell("SQL Prompter: checking the modules of " + database + " (" + p.Item1 + " of " + p.Item2 + ")...");
                    }).Task.FileAndForget("sqlprompter/invalidobjects/progress");
#pragma warning restore VSSDK007
                });
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                {
                    result = await Task.Run(() => loader.LoadAsync(progress, timeout.Token)).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Looking for invalid objects in " + database + " failed", ex);
            }
            finally
            {
                Interlocked.Exchange(ref running, 0);
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (result == null)
            {
                Tell("SQL Prompter: looking for invalid objects in " + database + " failed (see the log).");
                return;
            }

            Log.Write("Find invalid objects: " + result.Count + " in " + database + " (" + (int)(DateTime.UtcNow - started).TotalSeconds + " s).");
            if (result.Count == 0)
            {
                Tell("SQL Prompter: no invalid objects in " + database + ".");
                return;
            }

            var items = new List<Tuple<string, string, Action>>
            {
                Tuple.Create<string, string, Action>("Script all " + result.Count + " as ALTER", "Opens the scripts of all invalid objects in one new window.", () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
#pragma warning disable VSSDK007 // fire and forget on purpose
                    ThreadHelper.JoinableTaskFactory.RunAsync(() => ScriptAllAsync(definitions, result, database)).Task.FileAndForget("sqlprompter/invalidobjects/script");
#pragma warning restore VSSDK007
                }),
                Tuple.Create<string, string, Action>("Copy the list", "Copies the objects, their kinds and what is missing as text.", () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    Clipboard.SetText(InvalidObjects.ToText(result));
                    Tell("SQL Prompter: the list of " + result.Count + " invalid objects is copied.");
                }),
            };

            foreach (var invalid in result)
            {
                var item = invalid;
                items.Add(Tuple.Create<string, string, Action>(item.FullName + "  (" + item.KindText + ")", "missing: " + string.Join(", ", item.Problems), () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (item.TypeCode == "SN")
                    {
                        Tell("SQL Prompter: the synonym " + item.FullName + " points to " + string.Join(", ", item.Problems) + ", which does not exist.");
                        return;
                    }

                    GoToDefinitionHandler.OpenObject(view, item.Schema, item.Name);
                }));
            }

            Tell("SQL Prompter: " + result.Count + " invalid objects in " + database + ".");
            QuickActionsPopup.ShowItems(view, items, "Invalid objects of " + database + ": type to filter; Enter opens the object, Esc closes");
        }

        private static async Task ScriptAllAsync(DefinitionLoader loader, IReadOnlyList<InvalidObject> objects, string database)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Tell("SQL Prompter: scripting " + objects.Count + " objects...");
            var script = new StringBuilder();
            script.Append("-- Invalid objects of ").Append(database).Append(" (SQL Prompter, Find Invalid Objects)\r\n\r\n");
            try
            {
                await Task.Run(() => AppendScriptsAsync(loader, objects, script)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error("Scripting the invalid objects failed", ex);
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!SsmsConnection.OpenNewWindow(database, script.ToString()))
            {
                Tell("SQL Prompter: the new window could not be opened.");
                return;
            }

            Tell("SQL Prompter: scripted " + objects.Count + " invalid objects.");
        }

        private static async Task AppendScriptsAsync(DefinitionLoader loader, IReadOnlyList<InvalidObject> objects, StringBuilder script)
        {
            foreach (var item in objects)
            {
                script.Append("-- ").Append(item.FullName).Append(" (").Append(item.KindText).Append("): missing ").Append(string.Join(", ", item.Problems)).Append("\r\n");
                if (item.TypeCode == "SN")
                {
                    script.Append("GO\r\n\r\n");
                    continue;
                }

                ObjectDefinition definition;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    definition = await loader.LoadAsync(null, item.Schema, item.Name, timeout.Token).ConfigureAwait(false);
                }

                script.Append(definition == null ? "-- (no readable definition)\r\n" : DefinitionScript.ToAlter(definition.Script).TrimEnd() + "\r\n");
                script.Append("GO\r\n\r\n");
            }
        }

        private static void Tell(string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(SVsStatusbar)) is IVsStatusbar statusBar)
            {
                statusBar.SetText(text);
            }
        }

        private sealed class Progress : IProgress<Tuple<int, int>>
        {
            private readonly Action<Tuple<int, int>> report;

            public Progress(Action<Tuple<int, int>> report)
            {
                this.report = report;
            }

            public void Report(Tuple<int, int> value) => report(value);
        }
    }
}
