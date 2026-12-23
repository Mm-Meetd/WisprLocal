using System.Drawing;
using System.Windows.Forms;
using WpfApplication = System.Windows.Application;

namespace WisprLocal.Desktop.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon? _appIcon;
    private bool _shownMinimizeHint;

    public event EventHandler? OpenRequested;
    public event EventHandler? ToggleDictationRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService()
    {
        _appIcon = LoadEmbeddedIcon();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Speaklet", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Start / Stop Dictation", null, (_, _) => ToggleDictationRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Speaklet", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _notifyIcon = new NotifyIcon
        {
            Text = "Speaklet — Local Voice Dictation",
            Icon = _appIcon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    public void ShowMinimizeHintOnce()
    {
        if (_shownMinimizeHint)
        {
            return;
        }

        _shownMinimizeHint = true;
        _notifyIcon.ShowBalloonTip(
            2500,
            "Speaklet is still running",
            "Right-click the Speaklet tray icon to open or exit. Hold your push-to-talk key anytime to dictate.",
            ToolTipIcon.Info);
    }

    private static Icon? LoadEmbeddedIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/app-logo.ico", UriKind.Absolute);
            var streamInfo = WpfApplication.GetResourceStream(uri);
            if (streamInfo?.Stream is null)
            {
                return null;
            }

            using (streamInfo.Stream)
            {
                return new Icon(streamInfo.Stream);
            }
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _appIcon?.Dispose();
    }
}
