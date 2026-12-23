using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace WisprLocal.Desktop.Views;

public partial class RecordingPillWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    public RecordingPillWindow()
    {
        InitializeComponent();
        PositionBottomCenter();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, exStyle | WsExNoActivate | WsExToolWindow);
    }

    public void ShowStatus(string text, string hexColor)
    {
        Dispatcher.Invoke(() =>
        {
            StatusLabel.Text = text;
            StatusDot.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(hexColor)!;
            PositionBottomCenter();
            if (!IsVisible)
            {
                Show();
            }
        });
    }

    public async void FlashAndHide(string text, string hexColor, int delayMs = 950)
    {
        ShowStatus(text, hexColor);
        await Task.Delay(delayMs);
        Hide();
    }

    private void PositionBottomCenter()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2.0;
        Top = workArea.Bottom - Height - 36;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hwnd, int index, int newStyle);
}
