using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace Sinew.Studio.Views;

/// <summary>
/// The reports pane: Sinew's HTML output in the system web view (WebView2 on Windows, WKWebView on
/// macOS). On Linux the pane uses WPE WebKit when it is installed; WebKitGTK cannot be embedded, so
/// without WPE reports open in a separate window. When the system has no web view, the pane says so
/// and the plots pane still shows charts.
/// </summary>
internal sealed class ReportsView : Border
{
    private readonly TextBlock _hint;
    private readonly Button _openWindow;
    private readonly StackPanel _hintPanel;
    private NativeWebView? _webView;
    private NativeWebDialog? _dialog;
    private bool _useDialog;
    private bool _started;
    private string? _pending;
    private Uri? _pendingFile;
    private string? _last;

    public ReportsView()
    {
        _hint = new TextBlock { Text = "Reports, rendered notebooks and charts as web pages appear here.", Classes = { "empty-text" } };
        _openWindow = new Button
        {
            Content = "Open the report window",
            IsVisible = false,
            Classes = { "small" },
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _openWindow.Click += (_, _) =>
        {
            if (_last is not null)
            {
                ShowInDialog(_last);
            }
        };
        _hintPanel = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Margin = new Avalonia.Thickness(16),
            Children = { new TextBlock { Text = "No reports yet", Classes = { "empty-title" } }, _hint, _openWindow },
        };
        Child = _hintPanel;
    }

    /// <summary>Whether the platform created a web view adapter, in the pane or in the report window.</summary>
    public bool WebViewCreated { get; private set; }

    /// <summary>What the web view reported about itself, or why there is none.</summary>
    public string WebViewStatus { get; private set; } = "not started";

    /// <summary>Whether reports open in a separate window instead of the pane (Linux without WPE).</summary>
    public bool UsesWindow => _useDialog;

    /// <summary>Picks where reports show and creates the web view. Studio does this when the pane is first needed.</summary>
    public void EnsureWebView()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        IReadOnlyList<WebViewAdapterType>? preference = null;
        if (OperatingSystem.IsLinux())
        {
            var wpe = SafeInfo(WebViewAdapterType.WpeWebKit);
            if (wpe is { IsSupported: true, IsInstalled: true } && (wpe.SupportedScenarios & (WebViewEmbeddingScenario.NativeControlHost | WebViewEmbeddingScenario.OffscreenRenderer)) != 0)
            {
                preference = [WebViewAdapterType.WpeWebKit];
            }
            else if (SafeInfo(WebViewAdapterType.WebKitGtk) is { IsSupported: true, IsInstalled: true })
            {
                _useDialog = true;
                WebViewStatus = "report window (WebKitGTK; install WPE WebKit to show reports in the pane)";
                _hint.Text = "Reports open in their own window. Install WPE WebKit (libwpewebkit) to show them here instead.";
                return;
            }
            else
            {
                Unavailable("neither WPE WebKit nor WebKitGTK is installed");
                return;
            }
        }

        try
        {
            _webView = new NativeWebView { AdapterPreference = preference };
            _webView.EnvironmentRequested += (_, e) => UseOwnDataFolder(e);
            _webView.AdapterCreated += (_, _) =>
            {
                WebViewCreated = true;
                WebViewStatus = _webView.AdapterInfo?.ToString() ?? "created";
                if (_pending is not null)
                {
                    _webView.NavigateToString(_pending, null!);
                    _pending = null;
                }
                else if (_pendingFile is not null)
                {
                    _webView.Navigate(_pendingFile);
                }

                _pendingFile = null;
            };
            WebViewStatus = "waiting for the platform";
            Child = null;
            Child = new Panel { Children = { _hintPanel, _webView } };
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or DllNotFoundException)
        {
            _webView = null;
            Unavailable(ex.Message);
        }
    }

    public void Show(string html)
    {
        EnsureWebView();
        _last = html;
        if (_useDialog)
        {
            ShowInDialog(html);
            return;
        }

        if (_webView is null)
        {
            return;
        }

        _hintPanel.IsVisible = false;
        if (WebViewCreated)
        {
            _webView.NavigateToString(html, null!);
        }
        else
        {
            _pending = html;
        }
    }

    /// <summary>Shows an HTML file. The web view reads a large one itself: WebView2 takes no more than 2 MB as text.</summary>
    public void ShowFile(string path)
    {
        if (new FileInfo(path).Length < 1_000_000 || !OperatingSystem.IsWindows())
        {
            Show(File.ReadAllText(path));
            return;
        }

        EnsureWebView();
        if (_webView is null)
        {
            return;
        }

        _hintPanel.IsVisible = false;
        if (WebViewCreated)
        {
            _webView.Navigate(new Uri(path));
        }
        else
        {
            _pending = null;
            _pendingFile = new Uri(path);
        }
    }

    private void ShowInDialog(string html)
    {
        _openWindow.IsVisible = true;
        if (_dialog is null)
        {
            var dialog = new NativeWebDialog { Title = "Sinew report", AdapterPreference = [WebViewAdapterType.WebKitGtk] };
            dialog.AdapterCreated += (_, _) =>
            {
                WebViewCreated = true;
                WebViewStatus = "report window: " + (dialog.TryGetWebViewPlatformHandle()?.HandleDescriptor ?? "WebKitGTK");
            };
            dialog.Closing += (_, _) =>
            {
                _dialog = null;
                dialog.Dispose();
            };
            _dialog = dialog;
            dialog.NavigateToString(html);
            if (TopLevel.GetTopLevel(this) is { } owner)
            {
                dialog.Show(owner);
            }
            else
            {
                dialog.Show();
            }
        }
        else
        {
            _dialog.NavigateToString(html);
            _dialog.Focus();
        }
    }

    private void Unavailable(string reason)
    {
        WebViewStatus = $"unavailable: {reason}";
        _hint.Text = "This system has no web view, so reports cannot be shown yet. Charts still appear in Plots.";
    }

    private static DetailedWebViewAdapterInfo? SafeInfo(WebViewAdapterType type)
    {
        try
        {
            return WebViewAdapterInfo.GetAdapterInfo(type);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// WebView2 keeps its profile next to the program unless told otherwise, which fails for a person without write
    /// access to Program Files and leaves a folder behind after uninstalling. Studio keeps it in its own app data.
    /// </summary>
    internal static void UseOwnDataFolder(WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs webView2)
        {
            webView2.UserDataFolder = WebViewDataFolder;
        }
    }

    internal static string WebViewDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SinewStudio", "WebView2");
}
