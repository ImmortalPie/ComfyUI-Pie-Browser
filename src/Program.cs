using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("ComfyUI Pie Browser")]
[assembly: AssemblyDescription("Ultra-lightweight, zero-VRAM standalone WebView2 browser for ComfyUI")]
[assembly: AssemblyProduct("ComfyUI-Pie-Browser")]
[assembly: AssemblyCompany("ImmortalPie")]
[assembly: AssemblyCopyright("Copyright (c) 2026 ImmortalPie")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace ComfyUIPieBrowser
{
    [DataContract]
    public class WindowStateConfig
    {
        [DataMember(Name = "left")]
        public int Left { get; set; }

        [DataMember(Name = "top")]
        public int Top { get; set; }

        [DataMember(Name = "width")]
        public int Width { get; set; }

        [DataMember(Name = "height")]
        public int Height { get; set; }

        [DataMember(Name = "maximized")]
        public bool Maximized { get; set; }

        public WindowStateConfig()
        {
            SetDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        private void SetDefaults()
        {
            Left = -1;
            Top = -1;
            Width = 1400;
            Height = 900;
            Maximized = false;
        }
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "profileDir")]
        public string ProfileDir { get; set; }

        [DataMember(Name = "pollIntervalMs")]
        public int PollIntervalMs { get; set; }

        [DataMember(Name = "disableGpu")]
        public bool DisableGpu { get; set; }

        [DataMember(Name = "enableDevTools")]
        public bool EnableDevTools { get; set; }

        [DataMember(Name = "diskCacheLimitMb")]
        public int DiskCacheLimitMb { get; set; }

        [DataMember(Name = "window")]
        public WindowStateConfig Window { get; set; }

        public AppConfig()
        {
            SetDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        private void SetDefaults()
        {
            Url = "http://127.0.0.1:8188";
            ProfileDir = "";
            PollIntervalMs = 1500;
            DisableGpu = true;
            EnableDevTools = false;
            DiskCacheLimitMb = 50;
            Window = new WindowStateConfig();
        }

        public static string NormalizeUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return "http://127.0.0.1:8188";
            string trimmed = url.Trim();
            if (trimmed.IndexOf("://", StringComparison.Ordinal) < 0)
                trimmed = "http://" + trimmed;
            return trimmed;
        }

        public static AppConfig Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    using (var ms = new MemoryStream(bytes))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(AppConfig));
                        var cfg = serializer.ReadObject(ms) as AppConfig;
                        if (cfg != null)
                        {
                            cfg.Url = NormalizeUrl(cfg.Url);
                            if (cfg.PollIntervalMs < 500)
                                cfg.PollIntervalMs = 1500;
                            if (cfg.DiskCacheLimitMb < 10)
                                cfg.DiskCacheLimitMb = 50;
                            if (cfg.Window == null)
                                cfg.Window = new WindowStateConfig();
                            return cfg;
                        }
                    }
                }
            }
            catch
            {
                // Fall back to defaults if config is corrupted
            }

            var defaults = new AppConfig();
            defaults.Save(path);
            return defaults;
        }

        public void Save(string path)
        {
            try
            {
                string json = FormatJson();
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch
            {
                // Ignore non-fatal config save errors (e.g., read-only directory)
            }
        }

        private string FormatJson()
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"url\": \"" + EdgeImporter.EscapeJsonString(Url) + "\",");
            sb.AppendLine("  \"profileDir\": \"" + EdgeImporter.EscapeJsonString(ProfileDir) + "\",");
            sb.AppendLine("  \"pollIntervalMs\": " + PollIntervalMs + ",");
            sb.AppendLine("  \"disableGpu\": " + (DisableGpu ? "true" : "false") + ",");
            sb.AppendLine("  \"enableDevTools\": " + (EnableDevTools ? "true" : "false") + ",");
            sb.AppendLine("  \"diskCacheLimitMb\": " + DiskCacheLimitMb + ",");
            sb.AppendLine("  \"window\": {");
            sb.AppendLine("    \"left\": " + Window.Left + ",");
            sb.AppendLine("    \"top\": " + Window.Top + ",");
            sb.AppendLine("    \"width\": " + Window.Width + ",");
            sb.AppendLine("    \"height\": " + Window.Height + ",");
            sb.AppendLine("    \"maximized\": " + (Window.Maximized ? "true" : "false"));
            sb.AppendLine("  }");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }

    public class MainForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly string _appDir;
        private readonly string _configPath;
        private readonly AppConfig _config;
        private readonly string _targetUrl;

        private WebView2 _webView;
        private Panel _waitPanel;
        private Label _titleLabel;
        private Label _statusLabel;
        private Label _hintLabel;
        private Button _retryButton;

        private bool _webViewReady = false;
        private bool _isConnected = false;
        private bool _isClosing = false;
        private bool _appliedPendingImport = false;
        private int _dotStep = 0;
        private string _statusBaseText;
        private CancellationTokenSource _pollCts;
        private System.Windows.Forms.Timer _animTimer;

        public MainForm(string overrideUrl)
        {
            _appDir = AppDomain.CurrentDomain.BaseDirectory;
            _configPath = Path.Combine(_appDir, "config.json");
            _config = AppConfig.Load(_configPath);
            _targetUrl = string.IsNullOrWhiteSpace(overrideUrl)
                ? AppConfig.NormalizeUrl(_config.Url)
                : AppConfig.NormalizeUrl(overrideUrl);
            _statusBaseText = "Waiting for ComfyUI at " + _targetUrl;

            Text = "ComfyUI";
            BackColor = Color.FromArgb(18, 18, 20);
            ForeColor = Color.FromArgb(230, 230, 235);
            MinimumSize = new Size(640, 480);
            KeyPreview = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            ApplySavedWindowBounds();
            BuildUi();

            Load += MainForm_Load;
            FormClosing += MainForm_FormClosing;
            KeyDown += MainForm_KeyDown;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnableDarkTitleBar(Handle);
        }

        private static void EnableDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }
            }
            catch { }
        }

        private void ApplySavedWindowBounds()
        {
            int w = Math.Max(640, _config.Window.Width);
            int h = Math.Max(480, _config.Window.Height);

            if (_config.Window.Left >= -10000 && _config.Window.Top >= -10000 &&
                (_config.Window.Left != -1 || _config.Window.Top != -1))
            {
                var savedRect = new Rectangle(_config.Window.Left, _config.Window.Top, w, h);
                bool onAnyScreen = false;
                foreach (var screen in Screen.AllScreens)
                {
                    if (screen.WorkingArea.IntersectsWith(savedRect))
                    {
                        onAnyScreen = true;
                        break;
                    }
                }

                if (onAnyScreen)
                {
                    Size = new Size(w, h);
                    StartPosition = FormStartPosition.Manual;
                    Location = new Point(_config.Window.Left, _config.Window.Top);
                }
                else
                {
                    ClampAndCenter(w, h);
                }
            }
            else
            {
                ClampAndCenter(w, h);
            }

            if (_config.Window.Maximized)
            {
                WindowState = FormWindowState.Maximized;
            }
        }

        private void ClampAndCenter(int w, int h)
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int clampedW = Math.Max(640, Math.Min(w, area.Width));
            int clampedH = Math.Max(480, Math.Min(h, area.Height));
            Size = new Size(clampedW, clampedH);
            StartPosition = FormStartPosition.CenterScreen;
        }

        private void BuildUi()
        {
            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(18, 18, 20),
                Visible = false
            };

            _waitPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 18, 20)
            };

            var centerBox = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 4,
                BackColor = Color.Transparent
            };

            _titleLabel = new Label
            {
                Text = "ComfyUI Pie Browser",
                Font = new Font("Segoe UI", 16f, FontStyle.Regular),
                ForeColor = Color.FromArgb(240, 240, 245),
                AutoSize = true,
                Anchor = AnchorStyles.None,
                Margin = new Padding(0, 0, 0, 10)
            };

            _statusLabel = new Label
            {
                Text = _statusBaseText,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(165, 170, 180),
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                TextAlign = ContentAlignment.MiddleCenter,
                Anchor = AnchorStyles.None,
                Margin = new Padding(0, 0, 0, 6)
            };

            _hintLabel = new Label
            {
                Text = "Start ComfyUI and the canvas will load automatically.",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(115, 120, 130),
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                TextAlign = ContentAlignment.MiddleCenter,
                Anchor = AnchorStyles.None,
                Margin = new Padding(0, 0, 0, 18)
            };

            _retryButton = new Button
            {
                Text = "Retry Now",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(38, 40, 46),
                ForeColor = Color.FromArgb(225, 225, 230),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
                Size = new Size(110, 32),
                Anchor = AnchorStyles.None,
                Cursor = Cursors.Hand
            };
            _retryButton.FlatAppearance.BorderColor = Color.FromArgb(65, 68, 76);
            _retryButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(52, 55, 64);
            _retryButton.Click += (s, ev) => TriggerImmediateProbe();

            centerBox.Controls.Add(_titleLabel, 0, 0);
            centerBox.Controls.Add(_statusLabel, 0, 1);
            centerBox.Controls.Add(_hintLabel, 0, 2);
            centerBox.Controls.Add(_retryButton, 0, 3);

            _waitPanel.Controls.Add(centerBox);
            Action centerWaitingBox = () =>
            {
                centerBox.Location = new Point(
                    Math.Max(0, (_waitPanel.ClientSize.Width - centerBox.Width) / 2),
                    Math.Max(0, (_waitPanel.ClientSize.Height - centerBox.Height) / 2));
            };
            _waitPanel.Resize += (s, ev) => centerWaitingBox();
            centerBox.SizeChanged += (s, ev) => centerWaitingBox();
            Shown += (s, ev) => centerWaitingBox();

            Controls.Add(_webView);
            Controls.Add(_waitPanel);
            _waitPanel.BringToFront();

            _animTimer = new System.Windows.Forms.Timer { Interval = 500 };
            _animTimer.Tick += (s, ev) =>
            {
                if (_isConnected) return;
                _dotStep = (_dotStep + 1) % 4;
                string dots = new string('.', _dotStep);
                _statusLabel.Text = _statusBaseText + dots;
            };
            _animTimer.Start();
        }

        public static string ResolveProfileDirectory(AppConfig config, string appDir)
        {
            if (config != null && !string.IsNullOrWhiteSpace(config.ProfileDir))
            {
                string configured = config.ProfileDir.Trim();
                if (!Path.IsPathRooted(configured))
                {
                    configured = Path.GetFullPath(Path.Combine(appDir, configured));
                }
                return configured;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "ComfyUI-Pie-Browser", "profile");
        }

        private string ResolveProfileDirectory()
        {
            return ResolveProfileDirectory(_config, _appDir);
        }

        private string BuildBrowserArguments()
        {
            var sb = new StringBuilder();

            if (_config.DisableGpu)
            {
                // Strict software-only rendering: zero GPU compositor, zero WebGL, ~0 MB VRAM
                sb.Append("--disable-gpu ");
                sb.Append("--disable-gpu-compositing ");
                sb.Append("--disable-gpu-rasterization ");
                sb.Append("--disable-accelerated-2d-canvas ");
                sb.Append("--disable-accelerated-video-decode ");
                sb.Append("--disable-accelerated-video-encode ");
                sb.Append("--disable-webgl ");
                sb.Append("--disable-webgl2 ");
                sb.Append("--disable-3d-apis ");
            }

            // Strip browser bloat, background services, telemetry, and limit cache
            long cacheBytes = (long)_config.DiskCacheLimitMb * 1024L * 1024L;
            sb.Append("--disk-cache-size=").Append(cacheBytes).Append(' ');
            sb.Append("--disable-extensions ");
            sb.Append("--disable-sync ");
            sb.Append("--disable-background-networking ");
            sb.Append("--disable-component-update ");
            sb.Append("--disable-default-apps ");
            sb.Append("--disable-domain-reliability ");
            sb.Append("--disable-breakpad ");
            sb.Append("--disable-speech-api ");
            sb.Append("--disable-notifications ");
            sb.Append("--no-first-run ");
            sb.Append("--no-default-browser-check ");
            sb.Append("--renderer-process-limit=2 ");
            sb.Append("--disable-features=msEdgeSidebarV2,Translate,MediaRouter,OptimizationHints,InterestFeedContentSuggestions,AutofillServerCommunication");

            return sb.ToString();
        }

        private async void MainForm_Load(object sender, EventArgs e)
        {
            try
            {
                string profileDir = ResolveProfileDirectory();
                Directory.CreateDirectory(profileDir);

                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments = BuildBrowserArguments(),
                    AllowSingleSignOnUsingOSPrimaryAccount = false
                };

                var env = await CoreWebView2Environment.CreateAsync(null, profileDir, options);
                await _webView.EnsureCoreWebView2Async(env);

                ConfigureWebView(_webView.CoreWebView2);
                _webViewReady = true;

                StartServerPolling();
            }
            catch (Exception ex)
            {
                _animTimer.Stop();
                _statusLabel.Text = "Failed to initialize WebView2 runtime.";
                _hintLabel.Text = ex.Message;
                _retryButton.Visible = false;
            }
        }

        private void ConfigureWebView(CoreWebView2 core)
        {
            var s = core.Settings;
            s.IsStatusBarEnabled = false;
            s.IsBuiltInErrorPageEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.AreDevToolsEnabled = _config.EnableDevTools;
            s.AreDefaultContextMenusEnabled = true;
            s.AreBrowserAcceleratorKeysEnabled = true;
            s.IsWebMessageEnabled = false;

            core.NavigationCompleted += Core_NavigationCompleted;
            core.DocumentTitleChanged += Core_DocumentTitleChanged;
            core.NewWindowRequested += Core_NewWindowRequested;
            core.ProcessFailed += Core_ProcessFailed;
        }

        private void Core_DocumentTitleChanged(object sender, object e)
        {
            if (_webViewReady && _isConnected && _webView.CoreWebView2 != null)
            {
                string title = _webView.CoreWebView2.DocumentTitle;
                Text = string.IsNullOrWhiteSpace(title) ? "ComfyUI" : title;
            }
        }

        private async void Core_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_isClosing) return;

            if (e.IsSuccess)
            {
                if (!_appliedPendingImport && _webView.CoreWebView2 != null)
                {
                    string importPath = Path.Combine(_appDir, "import_settings.json");
                    if (File.Exists(importPath))
                    {
                        _appliedPendingImport = true;
                        bool imported = await ApplyPendingImportAsync(importPath);
                        if (imported && !_isClosing && _webViewReady && _webView.CoreWebView2 != null)
                        {
                            _statusBaseText = "Applying imported ComfyUI settings";
                            _dotStep = 0;
                            _statusLabel.Text = "Applying imported ComfyUI settings...";
                            _webView.CoreWebView2.Reload();
                            return;
                        }
                    }
                }

                _isConnected = true;
                _animTimer.Stop();
                _webView.Visible = true;
                _waitPanel.Visible = false;
                if (_webView.CoreWebView2 != null && !string.IsNullOrWhiteSpace(_webView.CoreWebView2.DocumentTitle))
                {
                    Text = _webView.CoreWebView2.DocumentTitle;
                }
                _webView.Focus();
            }
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                ShowWaitingOverlay("Connection lost. Waiting for ComfyUI at " + _targetUrl);
                StartServerPolling();
            }
        }

        private async Task<bool> ApplyPendingImportAsync(string importPath)
        {
            try
            {
                string rawJson = File.ReadAllText(importPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    try { File.Delete(importPath); } catch { }
                    return false;
                }

                string escapedJson = EdgeImporter.EscapeJsonString(rawJson);
                string script =
                    "(function(){" +
                    "try{" +
                    "var data=JSON.parse(\"" + escapedJson + "\");" +
                    "if(!data||typeof data!=='object')return -1;" +
                    "var keys=Object.keys(data);var n=0;" +
                    "for(var i=0;i<keys.length;i++){" +
                    "var k=keys[i];var v=data[k];" +
                    "if(v!==undefined&&v!==null){localStorage.setItem(k,typeof v==='string'?v:JSON.stringify(v));n++;}" +
                    "}" +
                    "return n;" +
                    "}catch(err){return -1;}" +
                    "})();";

                string jsResult = await _webView.CoreWebView2.ExecuteScriptAsync(script);
                int count;
                if (int.TryParse(jsResult, out count) && count >= 0)
                {
                    try { File.Delete(importPath); } catch { }
                    return count > 0;
                }
            }
            catch
            {
                // Non-fatal: continue loading ComfyUI normally
            }
            return false;
        }

        private void Core_NewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            try
            {
                Uri requested;
                Uri target;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out requested) &&
                    Uri.TryCreate(_targetUrl, UriKind.Absolute, out target))
                {
                    bool sameOrigin =
                        string.Equals(requested.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(requested.Host, target.Host, StringComparison.OrdinalIgnoreCase) &&
                        requested.Port == target.Port;

                    if (!sameOrigin && (requested.Scheme == "http" || requested.Scheme == "https"))
                    {
                        // Open external links (e.g. GitHub/docs from ComfyUI Manager) in the system browser
                        e.Handled = true;
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = e.Uri,
                            UseShellExecute = true
                        });
                    }
                }
            }
            catch
            {
                e.Handled = true;
            }
        }

        private void Core_ProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            if (_isClosing) return;

            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                _webViewReady = false;
                ShowWaitingOverlay("WebView2 process exited. Please reopen ComfyUI Pie Browser.");
                _animTimer.Stop();
                _retryButton.Visible = false;
                return;
            }

            ShowWaitingOverlay("Renderer stopped. Reconnecting to " + _targetUrl);
            StartServerPolling();
        }

        private void ShowWaitingOverlay(string status)
        {
            _isConnected = false;
            _statusBaseText = status;
            _dotStep = 0;
            _statusLabel.Text = status;
            _webView.Visible = false;
            _waitPanel.Visible = true;
            _waitPanel.BringToFront();
            _animTimer.Start();
            Text = "ComfyUI";
        }

        private void TriggerImmediateProbe()
        {
            if (!_webViewReady || _isConnected) return;
            StartServerPolling();
        }

        private void StartServerPolling()
        {
            StopServerPolling();
            _pollCts = new CancellationTokenSource();
            var token = _pollCts.Token;

            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && !_isClosing)
                {
                    bool up = await IsComfyUiReachableAsync(_targetUrl, token);
                    if (up && !token.IsCancellationRequested && !_isClosing)
                    {
                        try
                        {
                            BeginInvoke((Action)(() =>
                            {
                                if (_isClosing || !_webViewReady) return;
                                _statusBaseText = "Connecting to ComfyUI";
                                _dotStep = 0;
                                _statusLabel.Text = "Connecting to ComfyUI...";
                                _webView.CoreWebView2.Navigate(_targetUrl);
                            }));
                        }
                        catch { }
                        return;
                    }

                    try
                    {
                        await Task.Delay(_config.PollIntervalMs, token);
                    }
                    catch (TaskCanceledException)
                    {
                        return;
                    }
                }
            }, token);
        }

        private void StopServerPolling()
        {
            if (_pollCts != null)
            {
                try { _pollCts.Cancel(); } catch { }
                try { _pollCts.Dispose(); } catch { }
                _pollCts = null;
            }
        }

        private static async Task<bool> IsComfyUiReachableAsync(string url, CancellationToken token)
        {
            HttpWebRequest req = null;
            try
            {
                req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 1200;
                req.ReadWriteTimeout = 1200;
                req.AllowAutoRedirect = true;
                req.KeepAlive = false;

                using (token.Register(() => { try { req.Abort(); } catch { } }))
                {
                    var respTask = req.GetResponseAsync();
                    var completed = await Task.WhenAny(respTask, Task.Delay(1200, token));
                    if (completed != respTask)
                    {
                        try { req.Abort(); } catch { }
                        var ignored = respTask.ContinueWith(
                            t => { var _ = t.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted);
                        return false;
                    }

                    using (var resp = (HttpWebResponse)await respTask)
                    {
                        int code = (int)resp.StatusCode;
                        return code >= 200 && code < 500;
                    }
                }
            }
            catch (WebException wex)
            {
                // Any HTTP response (even 401/403/404) means a server is listening
                if (wex.Response != null)
                {
                    try { wex.Response.Close(); } catch { }
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private void MainForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (!_webViewReady || _webView.CoreWebView2 == null) return;

            if (e.KeyCode == Keys.F5)
            {
                e.Handled = true;
                if (_isConnected)
                    _webView.CoreWebView2.Reload();
                else
                    TriggerImmediateProbe();
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.R)
            {
                e.Handled = true;
                if (_isConnected)
                    _webView.CoreWebView2.Navigate(_targetUrl);
                else
                    TriggerImmediateProbe();
            }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            _isClosing = true;
            StopServerPolling();
            if (_animTimer != null)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
            }

            Rectangle bounds = (WindowState == FormWindowState.Normal) ? Bounds : RestoreBounds;
            _config.Window.Left = bounds.Left;
            _config.Window.Top = bounds.Top;
            _config.Window.Width = bounds.Width;
            _config.Window.Height = bounds.Height;
            _config.Window.Maximized = (WindowState == FormWindowState.Maximized);
            _config.Save(_configPath);
        }
    }

    internal static class Program
    {
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void EnableHighDpi()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    SetProcessDPIAware();
                }
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            EnableHighDpi();
            ServicePointManager.DefaultConnectionLimit = 8;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool importEdge = false;
            string overrideUrl = null;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--import-edge", StringComparison.OrdinalIgnoreCase))
                    {
                        importEdge = true;
                    }
                    else if (!args[i].StartsWith("--", StringComparison.Ordinal) && overrideUrl == null)
                    {
                        overrideUrl = args[i];
                    }
                }
            }

            if (importEdge)
            {
                string appDir = AppDomain.CurrentDomain.BaseDirectory;
                string configPath = Path.Combine(appDir, "config.json");
                AppConfig cfg = AppConfig.Load(configPath);
                string targetUrl = string.IsNullOrWhiteSpace(overrideUrl)
                    ? AppConfig.NormalizeUrl(cfg.Url)
                    : AppConfig.NormalizeUrl(overrideUrl);
                string profileDir = MainForm.ResolveProfileDirectory(cfg, appDir);
                string importJsonPath = Path.Combine(appDir, "import_settings.json");

                EdgeImportResult res = EdgeImporter.ImportFromEdge(targetUrl, profileDir, importJsonPath);
                if (res.Success)
                {
                    DialogResult choice = MessageBox.Show(
                        res.Message + "\r\n\r\nLaunch ComfyUI Pie Browser now?",
                        "ComfyUI Pie Browser - Edge Import",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);

                    if (choice != DialogResult.Yes)
                    {
                        return;
                    }
                }
                else
                {
                    MessageBox.Show(
                        res.Message,
                        "ComfyUI Pie Browser - Edge Import",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }
            }

            Application.Run(new MainForm(overrideUrl));
        }
    }
}
