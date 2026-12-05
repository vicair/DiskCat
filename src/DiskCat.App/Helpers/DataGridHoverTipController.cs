using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DiskCat.App.ViewModels;

namespace DiskCat.App.Helpers;

/// <summary>
/// Zero-churn singleton hover tooltip controller shared across all DataGrids in a Window.
/// - Reuses a single Popup + Border + TextBlock + DispatcherTimer for the entire window lifetime (no per-row HWND/visual allocations).
/// - Waits 400ms of stationary cursor hover before lazily building tooltip text and showing at cursor position.
/// - Immediately hides as soon as cursor moves (&gt;= 1.5 DIP), then starts a fresh 400ms countdown for the new position.
/// </summary>
public sealed class DataGridHoverTipController : IDisposable
{
    private const int HoverDelayMs = 400;
    private const double MoveHideThresholdDip = 1.5;
    private const double MaxPopupWidth = 520.0;
    private const double MaxPopupHeight = 420.0;

    private readonly Window _window;
    private readonly FrameworkElement _windowRoot;
    private readonly Popup _popup;
    private readonly Border _tipBorder;
    private readonly TextBlock _tipTextBlock;
    private readonly DispatcherTimer _hoverTimer;
    private readonly List<DataGrid> _attachedGrids = [];
    private readonly ScrollChangedEventHandler _scrollChangedHandler;

    private DataGrid? _activeGrid;
    private IHoverTipProvider? _pendingProvider;
    private Point _lastHoverPos;
    private bool _hasLastHoverPos;
    private bool _disposed;

    public bool IsPopupOpen => _popup.IsOpen;
    public string CurrentTipText => _tipTextBlock.Text;
    public Point CurrentPopupOffset => new(_popup.HorizontalOffset, _popup.VerticalOffset);

    public DataGridHoverTipController(Window window)
    {
        _window = window;
        _windowRoot = window.Content as FrameworkElement ?? window;

        _tipTextBlock = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = MaxPopupWidth - 24,
            IsHitTestVisible = false
        };
        _tipTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var shadow = new DropShadowEffect
        {
            BlurRadius = 12,
            ShadowDepth = 3,
            Direction = 270,
            Opacity = 0.22,
            Color = Colors.Black,
            RenderingBias = RenderingBias.Performance
        };
        shadow.Freeze();

