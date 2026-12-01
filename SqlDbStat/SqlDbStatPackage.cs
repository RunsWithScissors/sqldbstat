using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.Settings;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.Settings;
using SqlDbStat.Services;
using Screen = System.Windows.Forms.Screen;
using Task = System.Threading.Tasks.Task;

namespace SqlDbStat
{
    /// <summary>
    /// Package entry point. AutoLoad on the "no solution" context so the command is
    /// always available inside SSMS (which never has a VS solution open).
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration("SQL DbStat", "WinDirStat-style storage treemap for SQL Server.", "1.0")]
    [Guid(PackageGuidString)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(TreemapToolWindow), Style = VsDockStyle.Tabbed)]
    [ProvideAutoLoad(Microsoft.VisualStudio.VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    public sealed class SqlDbStatPackage : AsyncPackage
    {
        #region Fields

        public const string PackageGuidString = "a1b2c3d4-e5f6-47a8-b9c0-d1e2f3a4b5c6";

        // The first time the window ever opens it floats, centered, at this share of the
        // screen's width and height. After that SSMS remembers where the user put it.
        private const double FIRST_OPEN_SCREEN_FRACTION = 0.5;
        private const string SETTINGS_COLLECTION = "SqlDbStat";
        private const string FIRST_OPEN_PLACED_SETTING = "FirstOpenPlacementDone";

        private ObjectExplorerMenuInjector _oeMenu;

        #endregion

        #region Methods

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await ShowTreemapCommand.InitializeAsync(this);

            // Add the Object Explorer right-click entry (programmatic; see the injector).
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            _oeMenu = new ObjectExplorerMenuInjector(() =>
                JoinableTaskFactory.RunAsync(async () =>
                {
                    try { await ShowAndAnalyzeAsync(); }
                    catch { /* surfaced in the tool window's status line */ }
                }));
            _oeMenu.Start();
        }

        /// <summary>Helper the command uses to show + populate the tool window.</summary>
        public async Task ShowAndAnalyzeAsync()
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();

            // Create the window without showing it, so a first-time float doesn't flash as a tab.
            var window = await FindToolWindowAsync(typeof(TreemapToolWindow), 0, create: true, cancellationToken: DisposalToken);
            if (!(window?.Frame is IVsWindowFrame frame))
                throw new InvalidOperationException("Could not create the SQL DbStat window.");

            bool placeNow = !IsFirstOpenPlacementDone();
            if (placeNow)
                frame.SetProperty((int)__VSFPROPID.VSFPROPID_FrameMode, VSFRAMEMODE.VSFM_Float);

            Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(frame.Show());

            if (placeNow)
            {
                CenterFloatingFrame(frame);
                MarkFirstOpenPlacementDone();
            }

            if (window is TreemapToolWindow tw)
                await tw.Control.AnalyzeAsync();
        }

        // Sizes the floating frame to a share of the screen SSMS is on, and centers it.
        // WorkingArea leaves out the taskbar.
        private void CenterFloatingFrame(IVsWindowFrame frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var uiShell = GetService(typeof(SVsUIShell)) as IVsUIShell;
            IntPtr ownerHwnd = IntPtr.Zero;
            uiShell?.GetDialogOwnerHwnd(out ownerHwnd);
            var area = (ownerHwnd != IntPtr.Zero ? Screen.FromHandle(ownerHwnd) : Screen.PrimaryScreen).WorkingArea;

            int width = (int)(area.Width * FIRST_OPEN_SCREEN_FRACTION);
            int height = (int)(area.Height * FIRST_OPEN_SCREEN_FRACTION);
            int left = area.Left + (area.Width - width) / 2;
            int top = area.Top + (area.Height - height) / 2;

            Guid relativeTo = Guid.Empty;
            frame.SetFramePos(VSSETFRAMEPOS.SFP_fMove | VSSETFRAMEPOS.SFP_fSize, ref relativeTo, left, top, width, height);
        }

        private bool IsFirstOpenPlacementDone()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var store = new ShellSettingsManager(this).GetReadOnlySettingsStore(SettingsScope.UserSettings);
            return store.GetBoolean(SETTINGS_COLLECTION, FIRST_OPEN_PLACED_SETTING, false);
        }

        private void MarkFirstOpenPlacementDone()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var store = new ShellSettingsManager(this).GetWritableSettingsStore(SettingsScope.UserSettings);
            if (!store.CollectionExists(SETTINGS_COLLECTION))
                store.CreateCollection(SETTINGS_COLLECTION);
            store.SetBoolean(SETTINGS_COLLECTION, FIRST_OPEN_PLACED_SETTING, true);
        }

        #endregion
    }
}
