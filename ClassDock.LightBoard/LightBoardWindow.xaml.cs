using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ClassDock;

/// <summary>全屏轻白板：多页画布、与屏幕批注一致的笔迹/橡皮，以及页面概览。</summary>
public sealed partial class LightBoardWindow : Window
{
    private const double GridSpacing = 24;
    private const int MajorGridInterval = 5;
    private const double PenThickness = 3;
    private const double PanelSlideDistance = 48;

    private static readonly SolidColorBrush MinorGridBrush = new(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MajorGridBrush = new(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    private static readonly Color DefaultPenColor = Color.FromArgb(0xFF, 0xE8, 0x11, 0x23);
    private static readonly SolidColorBrush AccentBrush = new(DefaultPenColor);
    private static readonly SolidColorBrush NormalBrush = new(Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B));
    private static readonly SolidColorBrush SwatchBorderBrush = new(Color.FromArgb(0x1F, 0x00, 0x00, 0x00));

    private enum BoardTool
    {
        Select,
        Pen,
        Geometry,
        Eraser,
        Tools
    }

    private readonly ToggleButton[] _tools;
    private readonly HashSet<Border> _closingPanels = [];
    private BoardTool _tool = BoardTool.Select;
    private Color _penColor = DefaultPenColor;
    private double _penThickness = PenThickness;
    private PenKind _penKind = PenKind.Hard;
    private bool _sliderPinned;
    private bool _sliderHovered;
    private ColorPicker? _colorPicker;
    private Flyout? _colorFlyout;

    public IntPtr Hwnd { get; }

    /// <summary>用户请求关闭白板，由侧边栏窗口负责恢复面板。</summary>
    public event Action? ExitRequested;

    public LightBoardWindow()
    {
        InitializeComponent();
        App.ApplyWindowIcon(AppWindow);
        Hwnd = WindowNative.GetWindowHandle(this);
        InstallCursorHook();

        var presenter = AppWindow.Presenter as OverlappedPresenter;
        presenter?.SetBorderAndTitleBar(false, false);
        if (presenter is not null)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = true;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        AppWindow.IsShownInSwitchers = true;

        AppTheme.Apply(Root);
        ApplyBoardTheme();
        _tools = [SelectTool, DrawTool, GeometryTool, EraseTool, ToolsTool];
        _pages.Add(new BoardPage());
        RefreshPageIndicators();

        if (AppSettings.RememberPenColor) _penColor = FromArgbInt(AppSettings.LastPenColorArgb);
        RefreshAccent();
        UpdateThicknessVisuals();
        UpdateSwatchSelection();
        UpdateEraserSizeVisuals();
        _syncingEraserAutoSize = true;
        EraserAutoSizeSwitch.IsOn = AppSettings.SpeedEraser;
        _syncingEraserAutoSize = false;
        AddAccelerators();
        HookRulerLayer();
        GeometrySettings.FunctionPlotRequested += (_, _) => BeginFunctionPlacement();
        GeometrySettings.ShapeSelected += (_, _) => HideShapesPanel();

        Root.SizeChanged += (_, _) =>
        {
            DrawGrid();
            RefreshPageOverviewIfVisible();
        };
        Root.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler((_, e) =>
            {
                _overUiPanel = IsOverUiPanel(e.OriginalSource);
                if (_overUiPanel) HideEraserVisual();
            }), handledEventsToo: true);
        AppTheme.Changed += OnAppThemeChanged;
        Closed += (_, _) =>
        {
            FinishAllSessions();
            RestoreSystemCursor();
            AppTheme.Changed -= OnAppThemeChanged;
            AppTheme.Unapply(Root);
            if (_softRenderHooked) CompositionTarget.Rendering -= OnSoftInkRender;
            if (AppSettings.RememberPenColor) AppSettings.Save();
        };
    }

    /// <summary>按侧边栏传入的屏幕尺寸铺满窗口并显示。</summary>
    public void ShowFullscreen(int screenWpx, int screenHpx)
    {
        AppWindow.MoveAndResize(new RectInt32(0, 0, screenWpx, screenHpx));
        AppWindow.Show();
    }

