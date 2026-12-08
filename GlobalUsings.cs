global using AppMover.Helpers;
global using AppMover.Models;
global using AppMover.Services;

// ── Resolve WPF vs WinForms/Drawing name collisions ───────────────────────
// (UseWindowsForms=true brings System.Windows.Forms.* into scope)
global using Application        = System.Windows.Application;
global using Brush              = System.Windows.Media.Brush;
global using SolidColorBrush    = System.Windows.Media.SolidColorBrush;
global using Color              = System.Windows.Media.Color;
global using Cursors            = System.Windows.Input.Cursors;
global using UserControl        = System.Windows.Controls.UserControl;
global using MessageBox         = System.Windows.MessageBox;
global using MessageBoxButton   = System.Windows.MessageBoxButton;
global using MessageBoxImage    = System.Windows.MessageBoxImage;
global using MessageBoxResult   = System.Windows.MessageBoxResult;
global using HorizontalAlignment = System.Windows.HorizontalAlignment;
global using Button             = System.Windows.Controls.Button;
global using Orientation        = System.Windows.Controls.Orientation;
