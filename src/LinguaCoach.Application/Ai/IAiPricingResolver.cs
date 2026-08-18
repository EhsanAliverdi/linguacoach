namespace LinguaCoach.Application.Ai;

/// <summary>Resolved pricing for one provider/model pair. InputPer1KCharacters is only ever set for
/// non-token-billed models (TTS) — null for LLM pricing. PerImage is only ever set for image
/// generation models — null for LLM/TTS pricing.</summary>
public sealed record ResolvedModelPricing(
    decimal InputPer1KTokens, decimal OutputPer1KTokens, decimal? InputPer1KCharacters = null,
    decimal? PerImage = null,
    /// <summary>Veo-style per-second video pricing — appsettings-config-only for now (no DB
    /// override column yet; add one if a process without appsettings.json, e.g.
    /// tools/LinguaCoach.ContentSeeder, ever needs to see this too, mirroring how PerImage/
    /// InputPer1KCharacters already work).</summary>
    decimal? PerVideoSecond = null);

/// <summary>
/// Resolves AI model pricing. Priority: active DB override → appsettings config → null (zero cost).
/// </summary>
public interface IAiPricingResolver
{
    /// <summary>Returns the effective pricing for the given provider/model, or null if none configured.</summary>
    Task<ResolvedModelPricing?> ResolveAsync(string providerName, string modelName, CancellationToken ct = default);
}
