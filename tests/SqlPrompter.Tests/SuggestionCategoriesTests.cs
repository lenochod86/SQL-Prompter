using System.Linq;
using SqlPrompter.Core.Completion;
using Xunit;

namespace SqlPrompter.Tests
{
    public class SuggestionCategoriesTests
    {
        private static readonly (string Name, SuggestionCategory? Category)[] FromList =
        {
            ("Orders", SuggestionCategory.Tables),
            ("#work", SuggestionCategory.Tables),
            ("OrderTotals", SuggestionCategory.Views),
            ("ufnSplit", SuggestionCategory.Functions),
            ("WHERE", SuggestionCategory.Other),
            ("Loading", null),
        };

        [Theory]
        [InlineData(SuggestionKind.Table, SuggestionCategory.Tables)]
        [InlineData(SuggestionKind.ScriptTable, SuggestionCategory.Tables)]
        [InlineData(SuggestionKind.View, SuggestionCategory.Views)]
        [InlineData(SuggestionKind.Column, SuggestionCategory.Columns)]
        [InlineData(SuggestionKind.TableFunction, SuggestionCategory.Functions)]
        [InlineData(SuggestionKind.ScalarFunction, SuggestionCategory.Functions)]
        [InlineData(SuggestionKind.Function, SuggestionCategory.Functions)]
        [InlineData(SuggestionKind.Procedure, SuggestionCategory.Procedures)]
        [InlineData(SuggestionKind.Snippet, SuggestionCategory.Snippets)]
        [InlineData(SuggestionKind.Keyword, SuggestionCategory.Other)]
        [InlineData(SuggestionKind.Schema, SuggestionCategory.Other)]
        [InlineData(SuggestionKind.Variable, SuggestionCategory.Other)]
        public void KindsMapToCategories(SuggestionKind kind, SuggestionCategory expected) => Assert.Equal(expected, SuggestionCategories.Of(kind));

        [Fact]
        public void OnlyCategoriesWithItemsAreOfferedAfterAll()
        {
            Assert.Equal(new[] { SuggestionCategory.All, SuggestionCategory.Tables, SuggestionCategory.Views, SuggestionCategory.Functions, SuggestionCategory.Other },
                SuggestionCategories.Offered(FromList, i => i.Category));
        }

        [Fact]
        public void AListOfOneCategoryOffersNoChoice()
        {
            Assert.Empty(SuggestionCategories.Offered(new SuggestionCategory?[] { SuggestionCategory.Columns, SuggestionCategory.Columns, null }, c => c));
            Assert.Empty(SuggestionCategories.Offered(new SuggestionCategory?[0], c => c));
        }

        [Fact]
        public void FilterKeepsTheItemsOfTheCategoryInTheirOrder()
        {
            Assert.Equal(new[] { "Orders", "#work" }, SuggestionCategories.Filter(FromList, SuggestionCategory.Tables, i => i.Category).Select(i => i.Name));
            Assert.Equal(new[] { "OrderTotals" }, SuggestionCategories.Filter(FromList, SuggestionCategory.Views, i => i.Category).Select(i => i.Name));
            Assert.Equal(FromList.Length, SuggestionCategories.Filter(FromList, SuggestionCategory.All, i => i.Category).Count());
            Assert.Empty(SuggestionCategories.Filter(FromList, SuggestionCategory.Snippets, i => i.Category));
        }

        [Fact]
        public void NextGoesRoundTheOfferedCategories()
        {
            var offered = SuggestionCategories.Offered(FromList, i => i.Category);
            Assert.Equal(SuggestionCategory.Tables, SuggestionCategories.Next(offered, SuggestionCategory.All, 1));
            Assert.Equal(SuggestionCategory.Functions, SuggestionCategories.Next(offered, SuggestionCategory.Views, 1));
            Assert.Equal(SuggestionCategory.All, SuggestionCategories.Next(offered, SuggestionCategory.Other, 1));
            Assert.Equal(SuggestionCategory.Other, SuggestionCategories.Next(offered, SuggestionCategory.All, -1));
            Assert.Equal(SuggestionCategory.Tables, SuggestionCategories.Next(offered, SuggestionCategory.Snippets, 1));
            Assert.Equal(SuggestionCategory.Views, SuggestionCategories.Next(new SuggestionCategory[0], SuggestionCategory.Views, 1));
        }

        [Fact]
        public void AChosenCategoryTheListDoesNotOfferFallsBackToAll()
        {
            var offered = SuggestionCategories.Offered(FromList, i => i.Category);
            Assert.Equal(SuggestionCategory.Views, SuggestionCategories.Effective(offered, SuggestionCategory.Views));
            Assert.Equal(SuggestionCategory.All, SuggestionCategories.Effective(offered, SuggestionCategory.Snippets));
        }
    }
}
