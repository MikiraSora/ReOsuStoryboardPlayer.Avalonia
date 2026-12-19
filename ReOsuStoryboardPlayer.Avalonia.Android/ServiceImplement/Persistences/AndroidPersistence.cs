using System.IO;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Persistences;

[RegisterSingleton<IPersistence>]
public sealed class AndroidPersistence : FilePersistence
{
    public AndroidPersistence() : base(Path.Combine(
        global::Android.App.Application.Context.FilesDir.AbsolutePath, "setting.json"))
    {
    }
}
