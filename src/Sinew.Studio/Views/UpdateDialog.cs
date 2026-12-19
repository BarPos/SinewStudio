using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Updates;

namespace Sinew.Studio.Views;

/// <summary>
/// The popup for a new version: Update (download, check and install it, then start Studio again), Ignore (skip
/// this version) or Disable automatic checks. Closing it asks again at the next check. A Studio from a zip or built
/// from source has no installer to run, so Update opens the release page instead.
/// </summary>
internal sealed class UpdateDialog : Window
{
    private readonly StudioRelease _release;
    private readonly Installation _installation;
    private readonly Updater _updater;
    private readonly Button _update;
    private readonly Button _ignore;
    private readonly Button _disable;
    private readonly ProgressBar _progress;
    private readonly TextBlock _status;
    private readonly CancellationTokenSource _cancel = new();

    public UpdateDialog(StudioRelease release, Version current, Installation installation, Updater updater)
    {
        _release = release;
        _installation = installation;
        _updater = updater;
        StartInstaller = installation.StartInstaller;
        Title = "Update - Sinew Studio";
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 420;
        MaxWidth = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        bool canInstall = installation.AssetIn(release) is not null;
        _update = new Button { Content = canInstall ? "Update" : "Download", IsDefault = true, Classes = { "primary" }, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(_update, canInstall ? "Download the new version, check it, install it and start Studio again" : "Open the release page to download the new version");
        _ignore = new Button { Content = "Ignore" };
        ToolTip.SetTip(_ignore, $"Skip {release.Number}; Studio offers only a newer version");
        _disable = new Button { Content = "Disable automatic checks" };
        ToolTip.SetTip(_disable, "Stop looking for new versions when Studio starts; Settings, Updates turns it back on");
        var notes = Ui.Flat("What's new", "Open the release page with its notes");
        notes.Click += async (_, _) => await OpenPageAsync();
        _progress = new ProgressBar { Minimum = 0, Maximum = 1, IsVisible = false, Height = 6 };
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "muted" }, IsVisible = false };

        _update.Click += async (_, _) => await UpdateAsync();
        _ignore.Click += (_, _) => Choose(UpdateChoice.Ignore);
        _disable.Click += (_, _) => Choose(UpdateChoice.Disable);
        Closed += (_, _) => _cancel.Cancel();

        string kind = release.PreRelease ? "pre-release" : "version";
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"Sinew Studio {release.Number} is out", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = $"A new {kind} is ready. You have {(current.Major == 0 ? "a build from source" : current.ToString())}."
                        + (canInstall ? "" : " This Studio was not installed with the MSI or the disk image, so download the new version from its page."),
                    TextWrapping = TextWrapping.Wrap,
                },
                notes,
                _progress,
                _status,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Margin = new Thickness(0, 6, 0, 0),
                    Children = { _disable, _ignore, _update },
                },
            },
        };
    }

    /// <summary>What the person chose; null while the popup is open or when it was closed.</summary>
    public UpdateChoice? Choice { get; private set; }

    /// <summary>Raised once the installer helper started: Studio should close now, and the helper starts the new one.</summary>
    public event Action? InstallStarted;

    /// <summary>Starts the installer for a downloaded file; tests replace it so nothing is installed.</summary>
    internal Action<string> StartInstaller { get; set; }

    /// <summary>Where the downloaded, checked file was saved.</summary>
    internal string? Downloaded { get; private set; }

    /// <summary>What the popup says while it works, or the error that stopped it.</summary>
    internal string Status => _status.Text ?? "";

    private void Choose(UpdateChoice choice)
    {
        var settings = UpdateSettings.Load();
        (choice switch
        {
            UpdateChoice.Ignore => settings with { Ignored = _release.Number },
            UpdateChoice.Disable => settings with { Automatic = false },
            _ => settings,
        }).Save();
        Choice = choice;
        Close();
    }

    /// <summary>Downloads, checks and installs the new version, as the Update button does.</summary>
    internal async Task UpdateAsync()
    {
        if (_installation.AssetIn(_release) is not { } asset)
        {
            await OpenPageAsync();
            Choice = UpdateChoice.Update;
            Close();
            return;
        }

        _update.IsEnabled = _ignore.IsEnabled = _disable.IsEnabled = false;
        _progress.IsVisible = _status.IsVisible = true;
        _status.Text = $"Downloading {asset.Name}…";
        try
        {
            var progress = new Progress<double>(value => _progress.Value = value);
            Downloaded = await _updater.DownloadAsync(_release, asset, progress, _cancel.Token);
            _status.Text = "Checked. Studio closes now, installs the new version and opens again.";
            Choice = UpdateChoice.Update;
            StartInstaller(Downloaded);
            InstallStarted?.Invoke();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _status.Text = $"The update stopped: {ex.Message}";
            _progress.IsVisible = false;
            _update.Content = "Try again";
            _update.IsEnabled = _ignore.IsEnabled = _disable.IsEnabled = true;
        }
    }

    private async Task OpenPageAsync()
    {
        if (GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(_release.Page);
        }
    }
}

/// <summary>The buttons of the update popup.</summary>
internal enum UpdateChoice
{
    Update,
    Ignore,
    Disable,
}
