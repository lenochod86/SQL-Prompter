using System.Diagnostics;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

namespace SqlPrompter.Ssms
{
    /// <summary>Finds the text view of the active editor window for the menu commands.</summary>
    internal static class ActiveEditor
    {
        /// <summary>The active text view, or null if no editor has the focus.</summary>
        public static IWpfTextView GetView()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return Get(true);
        }

        /// <summary>The text view that was active last, also while a tool window has the focus (the Code Analysis Issues window follows it, #586).</summary>
        public static IWpfTextView GetLastView()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return Get(false);
        }

        private static IWpfTextView Get(bool mustHaveFocus)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsTextManager)) is IVsTextManager manager) ||
                manager.GetActiveView(mustHaveFocus ? 1 : 0, null, out var vsView) != VSConstants.S_OK || vsView == null)
            {
                return null;
            }

            var model = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
            return model?.GetService<IVsEditorAdaptersFactoryService>()?.GetWpfTextView(vsView);
        }

        /// <summary>Makes a window opened by the package a child of the SSMS main window.</summary>
        public static void SetOwner(System.Windows.Window window)
        {
            new System.Windows.Interop.WindowInteropHelper(window).Owner = Process.GetCurrentProcess().MainWindowHandle;
        }
    }
}
