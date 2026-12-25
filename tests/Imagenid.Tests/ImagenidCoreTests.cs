using System.IO;
using Imagenid.Core.Assets;
using Imagenid.Core.BackgroundRemoval;
using Imagenid.Core.Export;
using Imagenid.Core.Geometry;
using Imagenid.Core.History;
using Imagenid.Core.Model;
using Imagenid.Core.Rendering;
using Imagenid.Core.Serialization;
using Imagenid.Core.Storage;
using SkiaSharp;
using Xunit;

namespace Imagenid.Tests;

public class ImagenidCoreTests
{
    [Fact]
    public void UndoRedo_RestoresAndCoalescesCorrectly()
    {
        var doc = ProjectDocument.CreateDefault();
        var history = new UndoRedoManager();
        history.Reset(doc);

        var t = (TextObject)doc.Objects.First(o => o is TextObject);
        t.Text = "First";
        history.Record(doc, "Edit text 1", "text");
        t.Text = "Second";
        history.Record(doc, "Edit text 2", "text"); // should coalesce!

        Assert.Equal(1, history.UndoCount);
        var undone = history.Undo(doc)!;
        Assert.NotEqual("Second", ((TextObject)undone.Objects.First(o => o is TextObject)).Text);

        var redone = history.Redo(undone)!;
        Assert.Equal("Second", ((TextObject)redone.Objects.First(o => o is TextObject)).Text);
    }

    [Fact]
    public void AllShapeKinds_BuildValidNonEmptyPaths()
    {
        var bounds = SKRect.Create(10, 10, 200, 160);
        foreach (ShapeKind kind in Enum.GetValues<ShapeKind>())
        {
            var shape = new ShapeObject { Kind = kind };
            if (kind == ShapeKind.CustomBezier)
                shape.CustomBezierPoints = [new(0, 0), new(1, 0.2f), new(0.8f, 1), new(0.1f, 0.8f)];
            using var path = ShapePathBuilder.BuildPath(shape, bounds);
            Assert.False(path.IsEmpty, $"Shape {kind} produced an empty path");
        }
    }

