using System.Windows;

namespace AppMover.Licensing;

public partial class LicenseWindow : Window
{
    public bool Activated { get; private set; }
    public bool ContinueTrial { get; private set; }

    public LicenseWindow()
    {
        InitializeComponent();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var mgr = LicenseManager.Instance;
        var status = mgr.GetStatus();

        switch (status)
        {
            case LicenseStatus.Trial:
                TxtStatus.Text = $"You have {mgr.State.TrialMovesRemaining} free move(s) remaining.\nEnter a license key to unlock unlimited moves.";
                BtnContinueTrial.Visibility = Visibility.Visible;
                BtnContinueTrial.Content = $"Continue Trial ({mgr.State.TrialMovesRemaining} left)";
                break;

            case LicenseStatus.TrialExpired:
                TxtStatus.Text = "Your free trial has ended.\nPlease enter a license key to continue using AppMover.";
                BtnContinueTrial.Visibility = Visibility.Collapsed;
                break;

            case LicenseStatus.Expired:
                TxtStatus.Text = "Your license could not be validated and the offline grace period has expired.\nPlease connect to the internet or enter a new license key.";
                BtnContinueTrial.Visibility = Visibility.Collapsed;
                break;

            default:
                TxtStatus.Text = "Enter your license key to activate AppMover.";
                BtnContinueTrial.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private async void BtnActivate_Click(object sender, RoutedEventArgs e)
    {
        var key = TxtLicenseKey.Text.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            ShowError("Please enter a license key.");
            return;
        }

        BtnActivate.IsEnabled = false;
        BtnActivate.Content = "Activating...";
        TxtError.Visibility = Visibility.Collapsed;

        var (success, error) = await LicenseManager.Instance.ActivateAsync(key);

        if (success)
        {
            Activated = true;
            DialogResult = true;
            Close();
        }
        else
        {
            ShowError(error ?? "Activation failed.");
            BtnActivate.IsEnabled = true;
            BtnActivate.Content = "Activate";
        }
    }

    private void BtnContinueTrial_Click(object sender, RoutedEventArgs e)
    {
        ContinueTrial = true;
        DialogResult = true;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }
}
