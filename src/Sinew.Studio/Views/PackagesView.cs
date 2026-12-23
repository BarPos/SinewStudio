using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// The Packages pane: the dependencies of the project with the version sinew.lock pins and the newest one their range
/// allows (<c>sinew packages</c>), the registry (<c>sinew search</c>), and add, remove, upgrade and install. A plugin
/// runs its own program, so before one is installed the pane asks whether to allow it.
/// </summary>
internal sealed class PackagesView : DockPanel
{
    private readonly TextBox _query = new()
    {
        PlaceholderText = "Search the registry, or owner/repo",
        MinWidth = 120,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private readonly ListBox _dependencies = new() { Margin = new Thickness(2, 0), SelectionMode = SelectionMode.Single };
    private readonly ListBox _found = new() { Margin = new Thickness(2, 0), SelectionMode = SelectionMode.Single };
    private readonly TextBlock _foundTitle = new() { Classes = { "hint" }, Margin = new Thickness(8, 6, 8, 2), FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _summary = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextWrapping = TextWrapping.Wrap, MaxHeight = 120 };
    private readonly Button _add;
    private readonly Button _upgradeAll;
    private readonly Button _install;
    private readonly StackPanel _empty;
    private readonly Grid _body;
    private string? _folder;
    private bool _busy;

    public PackagesView()
    {
        var search = Ui.Small("Search", "List the packages in the registry whose name or description holds the text");
        search.Click += async (_, _) => await SearchAsync(_query.Text);
        _add = Ui.Small("Add", "Add the package named in the box: a registry name or owner/repo, with an optional @range such as @^1.2");
        _add.Click += async (_, _) => await AddAsync(_query.Text ?? "");
        _query.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (ProjectPackages.IsGitHub(_query.Text ?? ""))
                {
                    await AddAsync(_query.Text ?? "");
                }
                else
                {
                    await SearchAsync(_query.Text);
                }
            }
        };
        var refresh = Ui.Flat("↻", "List the packages again and look up new versions");
        refresh.Click += async (_, _) => await RefreshAsync();
        _upgradeAll = Ui.Flat("Upgrade all", "Move every package to the newest version its range allows (sinew upgrade)");
        _upgradeAll.Click += async (_, _) => await UpgradeAsync([]);
        _install = Ui.Flat("Install", "Install exactly what sinew.lock lists, as on a fresh clone (sinew install)");
        _install.Click += async (_, _) => await InstallAsync();

