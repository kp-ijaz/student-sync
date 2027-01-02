using System.Buffers.Binary;

namespace StudentSync.Application.Content;

/// <summary>
/// Removes privacy-sensitive metadata (EXIF GPS position, camera serials, captions, timestamps) from JPEG, PNG and WebP
/// images without decoding or re-encoding them. Only whole metadata segments/chunks are dropped; every byte of the
/// image data itself is copied unchanged, so quality and colour are preserved.
/// <list type="bullet">
/// <item>JPEG: drops APP1 (EXIF/XMP), APP13 (Photoshop/IPTC) and COM segments, and anything after EOI.</item>
/// <item>PNG: drops tEXt, zTXt, iTXt, eXIf and tIME chunks, and anything after IEND.</item>
/// </list>
/// </summary>
public static class ImageMetadataStripper
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly HashSet<string> PngMetadataChunks = ["tEXt", "zTXt", "iTXt", "eXIf", "tIME"];

    /// <summary>Returns a copy of <paramref name="image"/> without metadata.</summary>
    /// <exception cref="InvalidImageException">The bytes are not a well-formed image of the given type.</exception>
    public static byte[] Strip(ReadOnlySpan<byte> image, string contentType) => contentType switch
    {
        "image/jpeg" => StripJpeg(image),
        "image/png" => StripPng(image),
        "image/webp" => StripWebp(image),
        _ => throw new ArgumentException($"Unsupported content type '{contentType}'.", nameof(contentType)),
    };

    public static byte[] StripJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) throw new InvalidImageException("Missing JPEG start-of-image marker.");
        using var output = new MemoryStream(data.Length);
        output.Write(data[..2]);
        var pos = 2;
        while (true)
        {
            if (pos >= data.Length) throw new InvalidImageException("JPEG ends before the end-of-image marker.");
            if (data[pos] != 0xFF) throw new InvalidImageException("Unexpected bytes between JPEG segments.");
            // Any number of 0xFF fill bytes may precede a marker.
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) throw new InvalidImageException("JPEG ends inside a marker.");
            var marker = data[pos++];

            if (marker == 0xD9) // EOI: done; trailing bytes (often appended metadata) are dropped.
            {
                output.Write([0xFF, 0xD9]);
                return output.ToArray();
            }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) // stand-alone markers without a length
            {
                output.Write([0xFF, marker]);
                continue;
            }
            if (marker == 0x00) throw new InvalidImageException("Invalid JPEG marker.");
            if (pos + 2 > data.Length) throw new InvalidImageException("JPEG segment length is truncated.");
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            if (length < 2 || pos + length > data.Length) throw new InvalidImageException("JPEG segment length is invalid.");
            var segment = data.Slice(pos, length);
            pos += length;

            var drop = marker is 0xE1 or 0xED or 0xFE; // APP1 (EXIF/XMP), APP13 (IPTC), COM
            // A phone photo says which way up it is in its EXIF block. That one number is kept (in a new block that
            // holds nothing else), or a page of homework photographed upright would arrive lying on its side.
            if (marker == 0xE1 && Orientation(segment[2..]) is { } orientation)
            {
                output.Write([0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
                    (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, // big-endian TIFF header, first directory at offset 8
                    0, 1, // one entry
                    0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, // tag 0x0112, SHORT, count 1, value
                    0, 0, 0, 0]); // no further directory
            }
            if (!drop)
            {
                output.Write([0xFF, marker]);
                output.Write(segment);
            }

            if (marker == 0xDA)
            {
                // Start of scan: copy the entropy-coded data verbatim up to the next real marker. Inside scan data
                // 0xFF is followed by 0x00 (byte stuffing) or a restart marker, neither of which ends the scan.
                var start = pos;
                while (true)
                {
                    if (pos + 1 >= data.Length) throw new InvalidImageException("JPEG scan data is truncated.");
                    if (data[pos] == 0xFF)
                    {
                        var next = data[pos + 1];
                        if (next == 0x00 || next is >= 0xD0 and <= 0xD7) { pos += 2; continue; }
                        if (next == 0xFF) { pos++; continue; }
                        break;
                    }
                    pos++;
                }
                output.Write(data[start..pos]);
            }
        }
    }

    /// <summary>The orientation (1 to 8) named in an EXIF block, or null when there is none or the block is odd.</summary>
    private static int? Orientation(ReadOnlySpan<byte> app1)
    {
        if (app1.Length < 14 || !app1[..6].SequenceEqual("Exif\0\0"u8)) return null;
        var tiff = app1[6..];
        bool little;
        if (tiff[0] == 'I' && tiff[1] == 'I') little = true;
        else if (tiff[0] == 'M' && tiff[1] == 'M') little = false;
        else return null;
        ushort U16(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        uint U32(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
        var at = U32(tiff[4..]);
        if (at > tiff.Length - 2) return null;
        var entries = U16(tiff[(int)at..]);
        for (var i = 0; i < entries; i++)
        {
            var entry = (long)at + 2 + i * 12L;
            if (entry + 12 > tiff.Length) return null;
            var e = tiff.Slice((int)entry, 12);
            if (U16(e) != 0x0112) continue;
            var value = U16(e[8..]);
            return U16(e[2..]) == 3 && value is >= 1 and <= 8 ? value : null;
        }
        return null;
    }

    /// <summary>
    /// WebP: drops the EXIF and XMP chunks and clears their flags in the header. A WebP without the extended header
    /// cannot carry either and is returned as it is.
    /// </summary>
    public static byte[] StripWebp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8)) throw new InvalidImageException("Missing WebP header.");
        using var output = new MemoryStream(data.Length);
        output.Write(data[..12]);
        var pos = 12;
        while (pos < data.Length)
        {
            if (pos + 8 > data.Length) throw new InvalidImageException("WebP chunk header is truncated.");
            var type = data.Slice(pos, 4);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]);
            var whole = 8 + (long)length + (length & 1); // chunks are padded to an even length
            if (pos + 8 + (long)length > data.Length) throw new InvalidImageException("WebP chunk length is invalid.");
            var take = (int)Math.Min(whole, data.Length - pos);
            if (!(type.SequenceEqual("EXIF"u8) || type.SequenceEqual("XMP "u8)))
            {
                var start = (int)output.Position;
                output.Write(data.Slice(pos, take));
                if ((take & 1) == 1) output.WriteByte(0);
                if (type.SequenceEqual("VP8X"u8) && length >= 1)
                {
                    var buffer = output.GetBuffer();
                    buffer[start + 8] &= unchecked((byte)~0x0C); // the "has EXIF" and "has XMP" flags
                }
            }
            pos += take;
        }
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    public static byte[] StripPng(ReadOnlySpan<byte> data)
    {
        if (data.Length < PngSignature.Length || !data[..PngSignature.Length].SequenceEqual(PngSignature)) throw new InvalidImageException("Missing PNG signature.");
        using var output = new MemoryStream(data.Length);
        output.Write(PngSignature);
        var pos = PngSignature.Length;
        var first = true;
        while (true)
        {
            if (pos + 12 > data.Length) throw new InvalidImageException("PNG ends before the IEND chunk.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            if (length > int.MaxValue || pos + 12 + (long)length > data.Length) throw new InvalidImageException("PNG chunk length is invalid.");
            var type = System.Text.Encoding.ASCII.GetString(data.Slice(pos + 4, 4));
            if (first && type != "IHDR") throw new InvalidImageException("PNG must start with an IHDR chunk.");
            first = false;
            var total = 12 + (int)length; // length + type + data + CRC
            if (!PngMetadataChunks.Contains(type)) output.Write(data.Slice(pos, total));
            pos += total;
            if (type == "IEND") return output.ToArray(); // trailing bytes are dropped
        }
    }
}

/// <summary>The uploaded bytes are not a well-formed image.</summary>
public sealed class InvalidImageException(string message) : Exception(message);
