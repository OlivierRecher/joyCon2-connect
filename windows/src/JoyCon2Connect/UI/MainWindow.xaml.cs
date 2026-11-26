using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace JoyCon2Connect.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        using var icon = AppIcon.Create(64);
        Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }

    /// <summary>Closing hides to the notification area; the controllers stay connected.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }
}
