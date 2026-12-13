using System;
using System.Collections.Generic;
using System.Linq;
using SqlPrompter.Core.Analysis;
using SqlPrompter.Core.Model;

namespace SqlPrompter.Core.Completion
{
    public enum ReadinessState
    {
        /// <summary>A complete list of suggestions can be built.</summary>
        Ready,

        /// <summary>Database metadata is not loaded yet.</summary>
        NeedsMetadata,

        /// <summary>Columns of some objects are missing; Ready once they are loaded.</summary>
        NeedsColumns,

        /// <summary>The context refers to something the extension does not know (CTE, temporary table, another database …).</summary>
        Unsupported,
    }

    public sealed class Readiness
    {
        private Readiness(ReadinessState state, IReadOnlyList<DbObject> missingColumns)
        {
            State = state;
            MissingColumns = missingColumns ?? Array.Empty<DbObject>();
        }

        public ReadinessState State { get; }

        /// <summary>Objects whose columns need to be loaded.</summary>
        public IReadOnlyList<DbObject> MissingColumns { get; }

        /// <summary>
        /// Determines whether the metadata is enough for a complete list and what needs to be loaded.
        /// The list is offered anyway; missing parts are added on the next completion.
        /// </summary>
        public static Readiness Evaluate(CaretContext context, IDatabaseMetadata metadata, ScriptModel script = null)
        {
            switch (context.Kind)
            {
                case ContextKind.Keyword:
                case ContextKind.Name:
                case ContextKind.DataType:
                case ContextKind.Fallback:
                case ContextKind.Variable:
                    return new Readiness(ReadinessState.Ready, null);

                case ContextKind.ObjectName:
                    if (metadata == null)
                    {
                        return new Readiness(ReadinessState.NeedsMetadata, null);
                    }

                    return context.Qualifier.Count == 1 && context.Qualifier[0].Length > 0 && !metadata.HasSchema(context.Qualifier[0])
                        ? new Readiness(ReadinessState.Unsupported, null)
                        : new Readiness(ReadinessState.Ready, null);

                case ContextKind.InsertColumns:
                case ContextKind.Expression:
                    return EvaluateExpression(context, metadata, script ?? ScriptModel.Empty);

                default:
                    return new Readiness(ReadinessState.Unsupported, null);
            }
        }

        /// <summary>True for a three-part name (database.schema.table) of a database other than the one of the metadata (#443).</summary>
        public static bool IsOtherDatabase(TableSource source, IDatabaseMetadata metadata) =>
            source.Kind == TableSourceKind.Object && source.NameParts.Count == 3 && !string.IsNullOrEmpty(source.Database) &&
            (metadata == null || !string.Equals(source.Database, metadata.DatabaseName, StringComparison.OrdinalIgnoreCase));

