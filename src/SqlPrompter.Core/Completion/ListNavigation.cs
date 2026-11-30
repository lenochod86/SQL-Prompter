using System;

namespace SqlPrompter.Core.Completion
{
    /// <summary>Where the arrow and page keys move the selection of a suggestion list (#557).</summary>
    public static class ListNavigation
    {
        /// <summary>
        /// The row to select, or -1 to leave the selection as it is. A step of one row (Up, Down) wraps around at the ends of the list; a longer step (Page Up,
        /// Page Down) stops at them. Headings are never selected.
        /// </summary>
        /// <param name="selected">The selected row, or -1 when none is: Down then selects the first row and Up the last.</param>
        public static int Step(int count, int selected, int step, Func<int, bool> isHeading = null)
        {
            if (count <= 0 || step == 0)
            {
                return -1;
            }

            var direction = step < 0 ? -1 : 1;
            var wraps = step == 1 || step == -1;
            int index;
            if (selected < 0 || selected >= count)
            {
                index = direction > 0 ? 0 : count - 1;
            }
            else if (wraps)
            {
                index = (selected + step + count) % count;
            }
            else
            {
                index = Math.Max(0, Math.Min(count - 1, selected + step));
            }

            for (var tried = 0; tried < count; tried++)
            {
                if (isHeading == null || !isHeading(index))
                {
                    return index;
                }

                index += direction;
                if (index < 0 || index >= count)
                {
                    if (!wraps)
                    {
                        return -1;
                    }

                    index = direction > 0 ? 0 : count - 1;
                }
            }

            return -1;
        }
    }
}
