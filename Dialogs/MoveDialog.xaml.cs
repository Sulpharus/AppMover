using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AppMover.Models;
using AppMover.Services;

namespace AppMover;

public partial class MoveDialog : Window
{
    private readonly InstalledApp _app;
    private readonly string       _destPath;
    private CancellationTokenSource? _cts;
    private bool _moveInProgress;

    public bool       MoveSucceeded { get; private set; }
    public MoveResult? MoveResult   { get; private set; }

    public MoveDialog(InstalledApp app, string destPath)
    {
        _app      = app;
        _destPath = destPath;
        InitializeComponent();
        Loaded += MoveDialog_Loaded;
    }

    private void MoveDialog_Loaded(object sender, RoutedEventArgs e)
    {
        AppendLog($"Application:  {_app.DisplayName}");
        AppendLog($"Source:       {_app.InstallPath}");
        AppendLog($"Destination:  {_destPath}");
        if (_app.SizeBytes > 0)
            AppendLog($"App size:     {_app.SizeDisplay}");
        AppendLog("");
        AppendLog("Press 'Start Move' when ready.");
        AppendLog("A directory junction will be created at the original path");
        AppendLog("so existing shortcuts and registry entries keep working.");
    }

    // ── Engine start ──────────────────────────────────────────────────────
    private async void StartMove()
    {
        _moveInProgress           = true;
        BtnStartOrClose.IsEnabled = false;
        BtnCancel.IsEnabled       = true;
        _cts = new CancellationTokenSource();

        var engine = new MoveEngine();

        engine.LogLine += line => Dispatcher.InvokeAsync(() => AppendLog(line));

        engine.ProgressChanged += pct => Dispatcher.InvokeAsync(() =>
        {
            ProgressBar.Value = pct;
            TxtPercent.Text   = $"{pct:F0}%";
        });

        engine.PhaseChanged += phase => Dispatcher.InvokeAsync(() =>
        {
            TxtPhase.Text = phase;
        });

        AppendLog("");
        AppendLog("═══════════════════════════════════════");
        AppendLog("  Starting move operation…");
        AppendLog("═══════════════════════════════════════");
        AppendLog("");

        var result = await engine.MoveAsync(_app.InstallPath, _destPath, _cts.Token);

        MoveResult    = result;
        MoveSucceeded = result.Succeeded;
        _moveInProgress = false;

        OnMoveCompleted(result);
    }

    // ── Completion handling ───────────────────────────────────────────────
    private void OnMoveCompleted(MoveResult result)
    {
        if (result.Succeeded)
        {
            TxtPhase.Text             = "Complete";
            ProgressBar.Value         = 100;
            ProgressBar.Foreground    = (Brush)FindResource("Brush.Success");
            AppendLog("");
            AppendLog("✓  Move completed successfully.");
            BtnStartOrClose.Content   = "Close";
            BtnStartOrClose.IsEnabled = true;
            BtnCancel.IsEnabled       = false;
        }
        else
        {
            TxtPhase.Text             = "Failed";
            ProgressBar.Foreground    = (Brush)FindResource("Brush.Danger");
            AppendLog("");
            AppendLog($"✗  Move failed: {result.ErrorMessage}");
            AppendLog("   The application remains in its original location.");
            BtnStartOrClose.Content   = "Close";
            BtnStartOrClose.IsEnabled = true;
            BtnCancel.IsEnabled       = false;
        }
    }

    // ── Buttons ───────────────────────────────────────────────────────────
    private void BtnStartOrClose_Click(object sender, RoutedEventArgs e)
    {
        if (BtnStartOrClose.Content as string == "Close")
        {
            DialogResult = MoveSucceeded;
            Close();
            return;
        }

        // "Start Move"
        StartMove();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_moveInProgress)
        {
            var confirm = MessageBox.Show(
                "Cancel the move?\n\nAny files already copied will be deleted and the application restored to its original location.",
                "Cancel Move", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _cts?.Cancel();
            BtnCancel.IsEnabled = false;
            TxtPhase.Text       = "Cancelling…";
        }
        else
        {
            DialogResult = false;
            Close();
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_moveInProgress) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (!_moveInProgress) { DialogResult = false; Close(); }
    }

    // ── Log helper ────────────────────────────────────────────────────────
    private void AppendLog(string line)
    {
        TxtLog.Text += line + "\n";
        LogScroll.ScrollToEnd();
    }
}
