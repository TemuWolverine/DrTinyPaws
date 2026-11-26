using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Avalonia.ReactiveUI;
using DrTinyPaws.Android.Services;

namespace DrTinyPaws.Android
{
    [Application]
    public class Application : AvaloniaAndroidApplication<App>
    {
        protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
        {
        }

        public override void OnCreate()
        {
            DrTinyPaws.Services.ServiceLocator.NotificationService = new AndroidNotificationService(this);
            DrTinyPaws.Services.ServiceLocator.SecureStorage = new AndroidSecureStorage(this);
            DrTinyPaws.Services.ServiceLocator.OAuthLauncher = new AndroidOAuthLauncher(this);
            base.OnCreate();
        }

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            return base.CustomizeAppBuilder(builder)
                .WithInterFont()
                .UseReactiveUI();
        }
    }
}
