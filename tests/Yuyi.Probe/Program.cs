using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Yuyi.Core;
using Yuyi.Core.Audio;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.Probe;

internal static class Program
{
    private static int Main(string[] args)
    {
        var exitCode = 2;
        var thread = new Thread(() => exitCode = RunAsync(args).GetAwaiter().GetResult());
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("usage: capture | whisper <wav> <model> <home> | llama <home> <model> | sapi <text> <out.wav>");
            return 2;
        }

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "capture":
                    return await CaptureProbeAsync();
                case "whisper":
                    return await WhisperProbeAsync(args[1], args[2], args[3]);
                case "llama":
                    return await LlamaProbeAsync(args[1], args[2]);
                case "sapi":
                    return await SapiProbeAsync(args[1], args[2]);
                case "playback":
                    return await PlaybackProbeAsync(args[1], args.Length > 2 ? args[2] : null);
                case "mic":
                    return await MicrophoneProbeAsync();
                case "livecaptions":
                    return await LiveCaptionsProbeAsync(args.Length > 1 ? args[1] : null, args.Length > 2 ? int.Parse(args[2]) : 20);
                default:
                    Console.WriteLine("unknown command");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static short[] Sine(double seconds, double frequency, double amplitude = 0.25)
    {
        var rate = 16000;
        var count = (int)(seconds * rate);
        var samples = new short[count];
        for (var i = 0; i < count; i++) samples[i] = (short)(Math.Sin(2 * Math.PI * frequency * i / rate) * amplitude * 32767);
        return samples;
    }

