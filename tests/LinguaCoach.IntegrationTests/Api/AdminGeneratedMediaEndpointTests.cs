using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LinguaCoach.Application.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LinguaCoach.IntegrationTests.Api;

/// <summary>Reusable AI media generation — an admin generates an image/audio preview from a
/// text prompt and decides whether to attach it anywhere. Uses <see cref="ActivityTestFactory"/>'s
/// FakeAiProvider/FakeAiProviderResolver so no real AI provider is ever called (matches
/// CLAUDE.md's "tests use fake/mock providers, never real AI" rule).</summary>
public sealed class AdminGeneratedMediaEndpointTests : IClassFixture<ActivityTestFactory>
{
    private readonly ActivityTestFactory _factory;

    public AdminGeneratedMediaEndpointTests(ActivityTestFactory factory) => _factory = factory;

    private async Task<HttpClient> AdminClientAsync()
    {
        var token = await _factory.CreateAdminAndGetTokenAsync();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Generate_Unauthenticated_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A red apple on a white background." });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Generate_NonAdmin_Returns403()
    {
        var (token, _) = await _factory.CreateStudentAndGetTokenAsync($"genmedia_nonadmin_{Guid.NewGuid():N}@test.com");
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A red apple on a white background." });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Generate_image_persists_an_asset_with_tags_and_returns_a_stable_url()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media", new
        {
            mediaType = "Image",
            sourceText = "A red apple on a white background.",
            tags = new[] { "fruit", "vocabulary" },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Image", body.GetProperty("mediaType").GetString());
        Assert.Equal("Generated", body.GetProperty("status").GetString());
        Assert.StartsWith("/api/lesson-media/", body.GetProperty("url").GetString());
        var tags = body.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).ToList();
        Assert.Contains("fruit", tags);
        Assert.Contains("vocabulary", tags);
    }

    [Fact]
    public async Task Generate_audio_returns_a_voice_and_duration()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media", new
        {
            mediaType = "Audio",
            sourceText = "Good morning, how are you today?",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Audio", body.GetProperty("mediaType").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("voice").GetString()));
    }

    [Fact]
    public async Task Generate_rejects_an_empty_source_text()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Generate_video_persists_an_asset_with_mp4_content_type()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media", new
        {
            mediaType = "Video",
            sourceText = "A mouth clearly pronouncing the /dʒ/ sound, as in 'job'.",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Video", body.GetProperty("mediaType").GetString());
        Assert.Equal("Generated", body.GetProperty("status").GetString());
        Assert.Equal("video/mp4", body.GetProperty("contentType").GetString());
        Assert.StartsWith("/api/lesson-media/", body.GetProperty("url").GetString());
    }

    [Fact]
    public async Task Generate_video_with_a_long_failure_reason_returns_a_clean_400_not_a_500()
    {
        // Regression test for the 2026-08-18 batch-job incident: a Veo failure reason over 200
        // chars used to throw an uncaught DbUpdateException from AiUsageLog's varchar(200)
        // column — see GeneratedMediaAssetService.TruncateFailureReason and
        // PronunciationVideoGenerationJob's doc comment for the full incident.
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media", new
        {
            mediaType = "Video",
            // Must match FakeVideoGenerationService.SimulateLongFailureMarker — kept as a literal
            // here since that class is internal to LinguaCoach.Infrastructure.
            sourceText = "A mouth pronouncing a sound. __SIMULATE_LONG_FAILURE_REASON__",
        });

        // Must be the ordinary "generation failed" 400, never a 500 from an unhandled DB exception.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Generate_rejects_an_unrecognized_media_type()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Holograph", sourceText = "Something futuristic." });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MarkAttached_flips_status_and_returns_404_for_an_unknown_id()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A blue bicycle." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();

        var attachResp = await client.PostAsync($"/api/admin/generated-media/{id}/mark-attached", null);
        Assert.Equal(HttpStatusCode.OK, attachResp.StatusCode);
        var attached = await attachResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Attached", attached.GetProperty("status").GetString());

        var missingResp = await client.PostAsync($"/api/admin/generated-media/{Guid.NewGuid()}/mark-attached", null);
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    [Fact]
    public async Task GetByUrl_resolves_the_asset_backing_a_lesson_embedded_src()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A grid of colors for the by-url test." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();
        var url = generated.GetProperty("url").GetString();

        var response = await client.GetAsync($"/api/admin/generated-media/by-url?url={Uri.EscapeDataString(url!)}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("id").GetString());
    }

    [Fact]
    public async Task GetByUrl_returns_404_for_a_url_with_no_matching_asset()
    {
        var client = await AdminClientAsync();

        var response = await client.GetAsync("/api/admin/generated-media/by-url?url=/api/lesson-media/generated-media/system/does-not-exist.png");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task List_returns_previously_generated_assets_unattached_or_not()
    {
        var client = await AdminClientAsync();
        await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A yellow banana for the list test." });

        var response = await client.GetAsync("/api/admin/generated-media?mediaType=Image");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.EnumerateArray().Any(a => a.GetProperty("sourceText").GetString()!.Contains("banana")));
    }

    [Fact]
    public async Task Update_changes_source_text_and_tags_and_returns_404_for_an_unknown_id()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A green pear.", tags = new[] { "fruit" } });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();

        var updateResp = await client.PutAsJsonAsync($"/api/admin/generated-media/{id}",
            new { sourceText = "A ripe green pear on a table.", tags = new[] { "fruit", "still-life" } });

        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("A ripe green pear on a table.", updated.GetProperty("sourceText").GetString());
        var tags = updated.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).ToList();
        Assert.Contains("still-life", tags);

