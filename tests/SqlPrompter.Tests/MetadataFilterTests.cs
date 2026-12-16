using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SqlPrompter.Core.Model;
using SqlPrompter.Core.Settings;
using SqlPrompter.Metadata;
using Xunit;

namespace SqlPrompter.Tests
{
    public class MetadataFilterTests
    {
        private static MetadataFilter Filter(MetadataLoadMode mode, bool linked = true, params (string Server, string Database, string Schema)[] rules) =>
            new MetadataFilter(new MetadataLoadSettings
            {
                Mode = mode,
                LoadLinkedServers = linked,
                Rules = rules.Select(r => new MetadataLoadRule { Server = r.Server, Database = r.Database, Schema = r.Schema }).ToList(),
            });

        private static DatabaseSnapshot Shop()
        {
            var orders = new DbObject(1, "dbo", "Orders", DbObjectKind.Table, false);
            var archive = new DbObject(2, "archive", "Orders", DbObjectKind.Table, false);
            var report = new DbObject(3, "report", "Totals", DbObjectKind.View, false);
            var columns = new Dictionary<int, IReadOnlyList<DbColumn>>
            {
                [1] = new[] { new DbColumn("IdOrder", "int", false) },
                [2] = new[] { new DbColumn("IdOrder", "int", false) },
            };
            return new DatabaseSnapshot("Shop", "dbo", new[] { "dbo", "archive", "report" }, new[] { orders, archive, report }, "v1", columns,
                databases: new[] { "Shop", "ShopArchive" },
                linkedServers: new[] { "REMOTE" },
                foreignKeys: new[] { new DbForeignKey("FK_a", 2, 1, new[] { new DbForeignKeyColumn("IdOrder", "IdOrder") }) },
                procedures: new[] { new DbProcedure(4, "dbo", "AddOrder", new DbParameter[0]), new DbProcedure(5, "archive", "Move", new DbParameter[0]) });
        }

        [Theory]
        [InlineData("Archive*", "ArchiveShop", false)]
        [InlineData("Archive*", "archive2025", false)]
        [InlineData("Archive*", "Shop", true)]
        [InlineData("Shop?", "Shop1", false)]
        [InlineData("Shop?", "Shop", true)]
        public void AllExceptTheseLeavesOutMatchingDatabases(string pattern, string database, bool loads) =>
            Assert.Equal(loads, Filter(MetadataLoadMode.AllExceptThese, true, ("*", pattern, null)).LoadsDatabase("PROD01", database));

        [Fact]
        public void AnEmptyServerOrDatabaseMatchesEverything()
        {
            var filter = Filter(MetadataLoadMode.AllExceptThese, true, ("", "Archive*", ""));
            Assert.False(filter.LoadsDatabase("any", "ArchiveX"));
            Assert.False(Filter(MetadataLoadMode.AllExceptThese, true, ("TEST*", "", "")).LoadsDatabase("test01", "Shop"));
            Assert.True(Filter(MetadataLoadMode.AllExceptThese, true, ("TEST*", "", "")).LoadsDatabase("PROD01", "Shop"));
        }

        [Fact]
        public void OnlyTheseLoadsOnlyMatchingDatabases()
        {
            var filter = Filter(MetadataLoadMode.OnlyThese, true, ("localhost*", "Shop", null), ("PROD01", "Sales*", "dbo"));
            Assert.True(filter.LoadsDatabase("localhost,1433", "Shop"));
            Assert.True(filter.LoadsDatabase("PROD01", "SalesEU"));
            Assert.False(filter.LoadsDatabase("PROD01", "Shop"));
            Assert.False(filter.LoadsDatabase("localhost", "Other"));
            Assert.True(filter.ShowsSchema("PROD01", "SalesEU", "DBO"));
            Assert.False(filter.ShowsSchema("PROD01", "SalesEU", "archive"));
            Assert.True(filter.ShowsSchema("localhost", "Shop", "archive"));
        }

        [Fact]
        public void AllLoadsEverythingAndIgnoresTheRules()
        {
            var filter = Filter(MetadataLoadMode.All, true, ("*", "*", null));
            Assert.True(filter.LoadsDatabase("x", "y"));
            Assert.True(filter.ShowsSchema("x", "y", "z"));
        }

        [Fact]
        public void ARuleWithASchemaLeavesOutOnlyThatSchema()
        {
            var filter = Filter(MetadataLoadMode.AllExceptThese, true, ("", "Shop", "archive"));
            Assert.True(filter.LoadsDatabase("srv", "Shop"));
            Assert.False(filter.ShowsSchema("srv", "Shop", "Archive"));
            Assert.True(filter.ShowsSchema("srv", "Shop", "dbo"));
            Assert.True(filter.ShowsSchema("srv", "Other", "archive"));

            var shown = filter.Apply(Shop(), "srv");
            Assert.Equal(new[] { "dbo", "report" }, shown.Schemas);
            Assert.Equal(new[] { "dbo.Orders", "report.Totals" }, shown.Objects.Select(o => o.Schema + "." + o.Name));
            Assert.Null(shown.FindObject("archive", "Orders"));
            Assert.Equal(new[] { "AddOrder" }, shown.Procedures.Select(p => p.Name));
            Assert.Empty(shown.ForeignKeys);
            Assert.NotNull(shown.GetColumns(shown.FindObject("dbo", "Orders")));
            Assert.Equal(new[] { "Shop", "ShopArchive" }, shown.Databases);
            Assert.Equal("v1", shown.Version);
        }

