using System.Security.Claims;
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
                new GenerateMediaRequest(body.MediaType, body.SourceText, body.Tags, body.Voice, body.TargetLanguageCode, body.Content),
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

    // GET api/admin/generated-media?mediaType=Image|Audio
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

    // PUT api/admin/generated-media/{id}
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateMetadata(Guid id, [FromBody] UpdateMediaAssetRequestBody body, CancellationToken ct)
    {
        var result = await _mediaService.UpdateMetadataAsync(id, new UpdateMediaAssetRequest(body.SourceText, body.Tags, body.Content), ct);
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

    // POST api/admin/generated-media/{id}/regenerate
    // AI-regenerates an existing asset in place from a new/edited prompt — same storage key, same
    // cost-logged pipeline as POST /generated-media, but overwrites instead of creating a new row.
    [HttpPost("{id:guid}/regenerate")]
    public async Task<IActionResult> Regenerate(Guid id, [FromBody] RegenerateMediaRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _mediaService.RegenerateAsync(id, body.SourceText, body.Tags, body.Content, ct);
            return result is null ? NotFound() : Ok(result);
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
        string? Voice = null, string? TargetLanguageCode = null, string? Content = null);

    public sealed record UpdateMediaAssetRequestBody(
        string SourceText, IReadOnlyList<string>? Tags = null, string? Content = null);

    public sealed record RegenerateMediaRequestBody(
        string SourceText, IReadOnlyList<string>? Tags = null, string? Content = null);
}
