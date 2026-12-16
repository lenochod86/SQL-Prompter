using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using SqlPrompter.Core.Completion;

namespace SqlPrompter.Ssms
{
    /// <summary>
    /// The order and the filter of the editor's own list: the rules of <see cref="ListOrdering"/>, the same as in the list that SQL Prompter runs itself
    /// (#521). The built-in manager showed the unfiltered list after the first typed character and did not select the best match.
    /// </summary>
    [Export(typeof(IAsyncCompletionItemManagerProvider))]
    [Name("SqlPrompter.ItemManager")]
    [ContentType(SqlContentType.Name)]
    [Order(Before = "default")]
    internal sealed class SqlCompletionItemManagerProvider : IAsyncCompletionItemManagerProvider
    {
        public IAsyncCompletionItemManager GetOrCreate(ITextView textView) => new SqlCompletionItemManager();
    }

    internal sealed class SqlCompletionItemManager : IAsyncCompletionItemManager
    {
        public Task<ImmutableArray<CompletionItem>> SortCompletionListAsync(IAsyncCompletionSession session, AsyncCompletionSessionInitialDataSnapshot data, CancellationToken token) =>
            Task.FromResult(ListOrdering.Sort(data.InitialItemList, i => i.SortText).ToImmutableArray());

        public Task<FilteredCompletionModel> UpdateCompletionListAsync(IAsyncCompletionSession session, AsyncCompletionSessionDataSnapshot data, CancellationToken token)
        {
            var typed = session.ApplicableToSpan.GetText(data.Snapshot);
            var loose = SettingsService.Current.Behavior.LooseMatching;
            // The category buttons (#588): the categories of the whole list, the chosen one from the selected filter.
            var offered = SuggestionCategories.Offered(data.InitialSortedItemList, SqlCompletionSource.CategoryOf);
            var chosen = data.SelectedFilters.Where(f => f.IsSelected).Select(f => SqlCompletionSource.CategoryOf(f.Filter)).FirstOrDefault(c => c.HasValue) ?? SuggestionCategory.All;
            var category = SuggestionCategories.Effective(offered, chosen);
            var inCategory = SuggestionCategories.Filter(data.InitialSortedItemList, category, SqlCompletionSource.CategoryOf);
            var matches = ListOrdering.Filter(inCategory, typed, i => i.FilterText, loose, SqlCompletionSource.StaysFirst);
            var items = matches
                .Select(i => new CompletionItemWithHighlight(i, Highlight(i, typed, loose)))
                .ToImmutableArray();
            var filters = offered.Where(c => c != SuggestionCategory.All)
                .Select(c => new CompletionFilterWithState(SqlCompletionSource.CategoryFilters[c], isAvailable: true, isSelected: c == category))
                .ToImmutableArray();
            var hard = session.Properties.TryGetProperty(SqlCompletionSource.HardSelectionKey, out bool hardValue) && hardValue;
            // Where a name of the user's own is probably typed (an alias) the selection stays soft even after a typed fragment matches, so Enter keeps
            // what was typed (#560); a firm selection there made `FROM sys.objects w` + Enter insert WHERE.
            var hint = hard ? UpdateSelectionHint.Selected : UpdateSelectionHint.SoftSelected;
            var model = new FilteredCompletionModel(items, items.Length == 0 ? -1 : 0, filters, hint, centerSelection: false, uniqueItem: null);
            return Task.FromResult(model);
        }

        private static ImmutableArray<Span> Highlight(CompletionItem item, string typed, bool loose)
        {
            if (typed.Length == 0)
            {
                return ImmutableArray<Span>.Empty;
            }

            var match = NameMatcher.Match(item.DisplayText, typed, loose);
            return match == null ? ImmutableArray<Span>.Empty : match.Runs().Select(run => new Span(run.Key, run.Value)).ToImmutableArray();
        }
    }
}