        [Fact]
        public void ASnapshotThatNeedsNoFilterIsKept()
        {
            var snapshot = Shop();
            Assert.Same(snapshot, Filter(MetadataLoadMode.AllExceptThese, true, ("", "Other", "archive")).Apply(snapshot, "srv"));
            Assert.Same(snapshot, MetadataFilter.None.Apply(snapshot, "srv"));
        }

        [Fact]
        public async System.Threading.Tasks.Task LinkedServersSwitchedOffLoadNothing()
        {
            var filter = Filter(MetadataLoadMode.All, false);
            Assert.Empty(filter.Apply(Shop(), "srv").LinkedServers);
            var loader = filter.Wrap(new FakeLoader(), "srv");
            Assert.Empty((await loader.LoadLinkedDatabasesAsync("REMOTE", CancellationToken.None)));
            Assert.Empty((await loader.LoadLinkedObjectsAsync("REMOTE", "db", CancellationToken.None)));
            Assert.Empty((await loader.LoadLinkedColumnsAsync("REMOTE", "db", "dbo", "t", CancellationToken.None)));
            Assert.Equal(new[] { "REMOTE" }, (await Filter(MetadataLoadMode.All, true).Wrap(new FakeLoader(), "srv").LoadAsync(CancellationToken.None)).LinkedServers);
        }

        [Fact]
        public async System.Threading.Tasks.Task TheWrappedLoaderFiltersTheLoadedSnapshot()
        {
            var loader = Filter(MetadataLoadMode.OnlyThese, true, ("", "Shop", "dbo")).Wrap(new FakeLoader(), "srv");
            Assert.Equal(new[] { "Orders" }, (await loader.LoadAsync(CancellationToken.None)).Objects.Select(o => o.Name));
            Assert.Equal("v1", (await loader.GetVersionAsync(CancellationToken.None)));

            // The database of the connection decides, not the name the snapshot carries.
            var byConnection = Filter(MetadataLoadMode.AllExceptThese, true, ("", "Sales", "archive")).Wrap(new FakeLoader(), "srv", "Sales");
            Assert.DoesNotContain("archive", (await byConnection.LoadAsync(CancellationToken.None)).Schemas);
        }

        [Fact]
        public void SettingsKeepTheModeAsTextAndTheFingerprintChangesWithTheRules()
        {
            var settings = new PrompterSettings();
            settings.Metadata.Mode = MetadataLoadMode.AllExceptThese;
            settings.Metadata.Rules.Add(new MetadataLoadRule { Database = "Archive*" });
            var json = SettingsJson.Serialize(settings);
            Assert.Contains("\"AllExceptThese\"", json);
            var read = SettingsJson.Deserialize(json);
            Assert.Equal(MetadataLoadMode.AllExceptThese, read.Metadata.Mode);
            Assert.Equal("Archive*", read.Metadata.Rules.Single().Database);
            Assert.True(read.Metadata.LoadLinkedServers);
            var before = read.Metadata.Fingerprint();
            read.Metadata.Rules[0].Schema = "dbo";
            Assert.NotEqual(before, read.Metadata.Fingerprint());
            Assert.Equal(MetadataLoadMode.All, SettingsJson.Deserialize("{}").Metadata.Mode);
        }

        private sealed class FakeLoader : IMetadataLoader
        {
            public Task<DatabaseSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Shop());

            public Task<IReadOnlyDictionary<int, IReadOnlyList<DbColumn>>> LoadColumnsAsync(IReadOnlyCollection<int> objectIds, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyDictionary<int, IReadOnlyList<DbColumn>>>(new Dictionary<int, IReadOnlyList<DbColumn>>());

            public Task<IReadOnlyList<string>> LoadLinkedDatabasesAsync(string linkedServer, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<string>>(new[] { "db" });

            public Task<IReadOnlyList<DbColumn>> LoadLinkedColumnsAsync(string linkedServer, string database, string schema, string table, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<DbColumn>>(new[] { new DbColumn("a", "int", false) });

            public Task<IReadOnlyList<RemoteObject>> LoadLinkedObjectsAsync(string linkedServer, string database, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<RemoteObject>>(new[] { new RemoteObject("dbo", "t", DbObjectKind.Table, false) });

            public Task<string> GetVersionAsync(CancellationToken cancellationToken) => Task.FromResult("v1");
        }
    }
}
