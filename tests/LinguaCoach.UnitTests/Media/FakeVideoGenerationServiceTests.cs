using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Infrastructure.Videos;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Media;

public sealed class FakeVideoGenerationServiceTests
{
    private static FakeVideoGenerationService CreateSut() =>
        new(NullLogger<FakeVideoGenerationService>.Instance);

    [Fact]
    public async Task GenerateVideoAsync_always_succeeds_and_returns_mp4_content_type()
    {
        var sut = CreateSut();

        var result = await sut.GenerateVideoAsync("a mouth saying 'th'", new VideoGenerationOptions());

        result.Success.Should().BeTrue();
        result.VideoContentType.Should().Be("video/mp4");
        result.VideoBytes.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task GenerateVideoAsync_different_prompts_produce_different_bytes()
    {
        var sut = CreateSut();

        var a = await sut.GenerateVideoAsync("prompt one", new VideoGenerationOptions());
        var b = await sut.GenerateVideoAsync("a completely different prompt", new VideoGenerationOptions());

        a.VideoBytes.Should().NotEqual(b.VideoBytes);
    }

    [Fact]
    public async Task GenerateVideoAsync_reports_the_requested_duration_as_the_clip_duration()
    {
        var sut = CreateSut();

        var result = await sut.GenerateVideoAsync("a sound", new VideoGenerationOptions(DurationSeconds: 8));

        result.ClipDurationMs.Should().Be(8000);
    }
}
