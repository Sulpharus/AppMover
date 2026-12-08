using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AppMover.Models;
using AppMover.Services;

namespace AppMover;

public partial class HistoryDialog : Window
{
    private List<MoveRecord> _records = [];

    public HistoryDialog()
    {
        InitializeComponent();
        Loaded += HistoryDialog_Loaded;
    }

    private void HistoryDialog_Loaded(object sender, RoutedEventArgs e)
    {
        _records = HistoryService.Load();
        Rebuild();
    }

    // ── Build record cards ────────────────────────────────────────────────
    private void Rebuild()
    {
        RecordList.Children.Clear();

        var active = _records.Where(r => !r.IsUndone).ToList();
        var undone = _records.Where(r => r.IsUndone).ToList();

        if (_records.Count == 0)
        {
            PanelEmpty.Visibility  = Visibility.Visible;
            RecordScroll.Visibility = Visibility.Collapsed;
            TxtFooter.Text = "No move history.";
            return;
        }

        PanelEmpty.Visibility  = Visibility.Collapsed;
        RecordScroll.Visibility = Visibility.Visible;
        TxtFooter.Text = $"{active.Count} active move(s)   {undone.Count} undone";

        // Active moves first, then undone (greyed)
        foreach (var r in _records.OrderByDescending(r => r.Timestamp))
            RecordList.Children.Add(BuildCard(r));
    }

    private Border BuildCard(MoveRecord record)
    {
        var isUndone = record.IsUndone;
        var cardBg   = isUndone
            ? (Brush)FindResource("Brush.Background.Darkest")
            : (Brush)FindResource("Brush.Background.Item");

        // App name + timestamp
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameBlock = new TextBlock
        {
            Text       = record.AppName,
            FontSize   = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = isUndone
                ? (Brush)FindResource("Brush.Text.Muted")
                : (Brush)FindResource("Brush.Text.Primary"),
        };
        Grid.SetColumn(nameBlock, 0);
        header.Children.Add(nameBlock);

        var timeBlock = new TextBlock
        {
            Text       = record.TimestampDisplay,
            FontSize   = 11,
            Foreground = (Brush)FindResource("Brush.Text.Muted"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(timeBlock, 1);
        header.Children.Add(timeBlock);

        // Path arrow row
        var pathPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        pathPanel.Children.Add(MakeInfoRow("From", record.OriginalPath));
        pathPanel.Children.Add(MakeInfoRow("To",   record.NewPath));

        // Stats row
        var stats = new TextBlock
        {
            Margin     = new Thickness(0, 6, 0, 0),
            FontSize   = 11,
            Foreground = (Brush)FindResource("Brush.Text.Muted"),
            Text       = $"{record.FilesCopied:N0} files  ·  {record.SizeDisplay}" +
                         (record.RegistryPatched  > 0 ? $"  ·  {record.RegistryPatched} registry"  : "") +
                         (record.ShortcutsUpdated > 0 ? $"  ·  {record.ShortcutsUpdated} shortcuts" : ""),
        };

        // Status badge + undo button
        var actionRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Background    = isUndone
                ? new SolidColorBrush(Color.FromArgb(0x33, 0x8F, 0x98, 0xA0))
                : new SolidColorBrush(Color.FromArgb(0x33, 0x1A, 0x9F, 0xFF)),
            CornerRadius  = new CornerRadius(3),
            Padding       = new Thickness(8, 3, 8, 3),
            Child         = new TextBlock
            {
                Text       = record.StatusDisplay,
                FontSize   = 11,
                Foreground = isUndone
                    ? (Brush)FindResource("Brush.Text.Muted")
                    : (Brush)FindResource("Brush.Accent"),
            },
        };
        Grid.SetColumn(badge, 0);
        actionRow.Children.Add(badge);

        if (!isUndone)
        {
            var undoBtn = new Button
            {
                Content = "Undo Move",
                Style   = (Style)FindResource("ButtonGhost"),
                Tag     = record,
                Padding = new Thickness(14, 4, 14, 4),
            };
            undoBtn.Click += UndoBtn_Click;
            Grid.SetColumn(undoBtn, 2);
            actionRow.Children.Add(undoBtn);
        }

        // Assemble card content
        var content = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        content.Children.Add(header);
        content.Children.Add(pathPanel);
        content.Children.Add(stats);
        content.Children.Add(actionRow);

        var card = new Border
        {
            Background      = cardBg,
            BorderBrush     = (Brush)FindResource("Brush.Border"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child           = content,
            Opacity         = isUndone ? 0.55 : 1.0,
        };

        return card;
    }

    private static StackPanel MakeInfoRow(string label, string value)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin      = new Thickness(0, 2, 0, 0),
        };
        panel.Children.Add(new TextBlock
        {
            Text       = label + ":  ",
            FontSize   = 11,
            Foreground = Application.Current.MainWindow.FindResource("Brush.Text.Muted") as Brush,
            Width      = 34,
        });
        panel.Children.Add(new TextBlock
        {
            Text         = value,
            FontSize     = 11,
            Foreground   = Application.Current.MainWindow.FindResource("Brush.Text.Secondary") as Brush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return panel;
    }

    // ── Undo ──────────────────────────────────────────────────────────────
    private void UndoBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not MoveRecord record) return;

        var confirm = MessageBox.Show(
            $"Undo the move of \"{record.AppName}\"?\n\n" +
            $"Files will be moved back from:\n  {record.NewPath}\n\nto:\n  {record.OriginalPath}\n\n" +
            "The junction at the original path will be replaced with the real folder.",
            "Confirm Undo", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        // Show progress in a simple dialog
        var dlg = new UndoDialog(record) { Owner = this };
        dlg.ShowDialog();

        // Refresh list
        _records = HistoryService.Load();
        Rebuild();
    }

    // ── Window chrome ─────────────────────────────────────────────────────
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => DragMove();

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
