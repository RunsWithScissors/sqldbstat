using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using SqlDbStat.Services;

namespace SqlDbStat
{
    /// <summary>
    /// Hosts sql-dbstat.html in a WebView2: runs the scan, saves it to history, hands the
    /// snapshot to the page via window.loadFromHost(...), and answers the page's messages
    /// (export, list history, load a saved scan).
    /// </summary>
    public partial class TreemapControl : UserControl
    {
        #region Fields

        private const string MESSAGE_EXPORT = "export";
        private const string MESSAGE_LIST_HISTORY = "listHistory";
        private const string MESSAGE_LOAD_HISTORY = "loadHistory";

        private bool _webViewReady;
        private CancellationTokenSource _cts;
        // The server of the scan on screen; Compare lists history for this server only.
        private string _currentServer;

        #endregion

        #region Methods

        public TreemapControl()
        {
            InitializeComponent();
            _ = InitializeWebViewAsync();
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                // Isolate the WebView2 user-data folder under %LOCALAPPDATA% so we don't
                // need write access next to the DLL.
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SqlDbStat", "WebView2");
                Directory.CreateDirectory(userData);

                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await WebView.EnsureCoreWebView2Async(env);

                // Give the page a host-save hook so Export routes through a native Save dialog
                // instead of a raw download. Runs before page scripts.
                await WebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    "window.__hostSave = function(name, text, mime){" +
                    "  window.chrome.webview.postMessage(JSON.stringify({type:'export', name:name, text:text, mime:mime}));" +
                    "};");
                WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

                // Serve the embedded HTML from a virtual host so it loads as a real origin.
                string appDir = ExtractWebAssets();
                WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "sqldbstat.local", appDir, CoreWebView2HostResourceAccessKind.Allow);

