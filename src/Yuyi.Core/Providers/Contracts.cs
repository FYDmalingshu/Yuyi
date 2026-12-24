using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

public enum TranslationPurpose
{
    Subtitle,
    SpokenDialogue,
}

public interface ITranslationProvider
{
    string Id { get; }

    Task<string> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        TranslationPurpose purpose,
        EngineConfig config,
        CancellationToken cancellationToken);
}

public interface ITranscriptionProvider
{
    string Id { get; }

    Task<string> TranscribeAsync(
        byte[] wavBytes,
        string language,
        EngineConfig config,
        CancellationToken cancellationToken);
}

public enum TranscriptionPriority
{
    Normal,
    High,
}

/// <summary>Optional capability for local engines whose shared service can put a voice request ahead of queued subtitle work.</summary>
public interface IPrioritizedTranscriptionProvider
{
    Task<string> TranscribeAsync(
        byte[] wavBytes,
        string language,
        EngineConfig config,
        CancellationToken cancellationToken,
        TranscriptionPriority priority);
}

public sealed record TranslationContextPair(string Source, string Translation);

/// <summary>Optional LLM capability: use previous translated sentences and a fixed glossary.</summary>
public interface IContextualTranslationProvider : ITranslationProvider
{
    Task<string> TranslateWithContextAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        TranslationPurpose purpose,
        EngineConfig config,
        IReadOnlyList<TranslationContextPair>? context,
        IReadOnlyList<GlossaryTerm>? glossary,
        CancellationToken cancellationToken);
}

public sealed record EngineDescriptor(
    string Id,
    string DisplayName,
    string Summary,
    string Badge,
    bool IsLocal = false,
    bool NeedsApiKey = false,
    string? RiskNote = null,
    bool AvailableForVoice = true,
    bool SupportsContext = false)
{
    public override string ToString() => DisplayName;
}

public sealed class ProviderException : Exception
{
    public ProviderException(string message, int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }

    public int? StatusCode { get; }
}
