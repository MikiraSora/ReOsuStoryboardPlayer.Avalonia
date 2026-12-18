using Avalonia;
using AvaloniaDialogs.Views;
using ReOsuStoryboardPlayer.Avalonia.Utils;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs;

namespace ReOsuStoryboardPlayer.Avalonia.Views.Dialogs;

public partial class TemplateDialogView : BaseDialog
{
    [GeneratedStyledProperty]
    public partial DialogViewModelBase MainPageContent { get; set; }

    public TemplateDialogView()
    {
        DesignModeHelper.CheckOnlyForDesignMode();
    }

    public TemplateDialogView(DialogViewModelBase dialogViewModelBase)
    {
        MainPageContent = dialogViewModelBase;
        dialogViewModelBase?.SetDialogView(this);
        InitializeComponent();
        DataContext = this;
    }
}
