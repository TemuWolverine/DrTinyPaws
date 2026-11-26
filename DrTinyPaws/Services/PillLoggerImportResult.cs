namespace DrTinyPaws.Services;

public record PillLoggerImportResult(
    bool Success,
    int MedicationsImported,
    int IntakesImported,
    int DoseGroupsImported,
    string? ErrorMessage = null
);