        _query.Margin = new Thickness(6, 6, 6, 2);
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(6, 2, 4, 4), Children = { search, _add, refresh, _upgradeAll, _install } };
        var top = new StackPanel { Children = { _query, toolbar } };
        SetDock(top, Avalonia.Controls.Dock.Top);
        Children.Add(top);
        SetDock(_summary, Avalonia.Controls.Dock.Bottom);
        Children.Add(_summary);

        _dependencies.ContextRequested += (_, e) =>
        {
            if (SelectedDependency is { } package)
            {
                _dependencies.ContextMenu = DependencyMenu(package);
            }
            else
            {
                e.Handled = true;
            }
        };
        _dependencies.KeyDown += async (_, e) =>
        {
            if (e.Key is Key.Delete or Key.Back && SelectedDependency is { } package)
            {
                e.Handled = true;
                await RemoveAsync(package.Name);
            }
        };
        _found.DoubleTapped += async (_, e) =>
        {
            if (SelectedFound is { } package)
            {
                e.Handled = true;
                await AddAsync(package.Name);
            }
        };
        _found.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && SelectedFound is { } package)
            {
                e.Handled = true;
                await AddAsync(package.Name);
            }
        };
        _found.ContextRequested += (_, e) =>
        {
            if (SelectedFound is { } package)
            {
                _found.ContextMenu = Ui.Menu(
                    Ui.Item($"Add {package.Name}", () => _ = AddAsync(package.Name)),
                    Ui.Item("Copy the name", () => Copy(package.Name)));
            }
            else
            {
                e.Handled = true;
            }
        };

        var dependenciesTitle = new TextBlock { Text = "In this project", Classes = { "hint" }, Margin = new Thickness(8, 4, 8, 2), FontWeight = FontWeight.SemiBold };
        _body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,*") };
        Grid.SetRow(dependenciesTitle, 0);
        Grid.SetRow(_dependencies, 1);
        Grid.SetRow(_foundTitle, 2);
        Grid.SetRow(_found, 3);
        _body.Children.Add(dependenciesTitle);
        _body.Children.Add(_dependencies);
        _body.Children.Add(_foundTitle);
        _body.Children.Add(_found);
        _empty = Ui.EmptyState("No project", "Open a project folder (one with a sinew.toml) to see and add its packages.");
        Children.Add(new Panel { Children = { _empty, _body } });
        Show(null);
    }

    /// <summary>Asks whether a plugin may be installed; the window sets it. Without it, plugins are refused.</summary>
    public Func<PluginQuestion, Task<bool>>? AllowPlugin { get; set; }

    /// <summary>Puts a line of code into the file in front; the window sets it.</summary>
    public Action<string>? InsertCode { get; set; }

    /// <summary>Raised after a package was added, removed, upgraded or installed.</summary>
    public event Action? Changed;

    /// <summary>Raised when the list of dependencies was read.</summary>
    public event Action<IReadOnlyList<PackageEntry>>? Listed;

    /// <summary>The dependencies listed.</summary>
    public IReadOnlyList<PackageEntry> Packages { get; private set; } = [];

    /// <summary>The registry packages the last search found.</summary>
    public IReadOnlyList<RegistryPackage> Found { get; private set; } = [];

    /// <summary>The line under the lists: counts, or what the last command printed.</summary>
    public string Summary => _summary.Text ?? "";

    /// <summary>Whether a sinew command is running.</summary>
    public bool Busy => _busy;

    /// <summary>The dependency selected, or null.</summary>
    public PackageEntry? SelectedDependency => (_dependencies.SelectedItem as ListBoxItem)?.Tag as PackageEntry;

    /// <summary>The registry package selected, or null.</summary>
    public RegistryPackage? SelectedFound => (_found.SelectedItem as ListBoxItem)?.Tag as RegistryPackage;

    /// <summary>Shows the packages of the project in <paramref name="folder"/> (null for none).</summary>
    public void Show(string? folder)
    {
        if (folder == _folder && folder is not null)
        {
            return;
        }

        _folder = folder is not null && File.Exists(Path.Combine(folder, "sinew.toml")) ? folder : null;
        Packages = [];
        Found = [];
        Listed?.Invoke([]);
        _summary.Text = "";
        Fill();
        _ = RefreshAsync();
    }

    /// <summary>Lists the dependencies again, first from the lock file, then with the newest versions looked up.</summary>
    public async Task RefreshAsync()
    {
        string? folder = _folder;
        if (folder is null)
        {
            Packages = [];
            Fill();
            return;
        }

        try
        {
            var offline = await ProjectPackages.ListAsync(folder, offline: true);
            if (folder != _folder)
            {
                return;
            }

            Packages = offline;
            Listed?.Invoke(offline);
            Fill();
            _summary.Text = offline.Count == 0 ? "No packages yet. Search the registry above, or type owner/repo and press Add." : $"{Count(offline.Count, "package")}, looking up new versions…";
            if (offline.Count == 0)
            {
                return;
            }

            var online = await ProjectPackages.ListAsync(folder);
            if (folder != _folder)
            {
                return;
            }

            Packages = online;
            Fill();
            int upgrades = online.Count(p => p.CanUpgrade);
            int problems = online.Count(p => p.Problem is not null);
            _summary.Text = Count(online.Count, "package")
                + (upgrades > 0 ? $", {upgrades} can be upgraded" : ", all up to date")
                + (problems > 0 ? $", {problems} could not be looked up" : "");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            if (folder == _folder)
            {
                _summary.Text = ex.Message;
            }
        }
    }

    /// <summary>Lists the registry's packages that match <paramref name="text"/> (all of them for none).</summary>
    public async Task SearchAsync(string? text)
    {
        string? folder = _folder;
        if (folder is null)
        {
            return;
        }

        _foundTitle.Text = "Searching the registry…";
        _foundTitle.IsVisible = true;
        try
        {
            Found = await ProjectPackages.SearchAsync(folder, text);
            FillFound(text);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Found = [];
            FillFound(text);
            _foundTitle.Text = ex.Message;
        }
    }

    /// <summary>Adds a package: a registry name or owner/repo, with an optional @range. Asks first for a plugin.</summary>
    public Task<bool> AddAsync(string package)
    {
        package = package.Trim();
        if (package.Length == 0)
        {
            _summary.Text = "Type a package name, or owner/repo for a package from GitHub.";
            return Task.FromResult(false);
        }

        return ChangeAsync($"Adding {package}…", (folder, yes) => ProjectPackages.AddAsync(folder, package, yes));
    }

    /// <summary>Removes the dependency <paramref name="name"/>.</summary>
    public Task<bool> RemoveAsync(string name)
        => ChangeAsync($"Removing {name}…", (folder, _) => ProjectPackages.RemoveAsync(folder, name));

    /// <summary>Upgrades <paramref name="names"/>, or every dependency when empty. Asks first for a new plugin version.</summary>
    public Task<bool> UpgradeAsync(IReadOnlyList<string> names)
        => ChangeAsync(names.Count == 0 ? "Upgrading every package…" : $"Upgrading {string.Join(", ", names)}…", (folder, yes) => ProjectPackages.UpgradeAsync(folder, names, yes));

    /// <summary>Installs what sinew.lock lists.</summary>
    public Task<bool> InstallAsync()
        => ChangeAsync("Installing…", (folder, yes) => ProjectPackages.InstallAsync(folder, yes));

    private async Task<bool> ChangeAsync(string doing, Func<string, bool, Task<PackageOutcome>> run)
    {
        string? folder = _folder;
        if (folder is null || _busy)
        {
            return false;
        }

        SetBusy(true);
        _summary.Text = doing;
        try
        {
            var outcome = await run(folder, false);
            if (!outcome.Success && outcome.Plugin is { } plugin)
            {
                bool allowed = AllowPlugin is { } ask && await ask(plugin);
                if (!allowed)
                {
                    _summary.Text = $"{plugin.Name} {plugin.Version} was not installed: it is a plugin and was not allowed.";
                    await AfterChangeAsync();
                    return false;
                }

                outcome = await run(folder, true);
            }

            await AfterChangeAsync();
            _summary.Text = outcome.Output.Length > 0 ? outcome.Output : outcome.Success ? "Done." : "sinew could not do it.";
            if (outcome.Success)
            {
                Changed?.Invoke();
            }

            return outcome.Success;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
            _summary.Text = ex.Message;
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task AfterChangeAsync()
    {
        string summary = _summary.Text ?? "";
        await RefreshAsync();
        _summary.Text = summary;
        if (Found.Count > 0)
        {
            FillFound(null);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _add.IsEnabled = !busy;
        _upgradeAll.IsEnabled = !busy;
        _install.IsEnabled = !busy;
    }

    private ContextMenu DependencyMenu(PackageEntry package) => Ui.Menu(
        Ui.Item($"Upgrade {package.Name}", () => _ = UpgradeAsync([package.Name]), enabled: package.Source != "path"),
        Ui.Item($"Remove {package.Name}", () => _ = RemoveAsync(package.Name), new KeyGesture(Key.Delete)),
        null,
        Ui.Item($"Insert use {package.Module}", () => InsertCode?.Invoke($"use {package.Module}"), enabled: InsertCode is not null),
        Ui.Item("Copy the name", () => Copy(package.Name)));

    private void Fill()
    {
        _empty.IsVisible = _folder is null;
        _body.IsVisible = _folder is not null;
        string? selected = SelectedDependency?.Name;
        _dependencies.Items.Clear();
        foreach (var package in Packages)
        {
            var item = new ListBoxItem { Tag = package, Content = Row(package.Name, Versions(package), package.Problem ?? package.Description, package.Problem is not null, package.CanUpgrade ? "upgrade" : package.IsPlugin ? "plugin" : null) };
            ToolTip.SetTip(item, Tip(package));
            _dependencies.Items.Add(item);
            if (package.Name == selected)
            {
                _dependencies.SelectedItem = item;
            }
        }

        _foundTitle.IsVisible = Found.Count > 0 || _foundTitle.Text is { Length: > 0 };
    }

    private void FillFound(string? text)
    {
        _found.Items.Clear();
        var have = Packages.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var package in Found)
        {
            string badge = have.Contains(package.Name) ? "added" : package.IsPlugin ? "plugin" : "";
            var item = new ListBoxItem { Tag = package, Content = Row(package.Name, package.Latest ?? "", package.Description, false, badge.Length > 0 ? badge : null) };
            ToolTip.SetTip(item, $"{package.Name} {package.Latest}\n{package.Description}" + (package.Licence is { Length: > 0 } licence ? $"\nlicence: {licence}" : "") + "\nDouble-click to add it.");
            _found.Items.Add(item);
        }

        _foundTitle.Text = Found.Count == 0
            ? string.IsNullOrWhiteSpace(text) ? "The registry has no packages" : $"No package in the registry matches \"{text!.Trim()}\""
            : $"Registry: {Count(Found.Count, "package")}";
        _foundTitle.IsVisible = true;
    }

    private static Control Row(string name, string versions, string detail, bool problem, string? badge)
    {
        var first = new DockPanel();
        if (badge is not null)
        {
            var tag = new Border
            {
                Padding = new Thickness(5, 0),
                Margin = new Thickness(6, 0, 0, 0),
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = badge, FontSize = 11 },
            };
            tag.Bind(Border.BorderBrushProperty, tag.GetResourceObservable("StudioAccentBrush"));
            SetDock(tag, Avalonia.Controls.Dock.Right);
            first.Children.Add(tag);
        }

        first.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var panel = new StackPanel { Spacing = 1, Children = { first } };
        if (versions.Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = versions, Classes = { "hint" }, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        if (detail.Length > 0)
        {
            var second = new TextBlock { Text = detail, Classes = { "hint" }, TextTrimming = TextTrimming.CharacterEllipsis };
            if (problem)
            {
                second.Bind(TextBlock.ForegroundProperty, second.GetResourceObservable("StudioErrorBrush"));
            }

            panel.Children.Add(second);
        }

        return panel;
    }

    /// <summary>What a row shows beside a dependency's name: the pinned version, and the newer one an upgrade moves to.</summary>
    internal static string Versions(PackageEntry package)
    {
        if (package.Locked is null)
        {
            return package.Source == "path" ? "folder" : "not installed";
        }

        return package.CanUpgrade && package.Newest is { } newest ? $"{package.Locked} → {newest}" : package.Locked;
    }

    private static string Tip(PackageEntry package)
    {
        var lines = new List<string> { $"{package.Name} ({package.Kind}, use {package.Module})" };
        lines.Add(package.Source switch
        {
            "path" => $"from the folder {package.Path}",
            "github" => "from GitHub releases",
            _ => "from the registry",
        });
        if (package.Range is { } range)
        {
            lines.Add($"range {range}");
        }

        if (package.Locked is { } locked)
        {
            lines.Add($"pinned {locked} in sinew.lock");
        }

        if (package.Newest is { } newest)
        {
            lines.Add($"newest the range allows: {newest}");
        }

        if (package.Latest is { } latest && latest != package.Newest)
        {
            lines.Add($"newest published: {latest} (change the range in sinew.toml to move to it)");
        }

        if (package.IsPlugin)
        {
            lines.Add(package.Approved ? "plugin, allowed to run" : "plugin, not allowed yet");
        }

        if (package.Description.Length > 0)
        {
            lines.Add(package.Description);
        }

        if (package.Problem is { } problem)
        {
            lines.Add(problem);
        }

        return string.Join("\n", lines);
    }

    private void Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
    }

    private static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
}
