using System.Threading.Tasks;

namespace DrTinyPaws.Services.Sync;

public interface ISecureStorage
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value);
    Task RemoveAsync(string key);
}

