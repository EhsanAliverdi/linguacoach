using System.Security.Claims;
using System.Linq;
using LinguaCoach.Application.Media;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaCoach.Api.Controllers;

/// <summary>
/// Reusable AI media generation — an admin supplies a text prompt/script, gets back a preview
/// (image or audio), and decides whether to attach it anywhere. Deliberately not scoped to
/// Lessons: <see cref="IGeneratedMediaAssetService"/> is feature-agnostic, so any future admin
/// content-authoring surface can call the same endpoints.
/// </summary>
[ApiController]
[Route("api/admin/generated-media")]
[Authorize(Roles = "Admin")]
public sealed class AdminGeneratedMediaController : ControllerBase
{
    private readonly IGeneratedMediaAssetService _mediaService;

    public AdminGeneratedMediaController(IGeneratedMediaAssetService mediaService) => _mediaService = mediaService;

    // POST api/admin/generated-media
    [HttpPost]
    public async Task<IActionResult> Generate([FromBody] GenerateMediaRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _mediaService.GenerateAsync(
                new GenerateMediaRequest(
                    body.MediaType, body.SourceText, body.Tags, body.Voice, body.TargetLanguageCode,
                    body.Content, body.PromptMode, body.Description),
                GetCurrentUserId(), ct);
            return Ok(result);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/generated-media/{id}/mark-attached
    [HttpPost("{id:guid}/mark-attached")]
    public async Task<IActionResult> MarkAttached(Guid id, CancellationToken ct)
    {
        var result = await _mediaService.MarkAttachedAsync(id, ct);
        return result is null ? NotFound() : Ok(result);
    }

    // PATCH api/admin/generated-media/{id}/manually-reviewed  { value }
    [HttpPatch("{id:guid}/manually-reviewed")]
    public async Task<IActionResult> SetManuallyReviewed(Guid id, [FromBody] SetManuallyReviewedRequestBody body, CancellationToken ct)
    {
        var result = await _mediaService.SetManuallyReviewedAsync(id, body.Value, ct);
        return result is null ? NotFound() : Ok(result);
    }

    // GET api/admin/generated-media?mediaType=Image|Audio|Video
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? mediaType, CancellationToken ct)
    {
        var result = await _mediaService.ListAsync(mediaType, ct);
        return Ok(result);
    }

