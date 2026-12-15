using Avalonia.Controls;
using Avalonia.Media;

namespace Sinew.Studio.Views;

/// <summary>
/// The reports pane: Sinew's HTML output in the system web view (WebView2 on Windows, WKWebView on
/// macOS, WPE WebKit or WebKitGTK on Linux). When the system has no web view, it says so and the
/// plots pane still shows charts.
/// </summary>
internal sealed class ReportsView : Border
{
    private readonly TextBlock _hint;
    private NativeWebView? _webView;
    private string? _pending;

    public ReportsView()
    {
        _hint = new TextBlock
        {
            Text = "Reports and charts as HTML appear here.",
            Margin = new Avalonia.Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        };
        Child = _hint;
    }

    /// <summary>Whether the platform created a web view adapter.</summary>
    public bool WebViewCreated { get; private set; }

    /// <summary>What the web view reported about itself, or why there is none.</summary>
    public string WebViewStatus { get; private set; } = "not started";

    /// <summary>Creates the web view, unless it exists already. Studio does this when the pane is first needed.</summary>
    public void EnsureWebView()
    {
        if (_webView is not null)
        {
            return;
        }

        try
        {
            _webView = new NativeWebView();
            _webView.AdapterCreated += (_, _) =>
            {
                WebViewCreated = true;
                WebViewStatus = _webView.AdapterInfo?.ToString() ?? "created";
                if (_pending is not null)
                {
                    _webView.NavigateToString(_pending, null!);
                    _pending = null;
                }
            };
            WebViewStatus = "waiting for the platform";
            Child = null;
            Child = new Panel { Children = { _hint, _webView } };
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or DllNotFoundException)
        {
            _webView = null;
            WebViewStatus = $"unavailable: {ex.Message}";
            _hint.Text = "This system has no web view, so reports cannot be shown here yet. Charts still appear in Plots.";
        }
    }

    public void Show(string html)
    {
        EnsureWebView();
        if (_webView is null)
        {
            return;
        }

        _hint.IsVisible = false;
        if (WebViewCreated)
        {
            _webView.NavigateToString(html, null!);
        }
        else
        {
            _pending = html;
        }
    }
}
