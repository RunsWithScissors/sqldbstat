using System;
using System.ComponentModel.Design;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace SqlDbStat
{
    /// <summary>
    /// The "Analyze storage (treemap)" command. Placed on the Tools menu and on the
    /// Object Explorer context menu via the .vsct (see command placements there).
    /// </summary>
    internal sealed class ShowTreemapCommand
    {
        // Must match the .vsct GUIDs/IDs.
        public static readonly Guid CommandSet = new Guid("f7e6d5c4-b3a2-4190-8f7e-6d5c4b3a2190");
        public const int CommandId = 0x0100;

        private readonly SqlDbStatPackage _package;

        private ShowTreemapCommand(SqlDbStatPackage package, OleMenuCommandService commandService)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
            var menuCommandId = new CommandID(CommandSet, CommandId);
            var menuItem = new MenuCommand(Execute, menuCommandId);
            commandService.AddCommand(menuItem);
        }

        public static async Task InitializeAsync(SqlDbStatPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            _ = new ShowTreemapCommand(package, commandService);
        }

        private void Execute(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try { await _package.ShowAndAnalyzeAsync(); }
                catch (Exception ex)
                {
                    await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
                    VsShellUtilities.ShowMessageBox(
                        _package, ex.Message, "SQL DbStat",
                        Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_CRITICAL,
                        Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_OK,
                        Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                }
            });
        }
    }
}
