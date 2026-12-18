using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Desktop.Utils;
using ReOsuStoryboardPlayer.Avalonia.Desktop.Utils.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Utils;
using ReOsuStoryboardPlayer.Avalonia.Utils.Injections;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop;

internal class Program
{
    private static bool exceptionHandling;

    internal static ProcessStartInfo CreateStartInfo()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the player executable.");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        return start;
    }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (DesktopGraphics.TryRunProbe(args, out var exitCode))
        {
            Environment.ExitCode = exitCode;
            return;
        }

#if !DEBUG
        AppDomain.CurrentDomain.UnhandledException += async (sender, e) =>
        {
            ProcessException(sender, e.ExceptionObject as Exception, "AppDomain.CurrentDomain.UnhandledException");
        };
        TaskScheduler.UnobservedTaskException += (sender, e) =>
        {
            ProcessException(sender, e.Exception, "TaskScheduler.UnobservedTaskException");
            e.SetObserved();
        };
#endif
        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args, lifetime => lifetime.Exit += OnExit);
    }

    private static void OnExit(object sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (Application.Current is App app)
        {
            app.RootServiceProvider.GetService<PlayerSettingsStore>()?.Flush().GetAwaiter().GetResult();
            app.RootServiceProvider.GetService<ILogger<Program>>()?.LogInformation("BYE.");
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var persistence = new FilePersistence(Path.Combine(AppContext.BaseDirectory, "setting.json"));
        var graphics = new DesktopGraphics();
        return graphics.Configure(AppBuilder.Configure<App>(), persistence.Settings)
            .WithInterFont()
            .AppendDependencyInject(collection =>
                {
                    collection.AddReOsuStoryboardPlayerAvaloniaDesktop();
                    collection.AddSingleton<IPersistence>(persistence);
                    collection.AddSingleton(graphics.Presentation);
                    collection.AddSingleton<IGraphicsService>(provider =>
                    {
                        graphics.Observe(provider.GetRequiredService<IRenderManager>());
                        return graphics;
                    });
#if DEBUG
                    if (DesignModeHelper.IsDesignMode)
                        return;
#endif
                    collection.AddLogging(o =>
                    {
                        o.SetMinimumLevel(LogLevel.Debug);
                        o.AddProvider(new FileLoggerProvider());
                        o.AddDebug();
                        o.AddConsole();
                    });
                }
            )
            .LogToTrace();
    }

    private static void ProcessException(object sender, Exception exception, string trigSource)
    {
        if (exceptionHandling)
            return;
        exceptionHandling = true;

        var app = Application.Current as App;
        var logger = app?.RootServiceProvider?.GetService<ILogger<Program>>();
        logger?.LogInformationEx($"trigged by {trigSource}");

        try
        {
            if (app != null)
            {
                var windows = (app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
                    ?.Windows;
                if (windows != null)
                    foreach (var window in windows)
                        window.Hide();
            }
        }
        catch
        {
            // ignored
        }

        var (message, callstack) = TravalInnerExceptionMessage(exception) ?? ("<NO EXCEPTION>", string.Empty);
        var content = $"程序遇到致命错误，即将关闭，相关日志已保存。\n错误原因:{message}\nCallStack:{callstack}";

        logger.LogErrorEx(content);
        NativeMessageBox.Show(content);

        Environment.Exit(-1);

        exceptionHandling = false;

        (string message, string callstack)? TravalInnerExceptionMessage(Exception e)
        {
            return e is null ? null : TravalInnerExceptionMessage(e.InnerException) ?? (e.Message, e.StackTrace);
        }
    }
}
