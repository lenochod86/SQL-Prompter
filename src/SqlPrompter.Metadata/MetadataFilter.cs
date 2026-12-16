using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SqlPrompter.Core.Model;
using SqlPrompter.Core.Settings;

namespace SqlPrompter.Metadata
{
    /// <summary>
    /// What metadata is loaded (#590): the databases and schemas the rules of the settings page Connections allow, and whether linked servers are loaded.
    /// A rule matches a server, database and schema with the wildcards * and ?; an empty part matches everything. In the mode "only these" a database
    /// loads when a rule matches it and a schema shows when a rule of that database matches it; in "all except these" a rule without a schema leaves out
    /// the whole database and a rule with a schema only that schema.
    /// </summary>
    public sealed class MetadataFilter
    {
        private readonly MetadataLoadMode mode;
        private readonly IReadOnlyList<MetadataLoadRule> rules;

        public MetadataFilter(MetadataLoadSettings settings)
        {
            settings = settings ?? new MetadataLoadSettings();
            mode = settings.Mode;
            rules = (settings.Rules ?? new List<MetadataLoadRule>()).Where(r => r != null).Select(r => r.Clone()).ToList();
            LoadsLinkedServers = settings.LoadLinkedServers;
        }

        /// <summary>Everything loads.</summary>
        public static MetadataFilter None { get; } = new MetadataFilter(new MetadataLoadSettings());

        public bool LoadsLinkedServers { get; }

        /// <summary>False when nothing of the database may be loaded.</summary>
        public bool LoadsDatabase(string server, string database)
        {
            switch (mode)
            {
                case MetadataLoadMode.OnlyThese:
                    return rules.Any(r => MatchesDatabase(r, server, database));
                case MetadataLoadMode.AllExceptThese:
                    return !rules.Any(r => IsBlank(r.Schema) && MatchesDatabase(r, server, database));
                default:
                    return true;
            }
        }

        /// <summary>False when the objects of the schema are left out of a database that loads.</summary>
        public bool ShowsSchema(string server, string database, string schema)
        {
            switch (mode)
            {
                case MetadataLoadMode.OnlyThese:
                    return rules.Any(r => MatchesDatabase(r, server, database) && Matches(r.Schema, schema));
                case MetadataLoadMode.AllExceptThese:
                    return !rules.Any(r => MatchesDatabase(r, server, database) && Matches(r.Schema, schema));
                default:
                    return true;
            }
        }

        /// <summary>True when some schema of the database may be left out, so a loaded snapshot must be filtered.</summary>
        public bool FiltersSchemas(string server, string database) =>
            mode != MetadataLoadMode.All && rules.Any(r => !IsBlank(r.Schema) && MatchesDatabase(r, server, database));

        /// <summary>
        /// The snapshot without the objects of the left-out schemas (their procedures, triggers, indexes, constraints, keys and columns too) and, when
        /// linked servers do not load, without their names. The names of the databases stay: the server lists them.
        /// </summary>
        public DatabaseSnapshot Apply(DatabaseSnapshot snapshot, string server, string database = null)
        {
            if (snapshot == null)
            {
                return null;
            }

            database = string.IsNullOrEmpty(database) ? snapshot.DatabaseName : database;
            var schemas = FiltersSchemas(server, database);
            if (!schemas && LoadsLinkedServers)
            {
                return snapshot;
            }

            bool Shows(string schema) => !schemas || ShowsSchema(server, database, schema);
            var objects = snapshot.Objects.Where(o => Shows(o.Schema)).ToList();
            var ids = new HashSet<int>(objects.Select(o => o.Id));
            var columns = new Dictionary<int, IReadOnlyList<DbColumn>>();
            var primaryKeys = new Dictionary<int, IReadOnlyList<string>>();
            var functionParameters = new Dictionary<int, IReadOnlyList<DbParameter>>();
            foreach (var o in objects)
            {
                var c = snapshot.HasColumns(o.Id) ? snapshot.GetColumns(o) : null;
                if (c != null)
                {
                    columns[o.Id] = c;
                }

                var key = snapshot.GetPrimaryKey(o);
                if (key != null && key.Count > 0)
                {
                    primaryKeys[o.Id] = key;
                }

                var parameters = snapshot.GetFunctionParameters(o);
                if (parameters != null && parameters.Count > 0)
                {
                    functionParameters[o.Id] = parameters;
                }
            }

            return new DatabaseSnapshot(
                snapshot.DatabaseName,
                snapshot.DefaultSchema,
                snapshot.Schemas.Where(Shows).ToList(),
                objects,
                snapshot.Version,
                columns,
                snapshot.Databases,
                LoadsLinkedServers ? snapshot.LinkedServers : new string[0],
                snapshot.ForeignKeys.Where(k => ids.Contains(k.ChildObjectId) && ids.Contains(k.ReferencedObjectId)).ToList(),
                primaryKeys,
                snapshot.Procedures.Where(p => Shows(p.Schema)).ToList(),
                functionParameters,
                snapshot.Triggers.Where(t => t.Schema == null || Shows(t.Schema)).ToList(),
                snapshot.Indexes.Where(i => Shows(i.Schema)).ToList(),
                snapshot.Constraints.Where(c => Shows(c.Schema)).ToList());
        }

