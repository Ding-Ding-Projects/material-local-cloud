using LocalCloud.Desktop.Pages;

namespace LocalCloud.Desktop.Shell;

/// <summary>What shared controls need from the running shell without reaching into it. Set once by the window.</summary>
public static class ShellHooks
{
    /// <summary>The page context of the window, for controls that open dialogs or notify, such as the regex builder beside a search field.</summary>
    public static PageContext? Context { get; set; }
}
