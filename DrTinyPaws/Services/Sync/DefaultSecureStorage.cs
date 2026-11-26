using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public class DefaultSecureStorage : ISecureStorage
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _filePath;

    public DefaultSecureStorage()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DrTinyPaws");
        _filePath = Path.Combine(dir, "sync_credentials.json");
    }

    public async Task<string?> GetAsync(string key)
    {
        await _lock.WaitAsync();
        try
        {
            var dict = await ReadAllAsync();
            return dict.TryGetValue(key, out var value) ? value : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SetAsync(string key, string value)
    {
        await _lock.WaitAsync();
        try
        {
            var dict = await ReadAllAsync();
            dict[key] = value;
            await WriteAllAsync(dict);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RemoveAsync(string key)
    {
        await _lock.WaitAsync();
        try
        {
            var dict = await ReadAllAsync();
            if (dict.Remove(key))
            {
                await WriteAllAsync(dict);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<Dictionary<string, string>> ReadAllAsync()
    {
        if (!File.Exists(_filePath))
            return new Dictionary<string, string>();

        try
        {
            var json = await File.ReadAllTextAsync(_filePath);
            return JsonSerializer.Deserialize(json, SyncJsonContext.Default.StringDictionary) ?? new Dictionary<string, string>();
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    private async Task WriteAllAsync(Dictionary<string, string> dict)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(dict, SyncJsonContext.Default.StringDictionary);
        await File.WriteAllTextAsync(_filePath, json);
    }
}

