using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SqlPrompter.Core.Navigation;

namespace SqlPrompter.Metadata
{
    /// <summary>
    /// Find Invalid Objects (#582), read-only: the unresolved references of the modules (<c>sys.sql_expression_dependencies</c>), synonyms whose target is
    /// missing, and the modules on which <c>sys.dm_sql_referenced_entities</c> fails (a column that no longer exists). Nothing is refreshed or changed.
    /// </summary>
    public sealed class InvalidObjectLoader
    {
        private readonly Func<DbConnection> connectionFactory;

        /// <param name="connectionFactory">Returns a new, unopened connection to the database to check.</param>
        public InvalidObjectLoader(Func<DbConnection> connectionFactory)
        {
            this.connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        }

        /// <summary>The invalid objects in the order of their names. <paramref name="progress"/> gets (checked, total) while the modules are checked.</summary>
        public async Task<IReadOnlyList<InvalidObject>> LoadAsync(IProgress<Tuple<int, int>> progress, CancellationToken cancellationToken)
        {
            var found = new Dictionary<string, InvalidObject>(StringComparer.OrdinalIgnoreCase);
            InvalidObject Get(string schema, string name, string type)
            {
                var key = schema + "." + name;
                if (!found.TryGetValue(key, out var item))
                {
                    item = new InvalidObject(schema, name, type);
                    found[key] = item;
                }

                return item;
            }

            using (var connection = connectionFactory())
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                // Unresolved references to objects of this or another database of the server. A one-part name counts as existing in the schema of the module or in dbo.
                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 120;
                    command.CommandText =
                        "SELECT OBJECT_SCHEMA_NAME(d.referencing_id), OBJECT_NAME(d.referencing_id), RTRIM(o.type), d.referenced_database_name, d.referenced_schema_name, d.referenced_entity_name, m.definition "
                        + "FROM sys.sql_expression_dependencies AS d "
                        + "JOIN sys.objects AS o ON o.object_id = d.referencing_id "
                        + "JOIN sys.sql_modules AS m ON m.object_id = d.referencing_id "
                        + "WHERE d.referencing_class = 1 AND d.referenced_class = 1 AND d.referenced_id IS NULL AND d.referenced_server_name IS NULL AND d.is_ambiguous = 0 AND o.is_ms_shipped = 0 "
                        + "AND OBJECT_ID(ISNULL(QUOTENAME(d.referenced_database_name) + N'.', N'') + QUOTENAME(ISNULL(d.referenced_schema_name, OBJECT_SCHEMA_NAME(d.referencing_id))) + N'.' + QUOTENAME(d.referenced_entity_name)) IS NULL "
                        + "AND (d.referenced_schema_name IS NOT NULL OR OBJECT_ID(ISNULL(QUOTENAME(d.referenced_database_name) + N'.', N'') + N'[dbo].' + QUOTENAME(d.referenced_entity_name)) IS NULL) "
                        + "AND (d.referenced_database_name IS NULL OR DB_ID(d.referenced_database_name) IS NULL OR HAS_DBACCESS(d.referenced_database_name) = 1) "
                        + "ORDER BY 1, 2";
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            var database = reader.IsDBNull(3) ? null : reader.GetString(3);
                            var schema = reader.IsDBNull(4) ? null : reader.GetString(4);
                            var name = reader.GetString(5);
                            var definition = reader.IsDBNull(6) ? null : reader.GetString(6);
                            if (database == null && schema == null && InvalidObjects.IsLocalName(definition, name))
                            {
                                continue;
                            }

                            var item = Get(reader.GetString(0), reader.GetString(1), reader.GetString(2));
                            var text = InvalidObjects.ReferenceText(database, schema, name);
                            if (!item.Problems.Contains(text, StringComparer.OrdinalIgnoreCase))
                            {
                                item.Problems.Add(text);
                            }
                        }
                    }
                }

                // Synonyms whose target does not exist (a target on a linked server is not checked).
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT s.name, sy.name, sy.base_object_name FROM sys.synonyms AS sy JOIN sys.schemas AS s ON s.schema_id = sy.schema_id "
                        + "WHERE PARSENAME(sy.base_object_name, 4) IS NULL AND OBJECT_ID(sy.base_object_name) IS NULL "
                        + "AND (PARSENAME(sy.base_object_name, 3) IS NULL OR DB_ID(PARSENAME(sy.base_object_name, 3)) IS NULL OR HAS_DBACCESS(PARSENAME(sy.base_object_name, 3)) = 1)";
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            Get(reader.GetString(0), reader.GetString(1), "SN").Problems.Add(reader.GetString(2));
                        }
                    }
                }

                // Columns: sys.dm_sql_referenced_entities binds the module and fails on a column that is gone; each module is checked on its own.
                var modules = new List<Tuple<string, string, string>>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT OBJECT_SCHEMA_NAME(o.object_id), o.name, RTRIM(o.type) FROM sys.objects AS o JOIN sys.sql_modules AS m ON m.object_id = o.object_id "
                        + "WHERE o.is_ms_shipped = 0 AND m.definition IS NOT NULL AND o.type IN ('P', 'V', 'FN', 'IF', 'TF', 'TR') ORDER BY 1, 2";
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            modules.Add(Tuple.Create(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                        }
                    }
                }

                for (var i = 0; i < modules.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(Tuple.Create(i, modules.Count));
                    var module = modules[i];
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandTimeout = 30;
                        command.CommandText = "SELECT COUNT(*) FROM sys.dm_sql_referenced_entities(@name, N'OBJECT')";
                        var parameter = command.CreateParameter();
                        parameter.ParameterName = "@name";
                        parameter.Value = Quote(module.Item1) + "." + Quote(module.Item2);
                        command.Parameters.Add(parameter);
                        try
                        {
                            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch (DbException ex)
                        {
                            var problem = InvalidObjects.ProblemOfError(ErrorNumber(ex), ex.Message);
                            if (problem != null)
                            {
                                var item = Get(module.Item1, module.Item2, module.Item3);
                                if (!item.Problems.Contains(problem, StringComparer.OrdinalIgnoreCase))
                                {
                                    item.Problems.Add(problem);
                                }
                            }
                        }
                    }
                }

                progress?.Report(Tuple.Create(modules.Count, modules.Count));
            }

            return found.Values.OrderBy(o => o.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The SQL Server error number of a SqlException (read by reflection, the client library is chosen by the caller).</summary>
        private static int ErrorNumber(DbException ex)
        {
            var property = ex.GetType().GetProperty("Number");
            return property != null && property.GetValue(ex) is int number ? number : 0;
        }

        private static string Quote(string name) => "[" + (name ?? string.Empty).Replace("]", "]]") + "]";
    }
}