    // GET api/admin/generated-media/{id}
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _mediaService.GetByIdAsync(id, ct);
        return result is null ? NotFound() : Ok(result);
    }

    // GET api/admin/generated-media/by-url?url=/api/lesson-media/generated-media/system/abc123.png
    // Resolves a Lesson-embedded <img>/<audio> src to its asset — used by the Lesson editor's
    // "Edit" button on an embedded image, which only has the rendered src, never the asset id.
    [HttpGet("by-url")]
    public async Task<IActionResult> GetByUrl([FromQuery] string url, CancellationToken ct)
    {
        var result = await _mediaService.GetByUrlAsync(url, ct);
        return result is null ? NotFound() : Ok(result);
    }

    // POST api/admin/generated-media/register-existing
    // Backfills a Media Library entry for a Lesson-embedded image/audio/video that predates
    // 2026-08-19 auto-registration — see IGeneratedMediaAssetService.RegisterExistingByUrlAsync.
    // Called from the Lesson editor's "Edit image" flow when GetByUrl (above) 404s.
    [HttpPost("register-existing")]
    public async Task<IActionResult> RegisterExisting([FromBody] RegisterExistingRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _mediaService.RegisterExistingByUrlAsync(
                body.Url, body.Description, body.Tags, body.Content, GetCurrentUserId(), ct);
            return Ok(result);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // PUT api/admin/generated-media/{id}
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateMetadata(Guid id, [FromBody] UpdateMediaAssetRequestBody body, CancellationToken ct)
    {
        var result = await _mediaService.UpdateMetadataAsync(
            id, new UpdateMediaAssetRequest(body.SourceText, body.Tags, body.Content, body.Description), ct);
        return result is null ? NotFound() : Ok(result);
    }

    // GET api/admin/generated-media/{id}/usages
    [HttpGet("{id:guid}/usages")]
    public async Task<IActionResult> GetUsages(Guid id, CancellationToken ct)
        => Ok(await _mediaService.GetUsagesAsync(id, ct));

    // POST api/admin/generated-media/{id}/replace-file  (multipart/form-data, field name "file")
    // Overwrites the asset's existing file — same storage key, so every Lesson embedding it keeps
    // working with no Lesson-side change. Used by the media editor's "upload replacement" and
    // "save edits from canvas" actions.
    [HttpPost("{id:guid}/replace-file")]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IActionResult> ReplaceFile(Guid id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "A file is required." });

        var contentType = file.ContentType?.Split(';')[0].Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(contentType))
            return BadRequest(new { error = "File content type is required." });

        try
        {
            await using var stream = file.OpenReadStream();
            var result = await _mediaService.ReplaceFileAsync(id, stream, contentType, ct);
            return result is null ? NotFound() : Ok(result);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/generated-media/{id}/regenerate-preview
    // AI-generates a replacement from a new/edited prompt but persists nothing — the admin
    // previews the result and explicitly confirms (POST .../regenerate-confirm) or discards it.
    [HttpPost("{id:guid}/regenerate-preview")]
    public async Task<IActionResult> RegeneratePreview(Guid id, [FromBody] RegeneratePreviewRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _mediaService.RegeneratePreviewAsync(id, body.SourceText, ct);
            return result is null ? NotFound() : Ok(result);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/generated-media/{id}/regenerate-confirm
    // Persists a result previously returned by regenerate-preview — same storage key, so every
    // Lesson embedding this asset picks up the new file with no Lesson-side change. Never calls
    // the AI provider itself (the preview call already did, and was already cost-logged).
    [HttpPost("{id:guid}/regenerate-confirm")]
    public async Task<IActionResult> RegenerateConfirm(Guid id, [FromBody] RegenerateConfirmRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _mediaService.RegenerateConfirmAsync(
                id, new RegenerateConfirmRequest(body.DataUrl, body.SourceText, body.Tags, body.Content, body.Description), ct);
            return result is null ? NotFound() : Ok(result);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/generated-media/{id}/edit-chat
    // One turn of the Media Editor's "Chat with AI" image-edit panel — sends an instruction against
    // a reference image and returns a preview (never written to the asset). The admin accepts a
    // result via the existing replace-file endpoint, or keeps chatting.
    [HttpPost("{id:guid}/edit-chat")]
    public async Task<IActionResult> EditChat(Guid id, [FromBody] ImageEditChatRequestBody body, CancellationToken ct)
    {
        try
        {
            var history = (body.History ?? []).Select(t => new ImageEditChatTurn(t.Role, t.Text)).ToList();
            var result = await _mediaService.EditChatAsync(
                id, new ImageEditChatRequest(history, body.Message, body.ReferenceImageDataUrl), ct);
            return Ok(result);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // DELETE api/admin/generated-media/{id}
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var deleted = await _mediaService.DeleteAsync(id, ct);
        return deleted ? NoContent() : NotFound();
    }

    private Guid? GetCurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public sealed record GenerateMediaRequestBody(
        string MediaType, string SourceText, IReadOnlyList<string>? Tags = null,
        string? Voice = null, string? TargetLanguageCode = null, string? Content = null,
        bool PromptMode = false, string? Description = null);

    public sealed record UpdateMediaAssetRequestBody(
        string? SourceText, IReadOnlyList<string>? Tags = null, string? Content = null, string? Description = null);

    public sealed record RegisterExistingRequestBody(
        string Url, string Description, IReadOnlyList<string>? Tags = null, string? Content = null);

    public sealed record RegeneratePreviewRequestBody(string SourceText);

    public sealed record RegenerateConfirmRequestBody(
        string DataUrl, string SourceText, IReadOnlyList<string>? Tags = null, string? Content = null,
        string? Description = null);

    public sealed record ImageEditChatTurnBody(string Role, string Text);

    public sealed record ImageEditChatRequestBody(
        string Message, IReadOnlyList<ImageEditChatTurnBody>? History = null, string? ReferenceImageDataUrl = null);

    public sealed record SetManuallyReviewedRequestBody(bool Value);
}
