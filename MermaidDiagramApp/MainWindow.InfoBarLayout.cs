using MermaidDiagramApp.Helpers;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// v2.0.2: every InfoBar in MainWindow.xaml is Collapsed while closed and Visible while open, so closed bars
        /// reserve no layout space (their margins used to leave a blank band above the menu bar). Called right after
        /// InitializeComponent(); InfoBarClosedLayoutTests require every InfoBar in the XAML to be listed here.
        /// </summary>
        private void InitializeInfoBarLayoutSync()
        {
            InfoBarLayoutSync.Attach(
                BatchExportSummaryInfoBar,
                CreateSubDiagramReplaceInfoBar,
                PublishTestInfoBar,
                SnapshotResultInfoBar,
                PrDiffResultInfoBar,
                ThemeStatusInfoBar,
                ThemeHighContrastInfoBar,
                ThemeResetConfirmInfoBar,
                PluginStoreEditionInfoBar,
                PluginManagerInfoBar,
                PluginNativeWarningBar,
                PluginReviewNativeWarningBar,
                MarketplaceStoreNoticeInfoBar,
                UpdateInfoBar,
                AppUpdateInfoBar,
                PluginConsentInfoBar,
                DrawioBridgeInfoBar,
                DrawioStatusInfoBar,
                LinterInfoBar,
                KeyboardShortcutTipBar,
                CoEditInfoBar,
                CoEditLanInfoBar,
                ExternalChangeInfoBar,
                ImportRefreshInfoBar,
                CompareInfoBar,
                AiTestConnectionInfoBar,
                AiConsentInfoBar,
                AiStatusInfoBar,
                DiffExportInfoBar,
                LintFixInfoBar,
                WorkspaceExportInfoBar,
                WikiSyncInfoBar);
        }
    }
}
