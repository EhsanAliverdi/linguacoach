namespace LinguaCoach.Domain.Enums;

/// <summary>Kind of media an AI generation call produced. <see cref="Video"/> is reserved for a
/// future capability — nothing constructs a <see cref="Entities.GeneratedMediaAsset"/> with it
/// yet.</summary>
public enum GeneratedMediaType
{
    Image,
    Audio,
    Video,
}
