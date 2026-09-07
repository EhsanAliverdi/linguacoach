using FluentAssertions;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.UnitTests.Media;

public sealed class GeneratedMediaAssetEntityTests
{
    private static GeneratedMediaAsset CreateSut() => new(
        GeneratedMediaType.Image, "A red apple.", "storage/key.png", "image/png",
        "fake", "fake", voice: null, durationMs: null, tagsJson: "[\"fruit\"]", createdByUserId: null);

    [Fact]
    public void UpdateMetadata_changes_source_text_and_tags()
    {
        var sut = CreateSut();

        sut.UpdateMetadata("A ripe red apple on a table.", "[\"fruit\",\"still-life\"]");

        sut.SourceText.Should().Be("A ripe red apple on a table.");
        sut.TagsJson.Should().Be("[\"fruit\",\"still-life\"]");
    }

    [Fact]
    public void UpdateMetadata_treats_blank_source_text_as_null()
    {
        // SourceText is optional (null for manual uploads, which have no AI prompt) — a blank
        // update clears it rather than throwing, same as Content/Description.
        var sut = CreateSut();

        sut.UpdateMetadata("   ", "[]");

        sut.SourceText.Should().BeNull();
    }

    [Fact]
    public void UpdateMetadata_sets_description_independently_of_source_text_and_content()
    {
        var sut = CreateSut();

        sut.UpdateMetadata("A ripe red apple on a table.", "[]", content: "The word APPLE in red letters.",
            description: "A red apple on a white background.");

        sut.SourceText.Should().Be("A ripe red apple on a table.");
        sut.Content.Should().Be("The word APPLE in red letters.");
        sut.Description.Should().Be("A red apple on a white background.");
    }

    [Fact]
    public void UpdateMetadata_defaults_blank_tags_to_an_empty_array()
    {
        var sut = CreateSut();

        sut.UpdateMetadata("Updated text.", "");

        sut.TagsJson.Should().Be("[]");
    }

    [Fact]
    public void ReplaceFile_updates_content_type_but_never_the_storage_key()
    {
        var sut = CreateSut();
        var originalKey = sut.StorageKey;

        sut.ReplaceFile("image/jpeg");

        sut.ContentType.Should().Be("image/jpeg");
        sut.StorageKey.Should().Be(originalKey); // load-bearing: Lesson embeds reference this key
    }

    [Fact]
    public void ReplaceFile_rejects_empty_content_type()
    {
        var sut = CreateSut();

        var act = () => sut.ReplaceFile("   ");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ReplaceFile_does_not_detach_an_already_attached_asset()
    {
        var sut = CreateSut();
        sut.MarkAttached();

        sut.ReplaceFile("image/webp");

        sut.Status.Should().Be(GeneratedMediaStatus.Attached);
    }
}
