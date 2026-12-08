using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AppMover.Models;
using AppMover.Services;

namespace AppMover;

public partial class UndoDialog : Window
{
    private readonly MoveRecord _record;

    public UndoDialog(MoveRecord record)
    {
        _record = record;
        InitializeComponent();
        Loaded += UndoDialog_Loaded;
    }

    private async void UndoDialog_Loaded(object sender, RoutedEventArgs e)
    {
        TxtTitle.Text = $"Undoing — {_record.AppName}";

        var engine = new UndoEngine();
        engine.LogLine         += line  => Dispatcher.InvokeAsync(() => AppendLog(line));
        engine.ProgressChanged += pct   => Dispatcher.InvokeAsync(() => ProgressBar.Value = pct);
        engine.PhaseChanged    += phase => Dispatcher.InvokeAsync(() => TxtPhase.Text = phase);

        var success = await engine.UndoAsync(_record, CancellationToken.None);

        if (success)
            ProgressBar.Foreground = (Brush)FindResource("Brush.Success");
        else
            ProgressBar.Foreground = (Brush)FindResource("Brush.Danger");

        BtnClose.IsEnabled = true;
    }

    private void AppendLog(string line)
    {
        TxtLog.Text += line + "\n";
        LogScroll.ScrollToEnd();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => DragMove();

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
