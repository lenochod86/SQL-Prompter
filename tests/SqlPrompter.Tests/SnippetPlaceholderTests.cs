using System;
using System.Linq;
using SqlPrompter.Core.Snippets;
using Xunit;

namespace SqlPrompter.Tests
{
    public class SnippetPlaceholderTests
    {
        private static readonly Guid Known = new Guid("0f8fad5b-d9cb-469f-a165-70867728950e");

        private static SnippetContext Context() => new SnippetContext
        {
            NewLine = "\n",
            ServerName = "localhost,1433",
            MachineName = "WORKSTATION",
            Clipboard = () => "dbo.Orders",
            NewGuid = () => Known,
            Now = new DateTime(2026, 3, 9, 14, 5, 7),
        };

        private static ExpandedSnippet Expand(string body, params (string Name, string Default)[] fields) =>
            SnippetExpander.Expand(Snippet.Create("x", "", body, fields.Select(f => new SnippetPlaceholder { Name = f.Name, DefaultValue = f.Default })), Context());

        [Fact]
        public void TemplateParametersBecomeFieldsWithTheirDefaults()
        {
            var result = Expand("SELECT TOP <howmany,int,100> * FROM <table_name,sysname,MyTable>;");

            Assert.Equal("SELECT TOP 100 * FROM MyTable;", result.Text);
            Assert.Equal(new[] { "howmany", "table_name" }, result.Fields.Select(f => f.Name));
            Assert.Equal(new[] { "SELECT TOP ".Length }, result.Fields[0].Offsets);
            Assert.Equal(3, result.Fields[0].Length);
        }

        [Fact]
        public void EveryOccurrenceOfATemplateParameterIsOneField()
        {
            var result = Expand("DROP TABLE <t, sysname, dbo.T>; CREATE TABLE <t, sysname, dbo.T> (Id int);");

            Assert.Equal("DROP TABLE dbo.T; CREATE TABLE dbo.T (Id int);", result.Text);
            Assert.Single(result.Fields);
            Assert.Equal(new[] { 11, 31 }, result.Fields[0].Offsets);
        }

        [Fact]
        public void ATemplateParameterWithoutADefaultShowsItsNameAndNamesMayHaveSpaces()
        {
            var result = Expand("-- Author: <Author,,Name>\n-- Created: <Create Date,,>");

            Assert.Equal("-- Author: Name\n-- Created: Create Date", result.Text);
            Assert.Equal(new[] { "Author", "Create Date" }, result.Fields.Select(f => f.Name));
        }

        [Fact]
        public void ADefaultOfTheSnippetWinsOverTheTemplateDefault()
        {
            Assert.Equal("SELECT TOP 10", Expand("SELECT TOP <howmany,int,100>", ("howmany", "10")).Text);
        }

        [Theory]
        [InlineData("WHERE a <> b AND c < d, e > f")]
        [InlineData("IF @a <1, 2> 0")]
        [InlineData("SELECT '<>'")]
        public void ComparisonsAreNotTemplateParameters(string body)
        {
            var result = Expand(body);
            Assert.Equal(body, result.Text);
            Assert.Empty(result.Fields);
        }

        [Fact]
        public void NewPlaceholdersAreResolved()
        {
            var result = Expand("$GUID$|$PASTE$|$SERVER$|$MACHINE$|$TIME(HH:mm)$|$DATE(yyyy-MM-dd)$");

            Assert.Equal("0F8FAD5B-D9CB-469F-A165-70867728950E|dbo.Orders|localhost,1433|WORKSTATION|14:05|2026-03-09", result.Text);
            Assert.Empty(result.Fields);
        }

        [Fact]
        public void TimeWithoutAFormatUsesTheLongTimePattern()
        {
            Assert.Equal(new DateTime(2026, 3, 9, 14, 5, 7).ToString("T"), Expand("$TIME$").Text);
        }

        [Fact]
        public void TheClipboardIsReadOnlyWhenTheSnippetUsesIt()
        {
            var reads = 0;
            var context = Context();
            context.Clipboard = () => { reads++; return "x"; };
            SnippetExpander.Expand(Snippet.Create("x", "", "SELECT 1", null), context);
            Assert.Equal(0, reads);
            SnippetExpander.Expand(Snippet.Create("x", "", "SELECT $PASTE$", null), context);
            Assert.Equal(1, reads);
        }

        [Fact]
        public void SelectionMarkersLeaveTheirTextSelected()
        {
            var result = Expand("SELECT * FROM $SELECTIONSTART$dbo.Table$SELECTIONEND$");

            Assert.Equal("SELECT * FROM dbo.Table", result.Text);
            Assert.Equal("dbo.Table", result.Text.Substring(result.SelectionStart, result.SelectionEnd - result.SelectionStart));
        }

        [Fact]
        public void TemplateParametersAreColoredAsFields()
        {
            var text = "SELECT TOP <howmany,int,100> 1";
            var kinds = SnippetHighlighter.Classify(text);
            var start = text.IndexOf('<');
            Assert.All(Enumerable.Range(start, "<howmany,int,100>".Length), i => Assert.Equal(SnippetHighlighter.Field, kinds[i]));
            Assert.NotEqual(SnippetHighlighter.Field, kinds[0]);
        }

        [Fact]
        public void TemplateParametersAreListedAsFieldNames()
        {
            Assert.Equal(new[] { "table_name" }, SnippetText.FieldNames("SELECT * FROM <table_name,sysname,MyTable> -- $GUID$"));
        }
    }
}
