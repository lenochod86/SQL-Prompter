namespace SqlPrompter.Core.Completion
{
    /// <summary>Who commits when Enter is pressed while a suggestion list is open (#517, #573).</summary>
    public static class EnterCommitRule
    {
        /// <summary>
        /// Whether the editor's own completion session commits its selected item on Enter. Never while the list SQL Prompter runs itself is open: that list has the
        /// selection the user sees (the arrow keys move it), the editor's session may be a stale one from the typing before (a snippet prefix) with another
        /// selected item, and committing it inserts the wrong item.
        /// </summary>
        public static bool EditorSessionShouldCommit(bool ownListOpen, bool sessionDismissed, bool hardSelection, bool suggestionItemSelected, bool hasSelectedItem)
        {
            return !ownListOpen && !sessionDismissed && hardSelection && !suggestionItemSelected && hasSelectedItem;
        }

        /// <summary>
        /// Whether an editor's completion session that is still alive is a stale one that must be dismissed before a key (Enter, Tab) reaches it: its list
        /// was shown once and is no longer on the screen (the popup was closed or taken over by the list SQL Prompter runs itself). Left alive, such a
        /// session committed its selected (first) item over the text that had just been inserted, on an Enter meant as a line break (#573). A session whose
        /// list has not been shown yet (its items are still being computed after fast typing) is not stale.
        /// </summary>
        public static bool IsStaleSession(bool sessionDismissed, bool listWasShown, bool listShownNow)
        {
            return !sessionDismissed && listWasShown && !listShownNow;
        }
    }
}
