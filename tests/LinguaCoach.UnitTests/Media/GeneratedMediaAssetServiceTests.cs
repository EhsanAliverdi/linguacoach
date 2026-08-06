using FluentAssertions;
using LinguaCoach.Application.Media;
using LinguaCoach.Infrastructure.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Media;

/// <summary>Unit tests for GeneratedMediaAssetService.GenerateAsync's validation guards — the
/// TtsProviderResolver/ImageProviderResolver/DbContext/pricing-resolver dependencies are
/// unavailable in a unit test, so only paths where a guard fires before any of them is touched
/// are covered here (mirrors ListeningAudioServiceTests' "pass null! when the guard fires first"
/// convention). Real provider-call round-trips are covered by
/// AdminGeneratedMediaEndpointTests (integration, via ActivityTestFactory's fake providers).</summary>
public sealed class GeneratedMediaAssetServiceTests
{
    private static GeneratedMediaAssetService CreateSut() =>
        new(null!, null!, null!, null!, null!, NullLogger<GeneratedMediaAssetService>.Instance);

    [Fact]
    public async Task GenerateAsync_rejects_empty_source_text()
    {
        var sut = CreateSut();

        var act = () => sut.GenerateAsync(
            new GenerateMediaRequest("Image", "   "), createdByUserId: null);

        await act.Should().ThrowAsync<GeneratedMediaGenerationException>();
    }

    [Fact]
    public async Task GenerateAsync_rejects_video_as_not_yet_supported()
    {
        var sut = CreateSut();

        var act = () => sut.GenerateAsync(
            new GenerateMediaRequest("Video", "A short clip."), createdByUserId: null);

        await act.Should().ThrowAsync<GeneratedMediaGenerationException>();
    }

    [Fact]
    public async Task GenerateAsync_rejects_an_unrecognized_media_type()
    {
        var sut = CreateSut();

        var act = () => sut.GenerateAsync(
            new GenerateMediaRequest("Holograph", "Something futuristic."), createdByUserId: null);

        await act.Should().ThrowAsync<GeneratedMediaGenerationException>();
    }
}