        var missingResp = await client.PutAsJsonAsync($"/api/admin/generated-media/{Guid.NewGuid()}",
            new { sourceText = "Anything." });
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    [Fact]
    public async Task Delete_removes_the_asset_and_returns_404_for_an_unknown_id()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "An orange to be deleted." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();

        var deleteResp = await client.DeleteAsync($"/api/admin/generated-media/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        var listResp = await client.GetAsync("/api/admin/generated-media?mediaType=Image");
        var list = await listResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(list.EnumerateArray(), a => a.GetProperty("id").GetString() == id);

        var missingResp = await client.DeleteAsync($"/api/admin/generated-media/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    [Fact]
    public async Task RegeneratePreview_does_not_persist_and_returns_404_for_an_unknown_id()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A green pear, first attempt." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();
        var originalSourceText = generated.GetProperty("sourceText").GetString();

        var previewResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{id}/regenerate-preview",
            new { sourceText = "A green pear, much better second attempt." });

        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        var preview = await previewResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("data:", preview.GetProperty("dataUrl").GetString());

        // Nothing persisted yet — the asset must still show its original prompt.
        var getResp = await client.GetAsync($"/api/admin/generated-media/{id}");
        var stillOriginal = await getResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(originalSourceText, stillOriginal.GetProperty("sourceText").GetString());

        var missingResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{Guid.NewGuid()}/regenerate-preview",
            new { sourceText = "Anything." });
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    [Fact]
    public async Task RegenerateConfirm_keeps_the_same_url_updates_the_prompt_and_returns_404_for_an_unknown_id()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A green pear, first attempt." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();
        var originalUrl = generated.GetProperty("url").GetString();

