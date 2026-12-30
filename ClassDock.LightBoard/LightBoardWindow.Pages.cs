using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ClassDock;

public sealed partial class LightBoardWindow
{
    /// <summary>每页独立保存笔迹和撤销/重做栈；页面仅存在于本次白板会话。</summary>
    private sealed class BoardPage
    {
        public List<BoardStroke> Strokes { get; } = [];
        public List<BoardImage> Images { get; } = [];
        public Stack<EditAction> Undo { get; } = [];
        public Stack<EditAction> Redo { get; } = [];
    }

    private readonly List<BoardPage> _pages = [];
    private int _currentPageIndex;

    private BoardPage CurrentPage => _pages[_currentPageIndex];
    private List<BoardStroke> _strokes => CurrentPage.Strokes;
    private Stack<EditAction> _undo => CurrentPage.Undo;
    private Stack<EditAction> _redo => CurrentPage.Redo;

    private void OnPreviousPageClick(object sender, RoutedEventArgs e)
        => SwitchToPage(_currentPageIndex - 1);

    private void OnAddPageClick(object sender, RoutedEventArgs e)
    {
        FinishAllSessions();
        _pages.Insert(_currentPageIndex + 1, new BoardPage());
        _currentPageIndex++;
        LoadCurrentPage();
        RefreshPageIndicators();
        RefreshPageOverviewIfVisible();
    }

    private void SwitchToPage(int index)
    {
        if (index < 0 || index >= _pages.Count || index == _currentPageIndex) return;
        CancelPendingShape();
        FinishAllSessions();
        _currentPageIndex = index;
        LoadCurrentPage();
        RefreshPageIndicators();
        RefreshPageOverviewIfVisible();
    }

    private void LoadCurrentPage()
    {
        ClearSelection();
        InkLayer.Children.Clear();
        LaserLayer.Children.Clear();
        _laserStrokes.Clear();
        foreach (var stroke in CurrentPage.Strokes)
        {
            InkLayer.Children.Add(stroke.Visual);
            if (stroke.HiddenVisual is { } hidden) InkLayer.Children.Add(hidden);
        }
        foreach (var image in CurrentPage.Images) InkLayer.Children.Add(image.Visual);
    }

    private void RefreshPageIndicators()
    {
        string current = (_currentPageIndex + 1).ToString();
        string total = $"/ {_pages.Count}";
        LeftPageText.Text = current;
        RightPageText.Text = current;
        LeftTotalText.Text = total;
        RightTotalText.Text = total;
        LeftPreviousButton.IsEnabled = _currentPageIndex > 0;
        RightPreviousButton.IsEnabled = _currentPageIndex > 0;
        UpdateHistoryButtons();
    }

    private void OnPageOverviewClick(object sender, RoutedEventArgs e)
    {
        if (PageOverview.Visibility == Visibility.Visible) HidePageOverview();
        else ShowPageOverview();
    }

    private void ShowPageOverview()
    {
        CancelPendingShape();
        FinishAllSessions();
        HidePenPanel();
        HideEraserPanel();
        HideShapesPanel();
        RebuildPageOverview();
        PageOverview.Visibility = Visibility.Visible;
    }

    private void HidePageOverview()
    {
        if (PageOverview is null) return;
        PageOverview.Visibility = Visibility.Collapsed;
        PageList.Items.Clear();
    }

    private void OnClosePageOverviewClick(object sender, RoutedEventArgs e) => HidePageOverview();

    private void RefreshPageOverviewIfVisible()
    {
        if (PageOverview is not null && PageOverview.Visibility == Visibility.Visible) RebuildPageOverview();
    }

