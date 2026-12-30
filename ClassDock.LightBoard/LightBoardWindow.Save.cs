using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace ClassDock;

/// <summary>
/// 白板空间文件 (.cws) 保存：ZIP 容器，内含 manifest / canvas / strokes / objects / assets。
/// 页面按图层分片保存（layer_001 = 第 1 页），图片以 objects + assets 相对路径引用。
/// </summary>
public sealed partial class LightBoardWindow
{
    private const string CwsFormatVersion = "1.0.0";

    private static readonly JsonSerializerOptions CwsJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record CwsManifest(
        string FormatVersion, string Generator, string CreatedAt, string ModifiedAt, bool HasAssets);

    private sealed record CwsWindowState(double X, double Y, double Width, double Height, bool IsTopmost);

    private sealed record CwsCanvasSettings(
        string BackgroundType, string BackgroundColor, string GridColor, double ZoomFactor);

    private sealed record CwsCanvas(CwsWindowState WindowState, CwsCanvasSettings CanvasSettings);

    private sealed record CwsPoint(double X, double Y);

    private sealed record CwsStroke(
        string StrokeId, string ToolType, string Color, double Thickness, List<CwsPoint> Points,
        int Page, string? ShapeKind = null, string? LineStyle = null, bool Hidden = false);

    private sealed record CwsLayer(int LayerId, bool IsVisible, double Opacity, List<CwsStroke> Strokes);

    private sealed record CwsBounds(double X, double Y, double Width, double Height);

    private sealed record CwsObject(
        string ObjectId, string Type, CwsBounds Bounds, Dictionary<string, object?> Properties);

    private void OnSaveSpaceClick(object sender, RoutedEventArgs e)
    {
        FinishAllSessions();
        try
        {
            string path = SaveWhiteboardSpace();
            AppToast.Show("白板空间已保存", path);
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            AppToast.Show("保存白板空间失败", ex.Message);
        }
    }

    /// <summary>把当前白板写进 data\Saves\WhiteboardSpaces\白板空间_时间戳.cws。</summary>
    private string SaveWhiteboardSpace()
    {
        Directory.CreateDirectory(AppPaths.WhiteboardSpacesDir);
        string path = Path.Combine(AppPaths.WhiteboardSpacesDir, $"白板空间_{DateTime.Now:yyyyMMdd_HHmmss}.cws");
        if (File.Exists(path)) File.Delete(path);

        string stamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var assets = new List<(string Entry, string SourcePath)>();

        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        WriteJson(archive, "manifest.json", new CwsManifest(
            CwsFormatVersion, $"ClassDock {AppInfo.Version}", stamp, stamp, CurrentPage.Images.Count > 0));

        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        WriteJson(archive, "canvas.json", new CwsCanvas(
            new CwsWindowState(
                Math.Round(position.X / scale, 1), Math.Round(position.Y / scale, 1),
                Math.Round(size.Width / scale, 1), Math.Round(size.Height / scale, 1), true),
            new CwsCanvasSettings(
                _backgroundStyle == BoardBackgroundStyle.Blank ? "Solid" : _backgroundStyle.ToString(),
                ToHex(_boardBackground), ToHex(MajorGridBrush.Color), 1.0)));

        for (int pageIndex = 0; pageIndex < _pages.Count; pageIndex++)
        {
            var page = _pages[pageIndex];
            var strokes = new List<CwsStroke>();
            int index = 0;
            foreach (var stroke in page.Strokes)
            {
                strokes.Add(ToCwsStroke(stroke, pageIndex + 1, ref index, hidden: false));
                if (stroke.HiddenPoints.Count > 1)
                    strokes.Add(ToCwsHiddenStroke(stroke, pageIndex + 1, ref index));
            }
            WriteJson(archive, $"strokes/layer_{pageIndex + 1:000}.json",
                new CwsLayer(pageIndex + 1, true, 1.0, strokes));
        }

        int objectIndex = 0;
        for (int pageIndex = 0; pageIndex < _pages.Count; pageIndex++)
        {
            foreach (var image in _pages[pageIndex].Images)
            {
                objectIndex++;
                string? assetEntry = null;
                if (!string.IsNullOrEmpty(image.SourcePath) && File.Exists(image.SourcePath))
                {
                    string extension = Path.GetExtension(image.SourcePath);
                    assetEntry = $"assets/img_{DateTime.Now:yyyyMMdd_HHmmss}_{objectIndex:00}{extension}";
                    assets.Add((assetEntry, image.SourcePath));
                }
                WriteJson(archive, $"objects/obj_{objectIndex:000}.json", new CwsObject(
                    $"obj_{objectIndex:000}", "Image",
                    new CwsBounds(
                        Math.Round(image.Bounds.X, 2), Math.Round(image.Bounds.Y, 2),
                        Math.Round(image.Bounds.Width, 2), Math.Round(image.Bounds.Height, 2)),
                    new Dictionary<string, object?>
                    {
                        ["page"] = pageIndex + 1,
                        ["assetPath"] = assetEntry is null ? null : $"../{assetEntry}",
                        ["rotation"] = Math.Round(image.Angle, 2),
                        ["strokeColor"] = null
                    }));
            }
        }

        foreach (var (entry, sourcePath) in assets)
        {
            var zipEntry = archive.CreateEntry(entry, CompressionLevel.Optimal);
            using var entryStream = zipEntry.Open();
            using var fileStream = File.OpenRead(sourcePath);
            fileStream.CopyTo(entryStream);
        }

        return path;
    }

    private static CwsStroke ToCwsStroke(BoardStroke stroke, int page, ref int index, bool hidden)
    {
        index++;
        return new CwsStroke(
            $"s_{page:000}_{index:0000}",
            stroke.Shape != ShapeKind.None ? "Shape" : stroke.Kind == PenKind.Highlighter ? "Highlighter" : "Pen",
            ToHex(stroke.Color),
            Math.Round(stroke.BaseThickness, 2),
            stroke.Points.Select(p => new CwsPoint(Math.Round(p.X, 2), Math.Round(p.Y, 2))).ToList(),
            page,
            stroke.Shape == ShapeKind.None ? null : stroke.Shape.ToString(),
            stroke.LineStyle.ToString(),
            hidden);
    }

    private static CwsStroke ToCwsHiddenStroke(BoardStroke stroke, int page, ref int index)
    {
        index++;
        return new CwsStroke(
            $"s_{page:000}_{index:0000}",
            "Shape",
            ToHex(stroke.Color),
            Math.Round(stroke.BaseThickness, 2),
            stroke.HiddenPoints.Select(p => new CwsPoint(Math.Round(p.X, 2), Math.Round(p.Y, 2))).ToList(),
            page,
            stroke.Shape.ToString(),
            "Dash",
            true);
    }

    private static void WriteJson(ZipArchive archive, string entryName, object value)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var entryStream = entry.Open();
        using var writer = new StreamWriter(entryStream, new UTF8Encoding(false));
        writer.Write(JsonSerializer.Serialize(value, value.GetType(), CwsJson));
    }

    private static string ToHex(Windows.UI.Color color)
        => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
