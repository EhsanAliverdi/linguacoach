using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Storage;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Ai;

/// <summary>
/// 2026-08-13 — extracted from <c>LessonAiReviewService</c> (its original, only caller) so
/// Exercise's and Module's own AI Review services can reuse the exact same "read an embedded
/// image's bytes from storage for real vision inspection" logic instead of each re-implementing
/// it. Every embed in this app (Lesson body, Exercise schema content blocks) resolves to a
/// storage key the same way — a "/api/lesson-media/{key}" (or equivalent) URL prefix — so this
/// takes plain `src` strings rather than any one caller's own block/element shape.
/// </summary>
internal static class AiImageExtractionHelper
{
    private const string LessonMediaPrefix = "/api/lesson-media/";

    /// <summary>Reads each embedded image's actual bytes from storage (by the storage-key identity
    /// every "/api/lesson-media/{key}" embed's src is built from). A missing/unreadable file is
    /// skipped rather than failing the whole review — the text-only content is still worth
    /// reviewing.</summary>
    public static async Task<List<AiImageAttachment>> LoadImageAttachmentsFromLessonMediaAsync(
        IFileStorageService storage, IEnumerable<string?> imgSrcs, ILogger logger, CancellationToken ct)
    {
        var attachments = new List<AiImageAttachment>();

        foreach (var src in imgSrcs.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            var index = src!.IndexOf(LessonMediaPrefix, StringComparison.Ordinal);
            if (index < 0) continue;
            var storageKey = src[(index + LessonMediaPrefix.Length)..];

            try
            {
                await using var stream = await storage.ReadAsync(storageKey, ct);
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct);
                attachments.Add(new AiImageAttachment(ms.ToArray(), MimeTypeFor(storageKey)));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read image {StorageKey} for AI review; reviewing without it.", storageKey);
            }
        }

        return attachments;
    }

    public static string MimeTypeFor(string storageKey) => storageKey.ToLowerInvariant() switch
    {
        var k when k.EndsWith(".jpg") || k.EndsWith(".jpeg") => "image/jpeg",
        var k when k.EndsWith(".webp") => "image/webp",
        _ => "image/png",
    };
}
