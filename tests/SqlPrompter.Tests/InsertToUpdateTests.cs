using System.Collections.Generic;
using SqlPrompter.Core.Editing;
using SqlPrompter.Core.Model;
using SqlPrompter.Metadata;
using Xunit;

namespace SqlPrompter.Tests
{
    /// <summary>INSERT To UPDATE (#581): the caret is marked with <c>|</c>; a selection with two <c>|</c>.</summary>
    public sealed class InsertToUpdateTests
    {
        private static DatabaseSnapshot Database()
        {
            var objects = new[]
            {
                new DbObject(1, "dbo", "T", DbObjectKind.Table, false),
                new DbObject(2, "dbo", "NoKey", DbObjectKind.Table, false),
                new DbObject(3, "dbo", "Pair", DbObjectKind.Table, false),
            };
            return new DatabaseSnapshot("test", "dbo", new[] { "dbo" }, objects, "v1", primaryKeys: new Dictionary<int, IReadOnlyList<string>> { [1] = new[] { "Id" }, [3] = new[] { "A", "B" } })
                .WithColumns(new Dictionary<int, IReadOnlyList<DbColumn>>
                {
                    [1] = new[] { new DbColumn("Id", "int", false), new DbColumn("Name", "nvarchar(50)", true), new DbColumn("Stamp", "rowversion", false, isRowVersion: true) },
                    [2] = new[] { new DbColumn("X", "int", true), new DbColumn("Y", "int", true) },
                    [3] = new[] { new DbColumn("A", "int", false), new DbColumn("B", "int", false) },
                });
        }

        private static string Convert(string marked, out string reason)
        {
            var start = marked.IndexOf('|');
            var text = marked.Remove(start, 1);
            var end = text.IndexOf('|');
            if (end >= 0)
            {
                text = text.Remove(end, 1);
            }
            else
            {
                end = start;
            }

            return InsertToUpdate.Convert(text, start, end, Database(), null, out _, out reason);
        }

        [Fact]
        public void EachRowBecomesAnUpdateByTheKey()
        {
            Assert.Equal(
                "UPDATE dbo.T\r\nSET Name = N'a'\r\nWHERE Id = 1;\r\nUPDATE dbo.T\r\nSET Name = N'b'\r\nWHERE Id = 2;\r\nSELECT 1;",
                Convert("INSERT INTO dbo.T (Id, Name) VALUES (1, N'a'), (2, N'b');|\r\nSELECT 1;", out _));
        }

        [Fact]
        public void WithoutAColumnListTheInsertableColumnsAreUsed()
        {
            Assert.Equal("UPDATE T\r\nSET Name = NULL\r\nWHERE Id = 5;", Convert("INSERT T VALUES (5, |NULL)", out _));
        }

        [Fact]
        public void WithoutAKnownKeyTheStatementChangesNothingUntilEdited()
        {
            var result = Convert("INSERT INTO dbo.NoKey (X, Y) VALUES (1, 2)|", out _);
            Assert.Equal("UPDATE dbo.NoKey\r\nSET X = 1,\r\n    Y = 2\r\nWHERE 1 = 0 /* TODO: the key of the row; the primary key of dbo.NoKey is not known */;", result);
        }

        [Fact]
        public void ATemporaryTableHasNoKnownKey()
        {
            Assert.Contains("WHERE 1 = 0", Convert("INSERT INTO #t (a, b) VALUES (1, 2)|", out _));
        }

        [Fact]
        public void ACompositeKeyAndANullKeyValueAreHandled()
        {
            Assert.Equal(
                "UPDATE dbo.T\r\nSET Name = N'x'\r\nWHERE Id IS NULL;",
                Convert("INSERT INTO dbo.T (Name, Id) VALUES (N'x', NULL)|", out _));
            Assert.Equal("INSERT dbo.Pair (A, B) VALUES (1, 2)", Convert("INSERT dbo.Pair (A, B) VALUES (1, 2)|", out var reason));
            Assert.Contains("Every column", reason);
            Assert.Equal("UPDATE dbo.Pair\r\nSET [C D] = 3\r\nWHERE A = 1 AND B = 2;", Convert("INSERT dbo.Pair (A, [C D], B) VALUES (1, 3, 2)|", out _));
        }

        [Fact]
        public void TheIndentOfTheInsertIsKept()
        {
            Assert.Equal(
                "BEGIN\r\n    UPDATE dbo.T\r\n    SET Name = N'a'\r\n    WHERE Id = 1;\r\nEND",
                Convert("BEGIN\r\n    INSERT INTO dbo.T (Id, Name) VALUES (1, N'a');|\r\nEND", out _));
        }

        [Fact]
        public void EveryInsertOfTheSelectionIsConverted()
        {
            var result = Convert("|INSERT dbo.T (Id, Name) VALUES (1, 'a');\r\nSELECT 1;\r\nINSERT dbo.T (Id, Name) VALUES (2, 'b');|", out _);
            Assert.Equal("UPDATE dbo.T\r\nSET Name = 'a'\r\nWHERE Id = 1;\r\nSELECT 1;\r\nUPDATE dbo.T\r\nSET Name = 'b'\r\nWHERE Id = 2;", result);
        }

        [Theory]
        [InlineData("INSERT INTO dbo.T (Id, Name) SELECT Id, Name FROM dbo.U|", "INSERT ... VALUES")]
        [InlineData("INSERT INTO dbo.T DEFAULT VALUES|", "INSERT ... VALUES")]
        [InlineData("INSERT INTO dbo.Unknown VALUES (1)|", "not known")]
        [InlineData("INSERT INTO dbo.T (Id, Name) VALUES (1)|", "1 values for 2 columns")]
        [InlineData("SELECT 1|", "INSERT")]
        public void WhatCannotBeConvertedIsDeclined(string marked, string expected)
        {
            var text = marked.Replace("|", string.Empty);
            Assert.Equal(text, Convert(marked, out var reason));
            Assert.Contains(expected, reason);
        }
    }
}
