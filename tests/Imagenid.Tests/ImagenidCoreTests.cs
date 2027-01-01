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

    [Fact]
    public void UndoRedo_RapidCoalesceAndCompactSnapshot_PreservesEndpoints()
    {
        var doc = ProjectDocument.CreateDefault(1280, 720, "Perf Undo Test");
        var history = new UndoRedoManager();
        history.Reset(doc);

        var t = (TextObject)doc.Objects.First(o => o is TextObject);
        var originalText = t.Text;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 1; i <= 50; i++)
        {
            t.Text = $"Tick {i}";
            t.FontSize = 60 + i;
            history.Record(doc, "Adjust text", "slider_tick");
        }
        sw.Stop();

        Assert.Equal(1, history.UndoCount);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"50 coalesced undo snapshots took too long: {sw.ElapsedMilliseconds}ms");

        var undone = history.Undo(doc)!;
        Assert.Equal(originalText, ((TextObject)undone.Objects.First(o => o is TextObject)).Text);

        var redone = history.Redo(undone)!;
        Assert.Equal("Tick 50", ((TextObject)redone.Objects.First(o => o is TextObject)).Text);
    }

    [Fact]
    public void SceneRenderer_RepeatedFramesWithEffectsAndEmoji_DoNotDisposeCachedTypefacesOrLeak()
    {
        var doc = ProjectDocument.CreateDefault(1080, 1080, "Cache Reuse Test");
        doc.Background.IsTransparent = true;
        doc.Objects.Add(new StickerObject { Name = "Star", EmojiText = "⭐", X = 260, Y = 260, Width = 180, Height = 180 });
        doc.Objects.Add(new ShapeObject
        {
            Name = "Box",
            Kind = ShapeKind.RoundedRectangle,
            X = 540, Y = 800, Width = 320, Height = 140,
            Shadow = new ShadowEffect { Enabled = true, BlurRadius = 18, OffsetY = 8 },
            ThreeD = new ThreeDSettings { Enabled = true, Depth = 24 }
        });

        // Add large image to exercise preview mip caching without altering export resolution
        using (var large = new SKBitmap(2200, 1600, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var lc = new SKCanvas(large)) lc.Clear(SKColors.DeepSkyBlue);
            using var enc = SKImage.FromBitmap(large).Encode(SKEncodedImageFormat.Png, 100);
            var assetId = doc.AddAsset(enc.ToArray(), ".png");
            doc.Objects.Add(new ImageObject { Name = "Big", AssetId = assetId, X = 760, Y = 260, Width = 280, Height = 200 });
        }

        using var renderer = new SceneRenderer();
        renderer.SetPreviewMaxDimension(1200);
        var info = new SKImageInfo(540, 540, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);

        // Render 8 consecutive frames (exercises typeface cache, text path cache, blur cache, checkerboard shader, preview mip)
        for (int i = 0; i < 8; i++)
        {
            renderer.RenderDocument(surface.Canvas, doc, new RenderOptions
            {
                IsExport = false,
                InteractiveQuality = i % 2 == 0,
                ShowCheckerboard = true
            });
        }

        // Export must always produce full quality without side effects from interactive frames
        var png = ProjectExporter.RenderToBytes(doc, new ExportOptions
        {
            Format = ExportImageFormat.Png,
            Width = 1080,
            Height = 1080,
            TransparentBackground = true
        });
        Assert.True(png.Length > 2000);
        using var decoded = SKBitmap.Decode(png);
        Assert.Equal(1080, decoded.Width);
        Assert.Equal(1080, decoded.Height);
    }

    [Fact]
    public void SceneRenderer_BenchmarkHeavyScene_InteractiveFasterThanFullAndNoErrors()
    {
        var doc = ProjectDocument.CreateDefault(1080, 1080, "Bench");
        for (int i = 0; i < 6; i++)
        {
            doc.Objects.Add(new TextObject
            {
                Name = $"T{i}",
                Text = $"LAYER {i} 3D STYLE",
                FontSize = 72,
                Bold = true,
                X = 540,
                Y = 140 + i * 140,
                Width = 760,
                Height = 110,
                ThreeD = new ThreeDSettings { Enabled = true, Depth = 28, Quality = 36 },
                Shadow = new ShadowEffect { Enabled = true, BlurRadius = 20, OffsetY = 8 }
            });
        }

        using var renderer = new SceneRenderer();
        var info = new SKImageInfo(960, 720, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);

        // Warm-up
        renderer.RenderDocument(surface.Canvas, doc, new RenderOptions { IsExport = false, InteractiveQuality = false });

        var swFull = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
            renderer.RenderDocument(surface.Canvas, doc, new RenderOptions { IsExport = false, InteractiveQuality = false });
        swFull.Stop();

        var swFast = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
            renderer.RenderDocument(surface.Canvas, doc, new RenderOptions { IsExport = false, InteractiveQuality = true });
        swFast.Stop();

        Assert.True(swFast.ElapsedMilliseconds <= swFull.ElapsedMilliseconds + 150,
            $"Interactive ({swFast.ElapsedMilliseconds}ms) should be faster than or comparable to Full ({swFull.ElapsedMilliseconds}ms)");
    }

    [Fact]
    public void ShapeBooleanOps_UnionSubtractIntersectXor_ProduceValidSvgPath()
    {
        var a = new ShapeObject { Kind = ShapeKind.Circle, X = 200, Y = 200, Width = 140, Height = 140 };
        var b = new ShapeObject { Kind = ShapeKind.Rectangle, X = 250, Y = 200, Width = 140, Height = 100 };

        foreach (BooleanShapeOp op in Enum.GetValues<BooleanShapeOp>())
        {
            var res = ShapeBooleanOps.Combine([a, b], op);
            Assert.NotNull(res);
            Assert.False(string.IsNullOrWhiteSpace(res!.CombinedSvgPathData));
            var bounds = SKRect.Create(res.X - res.Width * 0.5f, res.Y - res.Height * 0.5f, res.Width, res.Height);
            using var path = ShapePathBuilder.BuildPath(res, bounds);
            Assert.False(path.IsEmpty, $"Boolean op {op} rebuilt an empty path");
        }
    }

    [Fact]
    public void MagicResizer_ScalesObjectsFontsAndGuidesProportionally()
    {
        var doc = ProjectDocument.CreateBlank(1000, 1000, "Magic");
        doc.VerticalGuides.Add(500f);
        doc.HorizontalGuides.Add(250f);
        doc.Objects.Add(new TextObject { Text = "Title", X = 500, Y = 500, Width = 400, Height = 100, FontSize = 80 });

        var resized = Imagenid.Core.Layout.MagicResizer.CloneAndReflow(doc, 1920, 1080, "16x9");
        Assert.Equal(1920, resized.Width);
        Assert.Equal(1080, resized.Height);
        Assert.Equal(960f, resized.VerticalGuides[0], 1f);
        Assert.Equal(270f, resized.HorizontalGuides[0], 1f);
        var txt = (TextObject)resized.Objects[0];
        Assert.Equal(960f, txt.X, 1f);
        Assert.Equal(540f, txt.Y, 1f);
        Assert.True(txt.FontSize > 80f);
    }

    [Fact]
    public void Export_ProducesValidIcoAndPdf()
    {
        var doc = ProjectDocument.CreateDefault(512, 512, "Icon PDF Test");
        var ico = ProjectExporter.RenderToBytes(doc, new ExportOptions { Format = ExportImageFormat.Ico, Width = 256, Height = 256, TransparentBackground = true });
        Assert.True(ico.Length > 200);
        Assert.Equal(0, ico[0]);
        Assert.Equal(0, ico[1]);
        Assert.Equal(1, ico[2]); // ICO header type = 1
        Assert.Equal(6, ico[4]); // 6 embedded PNG sizes

        var pdf = ProjectExporter.RenderToBytes(doc, new ExportOptions { Format = ExportImageFormat.Pdf, Width = 512, Height = 512, Dpi = 150 });
        Assert.True(pdf.Length > 500);
        Assert.Equal((byte)'%', pdf[0]);
        Assert.Equal((byte)'P', pdf[1]);
        Assert.Equal((byte)'D', pdf[2]);
        Assert.Equal((byte)'F', pdf[3]);
    }

    [Fact]
    public void LocalDatabase_SupportsRecentColorsCustomGradientsAndDeleteTextStyle()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"imagenid_db2_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new LocalDatabase(dbPath);
            db.SaveTextStyle(new SavedTextStyleItem("st1", "Neon", "{}", DateTime.UtcNow));
            Assert.Single(db.GetSavedTextStyles());
            db.DeleteTextStyle("st1");
            Assert.Empty(db.GetSavedTextStyles());

            db.AddRecentColor("#FF0055");
            db.AddRecentColor("#00AAFF");
            var colors = db.GetRecentColors();
            Assert.Equal(2, colors.Count);
            Assert.Equal("#00AAFF", colors[0]);

            db.SaveCustomGradient(new CustomGradientItem("g1", "Sunset", "{}", DateTime.UtcNow));
            Assert.Single(db.GetCustomGradients());
            db.DeleteCustomGradient("g1");
            Assert.Empty(db.GetCustomGradients());
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void BackgroundRemover_AutoDetectCornerColor_IdentifiesSolidBackdrop()
    {
        using var bmp = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(12, 200, 90, 255));
            c.DrawRect(SKRect.Create(20, 20, 24, 24), new SKPaint { Color = SKColors.Navy });
        }
        var detected = BackgroundRemover.AutoDetectCornerColor(bmp);
        Assert.Equal(12, detected.R);
        Assert.Equal(200, detected.G);
        Assert.Equal(90, detected.B);
    }

    [Fact]
    public void SceneRenderer_RendersNewTextWarpStrikethroughSweepGradientSymmetryAndDuotone()
    {
        var doc = ProjectDocument.CreateBlank(800, 600, "Upgrades Render");
        doc.Background.Fill = new BrushDefinition
        {
            Kind = BrushKind.SweepGradient,
            GradientAngleDegrees = 45,
            Stops = [new(0f, ColorRgba.FromHex("#3B82F6")), new(1f, ColorRgba.FromHex("#EC4899"))]
        };
        doc.VerticalGuides.Add(400);
        doc.Objects.Add(new TextObject
        {
            Text = "WARP TEST",
            X = 400, Y = 180, Width = 500, Height = 90, FontSize = 54,
            Strikethrough = true,
            WarpKind = TextWarpKind.Wave,
            Stroke = new StrokeEffect { Enabled = true, Width = 3, Dashed = true, Join = StrokeJoinKind.Miter, Cap = StrokeCapKind.Square }
        });
        doc.Objects.Add(new ShapeObject
        {
            Kind = ShapeKind.RoundedRectangle,
            UsePerCornerRadius = true, CornerTL = 40, CornerTR = 4, CornerBR = 40, CornerBL = 4,
            RingThicknessNormalized = 0.25f,
            X = 400, Y = 360, Width = 220, Height = 120
        });
        doc.Objects.Add(new DrawingObject
        {
            X = 400, Y = 300, Width = 800, Height = 600,
            SymmetryMode = DrawingSymmetryMode.Radial6,
            Strokes =
            [
                new DrawingStroke { Mode = DrawingPenMode.Calligraphy, Width = 6, Points = [new(420, 260), new(480, 220)] },
                new DrawingStroke { Mode = DrawingPenMode.Spray, Width = 10, Points = [new(440, 300), new(460, 310)] },
                new DrawingStroke { Mode = DrawingPenMode.Dotted, Width = 6, Points = [new(400, 200), new(440, 220), new(480, 240)] }
            ]
        });

        using var img = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(img)) c.Clear(SKColors.Gray);
        using var enc = SKImage.FromBitmap(img).Encode(SKEncodedImageFormat.Png, 100);
        var aid = doc.AddAsset(enc.ToArray(), ".png");
        doc.Objects.Add(new ImageObject
        {
            AssetId = aid, X = 120, Y = 480, Width = 120, Height = 120,
            ClipToPrevious = true,
            Adjustments = new ImageAdjustments { DuotoneEnabled = true, Pixelate = 12, Grain = 15, HalftoneEnabled = true }
        });

        var png = ProjectExporter.RenderToBytes(doc, new ExportOptions { Format = ExportImageFormat.Png, Width = 800, Height = 600 });
        Assert.True(png.Length > 1000);
    }

    [Fact]
    public void MagicWand_ContiguousSelectEraseFillAndExtract_Works()
    {
        using var src = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(src))
        {
            c.Clear(new SKColor(10, 120, 240, 255));
            c.DrawRect(SKRect.Create(10, 10, 12, 12), new SKPaint { Color = SKColors.Yellow });
        }

        var sel = Imagenid.Core.Selection.MagicWandSelector.SelectRegion(src, 1, 1, 15, contiguous: true);
        Assert.True(sel.SelectedCount > 800);
        Assert.False(sel.Mask[15 * 32 + 15]); // center yellow excluded

        using var erased = Imagenid.Core.Selection.MagicWandSelector.ApplyErase(src, sel);
        Assert.Equal(0, erased.GetPixel(1, 1).Alpha);
        Assert.Equal(255, erased.GetPixel(15, 15).Alpha);

        using var tinted = Imagenid.Core.Selection.MagicWandSelector.ApplyTintFill(src, sel, ColorRgba.FromHex("#EF4444"), 1f);
        Assert.Equal(239, tinted.GetPixel(1, 1).Red);

        var centerSel = Imagenid.Core.Selection.MagicWandSelector.SelectRegion(src, 15, 15, 10, contiguous: true);
        using var ext = Imagenid.Core.Selection.MagicWandSelector.ExtractSelection(src, centerSel);
        Assert.Equal(12, ext.Width);
        Assert.Equal(12, ext.Height);
    }

    [Fact]
    public void TemplateCatalog_AndFrames_AndBrandKit_AllWork()
    {
        Assert.True(TemplateCatalog.Templates.Count >= 8);
        foreach (var t in TemplateCatalog.Templates)
        {
            var doc = t.Build();
            Assert.True(doc.Objects.Count >= 2);
            var png = ProjectExporter.RenderThumbnailPng(doc, 120);
            Assert.True(png.Length > 200);
        }

        var frame = new FrameObject { Kind = FrameKind.Polaroid, X = 200, Y = 200, Width = 180, Height = 200 };
        var path = ShapePathBuilder.BuildFramePath(frame.Kind, SKRect.Create(110, 100, 180, 200), 20);
        Assert.False(path.IsEmpty);
        path.Dispose();

        var dbPath = Path.Combine(Path.GetTempPath(), $"imagenid_brand_{Guid.NewGuid():N}.db");
        try
        {
            using var db = new LocalDatabase(dbPath);
            db.SaveBrandPalette(new BrandPaletteItem("p1", "Primary", "#0F172A,#38BDF8", DateTime.UtcNow));
            Assert.Single(db.GetBrandPalettes());
            db.DeleteBrandPalette("p1");
            Assert.Empty(db.GetBrandPalettes());
            db.SaveBrandFont(new BrandFontItem("f1", "Segoe UI", DateTime.UtcNow));
            Assert.Single(db.GetBrandFonts());
            db.DeleteBrandFont("f1");
            Assert.Empty(db.GetBrandFonts());
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void SceneRenderer_30LayerSplitRenderAndFastThumbnails_PerformWell()
    {
        var doc = ProjectDocument.CreateBlank(1080, 1080, "30 Layer Bench");
        for (int i = 0; i < 30; i++)
        {
            if (i % 2 == 0)
            {
                doc.Objects.Add(new TextObject
                {
                    Name = $"Text {i}", Text = $"Layer {i}",
                    X = 200 + (i % 5) * 160, Y = 150 + (i / 5) * 150,
                    Width = 220, Height = 80, FontSize = 42,
                    ThreeD = new ThreeDSettings { Enabled = true, Depth = 14 },
                    Shadow = new ShadowEffect { Enabled = true, BlurRadius = 14, OffsetY = 6 }
                });
            }
            else
            {
                doc.Objects.Add(new ShapeObject
                {
                    Name = $"Shape {i}", Kind = ShapeKind.Star,
                    X = 200 + (i % 5) * 160, Y = 150 + (i / 5) * 150,
                    Width = 140, Height = 140,
                    Shadow = new ShadowEffect { Enabled = true, BlurRadius = 12 }
                });
            }
        }

        using var renderer = new SceneRenderer();
        var info = new SKImageInfo(800, 800, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var below = SKSurface.Create(info);
        using var above = SKSurface.Create(info);
        using var frame = SKSurface.Create(info);

        var opts = new RenderOptions { InteractiveQuality = false, IncludeOverlays = false };
        renderer.RenderLayerRange(below.Canvas, doc, 0, 15, true, false, opts);
        renderer.RenderLayerRange(above.Canvas, doc, 16, 30, false, true, opts);
        using var belowImg = below.Snapshot();
        using var aboveImg = above.Snapshot();

        var swDrag = System.Diagnostics.Stopwatch.StartNew();
        for (int f = 0; f < 20; f++)
        {
            frame.Canvas.Clear(SKColors.Transparent);
            frame.Canvas.DrawImage(belowImg, 0, 0);
            renderer.RenderSingleObject(frame.Canvas, doc, doc.Objects[15], new RenderOptions { InteractiveQuality = true, IncludeOverlays = false });
            frame.Canvas.DrawImage(aboveImg, 0, 0);
        }
        swDrag.Stop();
        Assert.True(swDrag.ElapsedMilliseconds < 2000, $"20 split-layer drag frames took {swDrag.ElapsedMilliseconds}ms");

        var swThumbs = System.Diagnostics.Stopwatch.StartNew();
        foreach (var o in doc.Objects)
        {
            var tb = renderer.RenderObjectThumbnailBytes(doc, o, 24);
            Assert.NotNull(tb);
            Assert.True(tb!.Length > 30);
        }
        swThumbs.Stop();
        Assert.True(swThumbs.ElapsedMilliseconds < 2000, $"30 fast thumbnails took {swThumbs.ElapsedMilliseconds}ms");
    }
}