    /// <summary>以横向 ListView 呈现页面卡片，点击预览切换，删除按钮不会触发切换。</summary>
    private void RebuildPageOverview()
    {
        PageList.Items.Clear();
        ListViewItem? currentItem = null;
        double width = Math.Max(1, InkLayer.ActualWidth);
        double height = Math.Max(1, InkLayer.ActualHeight);
        if (width <= 1 || height <= 1)
        {
            width = 1600;
            height = 900;
        }

        for (int i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            int pageIndex = i;
            var item = new ListViewItem
            {
                Width = 224,
                Height = 158,
                Margin = new Thickness(4),
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var preview = new Grid
            {
                Width = width,
                Height = height,
                Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x10, 0x3F, 0x36))
            };
            foreach (var stroke in page.Strokes)
            {
                preview.Children.Add(CloneStrokeVisual(stroke.Visual));
                if (stroke.HiddenVisual is { } hidden) preview.Children.Add(CloneStrokeVisual(hidden));
            }
            foreach (var image in page.Images)
            {
                preview.Children.Add(new Image
                {
                    Source = image.Visual.Source,
                    Width = image.Bounds.Width,
                    Height = image.Bounds.Height,
                    Stretch = Stretch.Fill,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(image.Bounds.X, image.Bounds.Y, 0, 0),
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform { Angle = image.Angle }
                });
            }

            var previewBorder = new Border
            {
                Width = 212,
                Height = 120,
                Background = preview.Background,
                BorderBrush = i == _currentPageIndex
                    ? AccentBrush
                    : new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(i == _currentPageIndex ? 2 : 1),
                CornerRadius = new CornerRadius(6),
                Child = new Viewbox { Stretch = Stretch.Uniform, Child = preview }
            };
            var previewButton = new Button
            {
                MinWidth = 0,
                MinHeight = 0,
                Margin = new Thickness(0, 0, 0, 4),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = previewBorder
            };
            ToolTipService.SetToolTip(previewButton, $"切换到第 {pageIndex + 1} 页");
            previewButton.Click += (_, _) =>
            {
                HidePageOverview();
                SwitchToPage(pageIndex);
            };
            layout.Children.Add(previewButton);

            var caption = new Grid { Height = 30 };
            caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Text = i == _currentPageIndex ? $"第 {i + 1} 页 · 当前" : $"第 {i + 1} 页"
            };
            caption.Children.Add(title);

            var delete = new Button
            {
                Width = 30,
                Height = 28,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                IsEnabled = _pages.Count > 1,
                Content = new FluentIcons.WinUI.SymbolIcon
                {
                    IconVariant = FluentIcons.Common.IconVariant.Regular,
                    Symbol = FluentIcons.Common.Symbol.Delete,
                    FontSize = 14
                }
            };
            Grid.SetColumn(delete, 1);
            ToolTipService.SetToolTip(delete, _pages.Count > 1 ? "删除此页" : "至少保留一页");
            delete.Click += (_, _) => DeletePage(page);
            caption.Children.Add(delete);
            Grid.SetRow(caption, 1);
            layout.Children.Add(caption);

            item.Content = layout;
            PageList.Items.Add(item);
            if (i == _currentPageIndex) currentItem = item;
        }

        if (currentItem is not null) PageList.ScrollIntoView(currentItem);
    }

    private void DeletePage(BoardPage page)
    {
        if (_pages.Count <= 1) return;
        int index = _pages.IndexOf(page);
        if (index < 0) return;

        if (index == _currentPageIndex) FinishAllSessions();
        _pages.RemoveAt(index);
        if (index == _currentPageIndex)
        {
            _currentPageIndex = Math.Min(index, _pages.Count - 1);
            LoadCurrentPage();
        }
        else if (index < _currentPageIndex)
        {
            _currentPageIndex--;
        }

        RefreshPageIndicators();
        RebuildPageOverview();
    }

    /// <summary>缩略图使用独立视觉副本，避免把当前画布元素重新父级化。</summary>
    private static Shape CloneStrokeVisual(Shape source)
    {
        if (source is Polyline line)
        {
            var clone = new Polyline
            {
                Stroke = line.Stroke,
                StrokeThickness = line.StrokeThickness,
                StrokeDashArray = line.StrokeDashArray,
                StrokeLineJoin = line.StrokeLineJoin,
                StrokeStartLineCap = line.StrokeStartLineCap,
                StrokeEndLineCap = line.StrokeEndLineCap,
                Opacity = line.Opacity,
                Stretch = Stretch.None,
                IsHitTestVisible = false
            };
            foreach (Point point in line.Points) clone.Points.Add(point);
            return clone;
        }

        var path = (Path)source;
        return new Path
        {
            Data = path.Data,
            Fill = path.Fill,
            Opacity = path.Opacity,
            Stretch = Stretch.None,
            IsHitTestVisible = false
        };
    }
}
