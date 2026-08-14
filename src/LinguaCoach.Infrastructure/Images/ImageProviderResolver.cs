using LinguaCoach.Application.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Images;

/// <summary>Mirrors <c>TtsProviderResolver</c> exactly: resolves the DB-configured
/// provider/model for an image-generation category, then returns the matching
/// <see cref="IImageGenerationService"/> implementation.</summary>
public sealed class ImageProviderResolver
{
    private readonly IAiProviderResolver _resolver;
    private readonly IServiceProvider _services;
    private readonly ILogger<ImageProviderResolver> _logger;

    public ImageProviderResolver(
        IAiProviderResolver resolver,
        IServiceProvider services,
        ILogger<ImageProviderResolver> logger)
    {
        _resolver = resolver;
        _services = services;
        _logger = logger;
    }

    public (IImageGenerationService Service, ImageGenerationOptions Options) Resolve(
        string featureKey, string categoryKey)
    {
        var selection = _resolver.ResolveImage(featureKey, categoryKey);

        IImageGenerationService service = selection.ProviderName.ToLowerInvariant() switch
        {
            "openai" => _services.GetRequiredService<OpenAiImageGenerationService>(),
            "gemini" => _services.GetRequiredService<GeminiImageGenerationService>(),
            "fake" => _services.GetRequiredService<FakeImageGenerationService>(),
            _ => throw new AiConfigurationUnavailableException(
                $"Unsupported image generation provider '{selection.ProviderName}' for '{featureKey}'.")
        };

        _logger.LogDebug(
            "Resolved image generation FeatureKey={FeatureKey} CategoryKey={CategoryKey} Provider={Provider} Model={Model}",
            featureKey, categoryKey, selection.ProviderName, selection.ModelName);

        return (service, new ImageGenerationOptions(
            selection.ModelName, selection.ApiKeyOverride, selection.EndpointOverride));
    }
}
