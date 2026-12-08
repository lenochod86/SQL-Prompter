using System.Collections.Generic;
using System.Linq;
using SqlPrompter.Core.Completion;
using SqlPrompter.Core.Model;
using SqlPrompter.Metadata;
using Xunit;
using static SqlPrompter.Tests.TestSupport;

namespace SqlPrompter.Tests
{
    /// <summary>#565: after JOIN the tables related by a foreign key stay above the other matches while text is typed.</summary>
    public class RelatedTablesFirstTests
    {
        /// <summary>UserQualifications points to Users; QualityChecks and Qualifiers are not related to anything.</summary>
        private static DatabaseSnapshot Schema()
        {
            var objects = new[]
            {
                new DbObject(1, "dbo", "Users", DbObjectKind.Table, false),
                new DbObject(2, "dbo", "QualityChecks", DbObjectKind.Table, false),
                new DbObject(3, "dbo", "UserQualifications", DbObjectKind.Table, false),
                new DbObject(4, "dbo", "Qualifiers", DbObjectKind.Table, false),
            };
            var keys = new[]
            {
                new DbForeignKey("FK_UserQualifications_Users", 3, 1, new[] { new DbForeignKeyColumn("IdUser", "IdUser") }),
            };
            return new DatabaseSnapshot("db", "dbo", new[] { "dbo" }, objects, "v1", null, null, null, keys,
                new Dictionary<int, IReadOnlyList<string>> { [1] = new[] { "IdUser" } });
        }

        private static IReadOnlyList<Suggestion> Shown(string sql, string typed)
        {
            var items = ListOrdering.Sort(SuggestionBuilder.Build(Analyze(sql), Schema()), s => s.SortText);
            return ListOrdering.Filter(items, typed, s => s.FilterText, true, s => s.StaysFirst);
        }

        [Fact]
        public void RelatedTableThatMatchesAsASubstringComesBeforeAPrefixMatch()
        {
            var shown = Shown("SELECT * FROM dbo.Users u JOIN Qual|", "Qual");

            Assert.True(shown[0].StaysFirst);
            Assert.Equal("UserQualifications", shown[0].DisplayText);
            Assert.Contains(shown, s => s.DisplayText == "QualityChecks" && !s.StaysFirst);
        }

        [Fact]
        public void EveryRelatedMatchIsAboveEveryUnrelatedTable()
        {
            var shown = Shown("SELECT * FROM dbo.Users u JOIN Q|", "Q");

            var lastRelated = shown.Select((s, i) => new { s, i }).Where(x => x.s.StaysFirst).Max(x => x.i);
            var firstOther = shown.Select((s, i) => new { s, i }).Where(x => !x.s.StaysFirst).Min(x => x.i);
            Assert.True(lastRelated < firstOther);
        }

        [Fact]
        public void WithoutTypedTextTheOrderStays()
        {
            var items = ListOrdering.Sort(SuggestionBuilder.Build(Analyze("SELECT * FROM dbo.Users u JOIN |"), Schema()), s => s.SortText);

            Assert.Equal(items, ListOrdering.Filter(items, string.Empty, s => s.FilterText, true, s => s.StaysFirst));
        }

        [Fact]
        public void UnrelatedItemsKeepTheOrderByTheKindOfMatch()
        {
            var shown = Shown("SELECT * FROM dbo.Users u JOIN Qual|", "Qual").Where(s => !s.StaysFirst && s.Kind == SuggestionKind.Table).Select(s => s.DisplayText).ToList();

            // Prefix matches first, then the substring (the plain UserQualifications item).
            Assert.True(shown.IndexOf("QualityChecks") < shown.IndexOf("UserQualifications"));
        }

        [Fact]
        public void OnlyTheForeignKeyItemsStayFirst()
        {
            var items = SuggestionBuilder.Build(Analyze("SELECT * FROM dbo.Users u JOIN |"), Schema());

            Assert.All(items.Where(s => s.StaysFirst), s => Assert.Equal(JoinSuggestionsGroup, s.Group));
            Assert.Contains(items, s => s.StaysFirst);
            Assert.DoesNotContain(SuggestionBuilder.Build(Analyze("SELECT * FROM |"), Schema()), s => s.StaysFirst);
        }

        private const int JoinSuggestionsGroup = -1;
    }
}