        /// <summary>Finds the object in the metadata for a table source, or null.</summary>
        public static DbObject Resolve(TableSource source, IDatabaseMetadata metadata)
        {
            if (source.Kind != TableSourceKind.Object || metadata == null || source.NameParts.Count > 3)
            {
                return null;
            }

            if (source.Database != null && !string.Equals(source.Database, metadata.DatabaseName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return FollowSynonym(metadata.FindObject(string.IsNullOrEmpty(source.Schema) ? null : source.Schema, source.ObjectName), metadata);
        }

        /// <summary>True for a source whose columns come from another database or a linked server: a three-part name of another database,
        /// a four-part name, or a synonym of this database that points there (#443, #574).</summary>
        public static bool IsRemote(TableSource source, IDatabaseMetadata metadata) =>
            source.Kind == TableSourceKind.Object && (source.NameParts.Count == 4 || IsOtherDatabase(source, metadata) || RemoteSynonymTarget(source, metadata) != null);

        /// <summary>
        /// The table a synonym of this database stands for when it points into another database of the server (database.schema.table)
        /// or to a linked server (server.database.schema.table), followed through a chain of synonyms of this database (#574).
        /// The result has the name parts of the target and the alias and scope of the source; null if the source is not such a synonym.
        /// </summary>
        public static TableSource RemoteSynonymTarget(TableSource source, IDatabaseMetadata metadata)
        {
            var synonym = Resolve(source, metadata);
            var target = synonym != null && synonym.Kind == DbObjectKind.Synonym ? synonym.SynonymTarget : null;
            if (target == null || !(target.Count == 4 || (target.Count == 3 && !string.Equals(target[0], metadata.DatabaseName, StringComparison.OrdinalIgnoreCase))))
            {
                return null;
            }

            return new TableSource(TableSourceKind.Object, target, source.Alias, source.ScopeLevel) { TokenIndex = source.TokenIndex };
        }

        /// <summary>
        /// A synonym has no columns of its own: its columns are those of the object it points to in this database.
        /// Returns the synonym itself if the target is elsewhere or unknown, so that nothing is offered for it here
        /// (a target in another database or on a linked server is found by <see cref="RemoteSynonymTarget"/>).
        /// </summary>
        public static DbObject FollowSynonym(DbObject dbObject, IDatabaseMetadata metadata)
        {
            for (var hops = 0; dbObject != null && dbObject.Kind == DbObjectKind.Synonym && hops < 8; hops++)
            {
                var target = dbObject.SynonymTarget;
                if (target == null || target.Count == 0 || target.Count > 3)
                {
                    return dbObject;
                }

                if (target.Count == 3 && !string.Equals(target[0], metadata.DatabaseName, StringComparison.OrdinalIgnoreCase))
                {
                    return dbObject;
                }

                var next = metadata.FindObject(target.Count > 1 ? target[target.Count - 2] : null, target[target.Count - 1]);
                if (next == null)
                {
                    return dbObject;
                }

                dbObject = next;
            }

            return dbObject;
        }

        private static Readiness EvaluateExpression(CaretContext context, IDatabaseMetadata metadata, ScriptModel script)
        {
            var needed = new List<TableSource>();
            if (context.QualifiedSource != null)
            {
                needed.Add(context.QualifiedSource);
            }
            else
            {
                needed.AddRange(context.Sources);
            }

            if (context.SelectWithoutFrom && context.QualifiedSource == null)
            {
                // Columns of all tables and views; user objects normally come with the first load.
                if (metadata == null)
                {
                    return new Readiness(ReadinessState.NeedsMetadata, null);
                }

                var all = metadata.Objects
                    .Where(o => !o.IsSystem && (o.Kind == DbObjectKind.Table || o.Kind == DbObjectKind.View) && metadata.GetColumns(o) == null)
                    .ToList();
                if (all.Count > 0)
                {
                    return new Readiness(ReadinessState.NeedsColumns, all);
                }
            }

            if (needed.Count == 0)
            {
                return new Readiness(ReadinessState.Ready, null);
            }

            if (metadata == null)
            {
                return new Readiness(ReadinessState.NeedsMetadata, null);
            }

            var missing = new List<DbObject>();
            var remote = false;
            foreach (var source in needed)
            {
                var scripted = script.Resolve(source, metadata);
                if (scripted != null)
                {
                    // CTE, temporary table, table variable or derived table; SELECT * in it needs the columns of database objects.
                    missing.AddRange(scripted.MissingColumns.Where(m => !missing.Contains(m)));
                    continue;
                }

                if (IsRemote(source, metadata))
                {
                    // Another database or a linked server: its columns load through SuggestionOptions.RemoteColumns, not with this database,
                    // and the columns of the other sources are still requested (#574).
                    remote |= source.ScopeLevel == 0 || source == context.QualifiedSource;
                    continue;
                }

                var dbObject = Resolve(source, metadata);
                if (dbObject == null || dbObject.Kind == DbObjectKind.Synonym)
                {
                    // Outer sources are only a bonus; an unknown source in the current block would make the list incomplete.
                    if (source.ScopeLevel == 0 || source == context.QualifiedSource)
                    {
                        return new Readiness(ReadinessState.Unsupported, null);
                    }

                    continue;
                }

                if (metadata.GetColumns(dbObject) == null && !missing.Contains(dbObject))
                {
                    missing.Add(dbObject);
                }
            }

            return missing.Count > 0
                ? new Readiness(ReadinessState.NeedsColumns, missing)
                : new Readiness(remote ? ReadinessState.Unsupported : ReadinessState.Ready, null);
        }
    }
}