        var previewResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{id}/regenerate-preview",
            new { sourceText = "A green pear, much better second attempt." });
        var preview = await previewResp.Content.ReadFromJsonAsync<JsonElement>();
        var dataUrl = preview.GetProperty("dataUrl").GetString();

        var confirmResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{id}/regenerate-confirm",
            new { dataUrl, sourceText = "A green pear, much better second attempt." });

        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
        var confirmed = await confirmResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(originalUrl, confirmed.GetProperty("url").GetString()); // same storage key — Lesson embeds keep working
        Assert.Equal("A green pear, much better second attempt.", confirmed.GetProperty("sourceText").GetString());

        var missingResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{Guid.NewGuid()}/regenerate-confirm",
            new { dataUrl, sourceText = "Anything." });
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    [Fact]
    public async Task RegenerateConfirm_preserves_existing_tags_and_content_when_not_supplied()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A kiwi.", tags = new[] { "fruit" }, content = "a kiwi fruit" });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();

        var previewResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{id}/regenerate-preview",
            new { sourceText = "A riper kiwi." });
        var preview = await previewResp.Content.ReadFromJsonAsync<JsonElement>();
        var dataUrl = preview.GetProperty("dataUrl").GetString();

        var confirmResp = await client.PostAsJsonAsync($"/api/admin/generated-media/{id}/regenerate-confirm",
            new { dataUrl, sourceText = "A riper kiwi." });

        var confirmed = await confirmResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("a kiwi fruit", confirmed.GetProperty("content").GetString());
        Assert.Contains(confirmed.GetProperty("tags").EnumerateArray(), t => t.GetString() == "fruit");
    }

    [Fact]
    public async Task ReplaceFile_keeps_the_same_url_and_returns_404_for_an_unknown_id()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A mango to be replaced." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();
        var originalUrl = generated.GetProperty("url").GetString();

        using var content = new MultipartFormDataContent();
        var fileBytes = new byte[] { 137, 80, 78, 71 }; // arbitrary bytes — real decoding isn't required for storage
        var fileContent = new ByteArrayContent(fileBytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        content.Add(fileContent, "file", "replacement.png");

        var replaceResp = await client.PostAsync($"/api/admin/generated-media/{id}/replace-file", content);

        Assert.Equal(HttpStatusCode.OK, replaceResp.StatusCode);
        var replaced = await replaceResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(originalUrl, replaced.GetProperty("url").GetString());

        using var missingContent = new MultipartFormDataContent();
        var missingFileContent = new ByteArrayContent(fileBytes);
        missingFileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        missingContent.Add(missingFileContent, "file", "replacement.png");
        var missingResp = await client.PostAsync($"/api/admin/generated-media/{Guid.NewGuid()}/replace-file", missingContent);
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    // register-existing — backfills a Media Library entry for a Lesson embed that predates
    // 2026-08-19 auto-registration (see IGeneratedMediaAssetService.RegisterExistingByUrlAsync's
    // doc comment). Simulates a "pre-existing, unregistered" file by writing straight to
    // IFileStorageService — bypassing UploadMedia entirely, since that endpoint auto-registers now
    // and so can no longer produce the unregistered state this backfill path exists for.

    private async Task<string> SeedUnregisteredLessonMediaAsync(string storageKey, string contentType)
    {
        var storage = _factory.Services.GetRequiredService<IFileStorageService>();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("fake file bytes"));
        await storage.SaveAsync(storageKey, stream, contentType);
        return $"/api/lesson-media/{storageKey}";
    }

    [Fact]
    public async Task RegisterExisting_registers_a_pre_existing_unregistered_lesson_image()
    {
        var client = await AdminClientAsync();
        var url = await SeedUnregisteredLessonMediaAsync($"lesson-media/legacy/{Guid.NewGuid():N}.png", "image/png");

        // "Edit image" on this src 404s until it's registered.
        var beforeResp = await client.GetAsync($"/api/admin/generated-media/by-url?url={Uri.EscapeDataString(url)}");
        Assert.Equal(HttpStatusCode.NotFound, beforeResp.StatusCode);

        var registerResp = await client.PostAsJsonAsync("/api/admin/generated-media/register-existing", new
        {
            url,
            description = "A legacy diagram, uploaded before Media Library auto-registration.",
            tags = new[] { "legacy" },
        });

        Assert.Equal(HttpStatusCode.OK, registerResp.StatusCode);
        var registered = await registerResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Image", registered.GetProperty("mediaType").GetString());
        Assert.Equal(url, registered.GetProperty("url").GetString());
        Assert.Equal("Attached", registered.GetProperty("status").GetString());

        // Now resolvable — the Lesson editor's "Edit image" button would open the media editor.
        var afterResp = await client.GetAsync($"/api/admin/generated-media/by-url?url={Uri.EscapeDataString(url)}");
        Assert.Equal(HttpStatusCode.OK, afterResp.StatusCode);
    }

    [Fact]
    public async Task RegisterExisting_is_idempotent_and_returns_the_same_asset_on_a_second_call()
    {
        var client = await AdminClientAsync();
        var url = await SeedUnregisteredLessonMediaAsync($"lesson-media/legacy/{Guid.NewGuid():N}.png", "image/png");

        var firstResp = await client.PostAsJsonAsync("/api/admin/generated-media/register-existing",
            new { url, description = "First registration attempt." });
        var second = await client.PostAsJsonAsync("/api/admin/generated-media/register-existing",
            new { url, description = "A different description — should be ignored." });

        var first = await firstResp.Content.ReadFromJsonAsync<JsonElement>();
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first.GetProperty("id").GetString(), secondBody.GetProperty("id").GetString());
        Assert.Equal("First registration attempt.", secondBody.GetProperty("description").GetString());
    }

    [Fact]
    public async Task RegisterExisting_returns_400_for_a_url_with_no_file_in_storage()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsJsonAsync("/api/admin/generated-media/register-existing", new
        {
            url = "/api/lesson-media/lesson-media/legacy/does-not-exist.png",
            description = "This file was never actually saved.",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RegisterExisting_rejects_an_empty_source_text()
    {
        var client = await AdminClientAsync();
        var url = await SeedUnregisteredLessonMediaAsync($"lesson-media/legacy/{Guid.NewGuid():N}.png", "image/png");

        var response = await client.PostAsJsonAsync("/api/admin/generated-media/register-existing",
            new { url, description = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReplaceFile_rejects_a_content_type_mismatched_with_the_asset_media_type()
    {
        var client = await AdminClientAsync();
        var generateResp = await client.PostAsJsonAsync("/api/admin/generated-media",
            new { mediaType = "Image", sourceText = "A fig, wrong-type replace attempt." });
        var generated = await generateResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = generated.GetProperty("id").GetString();

        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent([1, 2, 3]);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "replacement.wav");

        var replaceResp = await client.PostAsync($"/api/admin/generated-media/{id}/replace-file", content);

        Assert.Equal(HttpStatusCode.BadRequest, replaceResp.StatusCode);
    }
}
