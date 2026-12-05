namespace UsbAudioBridge;

/// <summary>UABA SBC profile: joint stereo, loudness allocation, eight bands and sixteen blocks.
/// Synthesis and allocation follow Bluetooth A2DP Appendix B.</summary>
public sealed class SbcDecoder
{
    public const int Frames = 128, MinBitpool = 2, MaxBitpool = 64, DefaultBitpool = 51;
    public static bool Supports(int rate) => rate is 44100 or 48000;
    public static int FrameBytes(int pool) => 13 + 2 * pool;
    readonly double[][] history = [new double[160], new double[160]];
    static readonly double[] matrix = Enumerable.Range(0,128)
        .Select(i => Math.Cos((i / 8 + 4) * (i % 8 + 0.5) * Math.PI / 8)).ToArray();
    static readonly double[] window = [
        0,.000156575398,.000343256425,.000554620202,.000823919506,.00113992507,.00147640169,.00178371725,
        .00201182542,.00210371989,.00199454554,.00161656283,.000902154502,-.000178805361,-.00164973098,-.00349717454,
        .00565949473,.00802941163,.0104584443,.0127472335,.0146525263,.0159045603,.0162208471,.0153184106,
        .0129371806,.00885757540,.00292408442,-.00491578024,-.0146404076,-.0261098752,-.0390751381,-.0531873032,
        .0679989431,.0829847578,.0975753918,.111196689,.123264548,.133264415,.140753505,.145389847,
        .146955068,.145389847,.140753505,.133264415,.123264548,.111196689,.0975753918,.0829847578,
        -.0679989431,-.0531873032,-.0390751381,-.0261098752,-.0146404076,-.00491578024,.00292408442,.00885757540,
        .0129371806,.0153184106,.0162208471,.0159045603,.0146525263,.0127472335,.0104584443,.00802941163,
        -.00565949473,-.00349717454,-.00164973098,-.000178805361,.000902154502,.00161656283,.00199454554,.00210371989,
        .00201182542,.00178371725,.00147640169,.00113992507,.000823919506,.000554620202,.000343256425,.000156575398];

    public void Reset() { foreach (var channel in history) Array.Clear(channel); }

    internal static void Validate(ReadOnlySpan<byte> frame, AudioFormat format, int pool)
    {
        if (!Supports(format.SampleRate) || format.Channels != 2 || format.Bits is not (16 or 24) || pool is < MinBitpool or > MaxBitpool ||
            frame.Length != FrameBytes(pool) || frame[0] != 0x9c ||
            frame[1] != (format.SampleRate == 48000 ? 0xfd : 0xbd) || frame[2] != pool ||
            (frame[4] & 1) != 0)
            throw new InvalidDataException("Unexpected SBC frame configuration.");
        int crc = 0x0f;
        for (int i = 1; i < 13; i++)
        {
            if (i == 3) continue;
            crc ^= frame[i];
            for (int bit = 0; bit < 8; bit++)
                crc = ((crc << 1) ^ ((crc & 128) == 0 ? 0 : 0x1d)) & 255;
        }
        if (crc != frame[3]) throw new InvalidDataException("Invalid SBC header CRC.");
    }

    // Scale factors and bit counts are channel-major. The final allocation passes alternate channels.
    static void Allocate(ReadOnlySpan<int> scales, int pool, Span<int> widths)
    {
        ReadOnlySpan<int> offsets = [-4,0,0,0,0,0,1,2];
        Span<int> need = stackalloc int[16];
        int slice = 0;
        for (int i = 0; i < 16; i++)
        {
            int loud = scales[i] - offsets[i % 8];
            need[i] = scales[i] == 0 ? -5 : loud > 0 ? loud / 2 : loud;
            slice = Math.Max(slice, need[i]);
        }
        int used = 0;
        for (;; slice--)
        {
            int cost = 0;
            foreach (int n in need)
            {
                int difference = n - slice;
                if (difference == 1) cost += 2;
                else if (difference is > 1 and < 16) cost++;
            }
            if (used + cost > pool) break;
            used += cost;
            if (used == pool) { slice--; break; }
        }
        for (int i = 0; i < 16; i++)
            widths[i] = need[i] < slice + 2 ? 0 : Math.Min(16, need[i] - slice);
        for (int pass = 0; pass < 2; pass++)
            for (int band = 0; band < 8; band++)
                for (int i = band; i < 16 && used < pool; i += 8)
                {
                    if (widths[i] < 16 && (pass == 1 || widths[i] >= 2)) { widths[i]++; used++; }
                    else if (pass == 0 && need[i] == slice + 1 && used + 2 <= pool)
                    { widths[i] = 2; used += 2; }
                }
    }

    public byte[] Decode(ReadOnlySpan<byte> frame, AudioFormat format, int pool)
    {
        Validate(frame, format, pool);
        Span<int> scales = stackalloc int[16], widths = stackalloc int[16];
        for (int i = 0; i < scales.Length; i++)
            scales[i] = (frame[5 + i/2] >> (i % 2 == 0 ? 4 : 0)) & 15;
        Allocate(scales, pool, widths);
        var pcm = new byte[Frames * format.BytesPerFrame];
        Span<double> bands = stackalloc double[16];
        int bitOffset = 13 * 8;
        for (int block = 0; block < 16; block++)
        {
            for (int i = 0; i < 16; i++)
            {
                int width = widths[i], value = 0;
                for (int b = 0; b < width; b++, bitOffset++)
                    value = (value << 1) | ((frame[bitOffset / 8] >> (7 - bitOffset % 8)) & 1);
                bands[i] = width == 0 ? 0 :
                    (1 << (scales[i] + 1)) * ((2.0 * value + 1) / ((1 << width) - 1) - 1);
            }
            for (int band = 0; band < 7; band++)
                if ((frame[4] & (128 >> band)) != 0)
                    (bands[band], bands[band+8]) = (bands[band]+bands[band+8], bands[band]-bands[band+8]);
            for (int ch = 0; ch < 2; ch++)
                Synthesize(bands.Slice(ch*8,8), history[ch], pcm, block*8, ch, format.BytesPerSample);
        }
        return pcm;
    }

    static void Synthesize(ReadOnlySpan<double> bands, double[] v, byte[] pcm, int first, int ch, int width)
    {
        Array.Copy(v, 0, v, 16, 144);
        for (int row = 0; row < 16; row++)
        {
            double sum = 0;
            for (int k = 0; k < 8; k++) sum += matrix[row*8+k] * bands[k];
            v[row] = sum;
        }
        for (int i = 0; i < 8; i++)
        {
            double sum = 0;
            for (int j = 0; j < 5; j++)
                sum += v[32*j+i] * window[16*j+i] + v[32*j+24+i] * window[16*j+8+i];
            int sample = (int)Math.Clamp(Math.Round(-8 * sum), short.MinValue, short.MaxValue);
            int at = ((first+i)*2+ch)*width;
            if (width == 3) pcm[at++] = 0;
            pcm[at] = (byte)sample;
            pcm[at+1] = (byte)(sample >> 8);
        }
    }
}
