using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlPrompter.Core.Completion
{
    /// <summary>The categories that narrow the suggestion list (#588); <see cref="All"/> shows every item.</summary>
    public enum SuggestionCategory
    {
        All,
        Tables,
        Views,
        Columns,
        Functions,
        Procedures,
        Snippets,
        Other,
    }

    /// <summary>The category of a suggestion, the categories a list offers, and the moves between them (Ctrl+Up, Ctrl+Down).</summary>
    public static class SuggestionCategories
    {
        /// <summary>The category that the kind of a suggestion belongs to (never <see cref="SuggestionCategory.All"/>).</summary>
        public static SuggestionCategory Of(SuggestionKind kind)
        {
            switch (kind)
            {
                case SuggestionKind.Table:
                case SuggestionKind.ScriptTable:
                    return SuggestionCategory.Tables;
                case SuggestionKind.View:
                    return SuggestionCategory.Views;
                case SuggestionKind.Column:
                    return SuggestionCategory.Columns;
                case SuggestionKind.Function:
                case SuggestionKind.ScalarFunction:
                case SuggestionKind.TableFunction:
                    return SuggestionCategory.Functions;
                case SuggestionKind.Procedure:
                    return SuggestionCategory.Procedures;
                case SuggestionKind.Snippet:
                    return SuggestionCategory.Snippets;
                default:
                    return SuggestionCategory.Other;
            }
        }

        /// <summary>The name shown on the button and in its tooltip.</summary>
        public static string Name(SuggestionCategory category) => category.ToString();

        /// <summary>
        /// The categories to offer for a list: <see cref="SuggestionCategory.All"/> and the categories that have items, in the order of the enum. A list whose
        /// items are all of one category gets no choice (an empty list): the buttons would only repeat it.
        /// </summary>
        public static IReadOnlyList<SuggestionCategory> Offered<T>(IEnumerable<T> items, Func<T, SuggestionCategory?> categoryOf)
        {
            var present = new HashSet<SuggestionCategory>();
            foreach (var item in items)
            {
                var category = categoryOf(item);
                if (category.HasValue && category.Value != SuggestionCategory.All)
                {
                    present.Add(category.Value);
                }
            }

            if (present.Count < 2)
            {
                return new SuggestionCategory[0];
            }

            return new[] { SuggestionCategory.All }.Concat(present.OrderBy(c => c)).ToArray();
        }

        /// <summary>The active category for a list: the chosen one while the list offers it, otherwise <see cref="SuggestionCategory.All"/>.</summary>
        public static SuggestionCategory Effective(IReadOnlyList<SuggestionCategory> offered, SuggestionCategory chosen) =>
            offered.Contains(chosen) ? chosen : SuggestionCategory.All;

        /// <summary>The items of the category (all of them for <see cref="SuggestionCategory.All"/>); an item without a category is shown only in All.</summary>
        public static IEnumerable<T> Filter<T>(IEnumerable<T> items, SuggestionCategory category, Func<T, SuggestionCategory?> categoryOf) =>
            category == SuggestionCategory.All ? items : items.Where(i => categoryOf(i) == category);

        /// <summary>The next (step 1) or the previous (step -1) offered category, round; the current one when nothing is offered.</summary>
        public static SuggestionCategory Next(IReadOnlyList<SuggestionCategory> offered, SuggestionCategory current, int step)
        {
            if (offered.Count == 0)
            {
                return current;
            }

            var index = IndexOf(offered, current);
            if (index < 0)
            {
                index = 0;
            }

            var next = ((index + Math.Sign(step)) % offered.Count + offered.Count) % offered.Count;
            return offered[next];
        }

        private static int IndexOf(IReadOnlyList<SuggestionCategory> list, SuggestionCategory value)
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] == value)
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
