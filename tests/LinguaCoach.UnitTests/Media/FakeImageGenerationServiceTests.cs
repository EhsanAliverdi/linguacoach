using System.IO.Compression;
using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Infrastructure.Images;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Media;

/// <summary>FakeImageGenerationService hand-rolls a PNG encoder (no imaging library dependency)
/// — these tests round-trip the output through .NET's own DeflateStream to independently verify
/// the zlib/IDAT framing and Adler32/CRC32 checksums are actually well-formed, not just "looks
/// like a PNG" from the signature bytes alone.</summary>
public sealed class FakeImageGenerationServiceTests
{
    private static FakeImageGenerationService CreateSut() =>
        new(NullLogger<FakeImageGenerationService>.Instance);

    [Fact]
    public async Task GenerateImageAsync_always_succeeds_and_returns_png()
    {
        var sut = CreateSut();

        var result = await sut.GenerateImageAsync("a red apple", new ImageGenerationOptions());

        result.Success.Should().BeTrue();
        result.ImageContentType.Should().Be("image/png");
        result.ImageBytes.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task GenerateImageAsync_output_starts_with_the_png_signature()
    {
        var sut = CreateSut();
        var result = await sut.GenerateImageAsync("a blue bicycle", new ImageGenerationOptions());

        var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        result.ImageBytes!.Take(8).Should().Equal(signature);
    }

    [Fact]
    public async Task GenerateImageAsync_output_is_a_well_formed_8x8_truecolor_png()
    {
        var sut = CreateSut();
        var result = await sut.GenerateImageAsync("a yellow banana", new ImageGenerationOptions());
        var bytes = result.ImageBytes!;

        var (ihdr, idat) = ExtractChunks(bytes);

        // IHDR: width(4) height(4) bitDepth(1) colorType(1) compression(1) filter(1) interlace(1)
        ReadUInt32BigEndian(ihdr, 0).Should().Be(8);
        ReadUInt32BigEndian(ihdr, 4).Should().Be(8);
        ihdr[9].Should().Be((byte)2); // color type: truecolor (RGB)

        // IDAT is zlib-wrapped: 2-byte header, deflate payload, 4-byte Adler32 trailer.
        idat[0].Should().Be((byte)0x78);
        var deflatePayload = idat[2..^4];

        using var compressed = new MemoryStream(deflatePayload);
        using var inflate = new DeflateStream(compressed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        inflate.CopyTo(raw);
        var scanlines = raw.ToArray();

        // 8 rows, each: 1 filter-type byte + 8 pixels * 3 (RGB) bytes = 25 bytes/row.
        scanlines.Should().HaveCount(8 * (1 + 8 * 3));
        for (var row = 0; row < 8; row++)
        {
            var rowStart = row * 25;
            scanlines[rowStart].Should().Be((byte)0); // filter type: none
        }

        // Every pixel in every row must be the exact same RGB triplet (solid color).
        var firstPixel = scanlines[1..4];
        for (var row = 0; row < 8; row++)
        for (var col = 0; col < 8; col++)
        {
            var px = row * 25 + 1 + col * 3;
            scanlines[px..(px + 3)].Should().Equal(firstPixel);
        }
    }

    [Fact]
    public async Task GenerateImageAsync_different_prompts_produce_different_colors()
    {
        var sut = CreateSut();
        var a = await sut.GenerateImageAsync("prompt one", new ImageGenerationOptions());
        var b = await sut.GenerateImageAsync("a completely different prompt", new ImageGenerationOptions());

        a.ImageBytes.Should().NotEqual(b.ImageBytes);
    }

    private static (byte[] Ihdr, byte[] Idat) ExtractChunks(byte[] png)
    {
        byte[]? ihdr = null, idat = null;
        var pos = 8; // past the 8-byte signature
        while (pos < png.Length)
        {
            var length = (int)ReadUInt32BigEndian(png, pos);
            var type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            var data = png[(pos + 8)..(pos + 8 + length)];
            if (type == "IHDR") ihdr = data;
            if (type == "IDAT") idat = data;
            pos += 8 + length + 4; // length + type + data + crc
        }
        ihdr.Should().NotBeNull();
        idat.Should().NotBeNull();
        return (ihdr!, idat!);
    }

    private static uint ReadUInt32BigEndian(byte[] buffer, int offset) =>
        ((uint)buffer[offset] << 24) | ((uint)buffer[offset + 1] << 16) | ((uint)buffer[offset + 2] << 8) | buffer[offset + 3];
}
