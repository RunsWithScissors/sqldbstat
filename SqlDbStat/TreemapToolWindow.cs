using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace SqlDbStat
{
    /// <summary>
    /// The dockable tool window that hosts the treemap. Opened from the SQL DbStat
    /// menu/toolbar command (see SqlDbStatPackage + the .vsct).
    /// </summary>
    [Guid("b6f0a1e2-3c4d-4e5f-9a0b-1c2d3e4f5a6b")]
    public class TreemapToolWindow : ToolWindowPane
    {
        public TreemapControl Control { get; }

        public TreemapToolWindow() : base(null)
        {
            Caption = "SQL DbStat";
            Control = new TreemapControl();
            Content = Control;
        }
    }
}