    [Fact]
    public void ProjectSerializer_RoundTripsAllObjectTypesAndAssets()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"imagenid_test_{Guid.NewGuid():N}.imagenid");
        try
        {
            var doc = ProjectDocument.CreateDefault(1280, 720, "RoundTrip Test");
            // Add embedded PNG image
            using var bmp = new SKBitmap(64, 64);
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.CornflowerBlue);
            using var imgData = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100);
            var assetId = doc.AddAsset(imgData.ToArray(), ".png");

            doc.Objects.Add(new ImageObject
            {
                Name = "Photo",
                AssetId = assetId,
                X = 320, Y = 360, Width = 300, Height = 240,
                Adjustments = new ImageAdjustments { Brightness = 12, Contrast = 18, Preset = ImageFilterPreset.Vivid },
                ChromaKey = new ChromaKeySettings { Enabled = true, TargetColor = ColorRgba.White, Tolerance = 20 }
            });
            doc.Objects.Add(new ShapeObject { Kind = ShapeKind.Star, PolygonSides = 6, X = 900, Y = 220, Width = 180, Height = 180 });
            doc.Objects.Add(new StickerObject { StickerId = BuiltInCatalog.Stickers[0].Id, X = 200, Y = 160, Width = 140, Height = 140 });
            doc.Objects.Add(new DrawingObject
            {
                Strokes =
                [
                    new DrawingStroke { Mode = DrawingPenMode.Neon, Color = ColorRgba.FromHex("#00F5D4"), Width = 8, Points = [new(100, 100), new(220, 180), new(340, 120)] }
                ]
            });

            ImagenidProjectSerializer.Save(doc, temp);
            Assert.True(File.Exists(temp));

            var loaded = ImagenidProjectSerializer.Load(temp);
            Assert.Equal("RoundTrip Test", loaded.Metadata.Title);
            Assert.Equal(1280, loaded.Width);
            Assert.Equal(720, loaded.Height);
            Assert.Equal(doc.Objects.Count, loaded.Objects.Count);
            Assert.True(loaded.Assets.ContainsKey(assetId));
            Assert.NotNull(ImagenidProjectSerializer.ReadThumbnail(temp));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    [Fact]
    public void Export_ProducesValidPngJpegAndWebP()
    {
        var doc = ProjectDocument.CreateDefault(1280, 720, "Export Test");
        var png = ProjectExporter.RenderToBytes(doc, new ExportOptions { Format = ExportImageFormat.Png, Width = 1280, Height = 720, TransparentBackground = true });
        var jpg = ProjectExporter.RenderToBytes(doc, new ExportOptions { Format = ExportImageFormat.Jpeg, Width = 640, Height = 360, Quality = 90 });
        var webp = ProjectExporter.RenderToBytes(doc, new ExportOptions { Format = ExportImageFormat.WebP, Width = 640, Height = 360, Quality = 90, TransparentBackground = true });

        Assert.True(png.Length > 1000);
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]); // 'P'

        Assert.True(jpg.Length > 1000);
        Assert.Equal(0xFF, jpg[0]);
        Assert.Equal(0xD8, jpg[1]);

        Assert.True(webp.Length > 500);
        Assert.Equal((byte)'R', webp[0]);
        Assert.Equal((byte)'I', webp[1]);
        Assert.Equal((byte)'F', webp[2]);
        Assert.Equal((byte)'F', webp[3]);

        using var decoded = SKBitmap.Decode(png);
        Assert.Equal(1280, decoded.Width);
        Assert.Equal(720, decoded.Height);
    }

    [Fact]
    public void BackgroundRemover_ChromaKeyAndMaskWork()
    {
        using var src = new SKBitmap(40, 40, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(src))
        {
            c.Clear(new SKColor(0, 255, 0, 255)); // pure green bg
            c.DrawRect(SKRect.Create(12, 12, 16, 16), new SKPaint { Color = SKColors.Crimson });
        }

        using var keyed = BackgroundRemover.ApplyChromaKey(src, new ChromaKeySettings
        {
            Enabled = true,
            TargetColor = new ColorRgba(0, 255, 0),
            Tolerance = 25,
            SmoothEdge = 10
        });

        Assert.Equal(0, keyed.GetPixel(2, 2).Alpha);       // green removed
        Assert.Equal(255, keyed.GetPixel(20, 20).Alpha);   // subject kept

        using var mask = BackgroundRemover.CreateOpaqueMask(40, 40);
        BackgroundRemover.PaintMaskStroke(mask, 20, 20, 20, 20, 5, 0f, erase: true);
        using var masked = BackgroundRemover.ApplyMask(keyed, mask);
        Assert.Equal(0, masked.GetPixel(20, 20).Alpha);    // erased manually
        BackgroundRemover.PaintMaskStroke(mask, 20, 20, 20, 20, 5, 0f, erase: false);
        using var restored = BackgroundRemover.ApplyMask(keyed, mask);
        Assert.Equal(255, restored.GetPixel(20, 20).Alpha); // restored manually
    }

    [Fact]
    public void PerspectiveWarp_SolvesIdentityAndQuad()
    {
        var rect = SKRect.Create(0, 0, 200, 100);
        var id = PerspectiveWarp.ComputeHomography(rect, new PerspectiveQuad());
        var mapped = id.MapPoint(new SKPoint(100, 50));
        Assert.InRange(mapped.X, 99.5f, 100.5f);
        Assert.InRange(mapped.Y, 49.5f, 50.5f);

        var skewed = PerspectiveWarp.ComputeHomography(rect, new PerspectiveQuad
        {
            Enabled = true,
            TopLeft = new(0.15f, 0.05f),
            TopRight = new(0.85f, 0.1f),
            BottomRight = new(1f, 1f),
            BottomLeft = new(0f, 0.95f)
        });
        var tl = skewed.MapPoint(new SKPoint(0, 0));
        Assert.InRange(tl.X, 29f, 31f);
        Assert.InRange(tl.Y, 4f, 6f);
    }

    [Fact]
    public void LocalDatabase_PersistsRecentStylesPrefsAndAutoSave()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"imagenid_db_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new LocalDatabase(dbPath);
            db.SetPreference("theme", "Dark");
            Assert.Equal("Dark", db.GetPreference("theme"));

            db.UpsertRecentProject(new RecentProjectItem(@"C:\Demo\test.imagenid", "Demo", 1080, 1080, [1, 2, 3], DateTime.UtcNow));
            var recents = db.GetRecentProjects();
            Assert.Single(recents);
            Assert.Equal("Demo", recents[0].Title);

            db.SaveTextStyle(new SavedTextStyleItem("s1", "Poster Title", "{}", DateTime.UtcNow));
            Assert.Single(db.GetSavedTextStyles());

            db.UpsertAutoSave(new AutoSaveEntry("d1", "Draft", null, @"C:\Draft.imagenid", DateTime.UtcNow));
            Assert.Single(db.GetAutoSaves());
            db.DeleteAutoSave("d1");
            Assert.Empty(db.GetAutoSaves());
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}