        _tipBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(6, 4, 10, 12), // breathing room for DropShadowEffect inside transparent Popup
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            IsHitTestVisible = false,
            Effect = shadow,
            Child = _tipTextBlock
        };
        _tipBorder.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
        _tipBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");

        _popup = new Popup
        {
            AllowsTransparency = true,
            IsHitTestVisible = false,
            StaysOpen = true,
            Placement = PlacementMode.Relative,
            PlacementTarget = _windowRoot,
            PopupAnimation = PopupAnimation.None,
            Child = _tipBorder
        };

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(HoverDelayMs)
        };
        _hoverTimer.Tick += HoverTimer_Tick;
        _scrollChangedHandler = Grid_ScrollChanged;

        _window.Deactivated += OnWindowInterrupt;
        _window.SizeChanged += OnWindowInterrupt;
        _window.LocationChanged += OnWindowInterrupt;
        _window.PreviewMouseDown += OnWindowInputInterrupt;
        _window.PreviewMouseWheel += OnWindowInputInterrupt;
        _window.PreviewKeyDown += OnWindowInputInterrupt;
    }

    public void Attach(params DataGrid[] grids)
    {
        foreach (var grid in grids)
        {
            if (_attachedGrids.Contains(grid)) continue;
            _attachedGrids.Add(grid);
            grid.PreviewMouseMove += Grid_PreviewMouseMove;
            grid.MouseLeave += Grid_MouseLeave;
            grid.IsVisibleChanged += Grid_IsVisibleChanged;
            grid.AddHandler(ScrollViewer.ScrollChangedEvent, _scrollChangedHandler);
        }
    }

    private void Grid_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, _activeGrid) && e.NewValue is false)
            Hide();
    }

    public void Hide()
    {
        _hoverTimer.Stop();
        if (_popup.IsOpen)
            _popup.IsOpen = false;
        _pendingProvider = null;
        _activeGrid = null;
        _hasLastHoverPos = false;
    }

    private void OnWindowInterrupt(object? sender, EventArgs e) => Hide();
    private void OnWindowInputInterrupt(object? sender, RoutedEventArgs e) => Hide();
    private void Grid_MouseLeave(object sender, MouseEventArgs e) => Hide();

    private void Grid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) > 0.01 || Math.Abs(e.HorizontalChange) > 0.01)
            Hide();
    }

    private void Grid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_disposed || sender is not DataGrid grid) return;
        HandleHoverMove(grid, e.OriginalSource as DependencyObject, e.GetPosition(_windowRoot));
    }

    internal void HandleHoverMove(DataGrid grid, DependencyObject? originalSource, Point posInWindow)
    {
        if (_disposed) return;

        // Ignore duplicate/synthetic WM_MOUSEMOVE events at the exact same pixel (which Windows can emit when Popup opens)
        if (_hasLastHoverPos &&
            Math.Abs(posInWindow.X - _lastHoverPos.X) < MoveHideThresholdDip &&
            Math.Abs(posInWindow.Y - _lastHoverPos.Y) < MoveHideThresholdDip)
        {
            return;
        }

        _lastHoverPos = posInWindow;
        _hasLastHoverPos = true;

        // Hide immediately whenever cursor moves
        if (_popup.IsOpen)
            _popup.IsOpen = false;

        _hoverTimer.Stop();

        var row = FindAncestorRow(originalSource);
        if (row?.Item is IHoverTipProvider provider)
        {
            _activeGrid = grid;
            _pendingProvider = provider;
            _hoverTimer.Start();
        }
        else
        {
            _activeGrid = null;
            _pendingProvider = null;
        }
    }

    private void HoverTimer_Tick(object? sender, EventArgs e)
    {
        _hoverTimer.Stop();
        if (_disposed || _pendingProvider is null || _activeGrid is null) return;
        if (!_activeGrid.IsVisible) return;

        // Guard against firing when user already switched away to another app (skip IsActive check only if window isn't active)
        if (!_window.IsActive && !_activeGrid.IsMouseOver) return;

        ShowAtCurrentPosition(_pendingProvider);
    }

    internal void ShowAtCurrentPosition(IHoverTipProvider provider)
    {
        // Lazily format tooltip text ONLY after 400ms stationary hover (0 allocations during fast cursor sweeping)
        var text = provider.GetHoverTipText();
        if (string.IsNullOrWhiteSpace(text))
        {
            if (_popup.IsOpen) _popup.IsOpen = false;
            return;
        }

        if (!string.Equals(_tipTextBlock.Text, text, StringComparison.Ordinal))
        {
            _tipTextBlock.Text = text;
        }

        _tipBorder.InvalidateMeasure();
        _tipBorder.Measure(new Size(MaxPopupWidth + 16, MaxPopupHeight + 16));
        double tipW = _tipBorder.DesiredSize.Width;
        double tipH = _tipBorder.DesiredSize.Height;

        double maxW = Math.Max(100, _windowRoot.ActualWidth);
        double maxH = Math.Max(100, _windowRoot.ActualHeight);

        // Place near cursor with automatic right/bottom edge flip so it never clips outside the window
        double x = _lastHoverPos.X + 14;
        if (x + tipW > maxW - 4)
            x = _lastHoverPos.X - tipW - 6;
        x = Math.Clamp(x, 4, Math.Max(4, maxW - tipW - 4));

        double y = _lastHoverPos.Y + 16;
        if (y + tipH > maxH - 4)
            y = _lastHoverPos.Y - tipH - 6;
        y = Math.Clamp(y, 4, Math.Max(4, maxH - tipH - 4));

        _popup.HorizontalOffset = x;
        _popup.VerticalOffset = y;
        _popup.IsOpen = true;
    }

    private static DataGridRow? FindAncestorRow(DependencyObject? source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is DataGridRow row) return row;
            if (cur is DataGridColumnHeader or ScrollBar or DataGrid) return null;

            cur = cur is Visual or Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Hide();
        _hoverTimer.Tick -= HoverTimer_Tick;

        _window.Deactivated -= OnWindowInterrupt;
        _window.SizeChanged -= OnWindowInterrupt;
        _window.LocationChanged -= OnWindowInterrupt;
        _window.PreviewMouseDown -= OnWindowInputInterrupt;
        _window.PreviewMouseWheel -= OnWindowInputInterrupt;
        _window.PreviewKeyDown -= OnWindowInputInterrupt;

        foreach (var grid in _attachedGrids)
        {
            grid.PreviewMouseMove -= Grid_PreviewMouseMove;
            grid.MouseLeave -= Grid_MouseLeave;
            grid.IsVisibleChanged -= Grid_IsVisibleChanged;
            grid.RemoveHandler(ScrollViewer.ScrollChangedEvent, _scrollChangedHandler);
        }
        _attachedGrids.Clear();
    }
}
