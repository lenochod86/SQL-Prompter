using System;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Utilities;
using SqlPrompter.Core.Navigation;
using SqlPrompter.Metadata;

namespace SqlPrompter.Ssms
{
    /// <summary>The tooltip over a name (#220): what an alias, table, column, variable, function or procedure is, from the loaded metadata.</summary>
    [Export(typeof(IAsyncQuickInfoSourceProvider))]
    [Name("SqlPrompter.QuickInfo")]
    [ContentType(SqlContentType.Name)]
    [Order(Before = "Default Quick Info Presenter")]
    internal sealed class HoverQuickInfoProvider : IAsyncQuickInfoSourceProvider
    {
        [Import]
        internal MetadataService Metadata { get; set; }

        public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer) => new HoverQuickInfoSource(Metadata);
    }

    internal sealed class HoverQuickInfoSource : IAsyncQuickInfoSource
    {
        private readonly MetadataService metadata;

        public HoverQuickInfoSource(MetadataService metadata)
        {
            this.metadata = metadata;
        }

        public async Task<QuickInfoItem> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            try
            {
                if (!SettingsService.Current.Behavior.ShowHover)
                {
                    return null;
                }

                var snapshot = session.TextView.TextSnapshot;
                var point = session.GetTriggerPoint(snapshot);
                if (point == null)
                {
                    return null;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                var position = point.Value.Position;
                if (!SqlBatch.TryGet(snapshot, position, out var batchStart, out var batch))
                {
                    return null;
                }

                var cache = metadata?.CacheForActiveWindow(out _, SqlBatch.FindUsedDatabase(snapshot, position));
                var others = metadata?.OtherDatabases();
                var info = HoverInfo.At(batch, position - batchStart, cache?.Current, others == null ? (System.Func<string, SqlPrompter.Core.Model.IDatabaseMetadata>)null : others.Snapshot);
                if (info == null)
                {
                    return null;
                }

                // The description from the database (MS_Description) of the table, column or procedure (#220, #206): asked for lazily, never waited for long.
                var text = info.Text;
                // The database the object is in: the window's own, or another one of the server (a three-part name, #443).
                var objectDatabase = info.Database == null ? cache?.Current as DatabaseSnapshot : others?.Snapshot(info.Database);
                if (info.DescriptionObject != null && objectDatabase != null && SettingsService.Current.Behavior.ShowDbDescriptions)
                {
                    SqlPrompter.Metadata.ObjectDescriptions got = null;
                    var arrived = new TaskCompletionSource<bool>();
                    DescriptionPreview.RequestAll(new DefinitionRef(objectDatabase.DatabaseName, info.DescriptionSchema, info.DescriptionObject), d =>
                    {
                        got = d;
                        arrived.TrySetResult(true);
                    });
                    if (await Task.WhenAny(arrived.Task, Task.Delay(1500, cancellationToken)) == arrived.Task && got != null)
                    {
                        var descriptions = got;
                        var description = info.DescriptionColumn != null
                            ? descriptions.Columns.FirstOrDefault(c => string.Equals(c.Key, info.DescriptionColumn, StringComparison.OrdinalIgnoreCase)).Value
                            : descriptions.ObjectDescription;
                        if (!string.IsNullOrWhiteSpace(description))
                        {
                            text += "\n\n" + SqlPrompter.Core.Completion.DescriptionText.Format(description, null);
                        }
                    }
                }

                var span = snapshot.CreateTrackingSpan(batchStart + info.Start, info.Length, SpanTrackingMode.EdgeInclusive);
                // SSMS already shows the kind, name (and parameters) of an object: leave those lines out, keep the description (#422).
                if (info.LinesInSsms > 0)
                {
                    var rest = text.Split(new[] { '\n' }, info.LinesInSsms + 1);
                    text = rest.Length > info.LinesInSsms ? rest[info.LinesInSsms].TrimStart('\n') : string.Empty;
                }

                var lines = text.Length == 0
                    ? new System.Collections.Generic.List<object>()
                    : text.Split('\n').Select(l => (object)new ClassifiedTextElement(new ClassifiedTextRun("natural language", l))).ToList();
                if (lines.Count == 0 && info.DocumentationUrl == null && info.DescriptionObject == null)
                {
                    // A local variable: SSMS shows its type itself (#603).
                    return null;
                }

                if (info.DocumentationUrl != null)
                {
                    // A built-in function (#585): a link to its documentation, opened in the browser only when clicked.
                    var url = info.DocumentationUrl;
                    lines.Add(new ClassifiedTextElement(new ClassifiedTextRun("natural language", "Microsoft documentation", () => OpenDocumentation(url), url, ClassifiedTextRunStyle.Underline)));
                }

                if (info.DescriptionObject != null && info.DescriptionColumn == null && objectDatabase is DatabaseSnapshot database)
                {
                    // The definition of the object below the short info, loaded in the background (#350).
                    lines.Add(HoverDefinitionPanel.Create(new DefinitionRef(database.DatabaseName, info.DescriptionSchema, info.DescriptionObject),
                        SqlPrompter.Core.Model.ObjectSummary.For(database, info.DescriptionSchema, info.DescriptionObject)));
                }

                return new QuickInfoItem(span, new ContainerElement(ContainerElementStyle.Stacked, lines));
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("Building the tooltip failed", ex);
                return null;
            }
        }

        private static void OpenDocumentation(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error("Opening the documentation failed", ex);
            }
        }

        public void Dispose()
        {
        }
    }
}
