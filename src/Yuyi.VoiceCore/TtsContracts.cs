using Yuyi.Core.Settings;

namespace Yuyi.VoiceCore;

public sealed record TtsAudio(byte[] Data, string MediaType);

public interface ITextToSpeechProvider
{
    string Id { get; }

    Task<TtsAudio> SynthesizeAsync(string text, EngineConfig config, CancellationToken cancellationToken);
}
