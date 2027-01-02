using System.Formats.Tar;
using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StudentSync.Application.Common;

namespace StudentSync.Infrastructure.Services;

public sealed class BackupOptions
{
    /// <summary>
    /// Where the nightly archive of uploaded files goes: a write-only upload link that ends in "/" (an Object Storage
    /// pre-authenticated request), to which the file name is added. Empty: no backup is taken here (another job on the
    /// machine does it, or there is nowhere to send it).
    /// </summary>
    public string? FilesUploadUrl { get; set; }
}

/// <summary>
/// The nightly copy of uploaded files (class videos, pictures on notes, handed-in work) for hosts where only the API
/// can read the files volume. One compressed archive of the whole storage folder is sent under the weekday's name, so
/// seven nights are kept and a file deleted from the app is gone from the copies a week later. The archive is written
/// to the temporary folder first (the upload needs its length) and removed afterwards. The link is a secret and is
/// never logged.
/// </summary>
public sealed class FilesBackupJob(IOptions<BackupOptions> backup, IOptions<StorageOptions> storage, IHttpClientFactory http, IClock clock, ILogger<FilesBackupJob> logger)
{
    public const string HttpClientName = "files-backup";

    public static string ArchiveName(DateTime utcNow) => $"railway-files-{utcNow.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture)}.tar.gz";

    /// <summary>Returns the number of files sent, or null when no upload link is set.</summary>
    public async Task<int?> RunAsync(CancellationToken ct)
    {
        var url = backup.Value.FilesUploadUrl?.Trim();
        if (string.IsNullOrEmpty(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps || !url.EndsWith('/'))
            throw new InvalidOperationException("Backup:FilesUploadUrl must be an https link that ends in \"/\".");

        var root = Path.GetFullPath(storage.Value.LocalRootPath);
        Directory.CreateDirectory(root);
        var count = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count();
        // The archive is written to the temp folder first: without room for it the backup would fill the disk half-way.
        var needed = new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!).AvailableFreeSpace;
        if (free < needed + 200_000_000)
            throw new InvalidOperationException($"Files backup not made: it needs about {needed / 1_000_000} MB of temporary space and {free / 1_000_000} MB is free.");
        var archive = Path.Combine(Path.GetTempPath(), $"files-backup-{Guid.NewGuid():N}.tar.gz");
        try
        {
            await using (var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var zip = new GZipStream(file, CompressionLevel.Fastest))
                await TarFile.CreateFromDirectoryAsync(root, zip, includeBaseDirectory: false, ct);

            var size = new FileInfo(archive).Length;
            await using var body = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            using var content = new StreamContent(body);
            content.Headers.ContentLength = size;
            content.Headers.ContentType = new("application/gzip");
            using var response = await http.CreateClient(HttpClientName).PutAsync(new Uri(target, ArchiveName(clock.UtcNow)), content, ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"The files backup was refused by the storage ({(int)response.StatusCode}).");
            logger.LogInformation("Files backup ok: {Files} file(s), {Megabytes:0.0} MB sent as {Name}", count, size / 1048576d, ArchiveName(clock.UtcNow));
            return count;
        }
        finally
        {
            try { File.Delete(archive); } catch (IOException) { /* removed with the container's temporary folder */ }
        }
    }
}
