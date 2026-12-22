namespace Yuyi.VoiceCore;

/// <summary>
/// DeepSeek (and other streaming TTS endpoints) can return a valid WAV stream whose RIFF and
/// data sizes are 0xFFFFFFFF until the stream ends. NAudio's WaveFileReader requires real sizes;
/// repair those placeholders in place from the bytes we actually received.
/// </summary>
public static class StreamingWavHeader
{
    public static bool Repair(byte[] data)
    {
        if (data.Length < 44 ||
            data[0] != (byte)'R' || data[1] != (byte)'I' || data[2] != (byte)'F' || data[3] != (byte)'F' ||
            data[8] != (byte)'W' || data[9] != (byte)'A' || data[10] != (byte)'V' || data[11] != (byte)'E')
            return false;

        var changed = false;
        var riffSize = ReadUInt32(data, 4);
        var pos = 12;
        var foundData = false;
        while (pos + 8 <= data.Length)
        {
            var isData = data[pos] == (byte)'d' && data[pos + 1] == (byte)'a' &&
                         data[pos + 2] == (byte)'t' && data[pos + 3] == (byte)'a';
            var chunkSize = ReadUInt32(data, pos + 4);
            var body = pos + 8;
            if (isData)
            {
                var available = data.Length - body;
                if (chunkSize == uint.MaxValue || chunkSize == 0 || chunkSize > (uint)available)
                {
                    WriteUInt32(data, pos + 4, (uint)available);
                    changed = true;
                }
                foundData = true;
                break;
            }

            if (chunkSize == uint.MaxValue || chunkSize > (uint)(data.Length - body)) break;
            var next = body + (long)chunkSize + (chunkSize & 1u);
            if (next > data.Length) break;
            pos = (int)next;
        }

        if (foundData && (riffSize == uint.MaxValue || riffSize > (uint)(data.Length - 8)))
        {
            WriteUInt32(data, 4, (uint)(data.Length - 8));
            changed = true;
        }
        return changed;
    }

    private static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);

    private static void WriteUInt32(byte[] data, int offset, uint value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }
}
