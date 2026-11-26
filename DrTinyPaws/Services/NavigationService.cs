using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using DrTinyPaws.ViewModels;
using DrTinyPaws.Views;

namespace DrTinyPaws.Services;

public class NavigationService : INavigationService
{
    private TransitioningContentControl? _sectionHost;
    private NavigationPage? _dashboardNavPage;
    private NavigationPage? _activeNavPage;

    public event Action? SectionResetToDashboard;

    public bool CanGoBack => _activeNavPage != null && _activeNavPage.StackDepth > 1;

    public static Page? CreatePage(ViewModelBase viewModel)
    {
        Page? page = viewModel switch
        {
            DashboardViewModel => new DashboardView(),
            TakeMedicationViewModel => new TakeMedicationView(),
            MedicationManagementViewModel => new MedicationManagementView(),
            MedicationEditViewModel => new MedicationEditView(),
            DoseGroupManagementViewModel => new DoseGroupManagementView(),
            SettingsViewModel => new SettingsView(),
            _ => null
        };

        if (page != null)
        {
            page.DataContext = viewModel;
            NavigationPage.SetHasNavigationBar(page, false);
        }

        return page;
    }

    public void Attach(TransitioningContentControl sectionHost, NavigationPage dashboardNavPage)
    {
        _sectionHost = sectionHost;
        _dashboardNavPage = dashboardNavPage;
        _activeNavPage = dashboardNavPage;
    }

    public async Task GoBackAsync()
    {
        if (_activeNavPage == null)
            return;

        var resetToDashboard = false;
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_activeNavPage.StackDepth > 1)
            {
                await _activeNavPage.PopAsync();
            }
            else if (!ReferenceEquals(_activeNavPage, _dashboardNavPage))
            {
                resetToDashboard = true;
            }
        });

        if (resetToDashboard)
        {
            await SwitchSectionAsync(null);
            SectionResetToDashboard?.Invoke();
        }
    }

    public async Task NavigateToAsync(ViewModelBase viewModel)
    {
        if (_activeNavPage == null)
            return;

        var page = CreatePage(viewModel);
        if (page != null)
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await _activeNavPage.PushAsync(page);
            });
        }
    }

    public async Task NavigateToRootAsync()
    {
        if (_activeNavPage == null)
            return;

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_activeNavPage.StackDepth > 1)
            {
                await _activeNavPage.PopToRootAsync();
            }
        });
    }

    public async Task SwitchSectionAsync(ViewModelBase? viewModel)
    {
        if (_sectionHost == null || _dashboardNavPage == null)
            return;

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (viewModel == null)
            {
                if (_dashboardNavPage.StackDepth > 1)
                {
                    await _dashboardNavPage.PopToRootAsync(null);
                }

                _activeNavPage = _dashboardNavPage;
                if (!ReferenceEquals(_sectionHost.Content, _dashboardNavPage))
                {
                    _sectionHost.Content = _dashboardNavPage;
                }
                return;
            }

            var page = CreatePage(viewModel);
            if (page == null)
                return;

            var sectionNavPage = new NavigationPage
            {
                Background = _dashboardNavPage.Background
            };
            await sectionNavPage.PushAsync(page, null);

            _activeNavPage = sectionNavPage;
            _sectionHost.Content = sectionNavPage;
        });
    }
}
