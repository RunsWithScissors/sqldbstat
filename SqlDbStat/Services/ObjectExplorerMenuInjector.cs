using System;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.Shell;
using Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer;

namespace SqlDbStat.Services
{
    /// <summary>
    /// Adds a "SQL DbStat: Analyze Storage" item to the SSMS Object Explorer
    /// right-click menu on Server and Database nodes.
    ///
    /// WHY REFLECTION: SSMS builds Object Explorer context menus dynamically, so a
    /// declarative .vsct CommandPlacement does NOT reliably reach OE nodes. The proven
    /// community technique (SSMS-Schema-Folders, ssms-object-explorer-menu) is to reach
    /// the OE WinForms TreeView by reflecting the non-public "Tree" property on
    /// IObjectExplorerService, then hook its context menu. Verified member name against
    /// SSMS 21.6.17; if a future build renames it, the probe below degrades to a no-op
    /// (the Tools-menu command still works).
    /// </summary>
    public sealed class ObjectExplorerMenuInjector
    {
        private readonly Action _onInvoke;
        private TreeView _tree;
        private ToolStripMenuItem _item;
        private Timer _acquireTimer;
        private int _attempts;

        public ObjectExplorerMenuInjector(Action onInvoke)
        {
            _onInvoke = onInvoke ?? throw new ArgumentNullException(nameof(onInvoke));
        }

        /// <summary>
        /// Object Explorer loads lazily, so poll briefly (on the UI thread) until the
        /// tree exists, then hook it. Safe to call from the package once the shell is up.
        /// </summary>
        public void Start()
        {
            _acquireTimer = new Timer { Interval = 1000 };
            _acquireTimer.Tick += (s, e) =>
            {
                _attempts++;
                if (TryHookTree() || _attempts > 60) // give up after ~1 min
                {
                    _acquireTimer.Stop();
                    _acquireTimer.Dispose();
                    _acquireTimer = null;
                }
            };
            _acquireTimer.Start();
        }

        private bool TryHookTree()
        {
            try
            {
                var oe = Package.GetGlobalService(typeof(IObjectExplorerService)) as IObjectExplorerService;
                if (oe == null) return false;

                // Reflect the non-public "Tree" property (SSMS-Schema-Folders technique).
                var treeProp = oe.GetType().GetProperty(
                    "Tree",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                var tree = treeProp?.GetValue(oe, null) as TreeView;
                if (tree == null) return false;

                _tree = tree;

                // Right-click selects the node in SSMS; we append our item just-in-time
                // when the tree's context menu is about to open.
                _tree.MouseUp += Tree_MouseUp;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void Tree_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            try
            {
                var node = _tree.GetNodeAt(e.X, e.Y);
                if (node == null) return;
                _tree.SelectedNode = node; // ensure the helper reads the right node

                if (!IsServerOrDatabase(node)) return;

                // SSMS assigns a ContextMenuStrip to the tree per node; append once it exists.
                var strip = _tree.ContextMenuStrip;
                if (strip == null) return;

                EnsureItem();
                if (!strip.Items.Contains(_item))
                {
                    strip.Items.Add(new ToolStripSeparator());
                    strip.Items.Add(_item);
                }
            }
            catch
            {
                // Never let a menu hook throw into SSMS.
            }
        }

        private void EnsureItem()
        {
            if (_item != null) return;
            _item = new ToolStripMenuItem("SQL DbStat: Analyze Storage")
            {
                Name = "SqlDbStat_AnalyzeStorage"
            };
            _item.Click += (s, e) => _onInvoke();
        }

        // Classify the node from its URN path (Server[...]/Database[...]/...).
        private static bool IsServerOrDatabase(TreeNode node)
        {
            var ni = (node as IServiceProvider)?.GetService(typeof(INodeInformation)) as INodeInformation;
            var urn = ni?.UrnPath ?? string.Empty;
            if (urn.EndsWith("/Server", StringComparison.OrdinalIgnoreCase)) return true;         // server root
            if (urn.IndexOf("/Database", StringComparison.OrdinalIgnoreCase) >= 0 &&
                urn.EndsWith("/Database", StringComparison.OrdinalIgnoreCase)) return true;         // a database node
            // Also allow the "Databases" folder and server node fallbacks:
            if (urn.EndsWith("Server", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
