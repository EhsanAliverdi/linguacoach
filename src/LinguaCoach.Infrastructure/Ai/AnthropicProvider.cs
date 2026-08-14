using Anthropic.SDK;
using Anthropic.SDK.Messaging;
using LinguaCoach.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Ai;

public sealed class AnthropicProvider : IAiProvider
{
    private const string DefaultModel = "claude-sonnet-4-6";
    private readonly IConfiguration _configuration;
    private readonly ILogger<AnthropicProvider> _logger;
    private readonly IAiPricingResolver _pricingResolver;

    public AnthropicProvider(IConfiguration configuration, ILogger<AnthropicProvider> logger, IAiPricingResolver pricingResolver)
    {
        _configuration = configuration;
        _logger = logger;
        _pricingResolver = pricingResolver;
    }

    public string ProviderName => "anthropic";

    public async Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
    {
        // ApiKeyOverride (from DB) takes precedence over env/config.
        var apiKey = request.ApiKeyOverride
            ?? _configuration["Anthropic:ApiKey"]
            ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiConfigurationUnavailableException(
                "Anthropic API key is not configured.",
                new InvalidOperationException("Set Anthropic:ApiKey, ANTHROPIC_API_KEY, or store it via admin."));
        }

        var modelToUse = string.IsNullOrWhiteSpace(request.ModelHint) ? DefaultModel : request.ModelHint;

        var client = new AnthropicClient(apiKey);
        var message = BuildMessage(request);
        var parameters = new MessageParameters
        {
            Messages = [message],
            Model = modelToUse,
            MaxTokens = request.MaxOutputTokens,
            Stream = false,
        };

        MessageResponse result;
        try
        {
            result = await client.Messages.GetClaudeMessageAsync(parameters, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Anthropic API call failed for prompt key {Key}", request.PromptKey);
            throw new AiProviderException($"Anthropic call failed: {ex.Message}", ex);
        }

        var responseText = result.Message.ToString();
        if (string.IsNullOrWhiteSpace(responseText))
        {
            throw new AiProviderException(
                "Anthropic response did not include text content.",
                new InvalidOperationException("Empty response from Anthropic API."));
        }

        var inputTokens = result.Usage?.InputTokens ?? 0;
        var outputTokens = result.Usage?.OutputTokens ?? 0;
        var resolved = await _pricingResolver.ResolveAsync(ProviderName, modelToUse, ct);
        var cost = resolved is null
            ? 0m
            : (inputTokens / 1000m) * resolved.InputPer1KTokens + (outputTokens / 1000m) * resolved.OutputPer1KTokens;

        if (resolved is null)
        {
            _logger.LogInformation(
                "Anthropic call complete: key={Key} input={Input} output={Output}; pricing not configured for model {Model}.",
                request.PromptKey, inputTokens, outputTokens, modelToUse);
        }
        else
        {
            _logger.LogInformation(
                "Anthropic call complete: key={Key} input={Input} output={Output} cost=${Cost:F6}",
                request.PromptKey, inputTokens, outputTokens, cost);
        }

        return new AiResponse(responseText, inputTokens, outputTokens, cost, modelToUse, ProviderName);
    }

    /// <summary>Plain text when there are no image attachments (unchanged from before); otherwise
    /// a content list mixing <see cref="TextContent"/> and <see cref="ImageContent"/> blocks, per
    /// Anthropic's multimodal message shape.</summary>
    private static Message BuildMessage(AiRequest request)
    {
        if (request.ImageAttachments is not { Count: > 0 })
            return new Message(RoleType.User, request.RenderedPrompt);

        var content = new List<ContentBase> { new TextContent { Text = request.RenderedPrompt } };
        content.AddRange(request.ImageAttachments.Select(a => new ImageContent
        {
            Source = new ImageSource
            {
                MediaType = a.MimeType,
                Data = Convert.ToBase64String(a.Bytes),
            },
        }));

        return new Message { Role = RoleType.User, Content = content };
    }
}
