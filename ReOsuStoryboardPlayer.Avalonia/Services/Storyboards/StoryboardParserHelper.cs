using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Parser;
using ReOsuStoryboardPlayer.Core.Parser.Stream;
using ReOsuStoryboardPlayer.Core.Serialization;
using ReOsuStoryboardPlayer.Core.Utils;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;

public static class StoryboardParserHelper
{
    public static async Task<List<StoryboardObject>> GetStoryboardObjects(ISimpleDirectory fsRoot, string file_path)
    {
        using var timer = StopwatchRun.Count($"Parse and optimize storyboard objects from {file_path}");
        using var stream = await SimpleIO.OpenRead(fsRoot, file_path);
        if (string.Equals(Path.GetExtension(file_path), ".osbin", System.StringComparison.OrdinalIgnoreCase))
            return StoryboardBinaryFormatter.Deserialize(stream).ToList();

        using var reader = new OsuFileReader(stream);
        return StoryboardParser.Read(reader);
    }
}
