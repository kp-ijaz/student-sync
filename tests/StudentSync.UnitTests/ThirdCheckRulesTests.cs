using System.Buffers.Binary;
using System.Net;
using System.Text;
using StudentSync.Application.Content;
using StudentSync.Application.Fees;
using StudentSync.Contracts;

namespace StudentSync.UnitTests;

/// <summary>Rules from the third security check (2027-01-02) that need no database.</summary>
public class ThirdCheckRulesTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")] // the same home or phone: one visitor
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void A_visitor_is_an_ipv4_address_or_an_ipv6_block(string address, string expected) =>
        Assert.Equal(expected, VisitorKey.Of(IPAddress.Parse(address)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an address")]
    public void Anything_else_is_one_shared_unknown_visitor(string? address) => Assert.Equal(VisitorKey.Unknown, VisitorKey.Of(address));

    private static byte[] Segment(byte marker, byte[] payload)
    {
        var s = new byte[4 + payload.Length];
        (s[0], s[1]) = (0xFF, marker);
        BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(2), (ushort)(payload.Length + 2));
        payload.CopyTo(s, 4);
        return s;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_photo_keeps_which_way_up_it_is_and_nothing_else_of_its_exif(bool littleEndian)
    {
        // An EXIF block with two entries: orientation 6 (turned on its side) and a made-up "where" entry.
        var tiff = new List<byte>();
        void U16(int v) => tiff.AddRange(littleEndian ? [(byte)v, (byte)(v >> 8)] : new[] { (byte)(v >> 8), (byte)v });
        void U32(int v) { if (littleEndian) { U16(v & 0xFFFF); U16(v >> 16); } else { U16(v >> 16); U16(v & 0xFFFF); } }
        tiff.AddRange(littleEndian ? "II"u8.ToArray() : "MM"u8.ToArray());
        U16(42); U32(8); U16(2);
        U16(0x0112); U16(3); U32(1); U16(6); U16(0);      // orientation
        U16(0x8825); U16(4); U32(1); U32(0x12345678);     // GPS pointer
        U32(0);
        var exif = Segment(0xE1, [.. "Exif\0\0"u8.ToArray(), .. tiff]);
        byte[] jpeg = [0xFF, 0xD8, .. exif, .. Segment(0xDB, [1, 2, 3]), 0xFF, 0xD9];

        var clean = ImageMetadataStripper.StripJpeg(jpeg);
        Assert.Equal(-1, clean.AsSpan().IndexOf(new byte[] { 0x88, 0x25 }));
        Assert.Equal(-1, clean.AsSpan().IndexOf(new byte[] { 0x12, 0x34, 0x56, 0x78 }));
        Assert.Equal(-1, clean.AsSpan().IndexOf(new byte[] { 0x78, 0x56, 0x34, 0x12 }));
        // Read back: the new block holds the orientation only, and stripping it again changes nothing.
        Assert.Equal(new byte[] { 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6 }, clean.AsSpan(2 + 4 + 6 + 8 + 2, 10).ToArray());
        Assert.Equal(clean, ImageMetadataStripper.StripJpeg(clean));
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var c = new byte[8 + data.Length + (data.Length & 1)];
        Encoding.ASCII.GetBytes(type).CopyTo(c, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(4), (uint)data.Length);
        data.CopyTo(c, 8);
        return c;
    }

    [Fact]
    public void A_webp_photo_loses_its_exif_and_xmp_and_keeps_its_picture()
    {
        var picture = Chunk("VP8 ", [9, 8, 7, 6, 5]);
        byte[] body = [.. "WEBP"u8.ToArray(), .. Chunk("VP8X", [0x0C | 0x10, 0, 0, 0, 1, 0, 0, 1, 0, 0]), .. picture,
            .. Chunk("EXIF", Encoding.ASCII.GetBytes("where-it-was-taken")), .. Chunk("XMP ", Encoding.ASCII.GetBytes("<who/>"))];
        byte[] webp = [.. "RIFF"u8.ToArray(), 0, 0, 0, 0, .. body];
        BinaryPrimitives.WriteUInt32LittleEndian(webp.AsSpan(4), (uint)body.Length);

        var clean = ImageMetadataStripper.StripWebp(webp);
        Assert.Equal(-1, clean.AsSpan().IndexOf("where-it-was-taken"u8));
        Assert.Equal(-1, clean.AsSpan().IndexOf("<who/>"u8));
        Assert.True(clean.AsSpan().IndexOf(picture) > 0);
        Assert.Equal((uint)(clean.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(clean.AsSpan(4)));
        Assert.Equal(0x10, clean[20]); // the "has EXIF" and "has XMP" flags are gone, the others stay
        Assert.Throws<InvalidImageException>(() => ImageMetadataStripper.StripWebp("RIFFxxxxWAVE"u8.ToArray()));
    }

    [Theory]
    [InlineData("AED", true)]
    [InlineData("INR", true)]
    [InlineData("KWD", false)]
    [InlineData("omr", false)]
    [InlineData("JPY", false)]
    public void Online_payment_links_are_for_currencies_counted_in_hundredths(string currency, bool ok) =>
        Assert.Equal(ok, PaymentLinkService.TwoDecimals(currency));
}