    /// <summary>工具单选；绘制或擦除已选中时再次单击会展开对应菜单。</summary>
    private void OnToolClick(object sender, RoutedEventArgs e)
    {
        var clicked = (ToggleButton)sender;
        foreach (var tool in _tools) tool.IsChecked = ReferenceEquals(tool, clicked);

        var toolKind = ReferenceEquals(clicked, DrawTool) ? BoardTool.Pen
            : ReferenceEquals(clicked, EraseTool) ? BoardTool.Eraser
            : ReferenceEquals(clicked, GeometryTool) ? BoardTool.Geometry
            : ReferenceEquals(clicked, ToolsTool) ? BoardTool.Tools
            : BoardTool.Select;

        if (_tool == toolKind)
        {
            if (toolKind == BoardTool.Pen) TogglePenPanel();
            else if (toolKind == BoardTool.Eraser) ToggleEraserPanel();
            else if (toolKind == BoardTool.Geometry) ToggleShapesPanel();
            else if (toolKind == BoardTool.Tools) ToggleToolsPanel();
            return;
        }

        FinishAllSessions();
        // 切换工具时取消「等待框选放置函数」的状态，避免下一次落笔被当成第二步
        _functionPlacementPending = false;
        HidePageOverview();
        if (toolKind != BoardTool.Geometry)
        {
            // 已画完待确认的单步图形直接落笔；未完成的立体草稿则丢弃
            if (_shapePhase == ShapePhase.Confirm) CommitPendingShape();
            else CancelPendingShape();
        }
        _tool = toolKind;
        HideEraserVisual();
        if (toolKind != BoardTool.Select) ClearSelection();
        if (_tool != BoardTool.Eraser) RestoreSystemCursor();
        if (_tool != BoardTool.Pen) HidePenPanel();
        if (_tool != BoardTool.Eraser) HideEraserPanel();
        if (_tool != BoardTool.Geometry) HideShapesPanel();
        if (_tool != BoardTool.Tools) HideToolsPanel();
        if (_tool == BoardTool.Tools) ShowSlidePanel(ToolsPanel);
    }

