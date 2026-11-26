using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace JoyCon2Connect.UI;

/// <summary>Notification-area icon: the app lives here, the window is optional.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    public TrayIcon(Action open, Action quit)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Ouvrir JoyCon2 Connect", null, (_, _) => open());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => quit());
        _icon = new NotifyIcon
        {
            Icon = AppIcon.Create(32),
            Text = "JoyCon2 Connect",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) open(); };
    }

    public void ShowBalloon(string message) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            _icon.ShowBalloonTip(2500, "JoyCon2 Connect", message, ToolTipIcon.None));

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>Draws the app icon (a blue and a red Joy-Con) so no binary asset is needed.</summary>
public static class AppIcon
{
    public static Icon Create(int size)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float w = size * 0.40f, h = size * 0.86f, top = size * 0.07f, r = w * 0.45f;
            Fill(g, Color.FromArgb(0, 150, 230), size * 0.07f, top, w, h, r);
            Fill(g, Color.FromArgb(255, 90, 75), size * 0.53f, top, w, h, r);
            using var dot = new SolidBrush(Color.FromArgb(40, 40, 40));
            float d = size * 0.16f;
            g.FillEllipse(dot, size * 0.07f + w / 2 - d / 2, top + h * 0.25f, d, d);
            g.FillEllipse(dot, size * 0.53f + w / 2 - d / 2, top + h * 0.62f, d, d);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static void Fill(Graphics g, Color c, float x, float y, float w, float h, float r)
    {
        using var path = new GraphicsPath();
        path.AddArc(x, y, 2 * r, 2 * r, 180, 90);
        path.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90);
        path.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90);
        path.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
        path.CloseFigure();
        using var brush = new SolidBrush(c);
        g.FillPath(brush, path);
    }
}
