using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.OpenGL;
using Avalonia.Platform;
using Avalonia.Skia;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Parameters;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;
using ReOsuStoryboardPlayer.Avalonia.Services.Plaform;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Utils;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Parser;
using ReOsuStoryboardPlayer.Core.Parser.Reader;
using ReOsuStoryboardPlayer.Core.Parser.Stream;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;

[RegisterSingleton<StoryboardLoader>]
public class StoryboardLoader
{
    public const long GpuCacheHeadroomBytes = 64L * 1024 * 1024;

    private static bool UsesTextureBudget(ISkiaSharpApiLease lease, GRBackend backend)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        if (backend != GRBackend.OpenGL)
            return backend == GRBackend.Vulkan;

        // Inspect the active context once per upload, including after an API fallback.
        // ANGLE exposes OpenGL ES and keeps the default budget.
        using var platform = lease.TryLeasePlatformGraphicsApi();
        return platform?.Context is IGlContext { Version.Type: GlProfileType.OpenGL };
    }

    private readonly ILogger<StoryboardLoader> logger;
    private readonly IParameterManager parameterManager;
    private readonly IPlatform platform;
    private readonly IPersistence persistence;
    private readonly IRenderManager renderManager;

    public StoryboardLoader(ILogger<StoryboardLoader> logger, IParameterManager parameterManager, IPlatform platform,
        IRenderManager renderManager, IPersistence persistence)
    {
        this.logger = logger;
        this.parameterManager = parameterManager;
        this.platform = platform;
        this.renderManager = renderManager;
        this.persistence = persistence;
    }


    public async Task<StoryboardInstance> LoadStoryboard(ISimpleDirectory fsRoot)
    {
        if (platform.SupportMultiThread)
            return await Task.Run(async () => await LoadStoryboardInternal(fsRoot));
        return await LoadStoryboardInternal(fsRoot);
    }

    public async Task<StoryboardInstance> LoadStoryboardInternal(ISimpleDirectory fsRoot)
    {
        logger.LogInformationEx($"fsRoot loaded: {fsRoot}");

        var sb = new StringBuilder();
        dumpDirectory(sb, fsRoot);
        logger.LogDebugEx(sb.ToString());

        var playerSettings = await persistence.Load();

        var info = await BeatmapFolderInfoEx.Parse(fsRoot, string.Empty, parameterManager.Parameters, playerSettings);
        if (info == null)
        {
            logger?.LogErrorEx("can't create BeatmapFolderInfo");
            return default;
        }

        logger.LogInformationEx($"info.osb_file_path: {info.osb_file_path}");
        logger.LogInformationEx($"info.folder_path: {info.folder_path}");
        logger.LogInformationEx($"info.IsWidescreenStoryboard: {info.IsWidescreenStoryboard}");
        foreach (var pair in info.DifficultFiles)
            logger.LogInformationEx($"info.DifficultFiles[{pair.Key}]: {pair.Value}");
        logger.LogInformationEx($"infoEx.audio_file_path: {info.audio_file_path}");
        logger.LogInformationEx($"infoEx.osu_file_path: {info.osu_file_path}");

        var storyboardInfo = await ParseStoryboardInfo(fsRoot, info);
        logger.LogInformationEx($"storyboardInfo.Title: {storyboardInfo.Title}");
        logger.LogInformationEx($"storyboardInfo.Artist: {storyboardInfo.Artist}");
        logger.LogInformationEx($"storyboardInfo.Creator: {storyboardInfo.Creator}");
        logger.LogInformationEx($"storyboardInfo.Source: {storyboardInfo.Source}");
        logger.LogInformationEx($"storyboardInfo.DifficultyName: {storyboardInfo.DifficultyName}");
        logger.LogInformationEx($"storyboardInfo.BeatmapId: {storyboardInfo.BeatmapId}");
        logger.LogInformationEx($"storyboardInfo.BeatmapSetId: {storyboardInfo.BeatmapSetId}");

        var osuObjects = string.IsNullOrWhiteSpace(info.osu_file_path)
            ? []
            : await StoryboardParserHelper.GetStoryboardObjects(fsRoot, info.osu_file_path);
        var osbObjects = !string.IsNullOrWhiteSpace(info.osb_file_path) && SimpleIO.ExistFile(fsRoot, info.osb_file_path)
            ? await StoryboardParserHelper.GetStoryboardObjects(fsRoot, info.osb_file_path)
            : [];

        var objectList = StoryboardParser.CombineLayers(osuObjects, osbObjects);
        logger.LogInformationEx($"Loaded {objectList.Count} storyboard objects.");

        var atlasQuality = OperatingSystem.IsWindows() && playerSettings is { AntiAliasing: false }
            ? playerSettings.FilterQuality : StoryboardFilterQuality.None;
        var resource = await BuildStoryboardResource(fsRoot, objectList, string.Empty, atlasQuality);

        logger.LogInformationEx("rebuild skImage as gpu texture resources at render context...");
        renderManager.InvokeInRender(drawingContext =>
        {
            var apiLeaseFeature = drawingContext.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (apiLeaseFeature == null)
            {
                logger.LogWarningEx("rebuild resource failed: TryGetFeature<ISkiaSharpApiLeaseFeature>() is null.");
                return;
            }

            using var apiLease = apiLeaseFeature.Lease();
            var grContext = apiLease.SkSurface?.Context as GRContext;
            if (grContext == null)
            {
                logger.LogWarningEx("rebuild resource failed: grContext is null.");
                return;
            }

            var adjustBudget = UsesTextureBudget(apiLease, grContext.Backend);
            var trimTextures = OperatingSystem.IsWindows() && grContext.Backend is GRBackend.OpenGL or GRBackend.Vulkan;
            long textureBytes = 0;
            // Animation objects refer to a base name, but the loaded images are numbered frames.
            foreach (var sprite in resource.Textures)
            {
                var img = sprite.Image;
                if (img == null)
                    continue;
                if (!img.IsTextureBacked)
                {
                    // Inspect large standalone textures before upload. Upload the same
                    // decoded pixels so we never need to read the image back from the GPU.
                    var raster = trimTextures && sprite != resource.UploadAtlas && img.AlphaType == SKAlphaType.Premul &&
                        sprite.Source.Width * sprite.Source.Height >= 128 * 1024 ? img.ToRasterImage(true) : null;
                    // An already rasterized image can be returned unchanged.
                    using var decoded = ReferenceEquals(raster, img) ? null : raster;
                    using var pixels = raster?.PeekPixels();
                    var textureImg = (raster ?? img).ToTextureImage(grContext);
                    if (textureImg == null)
                        continue;
                    sprite.Image = textureImg;
                    if (pixels != null)
                        sprite.TrimmedSource = SpriteCoverage.Trim(pixels, sprite.Source);
                    img.Dispose();
                }
                if (adjustBudget)
                    textureBytes += (long)sprite.Source.Width * (long)sprite.Source.Height * 4;
            }

            if (adjustBudget)
            {
                // Live textures already count towards Skia's budget. Leave room for transient
                // buffers and render targets, recalculating the limit when the map changes.
                const long maxBudget = 512L * 1024 * 1024;
                grContext.SetResourceCacheLimit(Math.Min(textureBytes + GpuCacheHeadroomBytes, maxBudget));
            }

            logger.LogInformationEx($"Uploaded storyboard textures using {grContext.Backend}.");
        });

        logger.LogInformationEx("BuildStoryboardResource() successfully");

        return new StoryboardInstance(fsRoot, storyboardInfo, info, objectList, resource);
    }

    private void dumpDirectory(StringBuilder sb, ISimpleDirectory fsRoot, int tabCount = 0)
    {
        if (fsRoot == null)
            return;

        var indent = new string(' ', tabCount * 4);
        sb.AppendLine($"{indent}[DIR] {fsRoot.DirectoryName}");
        sb.AppendLine();

        // 打印所有文件
        if (fsRoot.ChildFiles?.Length > 0)
        {
            foreach (var file in fsRoot.ChildFiles)
                sb.AppendLine($"{indent}  - {file.FileName} ({file.FileLength} bytes)");
            sb.AppendLine();
        }

        // 递归打印子目录
        if (fsRoot.ChildDictionaries != null)
            foreach (var subDir in fsRoot.ChildDictionaries)
                dumpDirectory(sb, subDir, tabCount + 1);
    }

    private async Task<StoryboardInfo> ParseStoryboardInfo(ISimpleDirectory fsRoot, BeatmapFolderInfoEx instanceInfoEx)
    {
        string stringOr(params string[] stringList)
        {
            foreach (var str in stringList)
                if (!string.IsNullOrWhiteSpace(str))
                    return str;
            return string.Empty;
        }

        var storyboardInfo = new StoryboardInfo();
        storyboardInfo.Title = "<n/a>";
        storyboardInfo.Artist = "<n/a>";
        storyboardInfo.DifficultyName = "<n/a>";
        storyboardInfo.Creator = "<n/a>";
        storyboardInfo.Source = "<n/a>";
        storyboardInfo.BeatmapId = -1;
        storyboardInfo.BeatmapSetId = -1;

        var osuFilePath = instanceInfoEx.osu_file_path;
        if (SimpleIO.ExistFile(fsRoot, osuFilePath))
            try
            {
                using var fs = await SimpleIO.OpenRead(fsRoot, osuFilePath);
                var osuReader = new OsuFileReader(fs);
                var sectionReader = new SectionReader(Section.Metadata, osuReader);

                string readProp(string str)
                {
                    return sectionReader.ReadProperty(str);
                }

                storyboardInfo.Title = stringOr(readProp("TitleUnicode"), readProp("Title"), "n/a");
                storyboardInfo.Artist = stringOr(readProp("ArtistUnicode"), readProp("Artist"), "n/a");
                storyboardInfo.Creator = stringOr(readProp("Creator"), "n/a");
                storyboardInfo.DifficultyName = stringOr(readProp("Version"), "n/a");
                storyboardInfo.Source = stringOr(readProp("Source"), "n/a");
                storyboardInfo.BeatmapId = int.Parse(stringOr(readProp("BeatmapID"), "-1"));
                storyboardInfo.BeatmapSetId = int.Parse(stringOr(readProp("BeatmapSetID"), "-1"));
            }
            catch (Exception e)
            {
                logger.LogErrorEx(e, $"can't open/parse osu file: {osuFilePath}, message: {e.Message}");
            }

        return storyboardInfo;
    }

    private async ValueTask<StoryboardResource> BuildStoryboardResource(ISimpleDirectory fsRoot,
        IReadOnlyList<StoryboardObject> storyboardObjectList, string folder_path, StoryboardFilterQuality atlasQuality)
    {
        Dictionary<string, SpriteResource> CacheDrawSpriteInstanceMap = new();
        var frames = new HashSet<SpriteResource>();
        var animations = new HashSet<(string, string, int)>();

        var resource = new StoryboardResource();

        foreach (var obj in storyboardObjectList)
            switch (obj)
            {
                case StoryboardBackgroundObject background:
                    var group = await _get(obj.ImageFilePath.ToLower());

                    if (group != null)
                        background.AdjustScale(group.Image.Height);
                    else
                        logger.LogWarningEx($"not found image:{obj.ImageFilePath}");

                    break;

                case StoryboardAnimation animation:
                    if (!animations.Add((animation.FrameBaseImagePath, animation.FrameFileExtension, animation.FrameCount)))
                        break;
                    for (var index = 0; index < animation.FrameCount; index++)
                    {
                        var path = animation.GetFramePath(index);
                        if (await _get(path) is SpriteResource frame)
                            frames.Add(frame);
                        else
                            logger.LogWarningEx($"not found image:{path}");
                    }

                    break;

                default:
                    var group3 = await _get(obj.ImageFilePath.ToLower());
                    if (group3 is null)
                        logger.LogWarningEx($"not found image:{obj.ImageFilePath}");
                    break;
            }

        resource.PinSpriteInstanceGroups(CacheDrawSpriteInstanceMap);
        // Keep the nearest-neighbour layout stable. Only cubic needs a wider border.
        resource.PackFrames(frames, OnDisposeSpriteResource,
            atlasQuality is StoryboardFilterQuality.Low or StoryboardFilterQuality.High ? storyboardObjectList : null,
            cubic: atlasQuality == StoryboardFilterQuality.High);

        return resource;

        async ValueTask<SpriteResource> _get(string image_name)
        {
            if (CacheDrawSpriteInstanceMap.TryGetValue(image_name, out var group))
                return group;

            var fix_image = image_name;
            //for Flex
            if (string.IsNullOrWhiteSpace(Path.GetExtension(fix_image)))
                fix_image += ".png";

            //load
            var file_path = Path.Combine(folder_path, fix_image);

            var tex = await _load_tex(file_path);
            if (tex == null)
            {
                file_path = Path.Combine( /*PlayerSetting.UserSkinPath ?? */string.Empty, fix_image);

                tex = await _load_tex(file_path);
                if (tex == null)
                    if (!image_name.EndsWith("-0") && await _get(image_name + "-0") is SpriteResource group2)
                        return group2;
            }

            if (tex != null)
            {
                group = CacheDrawSpriteInstanceMap[image_name] =
                    new SpriteResource(fix_image, tex, OnDisposeSpriteResource);
                logger.LogDebugEx($"Created Storyboard sprite instance from image file :{fix_image}");
            }

            return group;
        }

        async Task<SKImage> _load_tex(string file_path)
        {
            try
            {
                if (!SimpleIO.ExistFile(fsRoot, file_path))
                    return null;
                using var fs = await SimpleIO.OpenRead(fsRoot, file_path);
                var img = SKImage.FromEncodedData(fs);
                return img;
            }
            catch (Exception e)
            {
                logger.LogWarningEx($"Load texture \"{file_path}\" failed : {e.Message}");
                return null;
            }
        }
    }

    private void OnDisposeSpriteResource(SpriteResource obj)
    {
        //skimage dispose must in render thread/context
        renderManager.InvokeInRender(_ =>
        {
            obj.Image.Dispose();
            obj.Image = null;
        });
    }
}
