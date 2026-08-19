using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace LinguaCoach.IntegrationTests.Api;

/// <summary>Phase 3/4 pronunciation sound video endpoints — the delete/upload actions added
/// 2026-08-19/20 (see docs/reviews/2026-08-19-pronunciation-sounds-detail-and-video-management.md).
/// Runs against the real DI container (unlike the unit tests' fakes), so this is also the coverage
/// that catches a constructor-injection wiring mistake in LessonPronunciationSoundService — no
/// unit test exercises the real IGeneratedMediaAssetService/ILessonMediaService together.</summary>
public sealed class AdminLessonPronunciationVideoEndpointTests : IClassFixture<ApiTestFactory>
{
    private readonly ApiTestFactory _factory;

    public AdminLessonPronunciationVideoEndpointTests(ApiTestFactory factory) => _factory = factory;

    private async Task<HttpClient> AdminClientAsync()
    {
        var token = await _factory.CreateAdminAndGetTokenAsync();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<(HttpClient client, Guid lessonId, Guid videoId)> CreatePronunciationLessonWithOneSoundAsync()
    {
        var client = await AdminClientAsync();
        var createResp = await client.PostAsJsonAsync("/api/admin/lessons", new
        {
            title = $"Pronunciation Video Test {Guid.NewGuid():N}",
            body = "<p>Two sounds.</p>",
            skill = "pronunciation",
        });
        var lessonId = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var saveResp = await client.PutAsJsonAsync($"/api/admin/lessons/{lessonId}/pronunciation-sounds",
            new { sounds = new[] { new { ipa = "/dʒ/", exampleWord = "job" } } });
        var rows = await saveResp.Content.ReadFromJsonAsync<JsonElement>();
        var videoId = rows.EnumerateArray().First().GetProperty("id").GetGuid();

        return (client, lessonId, videoId);
    }

    private static MultipartFormDataContent VideoFileContent(byte[]? bytes = null)
    {
        var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes ?? [0, 1, 2, 3]);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        content.Add(fileContent, "file", "clip.mp4");
        return content;
    }

    [Fact]
    public async Task UploadVideo_on_a_pending_row_attaches_a_video_without_ai_generation()
    {
        var (client, _, videoId) = await CreatePronunciationLessonWithOneSoundAsync();

        var response = await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video", VideoFileContent());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Generated", body.GetProperty("status").GetString());
        Assert.StartsWith("/api/lesson-media/", body.GetProperty("videoUrl").GetString());
        Assert.True(body.TryGetProperty("generatedMediaAssetId", out var assetId));
        Assert.NotEqual(Guid.Empty, assetId.GetGuid());
    }

    [Fact]
    public async Task UploadVideo_on_an_already_generated_row_replaces_the_file_in_place()
    {
        var (client, _, videoId) = await CreatePronunciationLessonWithOneSoundAsync();
        var firstResp = await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video", VideoFileContent([1, 1, 1]));
        var first = await firstResp.Content.ReadFromJsonAsync<JsonElement>();
        var firstAssetId = first.GetProperty("generatedMediaAssetId").GetGuid();
        var firstUrl = first.GetProperty("videoUrl").GetString();

        var secondResp = await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video", VideoFileContent([2, 2, 2]));

        Assert.Equal(HttpStatusCode.OK, secondResp.StatusCode);
        var second = await secondResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(firstAssetId, second.GetProperty("generatedMediaAssetId").GetGuid());
        Assert.Equal(firstUrl, second.GetProperty("videoUrl").GetString());
    }

    [Fact]
    public async Task UploadVideo_rejects_a_non_video_content_type()
    {
        var (client, _, videoId) = await CreatePronunciationLessonWithOneSoundAsync();
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent([1, 2, 3]);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(fileContent, "file", "clip.png");

        var response = await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UploadVideo_returns_400_for_an_unknown_row()
    {
        var client = await AdminClientAsync();

        var response = await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{Guid.NewGuid()}/video", VideoFileContent());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DeleteVideo_clears_the_video_and_resets_to_pending_but_keeps_the_sound()
    {
        var (client, _, videoId) = await CreatePronunciationLessonWithOneSoundAsync();
        await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video", VideoFileContent());

        var deleteResp = await client.DeleteAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video");

        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);
        var body = await deleteResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Pending", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("videoUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("generatedMediaAssetId").ValueKind);
        Assert.Equal("/dʒ/", body.GetProperty("ipa").GetString()); // sound itself survives
    }

    [Fact]
    public async Task DeleteVideo_returns_400_for_an_unknown_row()
    {
        var client = await AdminClientAsync();

        var response = await client.DeleteAsync($"/api/admin/lessons/pronunciation-sounds/{Guid.NewGuid()}/video");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ListTargetSounds_includes_the_generated_media_asset_id_once_a_video_exists()
    {
        var (client, lessonId, videoId) = await CreatePronunciationLessonWithOneSoundAsync();
        await client.PostAsync($"/api/admin/lessons/pronunciation-sounds/{videoId}/video", VideoFileContent());

        var response = await client.GetAsync($"/api/admin/lessons/{lessonId}/pronunciation-sounds");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = await response.Content.ReadFromJsonAsync<JsonElement>();
        var row = rows.EnumerateArray().Single();
        Assert.Equal("Generated", row.GetProperty("status").GetString());
        Assert.True(row.TryGetProperty("generatedMediaAssetId", out var assetId));
        Assert.NotEqual(Guid.Empty, assetId.GetGuid());
    }
}