        /// <summary>A loader that loads through <paramref name="inner"/> and filters what it returns for the database of the connection.</summary>
        public IMetadataLoader Wrap(IMetadataLoader inner, string server, string database = null) => new FilteredLoader(inner, this, server, database);

        private static bool MatchesDatabase(MetadataLoadRule rule, string server, string database) =>
            Matches(rule.Server, server) && Matches(rule.Database, database);

        private static bool IsBlank(string pattern) => string.IsNullOrWhiteSpace(pattern) || pattern.Trim() == "*";

        /// <summary>Case-insensitive match with * (any text) and ? (one character); an empty pattern matches everything.</summary>
        public static bool Matches(string pattern, string value)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                return true;
            }

            var regex = "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(value ?? string.Empty, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        }

        private sealed class FilteredLoader : IMetadataLoader
        {
            private readonly IMetadataLoader inner;
            private readonly MetadataFilter filter;
            private readonly string server;
            private readonly string database;

            public FilteredLoader(IMetadataLoader inner, MetadataFilter filter, string server, string database)
            {
                this.inner = inner;
                this.filter = filter;
                this.server = server;
                this.database = database;
            }

            public async Task<DatabaseSnapshot> LoadAsync(CancellationToken cancellationToken) =>
                filter.Apply(await inner.LoadAsync(cancellationToken).ConfigureAwait(false), server, database);

            public Task<IReadOnlyDictionary<int, IReadOnlyList<DbColumn>>> LoadColumnsAsync(IReadOnlyCollection<int> objectIds, CancellationToken cancellationToken) =>
                inner.LoadColumnsAsync(objectIds, cancellationToken);

            public Task<IReadOnlyList<string>> LoadLinkedDatabasesAsync(string linkedServer, CancellationToken cancellationToken) =>
                filter.LoadsLinkedServers ? inner.LoadLinkedDatabasesAsync(linkedServer, cancellationToken) : Task.FromResult<IReadOnlyList<string>>(new string[0]);

            public Task<IReadOnlyList<DbColumn>> LoadLinkedColumnsAsync(string linkedServer, string database, string schema, string table, CancellationToken cancellationToken) =>
                filter.LoadsLinkedServers ? inner.LoadLinkedColumnsAsync(linkedServer, database, schema, table, cancellationToken) : Task.FromResult<IReadOnlyList<DbColumn>>(new DbColumn[0]);

            public Task<IReadOnlyList<RemoteObject>> LoadLinkedObjectsAsync(string linkedServer, string database, CancellationToken cancellationToken) =>
                filter.LoadsLinkedServers ? inner.LoadLinkedObjectsAsync(linkedServer, database, cancellationToken) : Task.FromResult<IReadOnlyList<RemoteObject>>(new RemoteObject[0]);

            public Task<string> GetVersionAsync(CancellationToken cancellationToken) => inner.GetVersionAsync(cancellationToken);
        }
    }
}
