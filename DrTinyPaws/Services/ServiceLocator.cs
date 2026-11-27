using DrTinyPaws.Services.Sync;
using DrTinyPaws.Services.Updates;

namespace DrTinyPaws.Services;

public static class ServiceLocator
{
    private static IDataStore? _dataStore;
    private static INavigationService? _navigationService;
    private static INotificationService? _notificationService;
    private static ISecureStorage? _secureStorage;
    private static IOAuthLauncher? _oauthLauncher;
    private static ISyncService? _syncService;
    private static IUpdateService? _updateService;

    public static IDataStore DataStore
    {
        get => _dataStore ??= new SqliteDataStore();
        set => _dataStore = value;
    }

    public static INavigationService NavigationService
    {
        get => _navigationService ??= new NavigationService();
        set => _navigationService = value;
    }

    public static INotificationService NotificationService
    {
        get => _notificationService ??= new DefaultNotificationService();
        set => _notificationService = value;
    }

    public static ISecureStorage SecureStorage
    {
        get => _secureStorage ??= new DefaultSecureStorage();
        set => _secureStorage = value;
    }

    public static IOAuthLauncher OAuthLauncher
    {
        get => _oauthLauncher ??= new DefaultOAuthLauncher();
        set => _oauthLauncher = value;
    }

    public static ISyncService SyncService
    {
        get => _syncService ??= new SyncService(DataStore, SecureStorage, OAuthLauncher);
        set => _syncService = value;
    }

    public static IUpdateService UpdateService
    {
        get => _updateService ??= new DefaultUpdateService();
        set => _updateService = value;
    }
}