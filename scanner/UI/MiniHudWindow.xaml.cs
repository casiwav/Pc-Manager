using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

public partial class MiniHudWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    private bool _sampling;
    private bool _refreshPending;
    private bool _liveSamplingActive;
    private bool _subscribedLiveSample;

    /// <summary>True once the window is closing, so hiding it then is not read as the user's choice.</summary>
    internal bool IsClosingWindow { get; private set; }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        IsClosingWindow = true;
        base.OnClosing(e);
    }

    public MiniHudWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionTopRight();
        SizeChanged += (_, _) => PositionTopRight();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                if (!_liveSamplingActive)
                {
                    SystemHealthMonitor.StartLiveSampling();
                    _liveSamplingActive = true;
                }
                if (!_subscribedLiveSample)
                {
                    SystemHealthMonitor.LiveSampleUpdated += OnLiveSampleUpdated;
                    _subscribedLiveSample = true;
                }
                PositionTopRight();
                _ = RefreshAsync();
            }
            else
            {
                StopLive();
            }
        };
        Closed += (_, _) => StopLive();
    }

    private void StopLive()
    {
        if (_subscribedLiveSample)
        {
            SystemHealthMonitor.LiveSampleUpdated -= OnLiveSampleUpdated;
            _subscribedLiveSample = false;
        }
        if (_liveSamplingActive)
        {
            SystemHealthMonitor.StopLiveSampling();
            _liveSamplingActive = false;
        }
    }

    private void OnLiveSampleUpdated()
    {
        if (!IsVisible) return;
        Dispatcher.InvokeAsync(() => _ = RefreshAsync());
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero) return;
        var exStyle = GetWindowLong(hwnd, GwlExStyle);
        _ = SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
    }

    private void PositionTopRight()
    {
        var work = SystemParameters.WorkArea;
        var w = ActualWidth > 0 ? ActualWidth : 260;
        Left = work.Right - w - 16;
        Top = work.Top + 16;
    }

    private async Task RefreshAsync()
    {
        if (!IsVisible) return;
        if (_sampling)
        {
            _refreshPending = true;
            return;
        }
        _sampling = true;
        try
        {
            var snap = await SystemHealthMonitor.CaptureAsync(forceSmartRefresh: false);

            var gpuLoadPart = snap.GpuUsagePercent.HasValue ? SystemHealthMonitor.FormatPercentInt(snap.GpuUsagePercent.Value) : null;
            var gpuTempPart = snap.GpuTempC.HasValue ? SystemHealthMonitor.FormatTempInt(snap.GpuTempC.Value) : null;
            var gpuFanPart = snap.GpuFanPercent.HasValue ? $"F{snap.GpuFanPercent.Value}%" : null;
            var gpuParts = new[] { gpuLoadPart, gpuTempPart, gpuFanPart }.Where(p => p is not null).ToArray();
            HudGpuText.Text = gpuParts.Length > 0 ? string.Join(" · ", gpuParts) : "—";
            HudCpuText.Text = SystemHealthMonitor.FormatPercentInt(snap.CpuUsagePercent);
            HudRamText.Text = SystemHealthMonitor.FormatPercentInt(snap.RamUsedPercent);
            HudDiskText.Text = snap.DiskActivePercent.HasValue
                ? SystemHealthMonitor.FormatPercentInt(snap.DiskActivePercent.Value)
                : "—";
        }
        catch
        {
            // Keep overlay resilient if a sensor sample is transiently unavailable
        }
        finally
        {
            _sampling = false;
            if (_refreshPending && IsVisible)
            {
                _refreshPending = false;
                _ = RefreshAsync();
            }
            else
            {
                _refreshPending = false;
            }
        }
    }
}
