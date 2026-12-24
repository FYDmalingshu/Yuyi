namespace Yuyi.Core.Audio;

/// <summary>
/// Adaptive energy VAD for game audio. It waits for a pause, trims most of the trailing silence
/// and emits normalized 16 kHz mono PCM16 segments. It is deliberately conservative about
/// music-only noise and never calls a remote service.
/// </summary>
public sealed class SpeechSegmenter
{
    private const int FrameMs = 20;
    private readonly int _sampleRate;
    private readonly int _frameSize;
    private readonly double _sensitivity;
    private readonly int _endSilenceFrames;
    private readonly int _maxSamples;
    private readonly int _preRollMax = 12; // 240 ms
    private readonly int _minSpeechSamples;
    private const double RelativeDropDb = 6.0; // pause below recent speech level even over steady music
    private double _speechPeakDb = -120;
    private int _startCooldownFrames;
    private readonly List<float> _pending = new();
    private readonly Queue<float[]> _preRoll = new();
    private readonly Queue<double> _recentDb = new();
    private readonly List<float> _current = new();
    private int _framesSeen;
    private int _aboveRun;
    private int _silenceRun;
    private bool _inSpeech;

    public SpeechSegmenter(int sampleRate = 16000, double sensitivity = 55, int endSilenceMs = 550, int maxSegmentSeconds = 12)
    {
        _sampleRate = sampleRate;
        _frameSize = sampleRate * FrameMs / 1000;
        _sensitivity = Math.Clamp(sensitivity, 0, 100);
        _endSilenceFrames = Math.Max(1, endSilenceMs / FrameMs);
        _maxSamples = maxSegmentSeconds * sampleRate;
        _minSpeechSamples = sampleRate * 180 / 1000;
    }

    public event Action<short[]>? SegmentCompleted;

    public int SegmentsEmitted { get; private set; }

    public void Feed(ReadOnlySpan<float> samples)
    {
        for (var i = 0; i < samples.Length; i++) _pending.Add(samples[i]);
        var offset = 0;
        while (_pending.Count - offset >= _frameSize)
        {
            var frame = new float[_frameSize];
            _pending.CopyTo(offset, frame, 0, _frameSize);
            offset += _frameSize;
            ProcessFrame(frame);
        }

        if (offset > 0) _pending.RemoveRange(0, offset);
    }

    public void Flush()
    {
        if (_inSpeech)
        {
            Complete(trimSilence: false, overlapFrames: 0);
        }

        _pending.Clear();
        _preRoll.Clear();
    }

    public void Reset()
    {
        _pending.Clear();
        _preRoll.Clear();
        _recentDb.Clear();
        _current.Clear();
        _framesSeen = 0;
        _aboveRun = 0;
        _silenceRun = 0;
        _inSpeech = false;
        _speechPeakDb = -120;
        _startCooldownFrames = 0;
    }

    private void ProcessFrame(float[] frame)
    {
        var db = AudioMath.RmsDb(frame);
        var threshold = CurrentThreshold();
        var startThreshold = threshold;

        if (!_inSpeech)
        {
            _framesSeen++;
            _preRoll.Enqueue(frame);
            while (_preRoll.Count > _preRollMax) _preRoll.Dequeue();
            RememberDb(db);
            if (_framesSeen < 8) return;
            if (_startCooldownFrames > 0)
            {
                _startCooldownFrames--;
                _aboveRun = 0;
                return;
            }

            if (db > startThreshold)
            {
                _aboveRun++;
            }
            else
            {
                _aboveRun = 0;
            }

            if (_aboveRun >= 2)
            {
                _inSpeech = true;
                _silenceRun = 0;
                _aboveRun = 0;
                _speechPeakDb = Math.Max(db, threshold);
                _current.Clear();
                foreach (var pre in _preRoll) _current.AddRange(pre);
                _preRoll.Clear();
            }

            return;
        }

        _current.AddRange(frame);
        if (db > _speechPeakDb) _speechPeakDb = db;
        else _speechPeakDb = Math.Max(threshold, _speechPeakDb - 0.04);
        // A pause can still be a pause when steady background music keeps the absolute
        // floor above the old silence threshold: detect a sustained drop relative to the
        // recent speech peak as a second endpoint cue.
        var belowAbsoluteFloor = db <= threshold - 4;
        var droppedFromSpeech = _speechPeakDb - db >= RelativeDropDb;
        if (belowAbsoluteFloor || droppedFromSpeech) _silenceRun++;
        else _silenceRun = 0;

        if (_silenceRun >= _endSilenceFrames)
        {
            Complete(trimSilence: true, overlapFrames: 0);
        }
        else if (_current.Count >= _maxSamples)
        {
            // Keep a short overlap so a word cut by the length cap is still intelligible.
            Complete(trimSilence: false, overlapFrames: 8);
        }
    }

    private double CurrentThreshold()
    {
        if (_recentDb.Count < 8) return -50;
        var values = _recentDb.ToArray();
        Array.Sort(values);
        var floor = values[(int)(values.Length * 0.2)];
        var adjustment = (_sensitivity - 50.0) * 0.16;
        return Math.Clamp(floor + 7.0 - adjustment, -52.0, -18.0);
    }

    private void RememberDb(double db)
    {
        _recentDb.Enqueue(db);
        while (_recentDb.Count > 200) _recentDb.Dequeue(); // last 4 seconds
    }

    private void Complete(bool trimSilence, int overlapFrames)
    {
        var samples = _current;
        var drop = 0;
        if (trimSilence)
        {
            // Keep at most 160 ms of the silence that ended the utterance.
            drop = Math.Max(0, _silenceRun - 8) * _frameSize;
            drop = Math.Min(drop, Math.Max(0, samples.Count - _minSpeechSamples));
        }

        var usableLength = samples.Count - drop;
        var emitLength = Math.Min(usableLength, _maxSamples);
        if (emitLength >= _minSpeechSamples)
        {
            var slice = new float[emitLength];
            samples.CopyTo(0, slice, 0, emitLength);
            var pcm = AudioMath.FloatToNormalizedPcm16(slice);
            SegmentsEmitted++;
            try { SegmentCompleted?.Invoke(pcm); } catch { /* consumer exceptions must not kill capture */ }
        }

        var overlap = new List<float[]>();
        if (overlapFrames > 0)
        {
            var availableFrames = samples.Count / _frameSize;
            var take = Math.Min(overlapFrames, availableFrames);
            for (var i = availableFrames - take; i < availableFrames; i++)
            {
                var frame = new float[_frameSize];
                samples.CopyTo(i * _frameSize, frame, 0, _frameSize);
                overlap.Add(frame);
            }
        }

        _current.Clear();
        _preRoll.Clear();
        foreach (var frame in overlap) _preRoll.Enqueue(frame);
        _silenceRun = 0;
        _aboveRun = 0;
        _inSpeech = false;
        _speechPeakDb = -120;
        _startCooldownFrames = overlapFrames > 0 ? 12 : 4;
    }
}
