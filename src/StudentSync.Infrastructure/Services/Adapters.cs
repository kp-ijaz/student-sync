using System.Linq.Expressions;
using Hangfire;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using StudentSync.Application.Common;

namespace StudentSync.Infrastructure.Services;

// ---------------- File storage ----------------

public sealed class StorageOptions
{
    public string LocalRootPath { get; set; } = ".storage";
}

/// <summary>
/// Private file storage on the local file system (development / single-node). Files are never served statically;
/// they are streamed by the API only after authorisation. Swap for an S3/Azure Blob implementation of <see cref="IFileStorage"/> in production.
/// </summary>
public sealed class LocalFileStorage(IOptions<StorageOptions> options) : IFileStorage
{
    private string PathFor(string key)
    {
        if (key.Contains("..") || Path.IsPathRooted(key)) throw new ArgumentException("Invalid storage key.");
        var root = Path.GetFullPath(options.Value.LocalRootPath);
        var full = Path.GetFullPath(Path.Combine(root, key));
        if (!full.StartsWith(root, StringComparison.Ordinal)) throw new ArgumentException("Invalid storage key.");
        return full;
    }

    public long? FreeBytes
    {
        get
        {
            try
            {
                var root = Path.GetFullPath(options.Value.LocalRootPath);
                Directory.CreateDirectory(root);
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
    }

    public async Task SaveAsync(string key, Stream content, CancellationToken ct)
    {
        var path = PathFor(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await content.CopyToAsync(fs, ct);
    }

    public Task<Stream> OpenReadAsync(string key, CancellationToken ct)
        => Task.FromResult<Stream>(new FileStream(PathFor(key), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        var path = PathFor(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }
}

/// <summary>Short-lived, tamper-proof download tokens bound to file, user and tenant (ASP.NET Core Data Protection).</summary>
public sealed class FileAccessTokens(IDataProtectionProvider provider) : IFileAccessTokens
{
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("StudentSync.FileAccess.v1").ToTimeLimitedDataProtector();

    public string Create(Guid fileId, Guid userId, Guid tenantId, TimeSpan lifetime, DateTime issuedAtUtc)
        => _protector.Protect($"{fileId:N}|{userId:N}|{tenantId:N}|{issuedAtUtc.Ticks}", lifetime);

    public bool TryValidate(string token, out Guid fileId, out Guid userId, out Guid tenantId, out DateTime issuedAtUtc)
    {
        fileId = userId = tenantId = Guid.Empty;
        issuedAtUtc = default;
        try
        {
            var parts = _protector.Unprotect(token).Split('|');
            if (parts.Length != 4 || !long.TryParse(parts[3], out var ticks)) return false;
            issuedAtUtc = new DateTime(ticks, DateTimeKind.Utc);
            return Guid.TryParse(parts[0], out fileId) && Guid.TryParse(parts[1], out userId) && Guid.TryParse(parts[2], out tenantId);
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
    }
}

// ---------------- Email ----------------

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "no-reply@studentsync.example.test";
    public string FromName { get; set; } = "BellMates";
}

public sealed class NotConfiguredTranscriptionProvider : ITranscriptionProvider
{
    public bool IsConfigured => false;
    public string ProviderName => "none";
    public Task<TranscriptionResult> TranscribeAsync(Stream audio, string contentType, string? languageHint, CancellationToken ct)
        => Task.FromResult(new TranscriptionResult(false, null, [], "No transcription provider is configured."));
}

public sealed class NotConfiguredLanguageModel : ILanguageModel
{
    public bool IsConfigured => false;
    public string ProviderName => "none";
    public string ModelName => "none";
    public Task<LlmResult> CompleteAsync(string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct)
        => Task.FromResult(new LlmResult(false, null, 0, 0, "No language model provider is configured."));
}

// ---------------- Background jobs ----------------

public sealed class HangfireBackgroundJobs(IBackgroundJobClient client) : IBackgroundJobs
{
    public string Enqueue<T>(Expression<Func<T, Task>> job) => client.Enqueue(job);
    public string Schedule<T>(Expression<Func<T, Task>> job, TimeSpan delay) => client.Schedule(job, delay);
}
