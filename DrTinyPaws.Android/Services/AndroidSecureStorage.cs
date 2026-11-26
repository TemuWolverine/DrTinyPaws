using System.Threading.Tasks;
using Android.Content;
using DrTinyPaws.Services.Sync;

namespace DrTinyPaws.Android.Services;

public class AndroidSecureStorage : ISecureStorage
{
    private const string PrefsName = "drtinypaws_sync_prefs";
    private readonly ISharedPreferences _prefs;

    public AndroidSecureStorage(Context context)
    {
        _prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private)!;
    }

    public Task<string?> GetAsync(string key)
    {
        return Task.FromResult(_prefs.GetString(key, null));
    }

    public Task SetAsync(string key, string value)
    {
        using var editor = _prefs.Edit()!;
        editor.PutString(key, value);
        editor.Apply();
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key)
    {
        using var editor = _prefs.Edit()!;
        editor.Remove(key);
        editor.Apply();
        return Task.CompletedTask;
    }
}