    private void OnPenToolDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        HideEraserPanel();
        HideShapesPanel();
        ShowSlidePanel(PenPanel);
        e.Handled = true;
    }

    private void OnEraserToolDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        HidePenPanel();
        HideShapesPanel();
        ShowSlidePanel(EraserPanel);
        e.Handled = true;
    }

    private void OnGeometryToolDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        HidePenPanel();
        HideEraserPanel();
        ShowSlidePanel(ShapesPanel);
        e.Handled = true;
    }

    private void TogglePenPanel()
    {
        HideEraserPanel();
        HideShapesPanel();
        if (PenPanel.Visibility == Visibility.Visible && !_closingPanels.Contains(PenPanel)) HidePenPanel();
        else ShowSlidePanel(PenPanel);
    }

    private void ToggleEraserPanel()
    {
        HidePenPanel();
        HideShapesPanel();
        if (EraserPanel.Visibility == Visibility.Visible && !_closingPanels.Contains(EraserPanel)) HideEraserPanel();
        else ShowSlidePanel(EraserPanel);
    }

    private void ToggleShapesPanel()
    {
        HidePenPanel();
        HideEraserPanel();
        if (ShapesPanel.Visibility == Visibility.Visible && !_closingPanels.Contains(ShapesPanel)) HideShapesPanel();
        else ShowSlidePanel(ShapesPanel);
    }

    private void HidePenPanel() => HideSlidePanel(PenPanel);

    private void HideEraserPanel() => HideSlidePanel(EraserPanel);

    private void HideShapesPanel() => HideSlidePanel(ShapesPanel);

    private void ShowSlidePanel(Border panel)
    {
        HidePageOverview();
        _closingPanels.Remove(panel);
        panel.Visibility = Visibility.Visible;
        var slide = new TranslateTransform { X = PanelSlideDistance };
        panel.RenderTransform = slide;
        panel.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var storyboard = new Storyboard();
        storyboard.Children.Add(BuildAnimation(slide, "X", PanelSlideDistance, 0, 220, ease));
        storyboard.Children.Add(BuildAnimation(panel, "Opacity", 0, 1, 180, ease));
        storyboard.Begin();
    }

    private void HideSlidePanel(Border panel)
    {
        if (panel.Visibility != Visibility.Visible || _closingPanels.Contains(panel)) return;
        _closingPanels.Add(panel);
        var slide = panel.RenderTransform as TranslateTransform ?? new TranslateTransform();
        panel.RenderTransform = slide;

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var storyboard = new Storyboard();
        storyboard.Children.Add(BuildAnimation(slide, "X", slide.X, PanelSlideDistance, 150, ease));
        storyboard.Children.Add(BuildAnimation(panel, "Opacity", panel.Opacity, 0, 130, ease));
        storyboard.Completed += (_, _) =>
        {
            if (!_closingPanels.Contains(panel)) return;
            _closingPanels.Remove(panel);
            storyboard.Stop();
            slide.X = 0;
            panel.Opacity = 1;
            panel.Visibility = Visibility.Collapsed;
        };
        storyboard.Begin();
    }

    private static DoubleAnimation BuildAnimation(DependencyObject target, string path,
        double from, double to, double ms, EasingFunctionBase ease)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = ease,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, path);
        return animation;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
        => (AppWindow.Presenter as OverlappedPresenter)?.Minimize();

    private void OnCloseClick(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();

    private void OnCardPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnThicknessChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _penThickness = e.NewValue;
        UpdateThicknessVisuals();
    }

    private double NominalThickness => _penKind switch
    {
        PenKind.Highlighter => _penThickness * 2.8,
        PenKind.Soft => _penThickness * 1.8,
        PenKind.Laser => _penThickness * 1.5,
        _ => _penThickness
    };

    private double StrokeOpacity => _penKind == PenKind.Highlighter ? 0.35 : 1;

    private void UpdateThicknessVisuals()
    {
        if (ThicknessLabel is null) return;
        ThicknessLabel.Text = $"粗细 {_penThickness:0.#}";
        if (ThicknessPreviewArea.Children.Count > 0
            && ThicknessPreviewArea.Children[0] is Path curve)
        {
            curve.StrokeThickness = Math.Max(1.5, NominalThickness);
        }
        if (ThicknessSlider is not null && Math.Abs(ThicknessSlider.Value - _penThickness) > 0.01)
            ThicknessSlider.Value = _penThickness;
    }

    private void OnPreviewAreaEntered(object sender, PointerRoutedEventArgs e)
    {
        _sliderHovered = true;
        SetSliderVisible(true);
    }

    private void OnPreviewAreaExited(object sender, PointerRoutedEventArgs e)
    {
        _sliderHovered = false;
        if (!_sliderPinned) SetSliderVisible(false);
    }

    private void SetSliderVisible(bool visible)
    {
        ThicknessSlider.Opacity = visible ? 1 : 0;
        ThicknessSlider.IsHitTestVisible = visible;
        if (ThicknessPreviewArea.Children[0] is Path curve) curve.Opacity = visible ? 0 : 1;
    }

    private void OnPinSliderClick(object sender, RoutedEventArgs e)
    {
        _sliderPinned = !_sliderPinned;
        SetSliderVisible(_sliderPinned || _sliderHovered);
    }

    private void OnThicknessPresetPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border { Tag: string tag } && double.TryParse(tag, out double value))
        {
            ThicknessSlider.Value = value;
            e.Handled = true;
        }
    }

    private void OnColorWheelPressed(object sender, PointerRoutedEventArgs e)
    {
        _colorFlyout ??= new Flyout
        {
            Placement = FlyoutPlacementMode.Top,
            Content = EnsureColorPicker()
        };
        _colorFlyout.ShowAt(ColorWheelSwatch);
        e.Handled = true;
    }

    private ColorPicker EnsureColorPicker()
    {
        if (_colorPicker is not null) return _colorPicker;
        var picker = new ColorPicker
        {
            Width = 320,
            MinWidth = 0,
            IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = true,
            IsColorPreviewVisible = true,
            IsColorSliderVisible = true,
            IsHexInputVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            Color = _penColor
        };
        picker.ColorChanged += OnPenColorChanged;
        _colorPicker = picker;
        return picker;
    }

    private void OnPenColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _penColor = args.NewColor;
        SavePenColor(_penColor);
        RefreshAccent();
        UpdateSwatchSelection();
    }

    private void OnSwatchPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { Tag: string hex }) return;
        _penColor = ParseHex(hex);
        SavePenColor(_penColor);
        if (_colorPicker is not null) _colorPicker.Color = _penColor;
        RefreshAccent();
        UpdateSwatchSelection();
        e.Handled = true;
    }

    private void UpdateSwatchSelection()
    {
        foreach (var child in SwatchGrid.Children)
        {
            if (child is not Border { Tag: string hex } border) continue;
            bool selected = ParseHex(hex).Equals(_penColor);
            border.BorderThickness = new Thickness(selected ? 2 : 1);
            border.BorderBrush = selected ? AccentBrush : SwatchBorderBrush;
        }
    }

    private void OnPenKindClick(object sender, RoutedEventArgs e)
    {
        var clicked = (ToggleButton)sender;
        HardPenButton.IsChecked = ReferenceEquals(clicked, HardPenButton);
        SoftPenButton.IsChecked = ReferenceEquals(clicked, SoftPenButton);
        HighlighterButton.IsChecked = ReferenceEquals(clicked, HighlighterButton);
        LaserButton.IsChecked = ReferenceEquals(clicked, LaserButton);
        _penKind = ReferenceEquals(clicked, SoftPenButton) ? PenKind.Soft
            : ReferenceEquals(clicked, HighlighterButton) ? PenKind.Highlighter
            : ReferenceEquals(clicked, LaserButton) ? PenKind.Laser
            : PenKind.Hard;
        UpdateThicknessVisuals();
    }

    private static Color ParseHex(string hex)
    {
        string digits = hex.TrimStart('#');
        if (digits.Length == 6) digits = "FF" + digits;
        uint value = Convert.ToUInt32(digits, 16);
        return Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    private static Color FromArgbInt(int argb)
    {
        uint value = unchecked((uint)argb);
        return Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    private static void SavePenColor(Color color)
    {
        if (!AppSettings.RememberPenColor) return;
        AppSettings.LastPenColorArgb = unchecked((int)((uint)0xFF000000
            | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B));
    }

    private void RefreshAccent()
    {
        AccentBrush.Color = ReadableAccent(_penColor);
        DrawToolIcon.Foreground = AccentBrush;
    }

    private void ApplyBoardTheme()
    {
        NormalBrush.Color = AppTheme.IsDark ? Colors.White : Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B);
        SwatchBorderBrush.Color = AppTheme.IsDark
            ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x1F, 0x00, 0x00, 0x00);
    }

    private void OnAppThemeChanged(object? sender, EventArgs e)
    {
        ApplyBoardTheme();
        RefreshAccent();
        UpdateSwatchSelection();
    }

    private static Color ReadableAccent(Color penColor)
    {
        Color background = AppTheme.IsDark ? Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B) : Colors.White;
        Color toward = AppTheme.IsDark ? Colors.White : Colors.Black;
        Color result = penColor;
        for (int i = 0; i < 12 && ContrastRatio(result, background) < 3.0; i++)
            result = Blend(result, toward, 0.18);
        return result;
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            double s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        double la = RelativeLuminance(a), lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromArgb(0xFF, Mix(from.R, to.R, amount), Mix(from.G, to.G, amount), Mix(from.B, to.B, amount));
    }

    private void AddAccelerators()
    {
        AddAccelerator(VirtualKey.Z, VirtualKeyModifiers.Control, Undo);
        AddAccelerator(VirtualKey.Y, VirtualKeyModifiers.Control, Redo);
        AddAccelerator(VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, Redo);
        AddAccelerator(VirtualKey.Delete, VirtualKeyModifiers.Control, ClearAll);
        AddAccelerator(VirtualKey.Delete, VirtualKeyModifiers.None, DeleteSelection);
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control, CopySelection);
        AddAccelerator(VirtualKey.V, VirtualKeyModifiers.Control, PasteClipboard);
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (PageOverview.Visibility == Visibility.Visible) HidePageOverview();
            else if (_shapePhase != ShapePhase.None) CancelPendingShape();
            else if (_selection.Count > 0 || _selectedImage is not null) ClearSelection();
            else if (ShapesPanel.Visibility == Visibility.Visible) HideShapesPanel();
            else if (ToolsPanel.Visibility == Visibility.Visible) HideToolsPanel();
            else if (PenPanel.Visibility == Visibility.Visible) HidePenPanel();
            else if (EraserPanel.Visibility == Visibility.Visible) HideEraserPanel();
            else ExitRequested?.Invoke();
        });
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            action();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    /// <summary>按当前背景样式重建参考网格：网格 / 点阵 / 空白三档。</summary>
    private void DrawGrid()
    {
        GridLayer.Children.Clear();
        double width = Root.ActualWidth, height = Root.ActualHeight;
        if (width <= 0 || height <= 0) return;
        if (_backgroundStyle == BoardBackgroundStyle.Blank) return;

        // 点阵：用圆头虚线沿横向铺点，一行一个元素，避免几千个圆点拖慢渲染
        if (_backgroundStyle == BoardBackgroundStyle.Dot)
        {
            for (double y = GridSpacing / 2; y <= height; y += GridSpacing)
            {
                GridLayer.Children.Add(new Line
                {
                    X1 = 0, Y1 = y, X2 = width, Y2 = y,
                    Stroke = MajorGridBrush,
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeDashCap = PenLineCap.Round,
                    StrokeDashArray = new DoubleCollection { 0.01, GridSpacing / 1.8 }
                });
            }
            return;
        }

        int verticalIndex = 0;
        for (double x = 0; x <= width; x += GridSpacing, verticalIndex++)
        {
            bool major = verticalIndex % MajorGridInterval == 0;
            GridLayer.Children.Add(new Line
            {
                X1 = x, Y1 = 0, X2 = x, Y2 = height,
                Stroke = major ? MajorGridBrush : MinorGridBrush,
                StrokeThickness = major ? 1 : 0.6
            });
        }

        int horizontalIndex = 0;
        for (double y = 0; y <= height; y += GridSpacing, horizontalIndex++)
        {
            bool major = horizontalIndex % MajorGridInterval == 0;
            GridLayer.Children.Add(new Line
            {
                X1 = 0, Y1 = y, X2 = width, Y2 = y,
                Stroke = major ? MajorGridBrush : MinorGridBrush,
                StrokeThickness = major ? 1 : 0.6
            });
        }
    }
}
