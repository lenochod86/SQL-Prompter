namespace SqlPrompter.Core.Editing
{
    /// <summary>
    /// The parts of a CamelCase or snake_case name for Ctrl+Left and Ctrl+Right (#597): <c>Customer|Order|Id</c>, <c>order_|line_|id</c>, <c>XML|Data</c>, <c>Order|2024</c>.
    /// Only boundaries inside one name count; at the start or the end of a name the editor moves by words as before (null).
    /// </summary>
    public static class WordParts
    {
        /// <summary>The next boundary of a part after <paramref name="position"/> in <paramref name="text"/>, or null when the name has none left.</summary>
        public static int? Next(string text, int position)
        {
            if (text == null || position < 0 || position >= text.Length || !IsWordChar(text[position]))
            {
                return null;
            }

            var end = position;
            while (end < text.Length && IsWordChar(text[end]))
            {
                end++;
            }

            for (var i = position + 1; i < end; i++)
            {
                if (IsBoundary(text, i))
                {
                    return i;
                }
            }

            return null;
        }

        /// <summary>The previous boundary of a part before <paramref name="position"/>, or null when the name has none left.</summary>
        public static int? Previous(string text, int position)
        {
            if (text == null || position <= 0 || position > text.Length || !IsWordChar(text[position - 1]))
            {
                return null;
            }

            var start = position - 1;
            while (start > 0 && IsWordChar(text[start - 1]))
            {
                start--;
            }

            for (var i = position - 1; i > start; i--)
            {
                if (IsBoundary(text, i))
                {
                    return i;
                }
            }

            return null;
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        /// <summary>A part starts at <paramref name="i"/> (both i - 1 and i are in the same name).</summary>
        private static bool IsBoundary(string text, int i)
        {
            char before = text[i - 1], at = text[i];
            if (before == '_')
            {
                return at != '_';
            }

            if (at == '_')
            {
                return false;
            }

            if (char.IsDigit(before) != char.IsDigit(at))
            {
                return true;
            }

            if (char.IsLower(before) && char.IsUpper(at))
            {
                return true;
            }

            // XMLData: the last capital of a run starts the next part.
            return char.IsUpper(before) && char.IsUpper(at) && i + 1 < text.Length && char.IsLower(text[i + 1]);
        }
    }
}
