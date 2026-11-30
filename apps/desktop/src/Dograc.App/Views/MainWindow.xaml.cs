using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Dograc.App.ViewModels;

namespace Dograc.App.Views;

public partial class MainWindow : Window
{
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private readonly MainShellViewModel _viewModel;
    private bool _webViewInitialized;

    public MainWindow(MainShellViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        SourceInitialized += OnSourceInitialized;
        SizeChanged += OnWindowSizeChanged;
        StateChanged += OnWindowStateChanged;
        DpiChanged += OnWindowDpiChanged;
        Loaded += (_, _) =>
        {
            _viewModel.UpdateAdaptiveLayout(ActualWidth > 0 ? ActualWidth : Width);
            UpdateMaximizedChromeVisuals();
        };

        _viewModel.PreviewPanel.PdfUriChanged += (_, uri) =>
            _ = Dispatcher.InvokeAsync(() => NavigatePdfPreviewAsync(uri));

        _viewModel.EvidencePanel.HighlightedChunkChanged += (_, chunkIndex) =>
            _ = Dispatcher.InvokeAsync(() => ScrollEvidenceChunkIntoView(chunkIndex), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewModel.UpdateAdaptiveLayout(e.NewSize.Width);
    }

    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs e)
    {
        _viewModel.UpdateAdaptiveLayout(ActualWidth);
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizedChromeVisuals();
        _viewModel.UpdateAdaptiveLayout(ActualWidth);
    }

    private void UpdateMaximizedChromeVisuals()
    {
        if (RootWindowBorder is not null)
        {
            RootWindowBorder.BorderThickness = WindowState == WindowState.Maximized
                ? new Thickness(0)
                : new Thickness(1);
        }
    }

    /// <summary>
    /// Clamps maximized borderless WindowChrome bounds strictly to the active monitor work area (rcWork)
    /// so taskbar, multi-monitor layouts, Windows Snap, and Per-Monitor DPI never clip edges or status bar.
    /// </summary>
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            WmGetMinMaxInfo(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                var work = monitorInfo.rcWork;
                var area = monitorInfo.rcMonitor;
                mmi.ptMaxPosition.x = Math.Abs(work.left - area.left);
                mmi.ptMaxPosition.y = Math.Abs(work.top - area.top);
                mmi.ptMaxSize.x = Math.Abs(work.right - work.left);
                mmi.ptMaxSize.y = Math.Abs(work.bottom - work.top);
            }
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private void ScrollEvidenceChunkIntoView(int chunkIndex)
    {
        if (chunkIndex < 0 || EvidenceChunksControl.Items.Count <= chunkIndex)
        {
            return;
        }

        EvidenceChunksControl.UpdateLayout();
        if (EvidenceChunksControl.ItemContainerGenerator.ContainerFromIndex(chunkIndex) is FrameworkElement container)
        {
            container.BringIntoView();
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
        => Close();

    private void OnOverflowButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.DataContext = button.DataContext;
            button.ContextMenu.IsOpen = true;
        }
    }

    private async void OnContextDocumentsDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            await _viewModel.DocumentsPanel.UploadFilePathsAsync(files);
        }
    }

    private async Task NavigatePdfPreviewAsync(string uri)
    {
        try
        {
            if (!_webViewInitialized)
            {
                await PdfWebView.EnsureCoreWebView2Async();
                _webViewInitialized = true;
            }

            PdfWebView.CoreWebView2?.Navigate(uri);
        }
        catch (Exception ex)
        {
            _viewModel.PreviewPanel.StatusNote =
                $"내장 PDF 뷰어 초기화 실패({ex.Message}). 상단 [외부 앱] 버튼으로 열 수 있습니다.";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
