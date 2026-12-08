using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using AppMover.Helpers;
using AppMover.Models;
using AppMover.Services;

namespace AppMover;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<InstalledApp> _apps = [];
    private ICollectionView? _appsView;
    private InstalledApp?    _selectedApp;
    private DriveInfoModel?  _selectedDrive;

    public MainWindow()
    {
        InitializeComponent();
        Loaded       += MainWindow_Loaded;
        StateChanged += MainWindow_StateChanged;
    }

    // ── Startup ──────────────────────────────────────────────────────────
    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _appsView = CollectionViewSource.GetDefaultView(_apps);
        _appsView.Filter = FilterApp;
        AppListBox.ItemsSource = _appsView;

        SetStatus("Scanning installed applications…");
        TxtAppCount.Text = "Scanning…";

        var worker = new BackgroundWorker();
        worker.DoWork += (_, args) => args.Result = AppDiscoveryService.Discover();
        worker.RunWorkerCompleted += Discovery_Completed;
        worker.RunWorkerAsync();
    }

    private void Discovery_Completed(object? sender, RunWorkerCompletedEventArgs e)
    {
        if (e.Error is not null)
        {
            SetStatus($"Error scanning apps: {e.Error.Message}");
            TxtAppCount.Text = "Error";
            return;
        }

        var discovered = (List<InstalledApp>)e.Result!;
        foreach (var app in discovered) _apps.Add(app);

        var count = _apps.Count;
        TxtAppCount.Text = $"{count} app{(count == 1 ? "" : "s")} found";
        SetStatus($"Found {count} installed application{(count == 1 ? "" : "s")}.");

        Task.Run(() => LoadIconsBatched(discovered));

        var needSize = discovered.Where(a => a.SizeBytes == 0).ToList();
        if (needSize.Count > 0) Task.Run(() => BackfillSizes(needSize));
    }

    private void LoadIconsBatched(List<InstalledApp> apps)
    {
        const int batchSize = 10;
        for (int i = 0; i < apps.Count; i += batchSize)
        {
            var batch = apps.Skip(i).Take(batchSize).ToList();
            Dispatcher.Invoke(() =>
            {
                foreach (var app in batch)
                    if (app.IconSource is null)
                        app.IconSource = AppDiscoveryService.LoadIcon(app);
                _appsView?.Refresh();
            });
            Thread.Sleep(10);
        }
    }

    private void BackfillSizes(List<InstalledApp> apps)
    {
        foreach (var app in apps)
        {
            app.SizeBytes = AppDiscoveryService.CalculateFolderSize(app.InstallPath);
            Dispatcher.InvokeAsync(() =>
            {
                _appsView?.Refresh();
                if (_selectedApp == app)
                    DetailSize.Text = app.SizeDisplay;
            });
        }
    }

    // ── Search & Sort ────────────────────────────────────────────────────
    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        => _appsView?.Refresh();

    private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_appsView is null) return;
        _appsView.SortDescriptions.Clear();
        var prop = CmbSort.SelectedIndex switch
        {
            1 => nameof(InstalledApp.DriveLetter),
            2 => nameof(InstalledApp.SizeBytes),
            _ => nameof(InstalledApp.DisplayName),
        };
        var dir = CmbSort.SelectedIndex == 2
            ? ListSortDirection.Descending
            : ListSortDirection.Ascending;
        _appsView.SortDescriptions.Add(new SortDescription(prop, dir));
    }

    private bool FilterApp(object obj)
    {
        if (obj is not InstalledApp app) return false;
        var q = TxtSearch.Text.Trim();
        return q.Length == 0
            || app.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || app.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    // ── App selection ─────────────────────────────────────────────────────
    private void AppListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedApp   = AppListBox.SelectedItem as InstalledApp;
        _selectedDrive = null;
        ShowDetail(_selectedApp);
    }

    private void ShowDetail(InstalledApp? app)
    {
        if (app is null)
        {
            PanelNoSelection.Visibility = Visibility.Visible;
            PanelDetail.Visibility      = Visibility.Collapsed;
            BtnKill.Visibility          = Visibility.Collapsed;
            return;
        }

        PanelNoSelection.Visibility = Visibility.Collapsed;
        PanelDetail.Visibility      = Visibility.Visible;
        BtnKill.Visibility          = Visibility.Visible;

        DetailIcon.Source    = app.IconSource;
        DetailName.Text      = app.DisplayName;
        DetailPublisher.Text = string.IsNullOrWhiteSpace(app.Publisher) ? "Unknown publisher" : app.Publisher;
        DetailPath.Text      = app.InstallPath;
        DetailSize.Text      = app.SizeBytes > 0 ? app.SizeDisplay : "Calculating…";
        DetailVersion.Text   = string.IsNullOrWhiteSpace(app.Version) ? "—" : app.Version;

        // Tell the drive picker which drive the app is currently on
        var driveLetter = Path.GetPathRoot(app.InstallPath)?.TrimEnd('\\') ?? string.Empty;
        DrivePicker.CurrentDriveLetter = driveLetter;

        // Reset action row
        PanelSubPath.Visibility  = Visibility.Collapsed;
        BtnMove.IsEnabled        = false;
        TxtMoveHint.Text         = "Select a destination drive above";
        TxtMoveHint.Visibility   = Visibility.Visible;

        SetStatus($"Selected: {app.DisplayName}");
    }

    // ── Drive picker ──────────────────────────────────────────────────────
    private void DrivePicker_DriveSelected(object? sender, DriveInfoModel? drive)
    {
        _selectedDrive = drive;

        if (drive is null || _selectedApp is null)
        {
            PanelSubPath.Visibility = Visibility.Collapsed;
            BtnMove.IsEnabled       = false;
            TxtMoveHint.Text        = "Select a destination drive above";
            TxtMoveHint.Visibility  = Visibility.Visible;
            return;
        }

        // Build default destination path (root of drive + last segment of install path)
        var appFolderName  = Path.GetFileName(_selectedApp.InstallPath.TrimEnd('\\', '/'));
        var destPath       = Path.Combine(drive.Root, appFolderName);
        TxtDestPath.Text   = destPath;

        // Show destination path panel
        PanelSubPath.Visibility = Visibility.Visible;

        // Check free space
        UpdateSpaceWarning(drive);
    }

    private void UpdateSpaceWarning(DriveInfoModel drive)
    {
        if (_selectedApp is null) return;

        var appSize = _selectedApp.SizeBytes;

        if (appSize > 0 && drive.FreeBytes < appSize)
        {
            TxtSpaceWarning.Text       = $"Warning: not enough free space. Need {_selectedApp.SizeDisplay}, have {drive.FreeDisplay}.";
            TxtSpaceWarning.Visibility = Visibility.Visible;
            BtnMove.IsEnabled          = false;
            TxtMoveHint.Text           = "Insufficient disk space";
            TxtMoveHint.Visibility     = Visibility.Visible;
        }
        else
        {
            TxtSpaceWarning.Visibility = Visibility.Collapsed;
            BtnMove.IsEnabled          = true;
            TxtMoveHint.Visibility     = Visibility.Collapsed;
        }
    }

    // ── Destination path edits ────────────────────────────────────────────
    private void TxtDestPath_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_selectedDrive is null || _selectedApp is null) return;
        UpdateSpaceWarning(_selectedDrive);
    }

    // ── Browse button ─────────────────────────────────────────────────────
    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedDrive is null || _selectedApp is null) return;

        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description         = $"Choose destination folder on {_selectedDrive.Letter}",
            SelectedPath        = TxtDestPath.Text,
            ShowNewFolderButton = true,
            UseDescriptionForTitle = true,
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            var chosen = dialog.SelectedPath;

            // Ensure the chosen folder is on the selected drive
            if (!chosen.StartsWith(_selectedDrive.Root, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    $"Please choose a folder on drive {_selectedDrive.Letter}.",
                    "Wrong drive", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // If the user picked a folder that IS the app's folder name, use it directly.
            // Otherwise append the app folder name so the dest doesn't collide with the parent.
            var appFolder = Path.GetFileName(_selectedApp.InstallPath.TrimEnd('\\', '/'));
            var chosenName = Path.GetFileName(chosen.TrimEnd('\\', '/'));
            TxtDestPath.Text = chosenName.Equals(appFolder, StringComparison.OrdinalIgnoreCase)
                ? chosen
                : Path.Combine(chosen, appFolder);

            UpdateSpaceWarning(_selectedDrive);
        }
    }

    // ── Kill processes button ─────────────────────────────────────────────
    private void BtnKill_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedApp is null) return;

        var folder  = _selectedApp.InstallPath.TrimEnd('\\', '/');
        var killed  = new List<string>();

        // 1. Stop Windows services running from this folder
        var stoppedSvcs = ServiceHelper.StopServicesInFolder(folder);
        foreach (var s in stoppedSvcs) killed.Add($"{s} (service)");

        // 2. Kill processes whose executable is inside this folder
        foreach (var proc in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                var exe = proc.MainModule?.FileName ?? string.Empty;
                if (exe.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                {
                    var name = proc.ProcessName;
                    proc.Kill(entireProcessTree: true);
                    killed.Add(name);
                }
            }
            catch { /* process may be protected or already gone */ }
            finally { try { proc.Dispose(); } catch { } }
        }

        if (killed.Count == 0)
        {
            SetStatus($"No running processes or services found in: {folder}");
            MessageBox.Show(
                "No running processes or services were found for this application.",
                "Nothing to close", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            var msg = $"Closed {killed.Count} item(s): {string.Join(", ", killed)}";
            SetStatus(msg);
            MessageBox.Show(msg + "\n\nYou can now move the application.",
                "Closed", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ── Move button ───────────────────────────────────────────────────────
    private void BtnMove_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedApp is null || _selectedDrive is null) return;

        if (!Licensing.LicenseManager.Instance.CanMove())
        {
            var licWin = new Licensing.LicenseWindow { Owner = this };
            var licResult = licWin.ShowDialog();
            if (licResult != true || (!licWin.Activated && !licWin.ContinueTrial))
                return;
        }

        var destPath = TxtDestPath.Text.Trim();
        if (string.IsNullOrWhiteSpace(destPath)) return;

        // Confirm before moving
        var confirm = MessageBox.Show(
            $"Move \"{_selectedApp.DisplayName}\" to:\n{destPath}\n\nA junction will be left at the original location so existing shortcuts continue to work. Continue?",
            "Confirm Move", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var dlg = new MoveDialog(_selectedApp, destPath)
        {
            Owner = this
        };
        dlg.ShowDialog();

        // Refresh the app's info after a successful move
        if (dlg.MoveSucceeded && dlg.MoveResult is not null)
        {
            var result = dlg.MoveResult;

            // Persist to history
            HistoryService.Append(new MoveRecord
            {
                AppName          = _selectedApp.DisplayName,
                OriginalPath     = _selectedApp.InstallPath,
                NewPath          = destPath,
                FilesCopied      = result.FilesCopied,
                BytesCopied      = result.BytesCopied,
                RegistryPatched  = result.RegistryChanges.Count,
                ShortcutsUpdated = result.ShortcutChanges.Count,
            });

            _selectedApp.InstallPath = destPath;
            _selectedApp.SizeBytes   = result.BytesCopied;
            ShowDetail(_selectedApp);
            _appsView?.Refresh();
            SetStatus($"Moved {_selectedApp.DisplayName}  →  {destPath}");

            Licensing.LicenseManager.Instance.RecordMove();
        }
    }

    // ── Title bar ─────────────────────────────────────────────────────────
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize();
        else DragMove();
    }

    private void TitleBar_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var pos  = PointToScreen(e.GetPosition(this));
        NativeMethods.ShowSystemMenu(hwnd, (int)pos.X, (int)pos.Y);
    }

    private void BtnHistory_Click(object sender, RoutedEventArgs e)
    {
        new HistoryDialog { Owner = this }.ShowDialog();
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)   => WindowState = WindowState.Minimized;
    private void BtnMaxRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void BtnClose_Click(object sender, RoutedEventArgs e)      => Close();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        BtnMaxRestore.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        BtnMaxRestore.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    internal void SetStatus(string message) => TxtStatus.Text = message;
}
