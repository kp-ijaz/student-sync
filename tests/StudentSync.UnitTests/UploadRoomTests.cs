using StudentSync.Application.Content;

namespace StudentSync.UnitTests;

/// <summary>Uploads are refused before the disk that also holds the database can fill up.</summary>
public class UploadRoomTests
{
    private const long Gb = 1_000_000_000;

    [Theory]
    [InlineData(1_000_000, 50 * Gb, true)]          // a picture, plenty of room
    [InlineData(2 * Gb, 10 * Gb, true)]             // a long video: 4 GB while it is copied, 6 GB stay free
    [InlineData(2 * Gb, 6 * Gb, false)]             // the same video would leave 2 GB: refused
    [InlineData(1_000_000, 3 * Gb, false)]          // the reserve itself is never used
    [InlineData(0, 3 * Gb, true)]
    public void An_upload_must_leave_the_reserve_free(long length, long free, bool fits) =>
        Assert.Equal(fits, FileService.HasRoomFor(length, free));

    [Fact]
    public void A_store_without_a_disk_of_its_own_is_never_blocked() => Assert.True(FileService.HasRoomFor(2 * Gb, null));
}