                WebView.CoreWebView2.Navigate("https://sqldbstat.local/sql-dbstat.html");
                WebView.CoreWebView2.NavigationCompleted += (s, e) => _webViewReady = true;
            }
            catch (Exception ex)
            {
                StatusText.Text = "WebView2 failed to start: " + ex.Message +
                                  "  (Install the Microsoft Edge WebView2 Runtime.)";
            }
        }

        // The page posts JSON strings: {type:'export'|'listHistory'|'loadHistory', ...}.
        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            _ = HandleWebMessageAsync(e.TryGetWebMessageAsString());
        }

        private async Task HandleWebMessageAsync(string message)
        {
            try
            {
                if (string.IsNullOrEmpty(message)) return;
                using (var doc = JsonDocument.Parse(message))
                {
                    var root = doc.RootElement;
                    string type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                    // History follows the scan on screen, which may be a loaded export of another
                    // server. ScanHistory makes the name folder-safe, so it can't leave its root.
                    string server = root.TryGetProperty("server", out var s) && s.ValueKind == JsonValueKind.String
                        ? s.GetString() : _currentServer;
                    switch (type)
                    {
                        case MESSAGE_EXPORT:
                            SaveExport(root);
                            break;
                        case MESSAGE_LIST_HISTORY:
                            await SendHistoryListAsync(server);
                            break;
                        case MESSAGE_LOAD_HISTORY:
                            await SendBaselineAsync(server, root.TryGetProperty("id", out var id) ? id.GetString() : null);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = "Page request failed: " + ex.Message;
            }
        }

        // Native Save dialog for Export.
        private void SaveExport(JsonElement root)
        {
            string name = root.TryGetProperty("name", out var n) ? n.GetString() : "sql-dbstat-export.csv";
            string text = root.TryGetProperty("text", out var x) ? x.GetString() : "";
            string ext = (Path.GetExtension(name) ?? ".csv").TrimStart('.').ToLowerInvariant();

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = name,
                DefaultExt = "." + ext,
                Filter = ext == "json"
                    ? "JSON (*.json)|*.json|All files (*.*)|*.*"
                    : "CSV (*.csv)|*.csv|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                File.WriteAllText(dlg.FileName, text);
                StatusText.Text = "Exported " + dlg.FileName;
            }
        }

        private async Task SendHistoryListAsync(string server)
        {
            var entries = server == null
                ? new System.Collections.Generic.List<HistoryEntry>()
                : ScanHistory.Default.List(server);
            string json = JsonSerializer.Serialize(entries, ScanSnapshot.JSON_OPTIONS);
            await WebView.CoreWebView2.ExecuteScriptAsync($"window.onHostHistory && window.onHostHistory({json})");
        }

        private async Task SendBaselineAsync(string server, string id)
        {
            if (server != null && ScanHistory.Default.TryLoad(server, id, out var snapshotJson))
            {
                await WebView.CoreWebView2.ExecuteScriptAsync($"window.onHostBaseline && window.onHostBaseline({snapshotJson})");
                return;
            }
            string message = JsonSerializer.Serialize("That saved scan is missing or damaged, so it can't be compared.");
            await WebView.CoreWebView2.ExecuteScriptAsync($"window.onHostBaseline && window.onHostBaseline(null, {message})");
        }

        // Writes sql-dbstat.html (embedded resource) to a temp app folder WebView2 can serve.
        private static string ExtractWebAssets()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SqlDbStat.web");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, "sql-dbstat.html");

            var asm = Assembly.GetExecutingAssembly();
            // Resource name = <RootNamespace>.Resources.sql-dbstat.html
            string resName = asm.GetName().Name + ".Resources.sql-dbstat.html";
            using (var stream = asm.GetManifestResourceStream(resName))
            {
                if (stream == null)
                    throw new FileNotFoundException("Embedded resource not found: " + resName);
                using (var file = File.Create(target))
                    stream.CopyTo(file);
            }
            return dir;
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await AnalyzeAsync();
        }

        /// <summary>Grab the current SSMS connection, scan, save to history, and load the page.</summary>
        public async Task AnalyzeAsync()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            var target = SsmsConnectionHelper.TryGetCurrent();
            if (target == null)
            {
                StatusText.Text = "No active SQL connection found. Click a server or database in Object Explorer first.";
                return;
            }

            RefreshButton.IsEnabled = false;
            SkippedText.Visibility = Visibility.Collapsed;
            var progress = new Progress<string>(msg => StatusText.Text = msg);
            try
            {
                StatusText.Text = $"Connecting to {target.ServerName}…";
                var snapshot = await SizeCollector.CollectAsync(
                    target.ConnectionString, target.Database,
                    includeSystemDatabases: false, progress, ct);

                await WaitForWebViewAsync(ct);

                string json = JsonSerializer.Serialize(snapshot, ScanSnapshot.JSON_OPTIONS);
                _currentServer = snapshot.Server;
                string historyNote = TrySaveHistory(snapshot, json);

                // JSON is valid JS, so we can pass it straight as the argument.
                await WebView.CoreWebView2.ExecuteScriptAsync($"window.loadFromHost({json})");

                StatusText.Text = SummaryText(snapshot) + historyNote;
                ShowSkipped(snapshot);
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Cancelled.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error: " + ex.Message;
            }
            finally
            {
                RefreshButton.IsEnabled = true;
            }
        }

        // A history failure is reported but never stops the scan from showing.
        private static string TrySaveHistory(ScanSnapshot snapshot, string json)
        {
            try
            {
                ScanHistory.Default.Save(snapshot, json);
                return "";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return " · scan not saved to history: " + ex.Message;
            }
        }

        // SQLPROD01 · 8 databases · 6,214 tables · SQL Server up 41 days
        private static string SummaryText(ScanSnapshot snapshot)
        {
            int databases = snapshot.Databases.Count;
            string text = $"{snapshot.Server} · {databases:N0} {(databases == 1 ? "database" : "databases")}" +
                          $" · {snapshot.Tables.Count:N0} tables";
            if (snapshot.SqlServerStartUtc.HasValue)
            {
                int days = (int)Math.Floor((snapshot.ScannedAtUtc - snapshot.SqlServerStartUtc.Value).TotalDays);
                text += $" · SQL Server up {days:N0} {(days == 1 ? "day" : "days")}";
            }
            return text;
        }

        private void ShowSkipped(ScanSnapshot snapshot)
        {
            var skipped = snapshot.Databases.Where(d => d.Skipped != null).ToList();
            if (skipped.Count == 0)
            {
                SkippedText.Visibility = Visibility.Collapsed;
                return;
            }

            SkippedText.Text = skipped.Count == 1 ? "1 database skipped" : $"{skipped.Count} databases skipped";
            SkippedText.ToolTip = "Skipped (scan kept going without them)" + Environment.NewLine +
                                  string.Join(Environment.NewLine, skipped.Select(d => $"{d.Name} — {d.Skipped}"));
            SkippedText.Visibility = Visibility.Visible;
        }

        private async Task WaitForWebViewAsync(CancellationToken ct)
        {
            // The page may still be loading the first time the window opens.
            for (int i = 0; i < 100 && !_webViewReady; i++)
                await Task.Delay(50, ct);
        }

        #endregion
    }
}
