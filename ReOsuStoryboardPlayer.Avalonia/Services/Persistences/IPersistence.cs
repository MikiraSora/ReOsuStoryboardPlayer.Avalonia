using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Models;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

public interface IPersistence
{
    string LoadError { get; }
    Task<StoryboardPlayerSetting> Load();
    Task Save();
}
