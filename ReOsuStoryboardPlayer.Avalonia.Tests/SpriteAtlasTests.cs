using System.Collections.Generic;
using System.Linq;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Commands;
using ReOsuStoryboardPlayer.Core.Kernel;
using ReOsuStoryboardPlayer.Core.PrimitiveValue;
using SkiaSharp;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class SpriteAtlasTests
{
    private static SpriteResource Tile(string name, SKColor color, int width, int height)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(color);
        return new SpriteResource(name, surface.Snapshot(), s => s.Image.Dispose());
    }

    private static List<StoryboardObject> Alternating(int count) =>
        Enumerable.Range(0, count).Select(i => new StoryboardObject
        {
            ImageFilePath = i % 2 == 0 ? "red" : "blue",
            Z = i,
            FrameStartTime = 0,
            FrameEndTime = 100,
            Postion = new Vector(160, 8),
            Scale = new Vector(1, 1),
            Color = ByteVec4.Full
        }).ToList();

    [Theory]
    [InlineData(StoryboardFilterQuality.Low)]
    [InlineData(StoryboardFilterQuality.High)]
    public void RepeatedTextureSwitchesShareOneDrawAndKeepTheLastLayerOnTop(StoryboardFilterQuality quality)
    {
        using var resources = new StoryboardResource();
        var red = Tile("red", SKColors.Red, 300, 8);
        var blue = Tile("blue", SKColors.Blue, 280, 12);
        var frame = Tile("frame", SKColors.Lime, 5, 5);
        var rare = Tile("rare", SKColors.Purple, 300, 8);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["red"] = red, ["blue"] = blue, ["frame"] = frame, ["rare"] = rare
        });
        var sprites = Alternating(64);
        resources.PackFrames([frame], s => s.Image.Dispose(), sprites, cubic: quality == StoryboardFilterQuality.High);

        if (quality == StoryboardFilterQuality.High)
        {
            Assert.NotNull(resources.CubicAtlas);
            Assert.False(frame.CubicAtlasSource.IsEmpty);
            Assert.False(red.CubicAtlasSource.IsEmpty);
            Assert.False(blue.CubicAtlasSource.IsEmpty);
            Assert.True(rare.CubicAtlasSource.IsEmpty);
            // Only one sprite fits the standard atlas, so all originals need
            // the same uploads they had before cubic batching was enabled.
            Assert.Null(resources.Atlas);
            Assert.True(resources.Textures.ToHashSet().SetEquals([resources.CubicAtlas, red, blue, frame, rare]));
        }
        else
        {
            Assert.NotNull(resources.Atlas);
            Assert.False(frame.AtlasSource.IsEmpty);
            Assert.False(red.AtlasSource.IsEmpty);
            Assert.False(blue.AtlasSource.IsEmpty);
            Assert.True(rare.AtlasSource.IsEmpty);
            Assert.Equal(new[] { resources.Atlas, rare }, resources.Textures);
        }
        using var bitmap = new SKBitmap(320, 16);
        using var canvas = new SKCanvas(bitmap);
        using var renderer = new StoryboardSpriteRenderer(true, GRBackend.Vulkan);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, sprites.Select(s => new StoryboardSprite(s)).ToArray(), resources,
            quality, false, SKRect.Create(320, 16));
        Assert.Equal(1, renderer.AtlasCalls);
        Assert.Equal(64, renderer.SpritesDrawn);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(10, 8));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(20, 8));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(160, 8));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(310, 8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneRotatingInstanceRequiresTransparentMarginsForTheSharedTexture(bool padded)
    {
        using var resources = new StoryboardResource();
        using var surface = SKSurface.Create(new SKImageInfo(300, 16));
        using var paint = new SKPaint { Color = SKColors.Red };
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawRect(2, 2, 296, padded ? 12 : 14, paint);
        var red = new SpriteResource("red", surface.Snapshot(), s => s.Image.Dispose());
        var blue = Tile("blue", SKColors.Blue, 280, 12);
        var frame = Tile("frame", SKColors.Lime, 5, 5);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["red"] = red, ["blue"] = blue, ["frame"] = frame
        });
        var sprites = Alternating(65);
        // This occurrence does not contribute to the switch count.
        sprites[^1].FrameStartTime = sprites[^1].FrameEndTime = 200;
        sprites[^1].AddCommand(new RotateCommand { EndValue = 1 });
        resources.PackFrames([frame], s => s.Image.Dispose(), sprites);

        Assert.Equal(padded, !red.AtlasSource.IsEmpty);
        Assert.False(blue.AtlasSource.IsEmpty);
        Assert.False(frame.AtlasSource.IsEmpty);
    }

    [Theory]
    [InlineData(16, true)]
    [InlineData(128, false)]
    public void RareOrDisjointSwitchesDoNotExpandTheAtlas(int count, bool overlap)
    {
        using var resources = new StoryboardResource();
        var red = Tile("red", SKColors.Red, 300, 8);
        var blue = Tile("blue", SKColors.Blue, 280, 12);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["red"] = red, ["blue"] = blue });
        var sprites = Alternating(count);
        if (!overlap)
            foreach (var sprite in sprites)
                sprite.FrameEndTime = sprite.FrameStartTime = sprite.Z;

        resources.PackFrames([], s => s.Image.Dispose(), sprites);
        Assert.Null(resources.Atlas);
        Assert.True(red.AtlasSource.IsEmpty);
        Assert.True(blue.AtlasSource.IsEmpty);
    }

    [Fact]
    public void SharedEndpointCountsButAnOversizedLayoutCannotDisplaceSmallFrames()
    {
        using var resources = new StoryboardResource();
        var red = Tile("red", SKColors.Red, 300, 8);
        var blue = Tile("blue", SKColors.Blue, 280, 12);
        var frame = Tile("frame", SKColors.White, 8, 8);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["red"] = red, ["blue"] = blue, ["frame"] = frame
        });
        var sprites = Alternating(64);
        foreach (var sprite in sprites)
        {
            sprite.FrameStartTime = sprite.Z;
            sprite.FrameEndTime = sprite.Z + 1;
        }

        var packed = new List<SpriteResource> { frame };
        frame.AtlasSource = SKRect.Create(1, 1, 8, 8);
        int width = 10, height = 10;
        SpriteAtlas.PackFrequentTextures(resources, sprites, packed, 256, ref width, ref height);
        Assert.Single(packed);
        Assert.Equal((10, 10), (width, height));
        Assert.Equal(SKRect.Create(1, 1, 8, 8), frame.AtlasSource);
        Assert.True(red.AtlasSource.IsEmpty);
        Assert.True(blue.AtlasSource.IsEmpty);

        SpriteAtlas.PackFrequentTextures(resources, sprites, packed, 512, ref width, ref height);
        Assert.Equal(3, packed.Count);
        Assert.InRange(width, 302, 512);
        Assert.InRange(height, 24, 512);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HighAndMediumShareOnePageUntilSwitchingToNoneOrLow(bool switchToLowerQuality)
    {
        var disposed = 0;
        using (var resources = new StoryboardResource())
        {
            var red = Tile("red", SKColors.Red, 4, 5);
            var blue = Tile("blue", SKColors.Blue, 3, 2);
            resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["red"] = red, ["blue"] = blue });
            resources.PackFrames([], s => { disposed++; s.Image.Dispose(); }, cubic: true);
            Assert.Equal(SKRect.Create(1, 1, 4, 5), red.AtlasSource);
            Assert.Equal(SKRect.Create(2, 2, 4, 5), red.CubicAtlasSource);
            Assert.Equal(new[] { resources.CubicAtlas }, resources.Textures);

            using var renderer = new StoryboardSpriteRenderer(backend: GRBackend.Vulkan);
            using var canvas = new SKNoDrawCanvas(1280, 960);
            var sprites = Alternating(4).Select(o => new StoryboardSprite(o)).ToArray();
            void Render(StoryboardFilterQuality quality)
            {
                renderer.DrawFrame(canvas, sprites, resources, quality, false, false, 1280, 960);
                Assert.Equal(1, renderer.AtlasCalls);
            }

            Render(StoryboardFilterQuality.High);
            Render(StoryboardFilterQuality.Medium);
            if (switchToLowerQuality)
            {
                Render(StoryboardFilterQuality.None);
                var standard = resources.Atlas;
                Assert.NotNull(standard);
                Assert.NotSame(resources.CubicAtlas, standard);
                Render(StoryboardFilterQuality.High);
                Render(StoryboardFilterQuality.Low);
                Assert.Same(standard, resources.Atlas);
            }
        }
        Assert.Equal(switchToLowerQuality ? 2 : 1, disposed);
    }

    [Fact]
    public void CubicPackingReplicatesTwoTexelsOnAllEdgesAndCorners()
    {
        using var resources = new StoryboardResource();
        var red = Tile("red", SKColors.Red, 1, 1);
        var blue = Tile("blue", SKColors.Blue, 5, 3);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource> { ["red"] = red, ["blue"] = blue });
        resources.PackFrames([red, blue], s => s.Image.Dispose(), cubic: true);

        Assert.NotNull(resources.CubicAtlas);
        using var pixels = resources.CubicAtlas.Image.PeekPixels();
        foreach (var sprite in new[] { red, blue })
        {
            var rect = sprite.CubicAtlasSource;
            Assert.False(rect.IsEmpty);
            for (var y = (int)rect.Top - 2; y < rect.Bottom + 2; y++)
            for (var x = (int)rect.Left - 2; x < rect.Right + 2; x++)
                Assert.Equal(sprite == red ? SKColors.Red : SKColors.Blue, pixels.GetPixelColor(x, y));
        }
    }

    [Fact]
    public void SparseExpansionKeepsTheOriginalAtlasAndStandaloneTextures()
    {
        using var resources = new StoryboardResource();
        var red = Tile("red", SKColors.Red, 1024, 1);
        var blue = Tile("blue", SKColors.Blue, 1, 1024);
        var frame = Tile("frame", SKColors.Lime, 8, 8);
        var glyph = Tile("glyph", SKColors.White, 4, 4);
        resources.PinSpriteInstanceGroups(new Dictionary<string, SpriteResource>
        {
            ["red"] = red, ["blue"] = blue, ["frame"] = frame, ["glyph"] = glyph
        });

        resources.PackFrames([frame], s => s.Image.Dispose(), Alternating(64));
        Assert.Equal(SKRect.Create(16, 10), resources.Atlas.Source);
        Assert.Equal(SKRect.Create(1, 1, 8, 8), frame.AtlasSource);
        Assert.Equal(SKRect.Create(11, 1, 4, 4), glyph.AtlasSource);
        Assert.True(red.AtlasSource.IsEmpty);
        Assert.True(blue.AtlasSource.IsEmpty);
        Assert.True(glyph.WhiteAtlasTile);
    }
}
