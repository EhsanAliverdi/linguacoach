using LinguaCoach.Application.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Videos;

/// <summary>Mirrors <c>ImageProviderResolver</c> exactly: resolves the DB-configured
/// provider/model for a video-generation category, then returns the matching
/// <see cref="IVideoGenerationService"/> implementation. Only "gemini" (Veo) and "fake" are
/// possible today — see <see cref="IAiProviderResolver.ResolveVideo"/>'s doc comment for why
/// there's no second real provider to fall back to.</summary>
public sealed class VideoProviderResolver
{
    private readonly IAiProviderResolver _resolver;
    private readonly IServiceProvider _services;
    private readonly ILogger<VideoProviderResolver> _logger;

    public VideoProviderResolver(
        IAiProviderResolver resolver,
        IServiceProvider services,
        ILogger<VideoProviderResolver> logger)
    {
        _resolver = resolver;
        _services = services;
        _logger = logger;
    }

    public (IVideoGenerationService Service, VideoGenerationOptions Options) Resolve(
        string featureKey, string categoryKey, int durationSeconds = 10)
    {
        var selection = _resolver.ResolveVideo(featureKey, categoryKey);

        IVideoGenerationService service = selection.ProviderName.ToLowerInvariant() switch
        {
            "gemini" => _services.GetRequiredService<GeminiVideoGenerationService>(),
            "fake" => _services.GetRequiredService<FakeVideoGenerationService>(),
            _ => throw new AiConfigurationUnavailableException(
                $"Unsupported video generation provider '{selection.ProviderName}' for '{featureKey}'.")
        };

        _logger.LogDebug(
            "Resolved video generation FeatureKey={FeatureKey} CategoryKey={CategoryKey} Provider={Provider} Model={Model}",
            featureKey, categoryKey, selection.ProviderName, selection.ModelName);

        return (service, new VideoGenerationOptions(
            selection.ModelName, selection.ApiKeyOverride, selection.EndpointOverride, durationSeconds));
    }
}
