using System.Text.Json.Serialization;
using ReOsuStoryboardPlayer.Avalonia.Models;

namespace ReOsuStoryboardPlayer.Avalonia.Utils;

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StoryboardPlayerSetting))]
internal partial class JsonSourceGenerationContext : JsonSerializerContext
{
}
