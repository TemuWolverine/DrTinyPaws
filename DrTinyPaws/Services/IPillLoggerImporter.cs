using System.Threading.Tasks;

namespace DrTinyPaws.Services;

public interface IPillLoggerImporter
{
    Task<PillLoggerImportResult> ImportAsync(string pillLoggerDbPath, string targetDbPath, bool clearExistingData = true);
}
