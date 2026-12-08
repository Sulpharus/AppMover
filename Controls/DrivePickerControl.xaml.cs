using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AppMover.Models;

namespace AppMover.Controls;

/// <summary>
/// Displays all fixed drives as clickable cards.
/// The caller sets <see cref="CurrentDriveLetter"/> to grey-out the app's source drive.
/// Subscribe to <see cref="DriveSelected"/> to know when the user picks a destination.
/// </summary>
public partial class DrivePickerControl : UserControl
{
    public event EventHandler<DriveInfoModel?>? DriveSelected;

    private string _currentDriveLetter = string.Empty;
    private DriveInfoModel? _selected;
    private readonly List<(Border Card, DriveInfoModel Drive)> _cards = [];

    public DrivePickerControl() => InitializeComponent();

    // ── Public API ────────────────────────────────────────────────────────

    /// <summary>
    /// Drive letter of the app currently being viewed (e.g. "C:").
    /// Cards matching this letter will be greyed out and non-selectable.
    /// </summary>
    public string CurrentDriveLetter
    {
        get => _currentDriveLetter;
        set
        {
            _currentDriveLetter = value;
            Rebuild();
        }
    }

    public DriveInfoModel? SelectedDrive => _selected;

    public void ClearSelection()
    {
        _selected = null;
        foreach (var (card, _) in _cards)
            ApplyStyle(card, false, false);
        DriveSelected?.Invoke(this, null);
    }

    // ── Build ─────────────────────────────────────────────────────────────
    private void Rebuild()
    {
        _cards.Clear();
        _selected = null;
        DriveCards.Items.Clear();

        var drives = DriveInfoModel.GetAll();
        foreach (var d in drives)
            d.IsCurrent = d.Letter.Equals(_currentDriveLetter, StringComparison.OrdinalIgnoreCase);

        var selectable = drives.Where(d => !d.IsCurrent).ToList();

        TxtNoDrives.Visibility = selectable.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        foreach (var drive in drives)
        {
            var card = BuildCard(drive);
            _cards.Add((card, drive));
            DriveCards.Items.Add(new ContentControl { Content = card });
        }
    }

    private Border BuildCard(DriveInfoModel drive)
    {
        // Letter label
        var letter = new TextBlock
        {
            Text       = drive.Letter,
            FontSize   = 18,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("Brush.Text.Primary"),
        };

        // Title line
        var title = new TextBlock
        {
            Text       = drive.DisplayTitle,
            FontSize   = 11,
            Foreground = (Brush)FindResource("Brush.Text.Secondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin     = new Thickness(0, 3, 0, 6),
        };

        // Space bar
        var barBg = new Border
        {
            Height          = 3,
            CornerRadius    = new CornerRadius(2),
            Background      = (Brush)FindResource("Brush.Background.ItemHover"),
        };
        var barFill = new Border
        {
            Height          = 3,
            CornerRadius    = new CornerRadius(2),
            Background      = UsedBarColor(drive),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        // We'll set the fill width after layout via a render callback
        barBg.Loaded += (_, _) =>
        {
            barFill.Width = Math.Max(4, barBg.ActualWidth * drive.UsedFraction);
        };
        barBg.SizeChanged += (_, _) =>
        {
            barFill.Width = Math.Max(4, barBg.ActualWidth * drive.UsedFraction);
        };
        var barGrid = new Grid();
        barGrid.Children.Add(barBg);
        barGrid.Children.Add(barFill);

        // "Current" badge
        var badge = new TextBlock
        {
            Text       = "Current location",
            FontSize   = 10,
            Foreground = (Brush)FindResource("Brush.Text.Muted"),
            Margin     = new Thickness(0, 4, 0, 0),
            Visibility = drive.IsCurrent ? Visibility.Visible : Visibility.Collapsed,
        };

        var stack = new StackPanel();
        stack.Children.Add(letter);
        stack.Children.Add(title);
        stack.Children.Add(barGrid);
        stack.Children.Add(badge);

        var border = new Border
        {
            Child         = stack,
            Background    = (Brush)FindResource("Brush.Background.Item"),
            BorderBrush   = (Brush)FindResource("Brush.Border"),
            BorderThickness = new Thickness(1),
            CornerRadius  = new CornerRadius(4),
            Padding       = new Thickness(14, 10, 14, 10),
            Margin        = new Thickness(0, 0, 8, 8),
            MinWidth      = 160,
            Cursor        = drive.IsCurrent ? Cursors.Arrow : Cursors.Hand,
        };

        if (drive.IsCurrent)
        {
            border.Opacity = 0.45;
        }
        else
        {
            border.MouseEnter += (_, _) =>
            {
                if (_selected != drive)
                    border.Background = (Brush)FindResource("Brush.Background.ItemHover");
            };
            border.MouseLeave += (_, _) =>
            {
                if (_selected != drive)
                    border.Background = (Brush)FindResource("Brush.Background.Item");
            };
            border.MouseLeftButtonUp += (_, _) => SelectDrive(drive, border);
        }

        return border;
    }

    private void SelectDrive(DriveInfoModel drive, Border clickedCard)
    {
        // Deselect previous
        foreach (var (card, _) in _cards)
        {
            card.Background   = (Brush)FindResource("Brush.Background.Item");
            card.BorderBrush  = (Brush)FindResource("Brush.Border");
        }

        _selected              = drive;
        clickedCard.Background  = new SolidColorBrush(Color.FromArgb(0x1A, 0x1A, 0x9F, 0xFF));
        clickedCard.BorderBrush = (Brush)FindResource("Brush.Accent");

        DriveSelected?.Invoke(this, drive);
    }

    private static void ApplyStyle(Border card, bool selected, bool current)
    {
        // Minimal — full style applied during Rebuild
        _ = selected; _ = current;
    }

    private static Brush UsedBarColor(DriveInfoModel drive)
    {
        if (drive.UsedFraction >= 0.9)
            return new SolidColorBrush(Color.FromRgb(0xE7, 0x4C, 0x3C)); // red
        if (drive.UsedFraction >= 0.75)
            return new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23)); // orange
        return new SolidColorBrush(Color.FromRgb(0x1A, 0x9F, 0xFF));      // blue
    }
}
