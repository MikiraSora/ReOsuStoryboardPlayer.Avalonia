using System.Collections.Generic;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Kernel;
using ReOsuStoryboardPlayer.Core.PrimitiveValue;
using SkiaSharp;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class StoryboardSpriteRendererTests
{
    private static SpriteResource Solid(string path, SKColor color, int width = 2)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, 2));
        surface.Canvas.Clear(color);
        return new SpriteResource(path, surface.Snapshot(), s => s.Image.Dispose());
    }

    private static SpriteResource PaddedTile()
    {
        using var surface = SKSurface.Create(new SKImageInfo(16, 12));
        surface.Canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = SKColors.White };
        surface.Canvas.DrawRect(3, 2, 4, 4, paint);
        var tile = new SpriteResource("tile", surface.Snapshot(), s => s.Image.Dispose());
        using var pixels = surface.PeekPixels();
        tile.TrimmedSource = SpriteCoverage.Trim(pixels, tile.Source);
        return tile;
    }

    private static StoryboardObject Sprite(string path, float x, SKColor tint, bool additive = false) => new()
    {
        ImageFilePath = path,
        Postion = new Vector(x, 2),
        Scale = new Vector(1, 1),
        Color = new ByteVec4(tint.Red, tint.Green, tint.Blue, tint.Alpha),
        IsAdditive = additive
    };

    private static StoryboardSprite[] Evaluate(List<StoryboardObject> sprites)
        => sprites.ConvertAll(static sprite => new StoryboardSprite(sprite)).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedAnglesKeepIndividualTransformsAndSkipZeroScales(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["bar"] = Solid("bar", SKColors.White, 6),
            ["other"] = Solid("other", SKColors.Purple)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        var a = Sprite("bar", 6, SKColors.Red);
        var b = Sprite("bar", 16, SKColors.Blue);
        var c = Sprite("bar", 26, SKColors.Lime);
        var zeroX = Sprite("other", 16, SKColors.White, true);
        var zeroY = Sprite("bar", 26, SKColors.White, true);
        zeroX.Scale = new Vector(0, 1);
        zeroY.Scale = new Vector(1, 0);
        a.Rotate = b.Rotate = System.MathF.PI / 2;
        b.Scale = new Vector(2, 2);
        using var renderer = new StoryboardSpriteRenderer(counted, GRBackend.Vulkan);
        using var bitmap = new SKBitmap(32, 12);
        using var canvas = new SKCanvas(bitmap);
        canvas.Translate(0, 4);
        void Draw()
        {
            canvas.Clear(SKColors.Black);
            renderer.Draw(canvas, Evaluate([a, zeroX, b, c, zeroY]), resources,
                StoryboardFilterQuality.Low, false, new SKRect(0, -4, 32, 8));
            Assert.Equal(3, renderer.SpritesDrawn);
            Assert.Equal(1, renderer.AtlasCalls);
        }
        Draw();
        Assert.Equal(SKColors.Red, bitmap.GetPixel(6, 4));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(16, 1));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(24, 6));
        a.Rotate = b.Rotate = 0;
        c.Rotate = -System.MathF.PI / 2;
        Draw();
        Assert.Equal(SKColors.Black, bitmap.GetPixel(6, 4));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(16, 1));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(26, 4));
    }

    [Fact]
    public void BatchesPreserveOrderTintBlendAndFallbackTransforms()
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["red"] = Solid("red", SKColors.Red)
        });
        var objects = new List<StoryboardObject>();
        for (var i = 0; i < 1031; i++)
            objects.Add(Sprite("white", 2, i == 1030 ? SKColors.Blue : SKColors.Red));
        objects.Add(Sprite("white", 2, SKColors.Red, true));
        objects.Add(Sprite("white", 6, SKColors.Blue));
        objects.Add(Sprite("red", 6, SKColors.White));
        objects.Add(Sprite("white", 6, SKColors.Lime));
        objects.Add(Sprite("missing", 6, SKColors.White));
        objects.Add(Sprite("white", 6, SKColors.Transparent));

        var reflected = Sprite("white", 11, SKColors.Blue);
        reflected.IsHorizonFlip = true;
        reflected.Scale = new Vector(2, 1);
        reflected.OriginOffset = new HalfVector(0.5f, 0);
        objects.Add(reflected);
        objects.Add(Sprite("white", 16, SKColors.Yellow));

        using var bitmap = new SKBitmap(18, 4);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer();
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate(objects), resources, StoryboardFilterQuality.Low, false, SKRect.Create(18, 4));

        Assert.Equal(SKColors.Magenta, bitmap.GetPixel(2, 2));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(6, 2));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(8, 2));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(11, 2));
        Assert.Equal(SKColors.Yellow, bitmap.GetPixel(16, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImageFallbackKeepsExactTintAcrossCacheEvictionsAndBlendChanges(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White)
        });
        using var bitmap = new SKBitmap(5, 5);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted);
        // More distinct colors than the entire four-way cache, then repeat after eviction.
        for (var i = 0; i < 3200; i++)
        {
            var n = i % 1500;
            var color = n == 0 ? SKColors.White : new SKColor((byte)n, (byte)(n >> 8), 70);
            var sprite = Sprite("white", 2, color, i % 2 == 0);
            sprite.Scale = new Vector(2, 1);
            canvas.Clear(SKColors.Black);
            renderer.Draw(canvas, [new StoryboardSprite(sprite)], resources, StoryboardFilterQuality.Low,
                false, SKRect.Create(5, 5));
            Assert.Equal(1, renderer.ImageCalls);
            Assert.Equal(color, bitmap.GetPixel(2, 2));
        }

        var tint = new SKColor(70, 20, 90);
        foreach (var additive in new[] { false, true, false })
        {
            var sprite = Sprite("white", 2, tint, additive);
            sprite.Scale = new Vector(2, 1);
            canvas.Clear(new SKColor(3, 4, 5));
            renderer.Draw(canvas, [new StoryboardSprite(sprite)], resources, StoryboardFilterQuality.Low,
                additive, SKRect.Create(5, 5));
            Assert.Equal(additive ? new SKColor(73, 24, 95) : tint, bitmap.GetPixel(2, 2));

            var white = SKColors.White.WithAlpha(additive ? (byte)128 : (byte)64);
            sprite = Sprite("white", 2, white, additive);
            sprite.Scale = new Vector(2, 1);
            canvas.Clear(SKColors.Transparent);
            renderer.Draw(canvas, [new StoryboardSprite(sprite)], resources, StoryboardFilterQuality.Low,
                additive, SKRect.Create(5, 5));
            Assert.Equal(white, bitmap.GetPixel(2, 2));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpaqueBackgroundReplacesOnlyFullyCoveredLayersInsideFrame(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["blue"] = Solid("blue", SKColors.Blue)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(800, 480);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted);
        var back = Sprite("blue", 320, SKColors.White);
        var cover = Sprite("white", 320, SKColors.Red);
        back.Postion = cover.Postion = new Vector(320, 240);
        back.Scale = cover.Scale = new Vector(330, 250);
        var front = Sprite("white", 2, SKColors.Lime);

        void Render(bool antialias = false)
        {
            canvas.Clear(SKColors.Black);
            renderer.DrawFrame(canvas, Evaluate([back, cover, front]), resources,
                StoryboardFilterQuality.Low, antialias, false, 800, 480);
            Assert.Equal(SKColors.Black, bitmap.GetPixel(79, 2));
            Assert.Equal(SKColors.Lime, bitmap.GetPixel(82, 2));
        }

        Render();
        Assert.Equal(2, renderer.SpritesDrawn);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(719, 479));
        Render(true);
        Assert.Equal(3, renderer.SpritesDrawn);
        cover.IsAdditive = true;
        Render();
        Assert.Equal(SKColors.Magenta, bitmap.GetPixel(400, 240));
        cover.IsAdditive = false;
        cover.Color = new ByteVec4(255, 0, 0, 128);
        Render();
        Assert.InRange(bitmap.GetPixel(400, 240).Blue, (byte)126, (byte)128);
        cover.Color = new ByteVec4(255, 0, 0, 255);
        cover.Scale = new Vector(300, 250);
        Render();
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(80, 240));
        Assert.Equal(SKColors.Red, bitmap.GetPixel(400, 240));
        cover.ImageFilePath = "blue";
        cover.Scale = back.Scale;
        Render();
        Assert.Equal(SKColors.Black, bitmap.GetPixel(400, 240));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NarrowDiagonalCanMissClipDespiteOverlappingScreenBounds(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White)
        });
        using var bitmap = new SKBitmap(12, 8);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted);
        var outside = Sprite("white", -5, SKColors.Blue);
        var corner = Sprite("white", -1, SKColors.Red);
        outside.Rotate = corner.Rotate = -System.MathF.PI / 4;
        outside.Scale = corner.Scale = new Vector(20, 0.75f);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([outside, corner]), resources, StoryboardFilterQuality.Low,
            false, SKRect.Create(12, 8));
        Assert.Equal(1, renderer.ImageCalls);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(0, 0));
    }

    [Theory]
    [InlineData(GRBackend.OpenGL)]
    [InlineData(GRBackend.Vulkan)]
    public void StaticSpritesShareAtlasAndKeepOrderAcrossScaleAndBlendChanges(GRBackend backend)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["blue"] = Solid("blue", SKColors.Blue)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(16, 5);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(backend: backend);
        var clip = SKRect.Create(16, 5);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([Sprite("white", 2, SKColors.Red), Sprite("blue", 2, SKColors.White)]),
            resources, StoryboardFilterQuality.Low, false, clip);
        Assert.Equal(1, renderer.AtlasCalls);
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(2, 2));

        var wide = Sprite("white", 6, SKColors.Red);
        wide.Scale = new Vector(3, 1);
        var translucent = Sprite("white", 6, SKColors.Lime.WithAlpha(128));
        var flipped = Sprite("blue", 12, SKColors.White);
        flipped.IsHorizonFlip = true;
        flipped.OriginOffset = new HalfVector(0.5f, 0);
        renderer.Draw(canvas, Evaluate([wide, translucent, Sprite("white", 7, SKColors.Blue, true), flipped]),
            resources, StoryboardFilterQuality.Low, false, clip);
        Assert.True(renderer.MeshCalls > 0);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(4, 2));
        Assert.Equal(new SKColor(127, 128, 0), bitmap.GetPixel(5, 2));
        Assert.Equal(new SKColor(127, 128, 255), bitmap.GetPixel(6, 2));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(10, 2));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(12, 2));
    }

    [Theory]
    [InlineData(GRBackend.Vulkan, true)]
    [InlineData(GRBackend.OpenGL, false)]
    public void StandaloneRunsKeepTextureBlendAndAtlasOrder(GRBackend backend, bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["strip"] = Solid("strip", SKColors.White, 512),
            ["green"] = Solid("green", SKColors.Lime, 512),
            ["tile"] = Solid("tile", SKColors.Blue),
            ["other"] = Solid("other", SKColors.White)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        Assert.True(resources.GetSprite("strip").AtlasSource.IsEmpty);
        using var renderer = new StoryboardSpriteRenderer(counted, backend, isWindows: true);
        using var bitmap = new SKBitmap(24, 6);
        using var canvas = new SKCanvas(bitmap);

        static StoryboardObject Strip(string path, float x, SKColor tint, bool add = false)
        {
            var sprite = Sprite(path, x, tint, add);
            sprite.Scale = new Vector(1f / 128, 1);
            return sprite;
        }

        var tile = Sprite("tile", 6, SKColors.White);
        tile.Scale = new Vector(2, 1);
        var rotated = Strip("strip", 22, SKColors.Red);
        rotated.Rotate = System.MathF.PI / 2;
        rotated.IsHorizonFlip = true;
        var objects = Evaluate([
            Strip("strip", 2, SKColors.Red), Strip("strip", 6, SKColors.Red),
            tile,
            Strip("green", 10, SKColors.White), Strip("green", 14, SKColors.White),
            Strip("strip", 14, SKColors.Blue), Strip("strip", 18, SKColors.Red),
            Strip("strip", 18, SKColors.Blue, true), Strip("strip", 2, SKColors.Lime, true),
            Strip("strip", 6, SKColors.Red.WithAlpha(128)), rotated
        ]);
        for (var i = 0; i < 2; i++)
        {
            canvas.Clear(SKColors.Black);
            renderer.Draw(canvas, objects, resources, StoryboardFilterQuality.Low, false, SKRect.Create(24, 6));
            Assert.Equal(6, renderer.MeshCalls);
            Assert.Equal(0, renderer.ImageCalls + renderer.AtlasCalls);
            Assert.Equal(objects.Length, renderer.SpritesDrawn);
            Assert.Equal(SKColors.Yellow, bitmap.GetPixel(2, 2));
            Assert.Equal(new SKColor(128, 0, 127), bitmap.GetPixel(6, 2));
            Assert.Equal(SKColors.Lime, bitmap.GetPixel(10, 2));
            Assert.Equal(SKColors.Blue, bitmap.GetPixel(14, 2));
            Assert.Equal(SKColors.Magenta, bitmap.GetPixel(18, 2));
            Assert.Equal(SKColors.Red, bitmap.GetPixel(22, 3));
            Assert.Equal(SKColors.Black, bitmap.GetPixel(20, 2));
        }
    }

    [Theory]
    [InlineData(StoryboardFilterQuality.Low, false, true, 1)]
    [InlineData(StoryboardFilterQuality.Low, false, false, 0)]
    [InlineData(StoryboardFilterQuality.Low, true, true, 0)]
    [InlineData(StoryboardFilterQuality.None, false, true, 0)]
    [InlineData(StoryboardFilterQuality.Medium, false, true, 0)]
    [InlineData(StoryboardFilterQuality.High, false, true, 0)]
    public void StandaloneMeshRequiresAdjacentCompatibleSprites(
        StoryboardFilterQuality quality, bool antialias, bool windows, int meshes)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["strip"] = Solid("strip", SKColors.White)
        });
        using var renderer = new StoryboardSpriteRenderer(true, GRBackend.OpenGL, windows, isBrowser: !windows);
        using var canvas = new SKNoDrawCanvas(24, 6);
        var wide = Sprite("strip", 4, SKColors.Red);
        wide.Scale = new Vector(2, 1);
        var add = Sprite("strip", 8, SKColors.Red, true);
        add.Scale = wide.Scale;
        var uniform = Sprite("strip", 12, SKColors.Blue);
        renderer.Draw(canvas, Evaluate([wide, wide, add, wide, uniform, wide]), resources,
            quality, antialias, SKRect.Create(24, 6));
        Assert.Equal(meshes, renderer.MeshCalls);
        Assert.Equal((antialias ? 6 : 5) - 2 * meshes, renderer.ImageCalls);
        Assert.Equal(antialias ? 0 : 1, renderer.AtlasCalls);
        Assert.Equal(6, renderer.SpritesDrawn);
    }

    [Fact]
    public void StandaloneRunsFollowResourceAndSamplingChanges()
    {
        using var first = new StoryboardResource();
        using var second = new StoryboardResource();
        first.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["strip"] = Solid("strip", SKColors.Red) });
        second.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["strip"] = Solid("strip", SKColors.Blue) });
        using var renderer = new StoryboardSpriteRenderer(backend: GRBackend.Vulkan);
        using var bitmap = new SKBitmap(10, 4);
        using var canvas = new SKCanvas(bitmap);
        var left = Sprite("strip", 2, SKColors.White);
        var right = Sprite(new string("strip".ToCharArray()), 8, SKColors.White);
        left.Scale = right.Scale = new Vector(2, 1);
        var sprites = Evaluate([left, right]);

        void Render(StoryboardResource source, StoryboardFilterQuality quality, SKColor expected)
        {
            canvas.Clear(SKColors.Black);
            renderer.Draw(canvas, sprites, source, quality, false, SKRect.Create(10, 4));
            Assert.Equal(quality == StoryboardFilterQuality.Low ? 1 : 0, renderer.MeshCalls);
            Assert.Equal(expected, bitmap.GetPixel(2, 2));
            Assert.Equal(expected, bitmap.GetPixel(8, 2));
        }

        Render(first, StoryboardFilterQuality.Low, SKColors.Red);
        first.Dispose();
        Render(second, StoryboardFilterQuality.Low, SKColors.Blue);
        Render(second, StoryboardFilterQuality.None, SKColors.Blue);
        Render(second, StoryboardFilterQuality.Low, SKColors.Blue);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MixedAtlasBatchesKeepOrderAndBlendChanges(bool counted, bool windowsGl)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["blue"] = Solid("blue", SKColors.Blue)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(16, 6);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted, windowsGl ? GRBackend.OpenGL : GRBackend.Vulkan, isWindows: true);
        var wide = Sprite("white", 4, SKColors.Red);
        wide.Scale = new Vector(3, 1);
        var blue = Sprite("blue", 4, SKColors.White.WithAlpha(128));
        var add = Sprite("white", 4, SKColors.Lime, true);
        add.Scale = new Vector(2, 1);
        var clip = SKRect.Create(16, 6);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([wide, blue, add]), resources, StoryboardFilterQuality.Low, false, clip);

        Assert.Equal(2, renderer.MeshCalls);
        Assert.Equal(0, renderer.AtlasCalls + renderer.ImageCalls);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(1, 2));
        Assert.Equal(SKColors.Yellow, bitmap.GetPixel(2, 2));
        Assert.Equal(new SKColor(127, 255, 128), bitmap.GetPixel(4, 2));
    }

    [Theory]
    [InlineData(StoryboardFilterQuality.None, false, true, false)]
    [InlineData(StoryboardFilterQuality.Low, false, true, false)]
    [InlineData(StoryboardFilterQuality.Low, true, false, false)]
    [InlineData(StoryboardFilterQuality.Medium, false, false, false)]
    [InlineData(StoryboardFilterQuality.High, false, false, false)]
    [InlineData(StoryboardFilterQuality.None, false, true, true)]
    [InlineData(StoryboardFilterQuality.Low, false, true, true)]
    [InlineData(StoryboardFilterQuality.Low, true, false, true)]
    [InlineData(StoryboardFilterQuality.High, false, false, true)]
    [InlineData(StoryboardFilterQuality.Low, false, false, true, false)]
    [InlineData(StoryboardFilterQuality.None, false, true, true, false, true)]
    [InlineData(StoryboardFilterQuality.Low, false, true, true, false, true)]
    [InlineData(StoryboardFilterQuality.Low, true, false, true, false, true)]
    [InlineData(StoryboardFilterQuality.Medium, false, false, true, false, true)]
    [InlineData(StoryboardFilterQuality.High, false, false, true, false, true)]
    public void RotatedReflectionKeepsAnchorAndRespectsSampling(
        StoryboardFilterQuality quality, bool antialias, bool batched, bool openGl, bool windows = true, bool browser = false)
    {
        using var resources = new StoryboardResource();
        using var tile = SKSurface.Create(new SKImageInfo(2, 2));
        tile.Canvas.Clear(SKColors.Blue);
        using var red = new SKPaint { Color = SKColors.Red };
        tile.Canvas.DrawRect(0, 0, 1, 2, red);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["striped"] = new("striped", tile.Snapshot(), s => s.Image.Dispose()),
            ["other"] = Solid("other", SKColors.White)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(16, 16);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(true, openGl ? GRBackend.OpenGL : GRBackend.Vulkan, windows, browser);
        var sprite = Sprite("striped", 8, SKColors.White);
        sprite.Postion = new Vector(8, 12);
        sprite.Scale = new Vector(4, 2);
        sprite.OriginOffset = new HalfVector(0.5f, 0);
        sprite.IsHorizonFlip = true;
        sprite.Rotate = System.MathF.PI / 2;
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([sprite]), resources, quality, antialias, SKRect.Create(16, 16));

        Assert.Equal(batched ? 1 : 0, renderer.MeshCalls);
        Assert.Equal(batched ? 0 : 1, renderer.ImageCalls);
        Assert.True(bitmap.GetPixel(8, 5).Blue > 220);
        Assert.True(bitmap.GetPixel(8, 10).Red > 220);
        Assert.Equal(SKColors.Black, bitmap.GetPixel(8, 13));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(11, 8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WebGlBatchesRotatedQuadsWithoutAbsorbingAnAdjacentParticleRun(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["bar"] = Solid("bar", SKColors.White),
            ["particle"] = Solid("particle", SKColors.Blue)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        var bar = Sprite("bar", 4, SKColors.Red);
        bar.Scale = new Vector(2, 1);
        bar.Rotate = System.MathF.PI / 2;
        var particle = Sprite("particle", 4, SKColors.White);
        using var bitmap = new SKBitmap(10, 6);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted, GRBackend.OpenGL, isWindows: false, isBrowser: true);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([bar, bar, particle, particle]), resources,
            StoryboardFilterQuality.Low, false, SKRect.Create(10, 6));

        Assert.Equal(1, renderer.MeshCalls);
        Assert.Equal(1, renderer.AtlasCalls);
        Assert.Equal(0, renderer.ImageCalls);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(4, 0));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(4, 2));
    }

    [Fact]
    public void VulkanMeshFlushesAtCapacityAndDoesNotReplayThePreviousTail()
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["blue"] = Solid("blue", SKColors.Blue)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(16, 4);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(backend: GRBackend.Vulkan);
        var wide = Sprite("white", 3, SKColors.Red);
        wide.Scale = new Vector(2, 1);
        var tail = Sprite("blue", 12, SKColors.White);
        tail.Scale = new Vector(2, 1);
        var sprites = new StoryboardSprite[2049];
        System.Array.Fill(sprites, new StoryboardSprite(wide));
        sprites[^1] = new StoryboardSprite(tail);
        var clip = SKRect.Create(16, 4);
        renderer.Draw(canvas, sprites, resources, StoryboardFilterQuality.Low, false, clip);
        Assert.Equal(2049, renderer.SpritesDrawn);
        Assert.Equal(SkiaBatch.IsSupported(GRBackend.Vulkan) ? 2 : 9, renderer.MeshCalls);
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(12, 2));

        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, [sprites[0]], resources, StoryboardFilterQuality.Low, false, clip);
        Assert.Equal(1, renderer.SpritesDrawn);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(3, 2));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(12, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShorterBatchesDoNotDrawStaleSprites(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["blue"] = Solid("blue", SKColors.Blue)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(16, 4);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted);
        var objects = new List<StoryboardObject>();
        for (var i = 0; i < 1024; i++)
            objects.Add(Sprite("white", i < 1000 ? 2 : 6, SKColors.Red));
        var wide = Sprite("blue", 10, SKColors.White);
        wide.Scale = new Vector(2, 1);
        var last = Sprite("blue", 14, SKColors.White);
        last.Scale = new Vector(2, 1);
        objects.Add(wide);
        objects.Add(last);
        renderer.Draw(canvas, Evaluate(objects), resources, StoryboardFilterQuality.Low, false, SKRect.Create(16, 4));
        objects.RemoveAt(1025);
        objects.RemoveRange(1000, 24);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate(objects), resources, StoryboardFilterQuality.Low, false, SKRect.Create(16, 4));
        Assert.Equal(SKColors.Red, bitmap.GetPixel(2, 2));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(6, 2));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(10, 2));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(14, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParticleRunsPreserveBatchOrderAndModulation(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White),
            ["green"] = Solid("green", SKColors.Green)
        });
        resources.PackFrames([], s => s.Image.Dispose());
        using var bitmap = new SKBitmap(24, 5);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted);
        var objects = new List<StoryboardObject>();
        for (var i = 0; i < 4096; i++)
            objects.Add(Sprite("white", i == 4095 ? 6 : 2, SKColors.White));
        objects.Add(Sprite("white", 10, SKColors.Red));
        objects.Add(Sprite("white", 10, SKColors.Blue, true));
        objects.Add(Sprite("green", 14, SKColors.White));
        var flipped = Sprite("white", 20, SKColors.Lime);
        flipped.Scale = new Vector(2, 1);
        flipped.IsHorizonFlip = true;
        objects.Add(flipped);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate(objects), resources, StoryboardFilterQuality.Low, false, SKRect.Create(24, 5));

        Assert.Equal(objects.Count, renderer.SpritesDrawn);
        Assert.Equal(SKColors.White, bitmap.GetPixel(2, 2));
        Assert.Equal(SKColors.White, bitmap.GetPixel(6, 2));
        Assert.Equal(SKColors.Magenta, bitmap.GetPixel(10, 2));
        Assert.Equal(SKColors.Green, bitmap.GetPixel(14, 2));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(20, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RotatedCornerCanIntersectClipEvenWhenAnchorIsOutside(bool counted)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["white"] = Solid("white", SKColors.White)
        });
        using var bitmap = new SKBitmap(12, 8);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(counted);
        var touches = Sprite("white", -1, SKColors.Red);
        touches.Scale = new Vector(3, 3);
        touches.Rotate = 0.3f;
        var far = Sprite("white", -30, SKColors.Blue);
        far.Scale = new Vector(-1, 2);
        far.Rotate = 1;
        var outside = Sprite("white", 30, SKColors.White);
        outside.Rotate = 0.3f;
        var reflected = Sprite("white", 13, SKColors.Lime);
        reflected.Scale = new Vector(-4, 1);
        reflected.Rotate = 0.05f;
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([touches, far, outside, reflected]), resources,
            StoryboardFilterQuality.Low, false, SKRect.Create(12, 8));

        Assert.Equal(2, renderer.SpritesDrawn);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(0, 2));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(11, 2));
    }

    [Theory]
    [InlineData(SKColorType.Bgra8888)]
    [InlineData(SKColorType.Rgba8888)]
    public void TransparentMarginsKeepOneTexelAndRespectAllFourEdges(SKColorType type)
    {
        using var surface = SKSurface.Create(new SKImageInfo(24, 16, type, SKAlphaType.Premul));
        using var paint = new SKPaint { Color = new SKColor(0, 0, 0, 1) };
        var source = SKRect.Create(4, 2, 16, 12);
        SKRect Trim()
        {
            using var pixels = surface.PeekPixels();
            return SpriteCoverage.Trim(pixels, source);
        }

        surface.Canvas.Clear(SKColors.Red);
        surface.Canvas.ClipRect(source);
        surface.Canvas.Clear(SKColors.Transparent);
        Assert.True(Trim().IsEmpty);
        foreach (var (x, y) in new[] { (4, 6), (19, 6), (9, 2), (9, 13) })
        {
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawRect(7, 4, 4, 4, paint);
            Assert.Equal(new SKRect(6, 3, 12, 9), Trim());
            surface.Canvas.DrawRect(x, y, 1, 1, paint);
            Assert.True(Trim().IsEmpty);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrimmingPreservesTheOriginalPivotAndSampling(bool packed)
    {
        var tile = PaddedTile();
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["tile"] = tile,
            ["neighbor"] = Solid("neighbor", SKColors.Purple)
        });
        if (packed)
            resources.PackFrames([], s => s.Image.Dispose());
        var trimmed = tile.TrimmedSource;
        var expected = new SKRect(2, 1, 8, 7);
        if (packed)
            expected.Offset(tile.AtlasSource.Left, tile.AtlasSource.Top);
        Assert.Equal(expected, trimmed);

        var first = Sprite("tile", 8, SKColors.Red);
        first.Postion = new Vector(8, 8);
        var second = Sprite("tile", 20, SKColors.Blue);
        second.Postion = new Vector(20, 8);
        var flipped = Sprite("tile", 36, SKColors.Lime);
        flipped.Postion = new Vector(36, 12);
        flipped.IsHorizonFlip = true;
        flipped.Scale = new Vector(2, 3);
        var rotated = Sprite("tile", 12, SKColors.White);
        rotated.Postion = new Vector(12, 28);
        rotated.OriginOffset = new HalfVector(0.5f, -0.5f);
        rotated.IsVerticalFlip = true;
        rotated.Rotate = System.MathF.PI / 2;
        rotated.Scale = new Vector(2, 3);
        var isolated = Sprite("tile", 32, SKColors.Yellow, true);
        isolated.Postion = new Vector(32, 48);
        isolated.Scale = new Vector(3, 2);
        var neighbor = Sprite("neighbor", 52, SKColors.White);
        var objects = Evaluate([first, second, neighbor, flipped, rotated, isolated]);
        using var bitmap = new SKBitmap(64, 64);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(true, GRBackend.Vulkan, isWindows: true);

        SKColor[] Draw(SKRect subset)
        {
            tile.TrimmedSource = subset;
            canvas.Clear(SKColors.Black);
            renderer.Draw(canvas, objects, resources, StoryboardFilterQuality.Low, false, SKRect.Create(64, 64));
            Assert.Equal(6, renderer.SpritesDrawn);
            Assert.Equal(packed ? 0 : 1, renderer.ImageCalls);
            return bitmap.Pixels;
        }

        var original = Draw(default);
        foreach (var color in new[] { SKColors.Red, SKColors.Blue, SKColors.Purple, SKColors.Lime, SKColors.White, SKColors.Yellow })
            Assert.Contains(color, original);
        var actual = Draw(trimmed);
        // Linear interpolation on the rotated quad can round a half step either way.
        for (var i = 0; i < actual.Length; i++)
        {
            Assert.InRange(actual[i].Red - original[i].Red, -1, 1);
            Assert.InRange(actual[i].Green - original[i].Green, -1, 1);
            Assert.InRange(actual[i].Blue - original[i].Blue, -1, 1);
            Assert.Equal(original[i].Alpha, actual[i].Alpha);
        }
    }

    [Theory]
    [InlineData(GRBackend.Vulkan, false, StoryboardFilterQuality.Low, false, 0)]
    [InlineData(GRBackend.OpenGL, true, StoryboardFilterQuality.Low, false, 0)]
    [InlineData(GRBackend.OpenGL, false, StoryboardFilterQuality.Low, false, 2)]
    [InlineData(null, true, StoryboardFilterQuality.Low, false, 2)]
    [InlineData(GRBackend.Vulkan, true, StoryboardFilterQuality.Low, true, 2)]
    [InlineData(GRBackend.Vulkan, true, StoryboardFilterQuality.None, false, 2)]
    [InlineData(GRBackend.Vulkan, true, StoryboardFilterQuality.Medium, false, 2)]
    [InlineData(GRBackend.Vulkan, true, StoryboardFilterQuality.High, false, 2)]
    public void OnlyLinearGpuBatchesCullTransparentMargins(GRBackend? backend, bool windows,
        StoryboardFilterQuality quality, bool antialias, int drawn)
    {
        using var resources = new StoryboardResource();
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["tile"] = PaddedTile() });
        using var renderer = new StoryboardSpriteRenderer(true, backend, windows, isBrowser: backend == GRBackend.OpenGL && !windows);
        using var canvas = new SKNoDrawCanvas(16, 12);
        var obj = Sprite("tile", -1, SKColors.White);
        renderer.Draw(canvas, Evaluate([obj, obj]), resources, quality, antialias, SKRect.Create(16, 12));
        Assert.Equal(drawn, renderer.SpritesDrawn);
    }

    [Fact]
    public void ReplacingATextureUpdatesItsSourceBounds()
    {
        using var resource = Solid("test", SKColors.White);
        using var previous = resource.Image;
        Assert.Equal(SKRect.Create(2, 2), resource.Source);
        resource.TrimmedSource = SKRect.Create(1, 1);
        using var surface = SKSurface.Create(new SKImageInfo(6, 4));
        resource.Image = surface.Snapshot();
        Assert.Equal(SKRect.Create(6, 4), resource.Source);
        Assert.True(resource.TrimmedSource.IsEmpty);
    }

    [Theory]
    [InlineData(StoryboardFilterQuality.Low, false)]
    [InlineData(StoryboardFilterQuality.Low, true)]
    [InlineData(StoryboardFilterQuality.High, false)]
    public void AnimationFramesKeepTheirEdgesAndColors(StoryboardFilterQuality quality, bool antialias)
    {
        using var resources = new StoryboardResource();
        var red = Solid("red", SKColors.Red);
        var blue = Solid("blue", SKColors.Blue);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["red"] = red, ["blue"] = blue });
        resources.PackFrames([red, blue], s => s.Image.Dispose());
        Assert.NotNull(resources.Atlas);

        var first = Sprite("red", 4, SKColors.White);
        var second = Sprite("blue", 12, SKColors.White);
        first.Scale = second.Scale = new Vector(4, 4);
        using var bitmap = new SKBitmap(16, 4);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer();
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, Evaluate([first, second]), resources, quality, antialias, SKRect.Create(16, 4));
        for (var x = 0; x < bitmap.Width; x++)
            Assert.Equal(x < 8 ? SKColors.Red : SKColors.Blue, bitmap.GetPixel(x, 2));
    }
}
