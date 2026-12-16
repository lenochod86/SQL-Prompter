using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlPrompter.Core.Sql
{
    /// <summary>A built-in function of SQL Server: its parameters as shown in the parameter info, what it returns and a one-line description (#585).</summary>
    public sealed class BuiltInFunction
    {
        internal BuiltInFunction(string name, string returns, string description, int minVersion, bool variadic, string[] parameters, string docSlug)
        {
            Name = name;
            Returns = returns;
            Description = description;
            MinVersion = minVersion;
            Variadic = variadic;
            Parameters = parameters;
            DocSlug = docSlug;
        }

        public string Name { get; }

        /// <summary>Each parameter as shown, e.g. <c>datepart</c> or <c>[style]</c> for an optional one.</summary>
        public IReadOnlyList<string> Parameters { get; }

        public string Returns { get; }

        public string Description { get; }

        /// <summary>The first major version of SQL Server that has the function (10 = 2008, 11 = 2012, 13 = 2016, 14 = 2017, 15 = 2019, 16 = 2022, 17 = 2025).</summary>
        public int MinVersion { get; }

        /// <summary>The last parameter repeats (<c>CONCAT</c>, <c>COALESCE</c>): arguments past it stay on it.</summary>
        public bool Variadic { get; }

        private string DocSlug { get; }

        /// <summary>The page of the Microsoft documentation of the function (opened by the user from the tooltip; SQL Prompter itself requests nothing).</summary>
        public string DocumentationUrl => "https://learn.microsoft.com/sql/t-sql/functions/" + DocSlug;

        /// <summary><c>DATEADD(datepart, number, date)</c>.</summary>
        public string Signature => Name + "(" + string.Join(", ", Parameters) + ")";

        /// <summary>The index of the parameter that the argument after <paramref name="commas"/> commas goes to; -1 past the last one.</summary>
        public int ParameterAt(int commas)
        {
            if (Parameters.Count == 0)
            {
                return -1;
            }

            if (commas < Parameters.Count)
            {
                return commas;
            }

            return Variadic ? Parameters.Count - 1 : -1;
        }

        /// <summary>The version line of the tooltip, e.g. <c>SQL Server 2017 and later</c>; null for the functions every supported version has.</summary>
        public string VersionText
        {
            get
            {
                switch (MinVersion)
                {
                    case 11: return "SQL Server 2012 and later";
                    case 13: return "SQL Server 2016 and later";
                    case 14: return "SQL Server 2017 and later";
                    case 15: return "SQL Server 2019 and later";
                    case 16: return "SQL Server 2022 and later";
                    case 17: return "SQL Server 2025 and later";
                    default: return null;
                }
            }
        }
    }

    /// <summary>The built-in functions the parameter info and the tooltip know (#585).</summary>
    public static class BuiltInFunctionCatalog
    {
        /// <summary>The date parts every date function takes, in the order of the documentation.</summary>
        public static readonly IReadOnlyList<string> DateParts = new[]
        {
            "year", "quarter", "month", "dayofyear", "day", "week", "weekday", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond",
        };

        private static readonly HashSet<string> DatePartFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATEPART", "DATENAME", "DATETRUNC", "DATE_BUCKET",
        };

        private static readonly Dictionary<string, BuiltInFunction> Functions = Build();

        /// <summary>All functions of the catalog.</summary>
        public static IEnumerable<BuiltInFunction> All => Functions.Values;

        /// <summary>The function of that name (any case), or null.</summary>
        public static BuiltInFunction Find(string name) => name != null && Functions.TryGetValue(name, out var function) ? function : null;

        /// <summary>True for the functions whose first argument is a date part (<c>DATEADD(day, …)</c>).</summary>
        public static bool TakesDatePart(string function) => function != null && DatePartFunctions.Contains(function);

        /// <summary>The date parts the first argument of the function can be: those of <see cref="DateParts"/>, and ISO_WEEK and TZOFFSET for DATEPART and DATENAME.</summary>
        public static IReadOnlyList<string> DatePartsOf(string function)
        {
            if (string.Equals(function, "DATEPART", StringComparison.OrdinalIgnoreCase) || string.Equals(function, "DATENAME", StringComparison.OrdinalIgnoreCase))
            {
                return DateParts.Concat(new[] { "iso_week", "tzoffset" }).ToArray();
            }

            return DateParts;
        }

        private static Dictionary<string, BuiltInFunction> Build()
        {
            var map = new Dictionary<string, BuiltInFunction>(StringComparer.OrdinalIgnoreCase);

            void Add(string name, string returns, string description, params string[] parameters) => Put(name, returns, description, 0, false, parameters);
            void Since(int version, string name, string returns, string description, params string[] parameters) => Put(name, returns, description, version, false, parameters);
            void Many(int version, string name, string returns, string description, params string[] parameters) => Put(name, returns, description, version, true, parameters);
            void Put(string name, string returns, string description, int version, bool variadic, string[] parameters) =>
                map[name] = new BuiltInFunction(name, returns, description, version, variadic, parameters, Slug(name));

            // Date and time.
            Add("DATEADD", "the type of date", "Adds number units of datepart to date.", "datepart", "number", "date");
            Add("DATEDIFF", "int", "Counts the datepart boundaries crossed between startdate and enddate.", "datepart", "startdate", "enddate");
            Since(13, "DATEDIFF_BIG", "bigint", "Counts the datepart boundaries crossed between startdate and enddate, as bigint.", "datepart", "startdate", "enddate");
            Add("DATEPART", "int", "Returns the datepart of date as a number.", "datepart", "date");
            Add("DATENAME", "nvarchar", "Returns the datepart of date as text (the name of the month or weekday).", "datepart", "date");
            Since(16, "DATETRUNC", "the type of date", "Truncates date to the start of its datepart.", "datepart", "date");
            Since(16, "DATE_BUCKET", "the type of date", "Returns the start of the bucket of number dateparts that date falls into.", "datepart", "number", "date", "[origin]");
            Since(11, "DATEFROMPARTS", "date", "Builds a date from its parts.", "year", "month", "day");
            Since(11, "DATETIMEFROMPARTS", "datetime", "Builds a datetime from its parts.", "year", "month", "day", "hour", "minute", "seconds", "milliseconds");
            Since(11, "DATETIME2FROMPARTS", "datetime2", "Builds a datetime2 from its parts.", "year", "month", "day", "hour", "minute", "seconds", "fractions", "precision");
            Since(11, "SMALLDATETIMEFROMPARTS", "smalldatetime", "Builds a smalldatetime from its parts.", "year", "month", "day", "hour", "minute");
            Since(11, "TIMEFROMPARTS", "time", "Builds a time from its parts.", "hour", "minute", "seconds", "fractions", "precision");
            Since(11, "DATETIMEOFFSETFROMPARTS", "datetimeoffset", "Builds a datetimeoffset from its parts.", "year", "month", "day", "hour", "minute", "seconds", "fractions", "hour_offset", "minute_offset", "precision");
            Since(11, "EOMONTH", "date", "Returns the last day of the month of start_date, optionally moved by month_to_add months.", "start_date", "[month_to_add]");
            Add("DAY", "int", "Returns the day of the month of date.", "date");
            Add("MONTH", "int", "Returns the month of date.", "date");
            Add("YEAR", "int", "Returns the year of date.", "date");
            Add("GETDATE", "datetime", "Returns the current date and time of the server.");
            Add("GETUTCDATE", "datetime", "Returns the current UTC date and time.");
            Add("SYSDATETIME", "datetime2(7)", "Returns the current date and time of the server with the highest precision.");
            Add("SYSUTCDATETIME", "datetime2(7)", "Returns the current UTC date and time with the highest precision.");
            Add("SYSDATETIMEOFFSET", "datetimeoffset(7)", "Returns the current date and time with the time zone offset of the server.");
            Add("SWITCHOFFSET", "datetimeoffset", "Moves a datetimeoffset to another time zone offset.", "datetimeoffset_expression", "timezoneoffset_expression");
            Add("TODATETIMEOFFSET", "datetimeoffset", "Adds a time zone offset to a date and time.", "datetime_expression", "timezoneoffset_expression");
            Add("ISDATE", "int", "Returns 1 when the expression is a valid date, time or datetime.", "expression");

            // Strings.
            Add("ASCII", "int", "Returns the code of the first character.", "character_expression");
            Add("CHAR", "char(1)", "Returns the character of a code.", "integer_expression");
            Add("NCHAR", "nchar(1)", "Returns the Unicode character of a code.", "integer_expression");
            Add("UNICODE", "int", "Returns the Unicode code of the first character.", "ncharacter_expression");
            Add("CHARINDEX", "int", "Returns the position of expressionToFind in expressionToSearch (0 when it is not there).", "expressionToFind", "expressionToSearch", "[start_location]");
            Add("PATINDEX", "int", "Returns the position of the first match of a LIKE pattern (0 when there is none).", "'%pattern%'", "expression");
            Many(11, "CONCAT", "a string", "Joins the values into one string; NULL counts as an empty string.", "string_value1", "string_value2", "...");
            Many(14, "CONCAT_WS", "a string", "Joins the values with the separator between them, skipping NULLs.", "separator", "argument1", "argument2", "...");
            Since(11, "FORMAT", "nvarchar", "Formats a value with a .NET format string and an optional culture.", "value", "format", "[culture]");
            Add("LEFT", "a string", "Returns the first integer_expression characters.", "character_expression", "integer_expression");
            Add("RIGHT", "a string", "Returns the last integer_expression characters.", "character_expression", "integer_expression");
            Add("LEN", "int", "Returns the number of characters, without trailing spaces.", "string_expression");
            Add("DATALENGTH", "int", "Returns the number of bytes of the value.", "expression");
            Add("LOWER", "a string", "Converts to lower case.", "character_expression");
            Add("UPPER", "a string", "Converts to upper case.", "character_expression");
            Add("LTRIM", "a string", "Removes leading spaces (or the characters given, SQL Server 2022 and later).", "character_expression", "[characters]");
            Add("RTRIM", "a string", "Removes trailing spaces (or the characters given, SQL Server 2022 and later).", "character_expression", "[characters]");
            Since(14, "TRIM", "a string", "Removes spaces (or the characters given with FROM) from both ends.", "[characters FROM] string");
            Add("REPLACE", "a string", "Replaces every occurrence of string_pattern with string_replacement.", "string_expression", "string_pattern", "string_replacement");
            Add("REPLICATE", "a string", "Repeats the string integer_expression times.", "string_expression", "integer_expression");
            Add("REVERSE", "a string", "Reverses the order of the characters.", "string_expression");
            Add("SPACE", "varchar", "Returns a string of spaces.", "integer_expression");
            Add("STR", "varchar", "Converts a number to text with a length and decimals.", "float_expression", "[length]", "[decimal]");
            Since(14, "STRING_AGG", "a string", "Joins the values of a group with the separator (WITHIN GROUP (ORDER BY …) sets the order).", "expression", "separator");
            Since(13, "STRING_ESCAPE", "nvarchar(max)", "Escapes special characters for the type ('json').", "text", "type");
            Since(13, "STRING_SPLIT", "a table of value", "Splits a string by a separator into rows (enable_ordinal adds the column ordinal, SQL Server 2022 and later).", "string", "separator", "[enable_ordinal]");
            Add("STUFF", "a string", "Deletes length characters at start and inserts replace_with_expression there.", "character_expression", "start", "length", "replace_with_expression");
            Add("SUBSTRING", "a string", "Returns length characters from start (1-based).", "expression", "start", "length");
            Since(14, "TRANSLATE", "a string", "Replaces each character of characters with the character at the same place in translations.", "inputString", "characters", "translations");
            Add("QUOTENAME", "nvarchar(258)", "Puts the name in brackets (or the quote character), doubling the closing one inside.", "character_string", "[quote_character]");
            Add("SOUNDEX", "varchar(4)", "Returns the SOUNDEX code of the string.", "character_expression");
            Add("DIFFERENCE", "int", "Compares the SOUNDEX codes of two strings (0 to 4).", "character_expression", "character_expression");
            Add("PARSENAME", "nvarchar(128)", "Returns a part of a dotted name (1 = object, 2 = schema, 3 = database, 4 = server).", "object_name", "object_piece");
            Since(11, "FORMATMESSAGE", "nvarchar", "Builds a message from a message number or a printf-style string.", "msg_number | msg_string", "param_value", "...");

            // Mathematics.
            Add("ABS", "the type of the argument", "Returns the absolute value.", "numeric_expression");
            Add("CEILING", "the type of the argument", "Returns the smallest integer greater than or equal to the value.", "numeric_expression");
            Add("FLOOR", "the type of the argument", "Returns the largest integer less than or equal to the value.", "numeric_expression");
            Add("ROUND", "the type of the argument", "Rounds to length decimal places (a function other than 0 truncates).", "numeric_expression", "length", "[function]");
            Add("POWER", "the type of the argument", "Raises the value to the power y.", "float_expression", "y");
            Add("SQRT", "float", "Returns the square root.", "float_expression");
            Add("SQUARE", "float", "Returns the square.", "float_expression");
            Add("SIGN", "the type of the argument", "Returns -1, 0 or 1 by the sign of the value.", "numeric_expression");
            Add("EXP", "float", "Returns e raised to the value.", "float_expression");
            Add("LOG", "float", "Returns the natural logarithm, or the logarithm in base.", "float_expression", "[base]");
            Add("LOG10", "float", "Returns the base-10 logarithm.", "float_expression");
            Add("PI", "float", "Returns the constant pi.");
            Add("RAND", "float", "Returns a pseudo-random number from 0 to 1.", "[seed]");

            // Conversion, logic and NULL.
            Add("CAST", "data_type", "Converts the expression to the data type.", "expression AS data_type[(length)]");
            Since(11, "TRY_CAST", "data_type", "Converts the expression to the data type, or returns NULL when it cannot.", "expression AS data_type[(length)]");
            Add("CONVERT", "data_type", "Converts the expression to the data type, with an optional style for dates and numbers.", "data_type[(length)]", "expression", "[style]");
            Since(11, "TRY_CONVERT", "data_type", "Converts the expression to the data type, or returns NULL when it cannot.", "data_type[(length)]", "expression", "[style]");
            Since(11, "PARSE", "data_type", "Converts a string to a date or number type by a culture.", "string_value AS data_type [USING culture]");
            Since(11, "TRY_PARSE", "data_type", "Converts a string to a date or number type by a culture, or returns NULL when it cannot.", "string_value AS data_type [USING culture]");
            Add("ISNULL", "the type of check_expression", "Returns replacement_value when check_expression is NULL.", "check_expression", "replacement_value");
            Many(0, "COALESCE", "the type of the highest precedence", "Returns the first argument that is not NULL.", "expression1", "expression2", "...");
            Add("NULLIF", "the type of expression1", "Returns NULL when the two expressions are equal, otherwise the first one.", "expression1", "expression2");
            Since(11, "IIF", "the type of the highest precedence", "Returns true_value when the condition holds, otherwise false_value.", "boolean_expression", "true_value", "false_value");
            Many(11, "CHOOSE", "the type of the highest precedence", "Returns the value at the 1-based index.", "index", "value1", "value2", "...");
            Many(16, "GREATEST", "the type of the highest precedence", "Returns the largest of the values, ignoring NULLs.", "expression1", "...");
            Many(16, "LEAST", "the type of the highest precedence", "Returns the smallest of the values, ignoring NULLs.", "expression1", "...");
            Add("ISNUMERIC", "int", "Returns 1 when the expression converts to a numeric type.", "expression");

            // Aggregates and window functions.
            Add("COUNT", "int", "Counts the rows, or the values that are not NULL.", "[ALL | DISTINCT] expression | *");
            Add("COUNT_BIG", "bigint", "Counts the rows, or the values that are not NULL, as bigint.", "[ALL | DISTINCT] expression | *");
            Add("SUM", "the type of the argument (widened)", "Adds up the values, ignoring NULLs.", "[ALL | DISTINCT] expression");
            Add("AVG", "the type of the argument (widened)", "Returns the average of the values, ignoring NULLs.", "[ALL | DISTINCT] expression");
            Add("MIN", "the type of the argument", "Returns the smallest value.", "[ALL | DISTINCT] expression");
            Add("MAX", "the type of the argument", "Returns the largest value.", "[ALL | DISTINCT] expression");
            Add("STDEV", "float", "Returns the statistical standard deviation of the values.", "[ALL | DISTINCT] expression");
            Add("VAR", "float", "Returns the statistical variance of the values.", "[ALL | DISTINCT] expression");
            Since(15, "APPROX_COUNT_DISTINCT", "bigint", "Returns the approximate number of distinct values that are not NULL.", "expression");
            Add("GROUPING", "tinyint", "Returns 1 when the column is aggregated by ROLLUP, CUBE or GROUPING SETS in the row.", "column_expression");
            Add("ROW_NUMBER", "bigint", "Numbers the rows of the partition from 1 by the ORDER BY of OVER.");
            Add("RANK", "bigint", "Ranks the rows of the partition; ties share a rank and leave gaps.");
            Add("DENSE_RANK", "bigint", "Ranks the rows of the partition; ties share a rank without gaps.");
            Add("NTILE", "bigint", "Splits the rows of the partition into a number of groups.", "integer_expression");
            Since(11, "LAG", "the type of scalar_expression", "Returns the value of a previous row of the partition.", "scalar_expression", "offset int = 1", "default = NULL");
            Since(11, "LEAD", "the type of scalar_expression", "Returns the value of a following row of the partition.", "scalar_expression", "offset int = 1", "default = NULL");
            Since(11, "FIRST_VALUE", "the type of scalar_expression", "Returns the value of the first row of the window frame.", "scalar_expression");
            Since(11, "LAST_VALUE", "the type of scalar_expression", "Returns the value of the last row of the window frame.", "scalar_expression");
            Since(11, "PERCENT_RANK", "float", "Returns the relative rank of the row in the partition (0 to 1).");
            Since(11, "CUME_DIST", "float", "Returns the cumulative distribution of the row in the partition.");
            Since(11, "PERCENTILE_CONT", "float", "Returns the interpolated percentile (WITHIN GROUP (ORDER BY …) OVER (…)).", "numeric_literal");
            Since(11, "PERCENTILE_DISC", "the type of the ORDER BY", "Returns the percentile value of the column (WITHIN GROUP (ORDER BY …) OVER (…)).", "numeric_literal");

            // JSON.
            Since(13, "ISJSON", "int", "Returns 1 when the string is valid JSON (of the type given, SQL Server 2022 and later).", "expression", "[json_type_constraint]");
            Since(13, "JSON_VALUE", "nvarchar(4000)", "Returns the scalar value at the JSON path.", "expression", "path");
            Since(13, "JSON_QUERY", "nvarchar(max)", "Returns the object or array at the JSON path.", "expression", "[path]");
            Since(13, "JSON_MODIFY", "nvarchar(max)", "Returns the JSON with the value at the path changed.", "expression", "path", "newValue");
            Since(13, "OPENJSON", "a table", "Reads JSON as rows (key, value, type, or the columns of WITH).", "jsonExpression", "[path]");
            Many(16, "JSON_OBJECT", "nvarchar(max)", "Builds a JSON object from key : value pairs.", "key : value", "...");
            Many(16, "JSON_ARRAY", "nvarchar(max)", "Builds a JSON array from the values.", "value", "...");
            Since(16, "JSON_PATH_EXISTS", "bit", "Returns 1 when the JSON path exists in the value.", "value_expression", "sql_json_path");

            // Metadata and system.
            Add("OBJECT_ID", "int", "Returns the id of the object of that name (NULL when there is none).", "'[database.][schema.]object_name'", "['object_type']");
            Add("OBJECT_NAME", "sysname", "Returns the name of the object of that id.", "object_id", "[database_id]");
            Add("OBJECT_SCHEMA_NAME", "sysname", "Returns the schema of the object of that id.", "object_id", "[database_id]");
            Add("OBJECTPROPERTY", "int", "Returns a property of an object.", "id", "property");
            Add("SCHEMA_NAME", "sysname", "Returns the name of the schema of that id, or the default schema.", "[schema_id]");
            Add("SCHEMA_ID", "int", "Returns the id of the schema of that name, or of the default schema.", "[schema_name]");
            Add("DB_NAME", "nvarchar(128)", "Returns the name of the database of that id, or of the current one.", "[database_id]");
            Add("DB_ID", "smallint", "Returns the id of the database of that name, or of the current one.", "['database_name']");
            Add("COL_NAME", "sysname", "Returns the name of a column by table id and column id.", "table_id", "column_id");
            Add("COL_LENGTH", "smallint", "Returns the length of a column in bytes.", "'table'", "'column'");
            Add("COLUMNPROPERTY", "int", "Returns a property of a column or parameter.", "id", "column", "property");
            Add("TYPE_NAME", "sysname", "Returns the name of the data type of that id.", "type_id");
            Add("TYPE_ID", "int", "Returns the id of the data type of that name.", "[schema_name.]type_name");
            Add("USER_NAME", "nvarchar(128)", "Returns the database user name of that id, or of the current user.", "[id]");
            Add("SUSER_SNAME", "nvarchar(128)", "Returns the login name of that security id, or of the current login.", "[server_user_sid]");
            Add("HOST_NAME", "nvarchar(128)", "Returns the name of the client computer.");
            Add("APP_NAME", "nvarchar(128)", "Returns the application name of the session.");
            Add("NEWID", "uniqueidentifier", "Returns a new random uniqueidentifier.");
            Add("NEWSEQUENTIALID", "uniqueidentifier", "Returns a GUID greater than the previous one on this computer (only in a column DEFAULT).");
            Add("SCOPE_IDENTITY", "numeric(38,0)", "Returns the last identity value inserted in the same scope.");
            Add("IDENT_CURRENT", "numeric(38,0)", "Returns the last identity value generated for the table in any session.", "'table_or_view'");
            Add("ERROR_MESSAGE", "nvarchar(4000)", "Returns the message of the error caught by CATCH.");
            Add("ERROR_NUMBER", "int", "Returns the number of the error caught by CATCH.");
            Add("ERROR_SEVERITY", "int", "Returns the severity of the error caught by CATCH.");
            Add("ERROR_STATE", "int", "Returns the state of the error caught by CATCH.");
            Add("ERROR_LINE", "int", "Returns the line of the error caught by CATCH.");
            Add("ERROR_PROCEDURE", "nvarchar(128)", "Returns the module where the error caught by CATCH occurred.");
            Add("XACT_STATE", "smallint", "Returns 1 for a committable transaction, -1 for an uncommittable one and 0 without one.");
            Many(0, "CHECKSUM", "int", "Returns a hash of the values (or of all columns with *).", "* | expression", "...");
            Many(0, "BINARY_CHECKSUM", "int", "Returns a binary hash of the values (or of all columns with *).", "* | expression", "...");
            Add("HASHBYTES", "varbinary(8000)", "Returns the hash of the input with the algorithm ('SHA2_256', 'SHA2_512', 'MD5' …).", "'algorithm'", "input");
            Since(13, "COMPRESS", "varbinary(max)", "Compresses the value with GZIP.", "expression");
            Since(13, "DECOMPRESS", "varbinary(max)", "Decompresses a GZIP value.", "expression");
            Since(13, "SESSION_CONTEXT", "sql_variant", "Returns the value of a key of the session context.", "N'key'");
            Since(16, "GENERATE_SERIES", "a table of value", "Returns the numbers from start to stop by step as rows.", "start", "stop", "[step]");
            return map;
        }

        private static string Slug(string name)
        {
            switch (name.ToUpperInvariant())
            {
                case "CAST":
                case "CONVERT":
                    return "cast-and-convert-transact-sql";
                case "GREATEST":
                case "LEAST":
                    return "logical-functions-" + name.ToLowerInvariant() + "-transact-sql";
                default:
                    return name.ToLowerInvariant().Replace('_', '-') + "-transact-sql";
            }
        }
    }
}
