using Android.App;
using Android.Content;
using Android.Content.PM;
using Avalonia.Android;
using DrTinyPaws.Android.Services;

namespace DrTinyPaws.Android;

[Activity(
    Label = "DrTinyPaws.Android",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher_round",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "drtinypaws",
    DataHost = "oauth2redirect")]
public class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AndroidOAuthLauncher.CompleteAuthCallback(Intent?.DataString);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        AndroidOAuthLauncher.CompleteAuthCallback(intent?.DataString);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _ = DrTinyPaws.Services.ServiceLocator.SyncService.OnAppResumedAsync();
    }
}
