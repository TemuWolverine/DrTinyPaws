using Avalonia.Input;
using DrTinyPaws.ViewModels;

namespace DrTinyPaws.Views;

public partial class DashboardView : ReactiveContentPage<DashboardViewModel>
{
    public DashboardView()
    {
        InitializeComponent();
    }

    private void OnEditDialogScrimPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        (DataContext as DashboardViewModel)?.CancelEditIntakeTime();
    }
}
