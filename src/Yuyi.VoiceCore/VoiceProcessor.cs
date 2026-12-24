using System.Diagnostics;
using Yuyi.Core.Memory;
using Yuyi.Core.Providers;

namespace Yuyi.VoiceCore;

public sealed record VoiceTurnResult(
    string Transcript,
    string Translation,
    TtsAudio Audio,
    double RecognitionMs,
    double TranslationMs,
    double SynthesisMs);

public enum VoiceStage
{
    Recognizing,
    Translating,
    Synthesizing,
}

/// <summary>The optional voice pipeline: WAV bytes → STT → spoken-English translation → TTS audio.</summary>
public static class VoiceProcessor
{
    public static async Task<VoiceTurnResult> ProcessAsync(
        byte[] wavBytes,
        VoiceSettings settings,
        IProgress<VoiceStage>? stageProgress,
        CancellationToken cancellationToken,
        ITextToSpeechProvider? ttsOverride = null,
        bool useLocalMemory = true,
        VoiceTurnGuard? turnGuard = null)
    {
        var sttConfig = settings.SttConfigs[settings.SelectedSttEngine];
        var translationConfig = settings.TranslationConfigs[settings.SelectedTranslationEngine];
        var ttsConfig = settings.TtsConfigs[settings.SelectedTtsEngine];
        EngineRegistry.ResetLocalFailures();
        var stt = EngineRegistry.CreateStt(settings.SelectedSttEngine, sttConfig);
        var translator = EngineRegistry.CreateTranslation(settings.SelectedTranslationEngine, translationConfig);
        var tts = ttsOverride ?? TtsEngineRegistry.Create(settings.SelectedTtsEngine);

        stageProgress?.Report(VoiceStage.Recognizing);
        var recognition = Stopwatch.StartNew();
        var transcript = stt is IPrioritizedTranscriptionProvider prioritized
            ? await prioritized.TranscribeAsync(wavBytes, settings.SourceLanguage, sttConfig, cancellationToken, TranscriptionPriority.High).ConfigureAwait(false)
            : await stt.TranscribeAsync(wavBytes, settings.SourceLanguage, sttConfig, cancellationToken).ConfigureAwait(false);
        transcript = transcript.Trim();
        recognition.Stop();
        if (string.IsNullOrWhiteSpace(transcript))
        {
            throw new ProviderException("没有识别到清晰的中文语音，请靠近麦克风再说一次。");
        }
        if (turnGuard is not null && turnGuard.ShouldSuppress(transcript, settings.SelectedSttEngine, DateTimeOffset.Now))
        {
            throw new VoiceTurnSuppressedException(transcript);
        }

        stageProgress?.Report(VoiceStage.Translating);
        var translation = Stopwatch.StartNew();
        var rememberedTranslation = "";
        var remembered = useLocalMemory &&
                         TranslationMemoryStore.TryLookup(transcript, settings.SourceLanguage, settings.TargetLanguage, out rememberedTranslation);
        string translated;
        if (remembered)
        {
            translated = rememberedTranslation.Trim();
        }
        else if (translator is IContextualTranslationProvider contextual)
        {
            var glossary = TranslationMemoryStore.GetGlossary(settings.SourceLanguage, settings.TargetLanguage);
            translated = Prompting.Clean(await contextual.TranslateWithContextAsync(
                transcript,
                settings.SourceLanguage,
                settings.TargetLanguage,
                TranslationPurpose.SpokenDialogue,
                translationConfig,
                null,
                glossary.Count > 0 ? glossary.ToArray() : null,
                cancellationToken).ConfigureAwait(false));
        }
        else
        {
            translated = Prompting.Clean(await translator.TranslateAsync(
                transcript,
                settings.SourceLanguage,
                settings.TargetLanguage,
                TranslationPurpose.SpokenDialogue,
                translationConfig,
                cancellationToken).ConfigureAwait(false));
        }
        translation.Stop();
        if (string.IsNullOrWhiteSpace(translated))
        {
            throw new ProviderException("翻译服务没有返回可朗读的英文。");
        }

        stageProgress?.Report(VoiceStage.Synthesizing);
        var synthesis = Stopwatch.StartNew();
        var audio = await tts.SynthesizeAsync(translated, ttsConfig, cancellationToken).ConfigureAwait(false);
        synthesis.Stop();
        return new VoiceTurnResult(transcript, translated, audio, recognition.Elapsed.TotalMilliseconds, translation.Elapsed.TotalMilliseconds, synthesis.Elapsed.TotalMilliseconds);
    }

}
