using System;

namespace DrTinyPaws.Services.Sync;

public record RemoteFileMetadata(
    string? ETag,
    DateTime? LastModifiedUtc,
    long? SizeBytes
);

