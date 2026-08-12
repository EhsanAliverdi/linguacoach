using System.Diagnostics;
using LinguaCoach.Application.Ai;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Images;

/// <summary>Generates a real, small, valid PNG (a solid-color square) — mirrors
/// <c>FakeTextToSpeechService</c>'s real-silent-WAV convention so tests/dev never need a real
/// API key.</summary>
internal sealed class FakeImageGenerationService : IImageGenerationService
{
    private readonly ILogger<FakeImageGenerationService> _logger;

    public FakeImageGenerationService(ILogger<FakeImageGenerationService> logger) => _logger = logger;

    public Task<ImageGenerationResult> GenerateImageAsync(
        string prompt, ImageGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var bytes = BuildSolidColorPng(prompt);
        sw.Stop();

        _logger.LogInformation(
            "Fake image generated Provider={Provider} DurationMs={DurationMs} Bytes={Bytes}",
            "Fake", sw.ElapsedMilliseconds, bytes.Length);

        return Task.FromResult(new ImageGenerationResult(
            Success: true,
            ImageBytes: bytes,
            ImageContentType: "image/png",
            Provider: "Fake",
            DurationMs: sw.ElapsedMilliseconds));
    }

    /// <summary>Fake edit: same real-PNG trick as <see cref="GenerateImageAsync"/>, seeded from the
    /// instruction text so different edit messages visibly differ — good enough for tests/dev,
    /// never a real edit of the input bytes.</summary>
    public Task<ImageEditResult> EditImageAsync(
        IReadOnlyList<ImageEditTurn> history, string message, byte[] referenceImageBytes,
        string referenceImageContentType, ImageGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var bytes = BuildSolidColorPng(message);
        sw.Stop();

        return Task.FromResult(new ImageEditResult(
            Success: true, ImageBytes: bytes, ImageContentType: "image/png",
            ResponseText: $"(fake) Edited: {message}", Provider: "Fake", DurationMs: sw.ElapsedMilliseconds));
    }

    /// <summary>Builds a minimal valid 8x8 solid-color PNG entirely by hand (no imaging library
    /// dependency) — the color is derived from the prompt so different prompts visibly differ.</summary>
    private static byte[] BuildSolidColorPng(string prompt)
    {
        const int size = 8;
        var hash = prompt.GetHashCode();
        byte r = (byte)(hash & 0xFF), g = (byte)((hash >> 8) & 0xFF), b = (byte)((hash >> 16) & 0xFF);

        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms))
        {
            writer.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }); // PNG signature

            WriteChunk(writer, "IHDR", BuildIhdr(size, size));

            var rawScanlines = new byte[(1 + size * 3) * size];
            for (var y = 0; y < size; y++)
            {
                var rowStart = y * (1 + size * 3);
                rawScanlines[rowStart] = 0; // filter type: none
                for (var x = 0; x < size; x++)
                {
                    var px = rowStart + 1 + x * 3;
                    rawScanlines[px] = r;
                    rawScanlines[px + 1] = g;
                    rawScanlines[px + 2] = b;
                }
            }
            WriteChunk(writer, "IDAT", ZlibStore(rawScanlines));

            WriteChunk(writer, "IEND", []);
        }
        return ms.ToArray();
    }

    private static byte[] BuildIhdr(int width, int height)
    {
        var ihdr = new byte[13];
        WriteUInt32BigEndian(ihdr, 0, (uint)width);
        WriteUInt32BigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type: truecolor (RGB)
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        return ihdr;
    }

    /// <summary>PNG requires zlib-wrapped IDAT data. .NET has no built-in raw zlib writer, but an
    /// uncompressed ("stored") DEFLATE block wrapped in a minimal zlib header/trailer is valid
    /// zlib and trivial to hand-roll — plenty for an 8x8 placeholder image.</summary>
    private static byte[] ZlibStore(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms))
        {
            writer.Write((byte)0x78); // zlib header: deflate, 32k window
            writer.Write((byte)0x01); // no dict, fastest level

            var offset = 0;
            while (offset < data.Length || offset == 0)
            {
                var blockLength = Math.Min(65535, data.Length - offset);
                var isFinal = offset + blockLength >= data.Length;
                writer.Write((byte)(isFinal ? 1 : 0));
                writer.Write((ushort)blockLength);
                writer.Write((ushort)~blockLength);
                writer.Write(data, offset, blockLength);
                offset += blockLength;
                if (data.Length == 0) break;
            }

            writer.Write(Adler32(data));
        }
        return ms.ToArray();
    }

    private static uint Adler32(byte[] data)
    {
        const uint modAdler = 65521;
        uint a = 1, b = 0;
        foreach (var t in data)
        {
            a = (a + t) % modAdler;
            b = (b + a) % modAdler;
        }
        var value = (b << 16) | a;
        var bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        return BitConverter.ToUInt32(bytes, 0);
    }

    private static void WriteChunk(BinaryWriter writer, string type, byte[] data)
    {
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        WriteUInt32BigEndianDirect(writer, (uint)data.Length);
        writer.Write(typeBytes);
        writer.Write(data);
        var crcInput = typeBytes.Concat(data).ToArray();
        WriteUInt32BigEndianDirect(writer, Crc32(crcInput));
    }

    private static void WriteUInt32BigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static void WriteUInt32BigEndianDirect(BinaryWriter writer, uint value)
    {
        var buffer = new byte[4];
        WriteUInt32BigEndian(buffer, 0, value);
        writer.Write(buffer);
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var t in data)
            crc = Crc32Table[(crc ^ t) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
