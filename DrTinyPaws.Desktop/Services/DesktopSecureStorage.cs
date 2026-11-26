using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DrTinyPaws.Services.Sync;

namespace DrTinyPaws.Desktop.Services;

public class DesktopSecureStorage : ISecureStorage
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _filePath;

    public DesktopSecureStorage()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DrTinyPaws");
        _filePath = Path.Combine(dir, "sync_secrets.dat");
    }

    public async Task<string?> GetAsync(string key)
    {
        await _lock.WaitAsync();
        try
        {
            var dict = await ReadAllAsync();
            return dict.TryGetValue(key, out var val) ? val : null;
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
        var result = new Dictionary<string, string>();
        if (!File.Exists(_filePath))
            return result;

        try
        {
            var encrypted = await File.ReadAllBytesAsync(_filePath);
            if (encrypted.Length <= 16)
                return result;

            var iv = encrypted[..16];
            var cipher = encrypted[16..];

            using var aes = Aes.Create();
            aes.Key = DeriveUserKey();
            aes.IV = iv;

            using var ms = new MemoryStream();
            using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
            {
                cs.Write(cipher, 0, cipher.Length);
                cs.FlushFinalBlock();
            }

            using var doc = JsonDocument.Parse(ms.ToArray());
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    result[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
            }
            return result;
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

        using var plainStream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(plainStream))
        {
            writer.WriteStartObject();
            foreach (var kvp in dict)
            {
                writer.WriteString(kvp.Key, kvp.Value);
            }
            writer.WriteEndObject();
        }

        using var aes = Aes.Create();
        aes.Key = DeriveUserKey();
        aes.GenerateIV();

        using var outStream = new MemoryStream();
        outStream.Write(aes.IV, 0, aes.IV.Length);
        using (var cs = new CryptoStream(outStream, aes.CreateEncryptor(), CryptoStreamMode.Write))
        {
            var plainBytes = plainStream.ToArray();
            cs.Write(plainBytes, 0, plainBytes.Length);
            cs.FlushFinalBlock();
        }

        await File.WriteAllBytesAsync(_filePath, outStream.ToArray());
    }

    private static byte[] DeriveUserKey()
    {
        var material = $"{Environment.MachineName}|{Environment.UserName}|DrTinyPaws.Sync.v1";
        return SHA256.HashData(Encoding.UTF8.GetBytes(material));
    }
}
