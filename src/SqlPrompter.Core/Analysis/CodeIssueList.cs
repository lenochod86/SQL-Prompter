using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlPrompter.Core.Analysis
{
    /// <summary>How the list of code analysis issues is grouped (#586).</summary>
    public enum IssueGrouping
    {
        /// <summary>No groups: the issues in the order of the script.</summary>
        None,

        /// <summary>A group per rule (by its code), the groups by code.</summary>
        Rule,

        /// <summary>Warnings first, then hints.</summary>
        Severity,
    }

    /// <summary>One issue as a row of the list: where it is, which rule found it and whether it can be repaired.</summary>
    public sealed class IssueRow
    {
        internal IssueRow(CodeIssue issue, int line, int column)
        {
            Issue = issue;
            Line = line;
            Column = column;
            Rule = AnalysisRules.Of(issue.Kind);
        }

        public CodeIssue Issue { get; }

        /// <summary>The rule of the catalog; null for an issue of a kind the catalog does not list.</summary>
        public AnalysisRule Rule { get; }

        public string Code => Rule?.Code ?? Issue.Kind.ToString();

        public string Title => Rule?.Title ?? Issue.Kind.ToString();

        public CodeIssueSeverity Severity => Issue.Severity;

        public string Message => Issue.Message;

        /// <summary>1-based line of the start of the issue.</summary>
        public int Line { get; }

        /// <summary>1-based column of the start of the issue.</summary>
        public int Column { get; }

        public bool HasFix => Issue.Fix != null;
    }

    /// <summary>A group of rows with its heading, e.g. <c>BP005 Asterisk in the select list (3)</c>; the only group of <see cref="IssueGrouping.None"/> has no heading.</summary>
    public sealed class IssueGroup
    {
        internal IssueGroup(string heading, IReadOnlyList<IssueRow> rows)
        {
            Heading = heading;
            Rows = rows;
        }

        public string Heading { get; }

        public IReadOnlyList<IssueRow> Rows { get; }
    }

    /// <summary>The rows, filter, groups and summary of the Code Analysis Issues window (#586); the window only shows them.</summary>
    public static class CodeIssueList
    {
        /// <summary>The issues of the script as rows in the order of the script.</summary>
        public static IReadOnlyList<IssueRow> Rows(string text, IEnumerable<CodeIssue> issues)
        {
            if (text == null || issues == null)
            {
                return new IssueRow[0];
            }

            var lineStarts = new List<int> { 0 };
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
                {
                    lineStarts.Add(i + 1);
                }
            }

            return issues.OrderBy(i => i.Start).ThenBy(i => i.Length).Select(issue =>
            {
                var start = Math.Max(0, Math.Min(issue.Start, text.Length));
                var index = lineStarts.BinarySearch(start);
                if (index < 0)
                {
                    index = ~index - 1;
                }

                return new IssueRow(issue, index + 1, start - lineStarts[index] + 1);
            }).ToList();
        }

        /// <summary>The rows whose code, rule title or message contains every word of the filter (case-insensitive); all of them for an empty filter.</summary>
        public static IReadOnlyList<IssueRow> Filter(IReadOnlyList<IssueRow> rows, string filter)
        {
            var words = (filter ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                return rows;
            }

            return rows.Where(r => words.All(w =>
                r.Code.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.Title.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.Message.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        }

        /// <summary>The rows in groups; inside a group in the order of the script.</summary>
        public static IReadOnlyList<IssueGroup> Group(IReadOnlyList<IssueRow> rows, IssueGrouping grouping)
        {
            switch (grouping)
            {
                case IssueGrouping.Rule:
                    return rows.GroupBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
                        .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(g => new IssueGroup(g.Key + " " + g.First().Title + " (" + g.Count() + ")", g.ToList()))
                        .ToList();
                case IssueGrouping.Severity:
                    return rows.GroupBy(r => r.Severity)
                        .OrderByDescending(g => g.Key)
                        .Select(g => new IssueGroup((g.Key == CodeIssueSeverity.Warning ? "Warnings" : "Hints") + " (" + g.Count() + ")", g.ToList()))
                        .ToList();
                default:
                    return new[] { new IssueGroup(null, rows) };
            }
        }

        /// <summary>The count at the top: <c>5 issues: 2 warnings, 3 hints</c>, with <c>(3 shown)</c> when a filter hides some.</summary>
        public static string Summary(IReadOnlyList<IssueRow> all, IReadOnlyList<IssueRow> shown)
        {
            if (all == null || all.Count == 0)
            {
                return "No issues";
            }

            var warnings = all.Count(r => r.Severity == CodeIssueSeverity.Warning);
            var hints = all.Count - warnings;
            var text = Plural(all.Count, "issue") + ": " + Plural(warnings, "warning") + ", " + Plural(hints, "hint");
            return shown != null && shown.Count != all.Count ? text + " (" + shown.Count + " shown)" : text;
        }

        /// <summary>The text of the details pane: the rule, its group and severity, what it is about and whether a repair exists.</summary>
        public static string Details(IssueRow row)
        {
            if (row == null)
            {
                return string.Empty;
            }

            var lines = new List<string> { row.Code + " " + row.Title };
            if (row.Rule != null)
            {
                lines.Add(AnalysisRules.CategoryName(row.Rule.Category) + ", " + (row.Severity == CodeIssueSeverity.Warning ? "warning" : "hint"));
            }

            lines.Add(string.Empty);
            lines.Add(row.Message);
            if (row.Rule != null && !string.Equals(row.Rule.Description, row.Message, StringComparison.Ordinal))
            {
                lines.Add(string.Empty);
                lines.Add("Why it matters: " + row.Rule.Description);
            }

            lines.Add(string.Empty);
            lines.Add(row.HasFix ? "A quick fix exists: Apply Fix repairs this place." : "No quick fix: change the code by hand.");
            return string.Join("\n", lines);
        }

        private static string Plural(int count, string noun) => count + " " + noun + (count == 1 ? string.Empty : "s");
    }
}
