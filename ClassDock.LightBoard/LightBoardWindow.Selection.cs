using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ClassDock;

/// <summary>选择、框选变换、复制粘贴与图片对象。</summary>
public sealed partial class LightBoardWindow
{
    /// <summary>白板图片对象：整体当作一个组件选中，可分别调整宽高、角度。</summary>
    private sealed class BoardImage
    {
        public required Image Visual { get; init; }
        public required Rect Bounds { get; set; }
        public double Angle { get; set; }
        public string? SourcePath { get; set; }
    }

    /// <summary>变换撤销用的笔迹快照。</summary>
    private sealed class StrokeSnapshot
    {
        public required BoardStroke Stroke { get; init; }
        public required Point[] Points { get; init; }
        public required Point[] Hidden { get; init; }
        public required double[] HalfWidths { get; init; }
        public required double VisibleThickness { get; init; }
        public required double HiddenThickness { get; init; }
    }

    private enum SelectGesture
    {
        None,
        Band,
        Move,
        Scale,
        Rotate
    }

    private readonly List<BoardStroke> _selection = [];
    private readonly List<BoardStroke> _clipboard = [];
    private BoardImage? _selectedImage;
    private Canvas? _adornerHost;
    private Rectangle? _bandVisual;
    private SelectGesture _selectGesture;
    private string _activeHandle = "";
    private Point _gestureStart;
    private Point _gestureStartLocal;
    private Point _bandEnd;
    private Rect _gestureBounds;
    private Rect _gestureImageBounds;
    private double _gestureImageAngle;
    private List<StrokeSnapshot> _gestureSnapshots = [];

    private const double HandleSize = 11;
    private const double RotateHandleOffset = 30;
    private const double RotateHandleSize = 22;
    private const double CloneOffset = 24;

    /// <summary>选择框下方的浮动操作条（克隆 / 删除）。</summary>
    private FrameworkElement? _actionBar;

    private void ClearActionBar()
    {
        if (_actionBar is null) return;
        SelectionLayer.Children.Remove(_actionBar);
        _actionBar = null;
    }

    /// <summary>在选择框下方放一条浮动操作条，空间不够时翻到上方。</summary>
    private void AddSelectionActions(Rect rect)
    {
        // 图片旋转后按实际外接矩形定位，操作条不会压到框内
        var anchor = _selectedImage is { } image ? ImageAabb(image) : rect;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(BuildSelectionAction("\uE8C8", "克隆", CloneSelection));
        row.Children.Add(BuildSelectionAction("\uE74D", "删除", DeleteSelection));

        var bar = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = row
        };
        SelectionLayer.Children.Add(bar);
        _actionBar = bar;

        bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = bar.DesiredSize;
        double viewWidth = Root.ActualWidth > 0 ? Root.ActualWidth : anchor.Right + size.Width;
        double viewHeight = Root.ActualHeight > 0 ? Root.ActualHeight : anchor.Bottom + size.Height;
        double x = anchor.X + anchor.Width / 2 - size.Width / 2;
        double y = anchor.Bottom + 14;
        if (y + size.Height > viewHeight - 8) y = anchor.Top - size.Height - 14;
        Canvas.SetLeft(bar, Math.Clamp(x, 8, Math.Max(8, viewWidth - size.Width - 8)));
        Canvas.SetTop(bar, Math.Max(8, y));
    }

    /// <summary>操作条上的单个按钮：图标在上、文字在下，与截图里的浮动按钮组一致。</summary>
    private static Button BuildSelectionAction(string glyph, string text, Action action)
    {
        var content = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        content.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 15,
            Foreground = new SolidColorBrush(NormalBrush.Color)
        });
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = new SolidColorBrush(NormalBrush.Color)
        });
        var button = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(6)
        };
        button.Click += (_, _) => action();
        return button;
    }

    // ── 图片导入 ──

    private async void OnImportImageClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        foreach (string ext in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" })
            picker.FileTypeFilter.Add(ext);
        InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        HideToolsPanel();
        _tool = BoardTool.Select;
        foreach (var tool in _tools) tool.IsChecked = ReferenceEquals(tool, SelectTool);
        InsertImage(file.Path);
    }

    /// <summary>把图片放到画布中央；解码完成后按真实比例居中缩放。</summary>
    private BoardImage InsertImage(string path)
    {
        double viewWidth = Root.ActualWidth > 0 ? Root.ActualWidth : 1280;
        double viewHeight = Root.ActualHeight > 0 ? Root.ActualHeight : 800;
        double maxWidth = Math.Max(160, viewWidth * 0.55);
        double maxHeight = Math.Max(160, viewHeight * 0.55);

        var bitmap = new BitmapImage();
        var visual = new Image
        {
            Source = bitmap,
            Width = maxWidth,
            Height = maxHeight,
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var image = new BoardImage
        {
            Visual = visual,
            Bounds = new Rect((viewWidth - maxWidth) / 2, (viewHeight - maxHeight) / 2, maxWidth, maxHeight),
            SourcePath = path
        };
        Canvas.SetLeft(visual, image.Bounds.X);
        Canvas.SetTop(visual, image.Bounds.Y);
        InkLayer.Children.Add(visual);
        CurrentPage.Images.Add(image);

        bitmap.ImageOpened += (_, _) =>
        {
            double pixelWidth = bitmap.PixelWidth, pixelHeight = bitmap.PixelHeight;
            if (pixelWidth <= 0 || pixelHeight <= 0) return;
            double scale = Math.Min(1, Math.Min(maxWidth / pixelWidth, maxHeight / pixelHeight));
            double width = Math.Max(24, pixelWidth * scale), height = Math.Max(24, pixelHeight * scale);
            visual.Stretch = Stretch.Fill;
            image.Bounds = new Rect((viewWidth - width) / 2, (viewHeight - height) / 2, width, height);
            ApplyImageBounds(image);
            if (ReferenceEquals(_selectedImage, image)) RefreshSelectionAdorner();
        };
        bitmap.UriSource = new Uri(path);

        _redo.Clear();
        _undo.Push(new EditAction(() => DetachImage(image), () => AttachImage(image)));
        UpdateHistoryButtons();
        SelectImage(image);
        RefreshPageOverviewIfVisible();
        return image;
    }

    private static void ApplyImageBounds(BoardImage image)
    {
        Canvas.SetLeft(image.Visual, image.Bounds.X);
        Canvas.SetTop(image.Visual, image.Bounds.Y);
        image.Visual.Width = Math.Max(8, image.Bounds.Width);
        image.Visual.Height = Math.Max(8, image.Bounds.Height);
        image.Visual.RenderTransformOrigin = new Point(0.5, 0.5);
        image.Visual.RenderTransform = new RotateTransform { Angle = image.Angle };
    }

    private void AttachImage(BoardImage image)
    {
        if (!CurrentPage.Images.Contains(image)) CurrentPage.Images.Add(image);
        InkLayer.Children.Add(image.Visual);
    }

    private void DetachImage(BoardImage image)
    {
        CurrentPage.Images.Remove(image);
        InkLayer.Children.Remove(image.Visual);
        if (ReferenceEquals(_selectedImage, image)) ClearSelection();
    }

    // ── 选择状态 ──

    private void ClearSelection()
    {
        _selection.Clear();
        _selectedImage = null;
        SelectionLayer.Children.Clear();
        _adornerHost = null;
        _bandVisual = null;
        _actionBar = null;
    }

    private void SelectImage(BoardImage image)
    {
        _selection.Clear();
        _selectedImage = image;
        RefreshSelectionAdorner();
    }

    private BoardImage? ImageAt(Point position)
    {
        for (int i = CurrentPage.Images.Count - 1; i >= 0; i--)
        {
            var image = CurrentPage.Images[i];
            if (ContainsRotated(image, position)) return image;
        }
        return null;
    }

    private static bool ContainsRotated(BoardImage image, Point position)
    {
        var center = Center(image.Bounds);
        double rad = -image.Angle * Math.PI / 180;
        double dx = position.X - center.X, dy = position.Y - center.Y;
        double x = center.X + dx * Math.Cos(rad) - dy * Math.Sin(rad);
        double y = center.Y + dx * Math.Sin(rad) + dy * Math.Cos(rad);
        return image.Bounds.Contains(new Point(x, y));
    }

    private static Point Center(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    private static Rect ImageAabb(BoardImage image)
    {
        var corners = RotatedCorners(image.Bounds, image.Angle);
        double minX = corners.Min(p => p.X), minY = corners.Min(p => p.Y);
        double maxX = corners.Max(p => p.X), maxY = corners.Max(p => p.Y);
        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    private static Point[] RotatedCorners(Rect rect, double angle)
    {
        var center = Center(rect);
        double rad = angle * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        Point Rotate(Point p)
        {
            double dx = p.X - center.X, dy = p.Y - center.Y;
            return new Point(center.X + dx * cos - dy * sin, center.Y + dx * sin + dy * cos);
        }
        return
        [
            Rotate(new Point(rect.Left, rect.Top)), Rotate(new Point(rect.Right, rect.Top)),
            Rotate(new Point(rect.Right, rect.Bottom)), Rotate(new Point(rect.Left, rect.Bottom))
        ];
    }

    private Rect SelectionBounds()
    {
        if (_selection.Count == 0) return Rect.Empty;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var stroke in _selection)
        {
            minX = Math.Min(minX, stroke.MinX);
            minY = Math.Min(minY, stroke.MinY);
            maxX = Math.Max(maxX, stroke.MaxX);
            maxY = Math.Max(maxY, stroke.MaxY);
        }
        return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }

    /// <summary>当前选择框（图片用旋转前的矩形）；无选择时为空。</summary>
    private Rect CurrentSelectionRect()
    {
        if (_selection.Count > 0) return SelectionBounds();
        return _selectedImage?.Bounds ?? Rect.Empty;
    }

    private double CurrentSelectionAngle() => _selectedImage?.Angle ?? 0;

    // ── 选择框与手柄 ──

    private void RefreshSelectionAdorner()
    {
        EnsureAdornerHost();
        ClearActionBar();
        var rect = CurrentSelectionRect();
        if (rect.IsEmpty || rect.Width <= 0)
        {
            SelectionLayer.Children.Clear();
            _adornerHost = null;
            return;
        }

        double angle = CurrentSelectionAngle();
        if (Math.Abs(angle) > 0.01)
        {
            var center = Center(rect);
            _adornerHost!.RenderTransformOrigin = new Point(0, 0);
            _adornerHost.RenderTransform = new RotateTransform { Angle = angle, CenterX = center.X, CenterY = center.Y };
        }

        var frame = new Rectangle
        {
            Width = rect.Width,
            Height = rect.Height,
            Stroke = AccentBrush,
            StrokeThickness = 1.4,
            StrokeDashArray = [4, 3],
            Fill = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(frame, rect.X);
        Canvas.SetTop(frame, rect.Y);
        _adornerHost!.Children.Add(frame);

        AddHandle("nw", new Point(rect.Left, rect.Top));
        AddHandle("n", new Point(rect.X + rect.Width / 2, rect.Top));
        AddHandle("ne", new Point(rect.Right, rect.Top));
        AddHandle("e", new Point(rect.Right, rect.Y + rect.Height / 2));
        AddHandle("se", new Point(rect.Right, rect.Bottom));
        AddHandle("s", new Point(rect.X + rect.Width / 2, rect.Bottom));
        AddHandle("sw", new Point(rect.Left, rect.Bottom));
        AddHandle("w", new Point(rect.Left, rect.Y + rect.Height / 2));

        double topX = rect.X + rect.Width / 2, topY = rect.Top;
        var stem = new Line
        {
            X1 = topX, Y1 = topY, X2 = topX, Y2 = topY - RotateHandleOffset,
            Stroke = AccentBrush,
            StrokeThickness = 1.2,
            StrokeDashArray = [2, 2],
            IsHitTestVisible = false
        };
        _adornerHost!.Children.Add(stem);

        // 旋转手柄用圆形按钮加旋转图标，和八个方块缩放手柄区分开
        var rotateHandle = new Border
        {
            Width = RotateHandleSize,
            Height = RotateHandleSize,
            CornerRadius = new CornerRadius(RotateHandleSize / 2),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1.8),
            Tag = "rotate",
            Child = new FontIcon
            {
                Glyph = "\uE7AD",
                FontSize = 11,
                Foreground = AccentBrush
            }
        };
        ToolTipService.SetToolTip(rotateHandle, "按住拖动旋转所选内容");
        rotateHandle.PointerPressed += OnSelectionHandlePressed;
        Canvas.SetLeft(rotateHandle, topX - RotateHandleSize / 2);
        Canvas.SetTop(rotateHandle, topY - RotateHandleOffset - RotateHandleSize / 2);
        _adornerHost!.Children.Add(rotateHandle);

        // 旋转过程中在把手上方显示当前角度，转了多少一眼可见
        if (_selectGesture == SelectGesture.Rotate)
        {
            double current = _selectedImage?.Angle ?? _pendingRotation;
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1B, 0x1B, 0x1B)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1, 7, 2),
                Child = new TextBlock
                {
                    Text = $"{current:0}°",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Colors.White)
                }
            };
            Canvas.SetLeft(badge, topX + RotateHandleSize / 2 + 4);
            Canvas.SetTop(badge, topY - RotateHandleOffset - 9);
            _adornerHost!.Children.Add(badge);
        }

        // 选择框下方的浮动操作条：克隆 / 删除；拖动变换期间先收起，避免跟着抖
        if (_selectGesture == SelectGesture.None) AddSelectionActions(rect);
    }

    private void EnsureAdornerHost()
    {
        if (_adornerHost is not null)
        {
            _adornerHost.Children.Clear();
            _adornerHost.RenderTransform = null;
            return;
        }
        _adornerHost = new Canvas();
        SelectionLayer.Children.Add(_adornerHost);
    }

    private void AddHandle(string tag, Point position)
    {
        var handle = new Border
        {
            Width = HandleSize,
            Height = HandleSize,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1.4),
            Tag = tag
        };
        ToolTipService.SetToolTip(handle, "拖动调整大小");
        handle.PointerPressed += OnSelectionHandlePressed;
        Canvas.SetLeft(handle, position.X - HandleSize / 2);
        Canvas.SetTop(handle, position.Y - HandleSize / 2);
        _adornerHost!.Children.Add(handle);
    }

    private void OnSelectionHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        e.Handled = true;
        var position = e.GetCurrentPoint(InkLayer).Position;
        StartSelectGesture(tag == "rotate" ? SelectGesture.Rotate : SelectGesture.Scale, position, e, tag);
    }

    // ── 手势 ──

    private bool BeginSelectInteraction(Point position, PointerRoutedEventArgs e)
    {
        if (_selectGesture != SelectGesture.None) return false;

        if (_selectedImage is { } selected && ContainsRotated(selected, position))
        {
            StartSelectGesture(SelectGesture.Move, position, e);
            return true;
        }
        if (ImageAt(position) is { } image)
        {
            SelectImage(image);
            StartSelectGesture(SelectGesture.Move, position, e);
            return true;
        }
        if (_selection.Count > 0 && SelectionBounds().Contains(position))
        {
            StartSelectGesture(SelectGesture.Move, position, e);
            return true;
        }

        ClearSelection();
        StartSelectGesture(SelectGesture.Band, position, e);
        return true;
    }

    private void StartSelectGesture(SelectGesture gesture, Point start, PointerRoutedEventArgs e, string handle = "")
    {
        _selectGesture = gesture;
        _activeHandle = handle;
        _gestureStart = start;
        _lastPointer = start;
        _bandEnd = start;
        _gestureBounds = CurrentSelectionRect();
        _gestureSnapshots = CaptureSnapshots();
        if (_selectedImage is { } selectedImage)
        {
            _gestureImageBounds = selectedImage.Bounds;
            _gestureImageAngle = selectedImage.Angle;
        }
        _gestureStartLocal = SelectSpace(start);

        InkLayer.CapturePointer(e.Pointer);
        var session = new PointerSession
        {
            PointerId = e.Pointer.PointerId,
            Tool = BoardTool.Select,
            Selecting = true
        };
        _sessions[session.PointerId] = session;
    }

    private void UpdateSelectGesture(Point position)
    {
        _lastPointer = position;
        switch (_selectGesture)
        {
            case SelectGesture.Band:
                _bandEnd = position;
                UpdateBandVisual();
                break;

            case SelectGesture.Move:
            {
                double dx = position.X - _gestureStart.X, dy = position.Y - _gestureStart.Y;
                ApplyLiveMatrix(new Matrix { M11 = 1, M22 = 1, OffsetX = dx, OffsetY = dy });
                if (_selectedImage is { } image)
                {
                    image.Bounds = new Rect(_gestureImageBounds.X + dx, _gestureImageBounds.Y + dy,
                        _gestureImageBounds.Width, _gestureImageBounds.Height);
                    ApplyImageBounds(image);
                }
                RefreshSelectionAdorner();
                break;
            }

            case SelectGesture.Scale:
            {
                var (scaleX, scaleY, anchor) = ScaleFactors(position);
                ApplyLiveMatrix(new Matrix
                {
                    M11 = scaleX,
                    M22 = scaleY,
                    OffsetX = anchor.X * (1 - scaleX),
                    OffsetY = anchor.Y * (1 - scaleY)
                });
                if (_selectedImage is { } image)
                {
                    image.Bounds = new Rect(
                        anchor.X + (_gestureImageBounds.X - anchor.X) * scaleX,
                        anchor.Y + (_gestureImageBounds.Y - anchor.Y) * scaleY,
                        Math.Max(8, _gestureImageBounds.Width * scaleX),
                        Math.Max(8, _gestureImageBounds.Height * scaleY));
                    ApplyImageBounds(image);
                }
                RefreshSelectionAdorner();
                break;
            }

            case SelectGesture.Rotate:
            {
                var center = Center(_gestureBounds);
                double delta = AngleOf(center, SelectSpace(position)) - AngleOf(center, _gestureStartLocal);
                ApplyLiveMatrix(RotateMatrix(center, delta));
                if (_selectedImage is { } image)
                {
                    image.Angle = _gestureImageAngle + delta;
                    ApplyImageBounds(image);
                }
                _pendingRotation = delta;
                RefreshSelectionAdorner();
                break;
            }
        }
    }

    private double _pendingRotation;

    /// <summary>把指针换算回图片未旋转时的坐标系，旋转过的图片也能正确拉伸。</summary>
    private Point SelectSpace(Point position)
    {
        if (_selectedImage is null || Math.Abs(_gestureImageAngle) < 0.01) return position;
        var center = Center(_gestureImageBounds);
        double rad = -_gestureImageAngle * Math.PI / 180;
        double dx = position.X - center.X, dy = position.Y - center.Y;
        return new Point(
            center.X + dx * Math.Cos(rad) - dy * Math.Sin(rad),
            center.Y + dx * Math.Sin(rad) + dy * Math.Cos(rad));
    }

    /// <summary>缩放系数：角手柄双向、边手柄单向，最小保留 6% 避免翻面。</summary>
    private (double ScaleX, double ScaleY, Point Anchor) ScaleFactors(Point position)
    {
        var rect = _gestureBounds;
        var local = SelectSpace(position);
        Point anchor = _activeHandle switch
        {
            "nw" => new Point(rect.Right, rect.Bottom),
            "ne" => new Point(rect.Left, rect.Bottom),
            "se" => new Point(rect.Left, rect.Top),
            "sw" => new Point(rect.Right, rect.Top),
            "n" => new Point(rect.X, rect.Bottom),
            "s" => new Point(rect.X, rect.Top),
            "e" => new Point(rect.Left, rect.Y),
            _ => new Point(rect.Right, rect.Y)
        };
        bool horizontal = _activeHandle is not ("n" or "s");
        bool vertical = _activeHandle is not ("e" or "w");
        double startX = _gestureStartLocal.X - anchor.X, startY = _gestureStartLocal.Y - anchor.Y;
        double scaleX = horizontal && Math.Abs(startX) > 2 ? (local.X - anchor.X) / startX : 1;
        double scaleY = vertical && Math.Abs(startY) > 2 ? (local.Y - anchor.Y) / startY : 1;
        return (Math.Clamp(scaleX, 0.06, 12), Math.Clamp(scaleY, 0.06, 12), anchor);
    }

    private static double AngleOf(Point center, Point p)
        => Math.Atan2(p.Y - center.Y, p.X - center.X) * 180 / Math.PI;

    private void UpdateBandVisual()
    {
        if (_bandVisual is null)
        {
            _bandVisual = new Rectangle
            {
                Stroke = AccentBrush,
                StrokeThickness = 1.2,
                StrokeDashArray = [3, 2],
                Fill = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                IsHitTestVisible = false
            };
            SelectionLayer.Children.Add(_bandVisual);
        }
        var rect = RectFrom(_gestureStart, _bandEnd);
        _bandVisual.Width = rect.Width;
        _bandVisual.Height = rect.Height;
        Canvas.SetLeft(_bandVisual, rect.X);
        Canvas.SetTop(_bandVisual, rect.Y);
    }

    private static Rect RectFrom(Point a, Point b) => new(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private static bool Intersects(Rect a, Rect b)
        => a.Left <= b.Right && b.Left <= a.Right && a.Top <= b.Bottom && b.Top <= a.Bottom;

    private void ApplyLiveMatrix(Matrix matrix)
    {
        foreach (var stroke in _selection)
        {
            stroke.Visual.RenderTransform = new MatrixTransform { Matrix = matrix };
            if (stroke.HiddenVisual is { } hidden) hidden.RenderTransform = new MatrixTransform { Matrix = matrix };
        }
    }

    private void FinishSelectGesture()
    {
        var gesture = _selectGesture;
        _selectGesture = SelectGesture.None;
        _activeHandle = "";
        if (gesture == SelectGesture.Band)
        {
            if (_bandVisual is not null)
            {
                SelectionLayer.Children.Remove(_bandVisual);
                _bandVisual = null;
            }
            SelectInBand(RectFrom(_gestureStart, _bandEnd));
            return;
        }

        // 笔迹的变换在松手时烘焙进点坐标，图片已经实时改好
        if (_selection.Count > 0 && gesture is SelectGesture.Move or SelectGesture.Scale or SelectGesture.Rotate)
        {
            if (gesture == SelectGesture.Move)
            {
                double dx = _lastPointer.X - _gestureStart.X, dy = _lastPointer.Y - _gestureStart.Y;
                BakeStrokes(new Matrix { M11 = 1, M22 = 1, OffsetX = dx, OffsetY = dy });
            }
            else if (gesture == SelectGesture.Scale)
            {
                var (scaleX, scaleY, anchor) = ScaleFactors(_lastPointer);
                BakeStrokes(new Matrix
                {
                    M11 = scaleX,
                    M22 = scaleY,
                    OffsetX = anchor.X * (1 - scaleX),
                    OffsetY = anchor.Y * (1 - scaleY)
                });
            }
            else
            {
                var center = Center(_gestureBounds);
                double delta = AngleOf(center, SelectSpace(_lastPointer)) - AngleOf(center, _gestureStartLocal);
                BakeStrokes(RotateMatrix(center, delta));
            }
            foreach (var stroke in _selection)
            {
                stroke.Visual.RenderTransform = null;
                if (stroke.HiddenVisual is { } hidden) hidden.RenderTransform = null;
                RefreshBounds(stroke);
            }
        }

        PushTransformUndo(gesture);
        _pendingRotation = 0;
        RefreshSelectionAdorner();
        RefreshPageOverviewIfVisible();
    }

    private Point _lastPointer;

    private void SelectInBand(Rect band)
    {
        ClearSelection();
        if (band.Width < 2 && band.Height < 2) band = new Rect(band.X - 3, band.Y - 3, 6, 6);

        foreach (var stroke in _strokes)
        {
            var bounds = new Rect(stroke.MinX, stroke.MinY,
                Math.Max(1, stroke.MaxX - stroke.MinX), Math.Max(1, stroke.MaxY - stroke.MinY));
            bool inBand = band.Contains(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2))
                || Intersects(band, bounds);
            if (inBand) _selection.Add(stroke);
        }

        if (_selection.Count == 0)
        {
            foreach (var image in CurrentPage.Images)
            {
                if (!Intersects(band, ImageAabb(image))) continue;
                _selectedImage = image;
                break;
            }
        }
        RefreshSelectionAdorner();
    }

    // ── 变换烘焙 / 快照 / 撤销 ──

    private List<StrokeSnapshot> CaptureSnapshots()
        => _selection.Select(stroke => new StrokeSnapshot
        {
            Stroke = stroke,
            Points = stroke.Points.ToArray(),
            Hidden = stroke.HiddenPoints.ToArray(),
            HalfWidths = stroke.HalfWidths.ToArray(),
            VisibleThickness = stroke.Visual is Polyline visible ? visible.StrokeThickness : 0,
            HiddenThickness = stroke.HiddenVisual is Polyline hidden ? hidden.StrokeThickness : 0
        }).ToList();

    private void PushTransformUndo(SelectGesture gesture)
    {
        if (gesture is not (SelectGesture.Move or SelectGesture.Scale or SelectGesture.Rotate)) return;
        if (_gestureSnapshots.Count == 0 && _selectedImage is null) return;

        var before = _gestureSnapshots;
        var after = CaptureSnapshots();
        var imageBefore = _selectedImage is null
            ? null
            : new ImageSnapshot(_selectedImage, _gestureImageBounds, _gestureImageAngle);
        var imageAfter = _selectedImage is null
            ? null
            : new ImageSnapshot(_selectedImage, _selectedImage.Bounds, _selectedImage.Angle);
        _gestureSnapshots = [];
        if (before.Count == 0 && imageBefore is null) return;
        // 只是点选没有实际变换：不写进历史
        if (SameSnapshots(before, after) && SameImage(imageBefore, imageAfter)) return;

        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var snapshot in before) RestoreSnapshot(snapshot);
                if (imageBefore is not null) RestoreImage(imageBefore);
                RefreshSelectionAdorner();
            },
            () =>
            {
                foreach (var snapshot in after) RestoreSnapshot(snapshot);
                if (imageAfter is not null) RestoreImage(imageAfter);
                RefreshSelectionAdorner();
            }));
        UpdateHistoryButtons();
    }

    private sealed record ImageSnapshot(BoardImage Image, Rect Bounds, double Angle);

    private static bool SameSnapshots(List<StrokeSnapshot> before, List<StrokeSnapshot> after)
    {
        if (before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
        {
            if (!before[i].Points.SequenceEqual(after[i].Points)) return false;
            if (!before[i].HalfWidths.SequenceEqual(after[i].HalfWidths)) return false;
        }
        return true;
    }

    private static bool SameImage(ImageSnapshot? before, ImageSnapshot? after)
    {
        if (before is null || after is null) return before is null && after is null;
        return before.Bounds.Equals(after.Bounds) && Math.Abs(before.Angle - after.Angle) < 0.01;
    }

    private static void RestoreImage(ImageSnapshot snapshot)
    {
        snapshot.Image.Bounds = snapshot.Bounds;
        snapshot.Image.Angle = snapshot.Angle;
        ApplyImageBounds(snapshot.Image);
    }

    private static void RestoreSnapshot(StrokeSnapshot snapshot)
    {
        var stroke = snapshot.Stroke;
        stroke.Points.Clear();
        stroke.Points.AddRange(snapshot.Points);
        stroke.HiddenPoints.Clear();
        stroke.HiddenPoints.AddRange(snapshot.Hidden);
        stroke.HalfWidths.Clear();
        stroke.HalfWidths.AddRange(snapshot.HalfWidths);
        if (stroke.Visual is Polyline visible && snapshot.VisibleThickness > 0)
            visible.StrokeThickness = snapshot.VisibleThickness;
        if (stroke.HiddenVisual is Polyline hidden && snapshot.HiddenThickness > 0)
            hidden.StrokeThickness = snapshot.HiddenThickness;
        RebuildStrokeGeometry(stroke, unitScale: true);
    }

    /// <summary>把矩阵烘焙进点坐标；软笔的半宽按缩放比例一起放大。</summary>
    private void BakeStrokes(Matrix matrix)
    {
        double scale = Math.Sqrt(Math.Abs(matrix.M11 * matrix.M22 - matrix.M12 * matrix.M21));
        if (scale <= 0 || double.IsNaN(scale)) scale = 1;
        foreach (var stroke in _selection)
        {
            for (int i = 0; i < stroke.Points.Count; i++) stroke.Points[i] = ApplyMatrix(matrix, stroke.Points[i]);
            for (int i = 0; i < stroke.HiddenPoints.Count; i++)
                stroke.HiddenPoints[i] = ApplyMatrix(matrix, stroke.HiddenPoints[i]);
            RebuildStrokeGeometry(stroke, unitScale: false, scale: scale);
        }
    }

    /// <summary>按当前点集合重建视觉；unitScale 表示点已经是原样恢复。</summary>
    private static void RebuildStrokeGeometry(BoardStroke stroke, bool unitScale, double scale = 1)
    {
        if (!unitScale && Math.Abs(scale - 1) > 0.001)
        {
            for (int i = 0; i < stroke.HalfWidths.Count; i++) stroke.HalfWidths[i] *= scale;
            if (stroke.Visual is Polyline visible)
                visible.StrokeThickness = Math.Max(0.6, visible.StrokeThickness * scale);
            if (stroke.HiddenVisual is Polyline hiddenLine)
                hiddenLine.StrokeThickness = Math.Max(0.6, hiddenLine.StrokeThickness * scale);
        }

        if (stroke.Visual is Polyline line)
        {
            line.Points.Clear();
            foreach (var point in stroke.Points) line.Points.Add(point);
            if (line.StrokeThickness <= 0) line.StrokeThickness = stroke.BaseThickness;
        }
        else RebuildSoftInk(stroke);

        if (stroke.HiddenVisual is Polyline hiddenVisual)
        {
            hiddenVisual.Points.Clear();
            foreach (var point in stroke.HiddenPoints) hiddenVisual.Points.Add(point);
        }
        RefreshBounds(stroke);
    }

    private static Point ApplyMatrix(Matrix matrix, Point p)
        => new(p.X * matrix.M11 + p.Y * matrix.M21 + matrix.OffsetX,
            p.X * matrix.M12 + p.Y * matrix.M22 + matrix.OffsetY);

    private static Matrix RotateMatrix(Point center, double degrees)
    {
        double rad = degrees * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        return new Matrix
        {
            M11 = cos,
            M12 = sin,
            M21 = -sin,
            M22 = cos,
            OffsetX = center.X - center.X * cos + center.Y * sin,
            OffsetY = center.Y - center.X * sin - center.Y * cos
        };
    }

    // ── 复制粘贴 / 删除 ──

    private void CopySelection()
    {
        if (_selection.Count == 0) return;
        _clipboard.Clear();
        foreach (var stroke in _selection) _clipboard.Add(CloneStroke(stroke));
    }

    /// <summary>克隆当前选择：复制一份并偏移若干像素，克隆体保持选中可直接拖走。</summary>
    private void CloneSelection()
    {
        if (_selectedImage is { } image)
        {
            CloneImage(image);
            return;
        }
        if (_selection.Count == 0) return;
        FinishAllSessions();
        var added = new List<BoardStroke>();
        foreach (var source in _selection)
        {
            var clone = CloneStroke(source);
            for (int i = 0; i < clone.Points.Count; i++)
                clone.Points[i] = new Point(clone.Points[i].X + CloneOffset, clone.Points[i].Y + CloneOffset);
            for (int i = 0; i < clone.HiddenPoints.Count; i++)
                clone.HiddenPoints[i] = new Point(clone.HiddenPoints[i].X + CloneOffset, clone.HiddenPoints[i].Y + CloneOffset);
            RebuildStrokeGeometry(clone, unitScale: true);
            InkLayer.Children.Add(clone.Visual);
            if (clone.HiddenVisual is { } hidden) InkLayer.Children.Add(hidden);
            _strokes.Add(clone);
            added.Add(clone);
        }
        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var stroke in added) DetachStroke(stroke);
                ClearSelection();
            },
            () =>
            {
                foreach (var stroke in added) AttachStroke(stroke);
                ClearSelection();
                _selection.AddRange(added);
                RefreshSelectionAdorner();
            }));
        UpdateHistoryButtons();
        ClearSelection();
        _selection.AddRange(added);
        RefreshSelectionAdorner();
        RefreshPageOverviewIfVisible();
    }

    /// <summary>克隆图片对象：同源图片、同角度，位置沿对角线偏移。</summary>
    private void CloneImage(BoardImage source)
    {
        var visual = new Image
        {
            Source = source.Visual.Source,
            Width = source.Bounds.Width,
            Height = source.Bounds.Height,
            Stretch = source.Visual.Stretch,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var clone = new BoardImage
        {
            Visual = visual,
            Bounds = new Rect(source.Bounds.X + CloneOffset, source.Bounds.Y + CloneOffset,
                source.Bounds.Width, source.Bounds.Height),
            Angle = source.Angle,
            SourcePath = source.SourcePath
        };
        ApplyImageBounds(clone);
        InkLayer.Children.Add(visual);
        CurrentPage.Images.Add(clone);

        _redo.Clear();
        _undo.Push(new EditAction(() => DetachImage(clone), () => AttachImage(clone)));
        UpdateHistoryButtons();
        SelectImage(clone);
        RefreshPageOverviewIfVisible();
    }

    private void PasteClipboard()
    {
        if (_clipboard.Count == 0) return;
        FinishAllSessions();
        var added = new List<BoardStroke>();
        foreach (var source in _clipboard)
        {
            var clone = CloneStroke(source);
            for (int i = 0; i < clone.Points.Count; i++)
                clone.Points[i] = new Point(clone.Points[i].X + 24, clone.Points[i].Y + 24);
            for (int i = 0; i < clone.HiddenPoints.Count; i++)
                clone.HiddenPoints[i] = new Point(clone.HiddenPoints[i].X + 24, clone.HiddenPoints[i].Y + 24);
            RebuildStrokeGeometry(clone, unitScale: true);
            InkLayer.Children.Add(clone.Visual);
            if (clone.HiddenVisual is { } hidden) InkLayer.Children.Add(hidden);
            _strokes.Add(clone);
            added.Add(clone);
        }
        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var stroke in added) DetachStroke(stroke);
                ClearSelection();
            },
            () =>
            {
                foreach (var stroke in added) AttachStroke(stroke);
                ClearSelection();
                _selection.AddRange(added);
                RefreshSelectionAdorner();
            }));
        UpdateHistoryButtons();
        ClearSelection();
        _selection.AddRange(added);
        RefreshSelectionAdorner();
        RefreshPageOverviewIfVisible();
    }

    private static BoardStroke CloneStroke(BoardStroke source)
    {
        var brush = new SolidColorBrush(source.Color);
        Polyline? sourceLine = source.Visual as Polyline;
        Shape visual = sourceLine is not null
            ? new Polyline
            {
                Stroke = sourceLine.Stroke,
                StrokeThickness = sourceLine.StrokeThickness,
                StrokeLineJoin = sourceLine.StrokeLineJoin,
                StrokeStartLineCap = sourceLine.StrokeStartLineCap,
                StrokeEndLineCap = sourceLine.StrokeEndLineCap,
                Opacity = sourceLine.Opacity,
                IsHitTestVisible = false
            }
            : new Path { Fill = brush, IsHitTestVisible = false };
        // 虚线样式不能整份复用同一个 DoubleCollection（XAML 集合只能属于一个元素），逐项复制
        if (visual is Polyline lineVisual) CopyDashArray(sourceLine, lineVisual);

        var clone = new BoardStroke
        {
            Visual = visual,
            BaseThickness = source.BaseThickness,
            Kind = source.Kind,
            Color = source.Color,
            Shape = source.Shape,
            LineStyle = source.LineStyle
        };
        clone.Points.AddRange(source.Points);
        clone.HalfWidths.AddRange(source.HalfWidths);
        clone.HiddenPoints.AddRange(source.HiddenPoints);
        RefreshBounds(clone);

        if (source.HiddenVisual is Polyline sourceHidden)
        {
            var hidden = new Polyline
            {
                Stroke = sourceHidden.Stroke,
                StrokeThickness = sourceHidden.StrokeThickness,
                StrokeLineJoin = sourceHidden.StrokeLineJoin,
                IsHitTestVisible = false
            };
            CopyDashArray(sourceHidden, hidden);
            clone.HiddenVisual = hidden;
        }
        RebuildStrokeGeometry(clone, unitScale: true);
        return clone;
    }

    /// <summary>把虚线样式逐项复制到新折线上，避免共享集合引发参数异常。</summary>
    private static void CopyDashArray(Polyline? source, Polyline target)
    {
        if (source?.StrokeDashArray is not { Count: > 0 } dash) return;
        var copy = new DoubleCollection();
        foreach (double value in dash) copy.Add(value);
        target.StrokeDashArray = copy;
    }

    private void DeleteSelection()
    {
        if (_selectedImage is { } image)
        {
            DetachImage(image);
            _redo.Clear();
            _undo.Push(new EditAction(() => AttachImage(image), () => DetachImage(image)));
            UpdateHistoryButtons();
            RefreshPageOverviewIfVisible();
            return;
        }
        if (_selection.Count == 0) return;

        var removed = _selection.ToList();
        var removedIndex = removed
            .Select(stroke => (stroke, index: _strokes.IndexOf(stroke)))
            .OrderBy(item => item.index)
            .ToList();
        foreach (var stroke in removed) DetachStroke(stroke);
        ClearSelection();
        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var (stroke, index) in removedIndex) AttachStrokeAt(stroke, index);
            },
            () =>
            {
                foreach (var stroke in removed) DetachStroke(stroke);
                ClearSelection();
            }));
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }
}
