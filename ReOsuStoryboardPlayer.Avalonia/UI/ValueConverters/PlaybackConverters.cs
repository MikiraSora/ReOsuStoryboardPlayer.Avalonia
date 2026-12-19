using Avalonia.Data.Converters;
using Avalonia.Media;
using FluentIcons.Common;

namespace ReOsuStoryboardPlayer.Avalonia.UI.ValueConverters;

public static class PlaybackConverters
{
    public static readonly FuncValueConverter<bool, string> StatusText =
        new(playing => playing ? "Playing" : "Paused");

    public static readonly FuncValueConverter<bool, IBrush> StatusBrush =
        new(playing => playing ? Brushes.LightGreen : Brushes.Orange);

    public static readonly FuncValueConverter<bool, Symbol> StatusIcon =
        new(playing => playing ? Symbol.Play : Symbol.Pause);

    public static readonly FuncValueConverter<bool, Symbol> PlayPauseIcon =
        new(playing => playing ? Symbol.PauseCircle : Symbol.PlayCircle);

    public static readonly FuncValueConverter<float, Symbol> VolumeIcon =
        new(volume => volume > 0 ? Symbol.Speaker2 : Symbol.SpeakerMute);
}
