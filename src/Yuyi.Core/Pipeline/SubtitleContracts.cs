namespace Yuyi.Core.Pipeline;

public enum CaptionStage
{
    Translating,
    Completed,
    Failed,
}

public sealed record CaptionEntry(
    Guid Id,
    DateTimeOffset Timestamp,
    string Original,
    string Translation,
    CaptionStage Stage,
    string? Error,
    double AudioSeconds,
    double RecognitionMs,
    double TranslationMs,
    double TotalMs,
    string? MetaOverride = null)
{
    public string TimeLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss");

    public string TranslationDisplay => Stage switch
    {
        CaptionStage.Translating => "等待译文…",
        CaptionStage.Failed => "翻译失败",
        _ => Translation,
    };

    public string ErrorText => Error ?? "";

    public string MetaLabel => MetaOverride ?? $"{AudioSeconds:0.0} 秒语音 · 识别 {RecognitionMs:0} ms · 翻译 {TranslationMs:0} ms";
}

public sealed record PipelineStatus(bool Running, string Message, bool IsError = false, string? Activity = null);

internal sealed record AudioSegment(byte[] WavBytes, DateTimeOffset CapturedAt, double DurationSeconds);
