using System.Text.Json.Serialization;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.Utils;

[JsonSerializable(typeof(LocalFileSystemInterop.JSDirectory))]
internal partial class JsonSourceGenerationContext : JsonSerializerContext
{
}