    private static double DftMagnitude(byte[] bytes, double frequency)
    {
        var frames = bytes.Length / 4;
        var n = Math.Min(frames, 44100 * 2);
        double re = 0, im = 0;
        for (var i = 0; i < n; i++)
        {
            var offset = i * 4;
            var left = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, 2)) / 32768.0;
            var angle = 2 * Math.PI * frequency * i / 44100.0;
            re += left * Math.Cos(angle);
            im -= left * Math.Sin(angle);
        }

        return Math.Sqrt(re * re + im * im) / Math.Max(1, n);
    }

    private static async Task<int> CaptureProbeAsync()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "probe-temp");
        Directory.CreateDirectory(dir);
        var wav440 = Path.Combine(dir, "tone440.wav");
        var wav1000 = Path.Combine(dir, "tone1000.wav");
        await File.WriteAllBytesAsync(wav440, AudioMath.BuildWav(Sine(10, 440)));
        await File.WriteAllBytesAsync(wav1000, AudioMath.BuildWav(Sine(10, 1000)));
        var script = Path.Combine(dir, "play.ps1");
        await File.WriteAllTextAsync(script, string.Join("\n", new[]
        {
            "param([string]$Wav)",
            "$p = New-Object System.Media.SoundPlayer -ArgumentList $Wav",
            "$p.PlayLooping()",
            "Start-Sleep -Seconds 12",
            "$p.Stop()",
        }), new UTF8Encoding(false));

        var powerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        Process StartPlayer(string wav)
        {
            var psi = new ProcessStartInfo(powerShell) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-ExecutionPolicy"); psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File"); psi.ArgumentList.Add(script); psi.ArgumentList.Add("-Wav"); psi.ArgumentList.Add(wav);
            return Process.Start(psi)!;
        }

        Process? target = null, other = null;
        try
        {
            target = StartPlayer(wav440);
            other = StartPlayer(wav1000);
            await Task.Delay(800);
            Console.WriteLine($"target pid={target.Id} other pid={other.Id}");
            var chunks = new List<byte[]>();
            var gate = new object();
            using var capture = new ProcessLoopbackCapture(target.Id);
            capture.DataAvailable += bytes => { lock (gate) chunks.Add(bytes); };
            capture.Faulted += ex => Console.Error.WriteLine("capture fault: " + ex.Message);
            await capture.StartAsync();
            Console.WriteLine("capture started");
            await Task.Delay(3500);
            await capture.StopAsync();
            byte[] all;
            lock (gate) all = chunks.SelectMany(x => x).ToArray();
            var nonzero = 0;
            for (var i = 0; i + 1 < all.Length; i += 2) if (all[i] != 0 || all[i + 1] != 0) nonzero++;
            Console.WriteLine($"packets={chunks.Count} bytes={all.Length} nonzeroSamples={nonzero}");
            if (all.Length > 0)
            {
                Console.WriteLine($"dft440={DftMagnitude(all, 440):0.0000} dft1000={DftMagnitude(all, 1000):0.0000}");
            }

            var pass = nonzero > 44100 && DftMagnitude(all, 440) > DftMagnitude(all, 1000) * 2;
            Console.WriteLine(pass ? "CAPTURE_PROBE_PASS: only the selected process was captured" : "CAPTURE_PROBE_FAIL");
            return pass ? 0 : 1;
        }
        finally
        {
            foreach (var p in new[] { target, other })
            {
                try { if (p is { HasExited: false }) p.Kill(true); } catch { }
                try { p?.Dispose(); } catch { }
            }
        }
    }

    private static async Task<int> WhisperProbeAsync(string wavPath, string modelPath, string home)
    {
        Environment.SetEnvironmentVariable("YUYI_HOME", home);
        AppPaths.EnsureCreated();
        var provider = new LocalWhisperSttProvider(modelPath);
        var config = new EngineConfig();
        var sw = Stopwatch.StartNew();
        var text = await provider.TranscribeAsync(await File.ReadAllBytesAsync(wavPath), "en", config, CancellationToken.None);
        sw.Stop();
        Console.WriteLine($"WHISPER_TEXT: {text}");
        Console.WriteLine($"WHISPER_MS: {sw.ElapsedMilliseconds}");
        provider.Dispose();
        return string.IsNullOrWhiteSpace(text) ? 1 : 0;
    }

    private static async Task<int> LlamaProbeAsync(string home, string modelPath)
    {
        Environment.SetEnvironmentVariable("YUYI_HOME", home);
        AppPaths.EnsureCreated();
        var provider = new LocalLlamaTranslationProvider(modelPath);
        var sw = Stopwatch.StartNew();
        var zh = await provider.TranslateAsync("Hold the line! I'm moving to the objective now.", "en", "zh-CN", TranslationPurpose.Subtitle, new EngineConfig(), CancellationToken.None);
        Console.WriteLine($"LLAMA_EN_ZH: {zh}");
        var en = await provider.TranslateAsync("我们守住这里，别让他们从左边绕过来！", "zh-CN", "en", TranslationPurpose.SpokenDialogue, new EngineConfig(), CancellationToken.None);
        Console.WriteLine($"LLAMA_ZH_EN: {en}");
        sw.Stop();
        Console.WriteLine($"LLAMA_MS_TOTAL: {sw.ElapsedMilliseconds}");
        provider.Dispose();
        return string.IsNullOrWhiteSpace(zh) || string.IsNullOrWhiteSpace(en) ? 1 : 0;
    }

    private static async Task<int> SapiProbeAsync(string text, string outPath)
    {
        var provider = new WindowsSapiTtsProvider();
        var voice = provider.GetInstalledVoices().FirstOrDefault(v => v.Culture.StartsWith("en", StringComparison.OrdinalIgnoreCase))?.Name ?? "";
        var audio = await provider.SynthesizeAsync(text, new EngineConfig { Voice = voice }, CancellationToken.None);
        await File.WriteAllBytesAsync(outPath, audio.Data);
        Console.WriteLine($"SAPI_BYTES: {audio.Data.Length}; voice={voice}; output={outPath}");
        return audio.Data.Length > 1000 ? 0 : 1;
    }

    private static async Task<int> PlaybackProbeAsync(string wavPath, string? deviceId)
    {
        var data = await File.ReadAllBytesAsync(wavPath);
        var sw = Stopwatch.StartNew();
        using var player = new AudioPlaybackService();
        await player.PlayAsync(new TtsAudio(data, "audio/wav"), deviceId, 0.05, allowDefaultFallback: true, CancellationToken.None);
        Console.WriteLine($"PLAYBACK_OK bytes={data.Length} ms={sw.ElapsedMilliseconds}");
        return 0;
    }

    private static async Task<int> MicrophoneProbeAsync()
    {
        var devices = AudioDeviceCatalog.GetMicrophones();
        Console.WriteLine("microphones=" + string.Join(" | ", devices.Select(x => x.DeviceNumber + ":" + x.Name)));
        if (devices.Count == 0) return 1;
        using var recorder = new MicrophoneRecorder();
        recorder.Start(devices[0].DeviceNumber);
        await Task.Delay(700);
        var pcm = recorder.Stop();
        Console.WriteLine($"MIC_OK bytes={pcm.Length} db={AudioMath.Pcm16RmsDb(AudioMath.BytesToPcm16(pcm)):0.0}");
        return pcm.Length >= 16000 ? 0 : 1;
    }

    /// <summary>Connects to an already-running Windows Live Captions and reports only counts, never caption text.</summary>
    private static async Task<int> LiveCaptionsProbeAsync(string? wavPath, int seconds)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        await using var reader = new WindowsLiveCaptionsReader();
        try { await reader.StartAsync(timeout.Token); }
        catch { Console.WriteLine("LIVE_CAPTIONS_DIAG=" + reader.LastAttachDiagnostic); throw; }
        Console.WriteLine("LIVE_CAPTIONS_ATTACHED");
        if (wavPath is null) return 0;

        AudioPlaybackService? player = null;
        Task? playback = null;
        if (File.Exists(wavPath))
        {
            var data = await File.ReadAllBytesAsync(wavPath);
            player = new AudioPlaybackService();
            playback = player.PlayAsync(new TtsAudio(data, "audio/wav"), null, 0.10, allowDefaultFallback: true, timeout.Token);
        }

        var count = 0;
        try
        {
            await foreach (var sentence in reader.ReadAsync(timeout.Token))
            {
                count++;
                Console.WriteLine($"LIVE_CAPTIONS_SENTENCE chars={sentence.Length}");
                if (count >= 2) break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            timeout.Cancel();
            if (playback is not null)
            {
                try { await playback; } catch { }
            }
            player?.Dispose();
        }

        Console.WriteLine($"LIVE_CAPTIONS_SENTENCES={count}");
        return count > 0 ? 0 : 1;
    }
}
