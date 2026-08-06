namespace LinguaCoach.Domain.Enums;

/// <summary>Whether an AI-generated media asset was ever actually used somewhere, or is just
/// sitting in the library unattached. Every generation is persisted regardless of status — an
/// admin previewing-then-discarding a generation still keeps the row/file for future reuse.</summary>
public enum GeneratedMediaStatus
{
    Generated,
    Attached,
}
