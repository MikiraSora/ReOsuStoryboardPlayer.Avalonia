using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Microsoft.Extensions.DependencyInjection;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;

namespace ReOsuStoryboardPlayer.Avalonia.Views;

public partial class MainView : UserControl
{
    private readonly RenderActionInvoker renderInvoker;

    public MainView()
    {
        InitializeComponent();
    }

    [ActivatorUtilitiesConstructor]
    public MainView(IRenderManager renderManager) : this()
    {
        renderInvoker = new RenderActionInvoker(renderManager);
        AttachedToVisualTree += (_, _) =>
        {
            renderManager.OnRequestInvaildVisual += RequestRender;
            if (renderManager.NeedInvokeProcessMethod)
                RequestRender();
        };
        DetachedFromVisualTree += (_, _) => renderManager.OnRequestInvaildVisual -= RequestRender;
    }

    private void RequestRender()
    {
        if (Dispatcher.CheckAccess())
            InvalidateVisual();
        else
            Dispatcher.Post(InvalidateVisual);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (renderInvoker != null)
            context.Custom(renderInvoker);
    }

    private class RenderActionInvoker : ICustomDrawOperation
    {
        private readonly IRenderManager renderManager;

        public RenderActionInvoker(IRenderManager renderManager)
        {
            this.renderManager = renderManager;
        }

        public void Dispose()
        {
            // TODO 在此释放托管资源
        }

        public bool Equals(ICustomDrawOperation other)
        {
            return this == other;
        }

        public bool HitTest(Point p)
        {
            return false;
        }

        public void Render(ImmediateDrawingContext context)
        {
            renderManager.ProcessPendingInvokeRenderAction(context);
        }

        public Rect Bounds => renderManager.NeedInvokeProcessMethod ? new Rect(0, 0, 1, 1) : new Rect(0, 0, 0, 0);
    }
}
