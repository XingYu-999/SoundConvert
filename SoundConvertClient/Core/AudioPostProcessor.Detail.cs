namespace UsbAudioBridge;

public sealed partial class AudioPostProcessor
{
    // Causal harmonic excitation for band-limited material. No original
    // high-frequency information can be inferred from a lossy stream.
    public const int MinimumDetailRate = 32000;
    sealed class DetailState
    {
        public readonly FilterState Lower = new(), Upper = new(), Upper2 = new();
        public readonly FilterState Treble = new(), Harmonics = new(), Output = new();
        public double MidPower, HighPower;
        public void Clear()
        {
            Lower.Clear(); Upper.Clear(); Upper2.Clear();
            Treble.Clear(); Harmonics.Clear(); Output.Clear();
            MidPower = HighPower = 0;
        }
    }

    readonly DetailState detailLeft = new(), detailRight = new();
    Biquad lowerCut, upperCut, trebleCut, detailCut, outputCut;
    double detailMix, powerStep;

    static Biquad Butterworth(int rate, double frequency, bool highPass)
    {
        double w = 2 * Math.PI * frequency / rate, cos = Math.Cos(w);
        double alpha = Math.Sin(w) / Math.Sqrt(2), scale = 1 / (1 + alpha);
        double b = (highPass ? 1 + cos : 1 - cos) * .5 * scale;
        return new(b, highPass ? -2 * b : 2 * b, b, -2 * cos * scale, (1 - alpha) * scale);
    }

    void ResetDetail(int sampleRate)
    {
        detailMix = 0;
        detailLeft.Clear(); detailRight.Clear();
        if (sampleRate < MinimumDetailRate) return;
        lowerCut = Butterworth(sampleRate, 2400, true);
        upperCut = Butterworth(sampleRate, 5600, false);
        trebleCut = Butterworth(sampleRate, 7800, true);
        detailCut = Butterworth(sampleRate, 6100, true);
        outputCut = Butterworth(sampleRate, 11200, false);
        powerStep = 1 - Math.Exp(-1 / (.015 * sampleRate));
    }

    double Enhance(double dry, DetailState state)
    {
        // Limit bandwidth before the nonlinearity, then reject its DC and
        // low-frequency products. Use independent channel histories.
        double mid = state.Upper2.Run(state.Upper.Run(state.Lower.Run(dry, lowerCut), upperCut), upperCut);
        double high = state.Treble.Run(dry, trebleCut);
        state.MidPower += powerStep * (mid * mid - state.MidPower);
        state.HighPower += powerStep * (high * high - state.HighPower);
        double extra = state.Output.Run(state.Harmonics.Run(mid * mid, detailCut), outputCut);
        // Reduce excitation in silence and when treble is already present.
        double weight = state.MidPower / (state.MidPower + 4 * state.HighPower + 1e-6);
        double headroom = Math.Max(0, 1 - Math.Abs(dry));
        return dry + detailMix * weight * Math.Clamp(.65 * extra, -headroom, headroom);
    }
}
