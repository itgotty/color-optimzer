using System.Windows;
using ColorOptimizer.Services;

namespace ColorOptimizer.Views;

public partial class WelcomeWindow : Window
{
    public WelcomeWindow(GpuInfo gpu)
    {
        InitializeComponent();
        GpuText.Text = $"{gpu.Name} ({gpu.VendorName})";
    }

    private void AckCheck_Changed(object sender, RoutedEventArgs e)
    {
        GetStartedButton.IsEnabled = AckCheck.IsChecked == true;
    }

    private void GetStarted_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
