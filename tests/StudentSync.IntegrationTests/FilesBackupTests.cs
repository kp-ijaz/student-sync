using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StudentSync.Application.Common;
using StudentSync.Infrastructure.Services;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The nightly copy of uploaded files: one archive of the storage folder, sent under the weekday's name with its
/// length; nothing is sent without an upload link, a refusal is an error, and no archive is left behind.
/// </summary>
public sealed class FilesBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"files-backup-test-{Guid.NewGuid():N}");
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private sealed class Clock(DateTime now) : IClock { public DateTime UtcNow => now; }

    private sealed class Storage(HttpStatusCode answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<(HttpMethod Method, Uri Url, long? Length, byte[] Body)> Calls { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.Method, request.RequestUri!, request.Content!.Headers.ContentLength, await request.Content.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(answer);
        }
    }

    private FilesBackupJob Job(string? url, Storage storage) => new(Options.Create(new BackupOptions { FilesUploadUrl = url }),
        Options.Create(new StorageOptions { LocalRootPath = _root }), storage, new Clock(new DateTime(2027, 1, 1, 21, 45, 0, DateTimeKind.Utc)), NullLogger<FilesBackupJob>.Instance);

    private static int LeftBehind() => Directory.GetFiles(Path.GetTempPath(), "files-backup-*.tar.gz").Length;

    [Fact]
    public async Task The_storage_folder_is_sent_as_one_archive_under_the_weekday_name()
    {
        Directory.CreateDirectory(Path.Combine(_root, "tenant", "2027", "01"));
        await File.WriteAllTextAsync(Path.Combine(_root, "tenant", "2027", "01", "a"), "first file (fictional)");
        await File.WriteAllTextAsync(Path.Combine(_root, "tenant", "b"), "second file (fictional)");
        var before = LeftBehind();
        var storage = new Storage(HttpStatusCode.OK);

        Assert.Equal(2, await Job("https://storage.example.test/p/secret/o/", storage).RunAsync(CancellationToken.None));

        var call = Assert.Single(storage.Calls);
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("https://storage.example.test/p/secret/o/railway-files-Fri.tar.gz", call.Url.AbsoluteUri); // 1 January 2027 is a Friday
        Assert.Equal(call.Body.Length, call.Length);
        using var tar = new TarReader(new GZipStream(new MemoryStream(call.Body), CompressionMode.Decompress));
        var files = new Dictionary<string, string>();
        while (await tar.GetNextEntryAsync() is { } entry)
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile) files[entry.Name] = await new StreamReader(entry.DataStream!).ReadToEndAsync();
        Assert.Equal(2, files.Count);
        Assert.Equal("first file (fictional)", files["tenant/2027/01/a"]);
        Assert.Equal("second file (fictional)", files["tenant/b"]);
        Assert.Equal(before, LeftBehind());
    }

    [Fact]
    public async Task Nothing_is_sent_without_a_link_and_an_empty_folder_still_replaces_the_old_copy()
    {
        var storage = new Storage(HttpStatusCode.OK);
        Assert.Null(await Job(null, storage).RunAsync(CancellationToken.None));
        Assert.Null(await Job("  ", storage).RunAsync(CancellationToken.None));
        Assert.Empty(storage.Calls);
        // No files: an (empty) archive still goes, so last week's copy with since-deleted files does not stay.
        Assert.Equal(0, await Job("https://storage.example.test/o/", storage).RunAsync(CancellationToken.None));
        Assert.Single(storage.Calls);
    }

    [Fact]
    public async Task A_refusal_or_an_unsafe_link_is_an_error_and_leaves_no_archive()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "a"), "file (fictional)");
        var before = LeftBehind();
        await Assert.ThrowsAsync<HttpRequestException>(() => Job("https://storage.example.test/o/", new Storage(HttpStatusCode.Forbidden)).RunAsync(CancellationToken.None));
        Assert.Equal(before, LeftBehind());
        var storage = new Storage(HttpStatusCode.OK);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Job("http://storage.example.test/o/", storage).RunAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Job("https://storage.example.test/o", storage).RunAsync(CancellationToken.None));
        Assert.Empty(storage.Calls);
    }
}
