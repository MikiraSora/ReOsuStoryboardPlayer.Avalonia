using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.UI.ValueConverters;
using ReOsuStoryboardPlayer.Avalonia.Utils;
using ReOsuStoryboardPlayer.Avalonia.Utils.Injections;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;
using ReOsuStoryboardPlayer.Avalonia.ViewModels;
using ReOsuStoryboardPlayer.Avalonia.Views;
using ReOsuStoryboardPlayer.Core.Utils;

namespace ReOsuStoryboardPlayer.Avalonia;

public class App : Application
{
    public IServiceProvider RootServiceProvider { get; private set; }
    public Visual VisualRoot { get; private set; }
    public TopLevel TopLevel => TopLevel.GetTopLevel(VisualRoot);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        InitServiceProvider();

        //add ViewLocator
        var viewLocator = RootServiceProvider.Resolve<ViewLocator>();
        DataTemplates.Add(viewLocator);

        var logger = RootServiceProvider.GetService<ILogger<App>>();
        var osblogger = RootServiceProvider.GetService<ILoggerFactory>().CreateLogger("OsuStoryboardPlayerCoreLog");
        Log.LogImplement = (caller, message, level) =>
        {
            var logLevl = level switch
            {
                Log.LogLevel.Debug => LogLevel.Debug,
                Log.LogLevel.Error => LogLevel.Error,
                Log.LogLevel.User => LogLevel.Information,
                Log.LogLevel.Warn => LogLevel.Warning,
                /*Log.LogLevel.None or */_ => LogLevel.Information
            };
            osblogger.Log(logLevl, $"{caller}(): {message}");
        };

        var injectableConverters = RootServiceProvider.GetServices<IInjectableValueConverter>();
        var injectableMultiValueConverters = RootServiceProvider.GetServices<IInjectableMultiValueConverter>();

        foreach (var converter in injectableConverters.AsEnumerable<object>().Concat(injectableMultiValueConverters))
        {
            var key = converter.GetType().Name /*.Replace("ValueConverter", string.Empty)*/;

            logger.LogInformationEx($"add injectable converter, key: {key} -> {converter.GetType().FullName}");
            Resources[key] = converter;
        }

        var mainViewModel = RootServiceProvider.Resolve<MainViewModel>();

        MainView CreateMainView()
        {
            var view = RootServiceProvider.Resolve<MainView>();
            VisualRoot = view;
            view.DataContext = mainViewModel;
            return view;
        }

        switch (ApplicationLifetime)
        {
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.MainWindow = new MainWindow
                {
                    DataContext = mainViewModel,
                    Content = RootServiceProvider.Resolve<MainView>()
                };
                VisualRoot = desktop.MainWindow;
                break;
            case IActivityApplicationLifetime activity:
                activity.MainViewFactory = CreateMainView;
                break;
            case ISingleViewApplicationLifetime singleViewPlatform:
                singleViewPlatform.MainView = CreateMainView();
                break;
        }

        logger.LogInformationEx("OnFrameworkInitializationCompleted() done");
        base.OnFrameworkInitializationCompleted();
    }

    private void InitServiceProvider()
    {
        if (RootServiceProvider is not null)
            throw new Exception("InitServiceProvider() has been called.");

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(Dispatcher);

        /*
        //dialog
        serviceCollection.AddSingleton<IDialogService>(provider =>
        {
            var logger = provider.GetService<ILoggerFactory>().CreateLogger<DialogManager>();
            var viewLocator = new ViewLocator();
            var dialogFactory = new DialogFactory().AddMessageBox();

            var viewModelFactory = provider.GetService<ViewModelFactory>();

            var dialogService = new DialogService(
                new DialogManager(viewLocator, dialogFactory, logger),
                viewModelType => viewModelFactory.CreateViewModel(viewModelType));
            return dialogService;
        });
        */

        //logging
        serviceCollection.AddLogging(o =>
        {
            o.SetMinimumLevel(LogLevel.Debug);
            o.AddProvider(new EventBoardcastLoggerProvider());
        });
        serviceCollection.AddTypeCollectedActivator(ViewTypeCollectedActivator.Default);

        serviceCollection.AddReOsuStoryboardPlayerAvalonia();

        //add other DI collection from other assemblies.
        AppBuilderMethodExtensions.AppBuilderStatic.injectConfigFunc?.Invoke(serviceCollection);

        RootServiceProvider = serviceCollection.BuildServiceProvider();
    }
}
