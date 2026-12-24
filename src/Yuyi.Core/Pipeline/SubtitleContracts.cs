using System.Text.Json.Serialization;

namespace Yuyi.Core.Pipeline;

public enum CaptionStage
{
    Translating,
    Completed,
    Failed,
    Skipped,
}

public static class CaptionSources
{
    public const string Window = "窗口采集";
    public const string PlaybackDevice = "播放设备采集";
    public const string LiveCaptions = "Windows 实时字幕";
    public const string Microphone = "用户麦克风";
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
    string? MetaOverride = null,
    string SourceLabel = CaptionSources.Window)
{
    [JsonIgnore]
    public string TimeLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss");

    [JsonIgnore]
    public string TranslationDisplay => Stage switch
    {
        CaptionStage.Translating => "等待译文…",
        CaptionStage.Failed => "翻译失败",
        CaptionStage.Skipped => "翻译已跳过（积压）",
        _ => Translation,
    };

    [JsonIgnore]
    public string ErrorText => Error ?? "";

    [JsonIgnore]
    public string MetaLabel => MetaOverride ?? $"{AudioSeconds:0.0} 秒语音 · 识别 {RecognitionMs:0} ms · 翻译 {TranslationMs:0} ms";
}

public sealed record PipelineStatus(bool Running, string Message, bool IsError = false, string? Activity = null);

public sealed record PipelineBacklog(int Pending, double LagSeconds);

internal sealed record AudioSegment(short[] Pcm16, DateTimeOffset CapturedAt, double DurationSeconds);
