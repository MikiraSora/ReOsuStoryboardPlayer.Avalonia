using System.Text.Json;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Utils;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

public static class PlayerSettingsJson
{
    // Desktop and browser previously stored a JSON string under the model's full type name.
    private const string LegacyKey = "ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting";

    public static StoryboardPlayerSetting Deserialize(string json)
    {
        var root = JsonElement.Parse(json);
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(LegacyKey, out var legacy))
        {
            // The serializer reports invalid string escapes as JsonException for the backup path.
            var nested = legacy.Deserialize(JsonSourceGenerationContext.Default.String)
                ?? throw new JsonException("Expected a JSON string for legacy player settings.");
            root = JsonElement.Parse(nested);
        }

        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("Expected a player settings object.");
        return root.Deserialize(StoryboardPlayerSetting.JsonTypeInfo);
    }

    public static string Serialize(StoryboardPlayerSetting settings) =>
        JsonSerializer.Serialize(settings, StoryboardPlayerSetting.JsonTypeInfo);
}
