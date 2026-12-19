using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Models;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Render;

public sealed record GraphicsStatus(string Api, string Gpu, string ApiError, string GpuError);

public sealed record GraphicsDevices(GraphicsAdapter[] Adapters, string Error = null);

public interface IGraphicsService
{
    Task<GraphicsStatus> GetStatus();
    Task<GraphicsDevices> GetDevices(GraphicsApi api);
}
