using System.Collections.Generic;
using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Completion;
using SqlPrompter.Core.Model;
using SqlPrompter.Core.Navigation;
using SqlPrompter.Core.Sql;
using SqlPrompter.Metadata;
using Xunit;
using static SqlPrompter.Tests.TestSupport;

namespace SqlPrompter.Tests
{
    public class SynonymTests
    {
        private static DatabaseSnapshot WithSynonyms()
        {
            var objects = new[]
            {
                new DbObject(1, "dbo", "Users", DbObjectKind.Table, false),
                new DbObject(2, "dbo", "U", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[dbo].[Users]")),
                new DbObject(3, "dbo", "U2", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[dbo].[U]")),
                new DbObject(4, "dbo", "Remote", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[OtherServer].[Db].[dbo].[T]")),
                new DbObject(5, "dbo", "Dangling", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[dbo].[Missing]")),
                new DbObject(6, "dbo", "Contracts", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[Archive].[dbo].[Contracts]")),
                new DbObject(7, "dbo", "C2", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[dbo].[Contracts]")),
                new DbObject(8, "dbo", "Orders", DbObjectKind.Table, false),
                new DbObject(9, "dbo", "Self", DbObjectKind.Synonym, false, SqlIdentifier.SplitName("[test].[dbo].[Users]")),
            };
            return new DatabaseSnapshot("test", "dbo", new[] { "dbo" }, objects, "v1")
                .WithColumns(new Dictionary<int, IReadOnlyList<DbColumn>> { [1] = Columns("Id", "Name") });
        }

        /// <summary>The other database of the server the synonyms Contracts and C2 point into.</summary>
        private static DatabaseSnapshot Archive()
        {
            var objects = new[] { new DbObject(1, "dbo", "Contracts", DbObjectKind.Table, false) };
            return new DatabaseSnapshot("Archive", "dbo", new[] { "dbo" }, objects, "v1").WithColumns(new Dictionary<int, IReadOnlyList<DbColumn>>
            {
                [1] = new[] { new DbColumn("ContractId", "int", false), new DbColumn("Signed", "datetime", true) },
            });
        }

        /// <summary>Remote columns as SSMS gives them: a table of Archive, and dbo.T on the linked server OtherServer.</summary>
        private static SuggestionOptions Remote(IList<string> calls = null) =>
            new SuggestionOptions(SqlPrompter.Core.Settings.KeywordCase.MatchTyped, null, source =>
            {
                calls?.Add(string.Join(".", source.NameParts));
                if (source.NameParts.Count == 4)
                {
                    return string.Join(".", source.NameParts) == "OtherServer.Db.dbo.T" ? Columns("RemoteId", "RemoteName") : null;
                }

                var found = Readiness.Resolve(source, Archive());
                return found == null ? null : Archive().GetColumns(found);
            });

        private static string[] ColumnNames(IEnumerable<Suggestion> items) =>
            items.Where(i => i.Kind == SuggestionKind.Column).Select(i => i.DisplayText).OrderBy(x => x).ToArray();

        [Fact]
        public void NameIsSplitIntoParts()
        {
            Assert.Equal(new[] { "dbo", "Order Details" }, SqlIdentifier.SplitName("[dbo].[Order Details]"));
            Assert.Equal(new[] { "A", "B", "C" }, SqlIdentifier.SplitName("A.B.C"));
        }

        [Fact]
        public void SynonymsAreOffered()
        {
            var items = SuggestionBuilder.Build(Analyze("SELECT * FROM |"), WithSynonyms());

            var synonym = items.Single(i => i.DisplayText == "U");
            Assert.Equal(SuggestionKind.Table, synonym.Kind);
            Assert.Contains("synonym", synonym.Description);
            Assert.Contains("dbo.Users", synonym.Description);
        }

        [Theory]
        [InlineData("U")]
        [InlineData("U2")]
        [InlineData("Self")]
        public void ColumnsComeFromTheTargetAlsoThroughAChain(string name)
        {
            var db = WithSynonyms();

            var items = SuggestionBuilder.Build(Analyze("SELECT | FROM dbo." + name + " s"), db);
            Assert.Contains(items, i => i.Kind == SuggestionKind.Column && i.DisplayText == "Name");
            Assert.Equal(ReadinessState.Ready, Readiness.Evaluate(Analyze("SELECT | FROM dbo." + name + " s"), db).State);
        }

        [Theory]
        [InlineData("SELECT | FROM dbo.Contracts s")]
        [InlineData("SELECT s.| FROM dbo.Contracts s")]
        [InlineData("SELECT * FROM dbo.Contracts s WHERE |")]
        [InlineData("SELECT * FROM dbo.Users u JOIN dbo.Contracts s ON s.|")]
        [InlineData("SELECT Contracts.| FROM dbo.Contracts")]
        [InlineData("SELECT s.| FROM dbo.C2 s")]
        public void ASynonymIntoAnotherDatabaseOffersTheColumnsOfItsTarget(string sql)
        {
            var calls = new List<string>();

            var items = SuggestionBuilder.Build(Analyze(sql), WithSynonyms(), null, Remote(calls));

            Assert.Contains("ContractId", ColumnNames(items));
            Assert.Contains("Signed", ColumnNames(items));
            Assert.Contains("Archive.dbo.Contracts", calls);
            Assert.Equal(ReadinessState.Unsupported, Readiness.Evaluate(Analyze(sql), WithSynonyms()).State);
        }

        [Fact]
        public void ASynonymToALinkedServerOffersTheColumnsOfItsTarget()
        {
            var calls = new List<string>();

            var items = SuggestionBuilder.Build(Analyze("SELECT s.| FROM dbo.Remote s"), WithSynonyms(), null, Remote(calls));

            Assert.Equal(new[] { "RemoteId", "RemoteName" }, ColumnNames(items));
            Assert.Equal(new[] { "OtherServer.Db.dbo.T" }, calls.Distinct().ToArray());
        }

        [Fact]
        public void NothingIsOfferedForARemoteSynonymWhileItsColumnsLoad()
        {
            var options = new SuggestionOptions(SqlPrompter.Core.Settings.KeywordCase.MatchTyped, null, s => null);

            Assert.Empty(ColumnNames(SuggestionBuilder.Build(Analyze("SELECT s.| FROM dbo.Contracts s"), WithSynonyms(), null, options)));
        }

        [Fact]
        public void TheStarOfASynonymIntoAnotherDatabaseExpandsToTheColumnsOfItsTarget()
        {
            const string sql = "SELECT * FROM dbo.Contracts s";
            var caret = sql.IndexOf('*') + 1;
            var options = Remote().WithEditor(new EditorLayout { NewLine = "\n", LinePrefix = "SELECT " });

            var expansion = StarExpander.TryExpand(sql, caret, WithSynonyms(), ScriptModel.Build(sql, caret), options);

            Assert.NotNull(expansion);
            Assert.Equal("SELECT s.ContractId,\n       s.Signed FROM dbo.Contracts s", sql.Remove(expansion.Start, expansion.Length).Insert(expansion.Start, expansion.Text));
        }

        [Fact]
        public void TheStarOfASynonymToALinkedServerExpandsToTheColumnsOfItsTarget()
        {
            const string sql = "SELECT * FROM dbo.Remote r";
            var caret = sql.IndexOf('*') + 1;

            var expansion = StarExpander.TryExpand(sql, caret, WithSynonyms(), ScriptModel.Build(sql, caret), Remote().WithEditor(new EditorLayout { NewLine = "\n" }));

            Assert.NotNull(expansion);
            Assert.Contains("r.RemoteId", expansion.Text);
            Assert.Contains("r.RemoteName", expansion.Text);
        }

        [Theory]
        [InlineData("Contracts", "Archive.dbo.Contracts")]
        [InlineData("C2", "Archive.dbo.Contracts")]
        [InlineData("Remote", "OtherServer.Db.dbo.T")]
        public void TheRemoteTargetOfASynonymIsFound(string name, string expected)
        {
            var source = new TableSource(TableSourceKind.Object, new[] { "dbo", name }, "s", 0);

            var target = Readiness.RemoteSynonymTarget(source, WithSynonyms());

            Assert.Equal(expected, string.Join(".", target.NameParts));
            Assert.Equal("s", target.Alias);
            Assert.True(Readiness.IsRemote(source, WithSynonyms()));
        }

        [Theory]
        [InlineData("U")]
        [InlineData("Self")]
        [InlineData("Dangling")]
        [InlineData("Users")]
        public void SynonymsOfThisDatabaseAndTablesAreNotRemote(string name)
        {
            var source = new TableSource(TableSourceKind.Object, new[] { "dbo", name }, "s", 0);

            Assert.Null(Readiness.RemoteSynonymTarget(source, WithSynonyms()));
            Assert.False(Readiness.IsRemote(source, WithSynonyms()));
        }

        [Fact]
        public void ASynonymWithoutAKnownTargetOffersNoColumns()
        {
            var db = WithSynonyms();
            var context = Analyze("SELECT | FROM dbo.Dangling s");

            Assert.DoesNotContain(SuggestionBuilder.Build(context, db, null, Remote()), i => i.Kind == SuggestionKind.Column);
            Assert.Equal(ReadinessState.Unsupported, Readiness.Evaluate(context, db).State);
        }

        [Fact]
        public void ARemoteSynonymDoesNotStopTheLoadOfTheColumnsOfTheOtherTables()
        {
            // The columns of dbo.Orders are not loaded yet: they must be requested even though the synonym comes first.
            var readiness = Readiness.Evaluate(Analyze("SELECT | FROM dbo.Contracts s JOIN dbo.Orders o ON 1 = 1"), WithSynonyms());

            Assert.Equal(ReadinessState.NeedsColumns, readiness.State);
            Assert.Equal(new[] { "Orders" }, readiness.MissingColumns.Select(o => o.Name).ToArray());
        }

        private static HoverText Hover(string marked)
        {
            var caret = marked.IndexOf('|');
            return HoverInfo.At(marked.Remove(caret, 1), caret, WithSynonyms(), db => string.Equals(db, "Archive", System.StringComparison.OrdinalIgnoreCase) ? Archive() : null);
        }

        [Fact]
        public void TheTooltipOfASynonymIntoAnotherDatabaseNamesItsTarget()
        {
            Assert.Equal("Synonym dbo.Contracts -> Archive.dbo.Contracts\n2 columns", Hover("SELECT * FROM dbo.Contr|acts s").Text);
            Assert.Equal("Synonym dbo.Remote -> OtherServer.Db.dbo.T", Hover("SELECT * FROM dbo.Rem|ote s").Text);
        }

        [Theory]
        [InlineData("SELECT s.Sig|ned FROM dbo.Contracts s", "Column s.Signed: datetime NULL")]
        [InlineData("SELECT Contracts.Sig|ned FROM dbo.Contracts", "Column Contracts.Signed: datetime NULL")]
        public void AColumnOfASynonymIntoAnotherDatabaseShowsItsType(string marked, string expected)
        {
            var info = Hover(marked);

            Assert.StartsWith(expected, info.Text);
            Assert.Equal("Archive", info.Database);
        }
    }
}
