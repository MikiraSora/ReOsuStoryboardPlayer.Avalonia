using System.Collections.Generic;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.PrimitiveValue;
using SkiaSharp;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class StoryboardSpriteRendererTests
{
    private static SpriteResource Solid(string path, SKColor color)
    {
        using var surface = SKSurface.Create(new SKImageInfo(2, 2));
        surface.Canvas.Clear(color);
        return new SpriteResource(path, surface.Snapshot(), s => s.Image.Dispose());
    }

    private static StoryboardObject Sprite(string path, float x, SKColor tint, bool additive = false) => new()
    {
        ImageFilePath = path,
        Postion = new Vector(x, 2),
        Scale = new Vector(1, 1),
        Color = new ByteVec4(tint.Red, tint.Green, tint.Blue, tint.Alpha),
        IsAdditive = additive
    };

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
        renderer.Draw(canvas, objects, resources, StoryboardFilterQuality.Low, false, SKRect.Create(18, 4));

        Assert.Equal(SKColors.Magenta, bitmap.GetPixel(2, 2));
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(6, 2));
        Assert.Equal(SKColors.Blue, bitmap.GetPixel(8, 2));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(11, 2));
        Assert.Equal(SKColors.Yellow, bitmap.GetPixel(16, 2));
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
        renderer.Draw(canvas, [first, second], resources, quality, antialias, SKRect.Create(16, 4));
        for (var x = 0; x < bitmap.Width; x++)
            Assert.Equal(x < 8 ? SKColors.Red : SKColors.Blue, bitmap.GetPixel(x, 2));
    }
}
