using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
namespace UsbAudioBridge.Checks;

public static class AudioExtensionBenchmark
{
    // Keep the benchmark loop itself out of tier transitions while measuring
    // per-thread allocations. Leave the production DSP and meter unchanged.
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    static (double Elapsed,long Allocated) Measure(AudioPostProcessor processor, AudioLevelMeter meter,
        float[] source,float[] block,int iterations)
    {
        long start=Stopwatch.GetTimestamp(), bytes=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<iterations;i++){
            source.AsSpan().CopyTo(block);
            processor.Process(block);
            meter.ObserveInterleaved(block,2);
        }
        long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
        return (Stopwatch.GetElapsedTime(start).TotalMilliseconds,allocated);
    }

    public static void Run(string output)
    {
        var results = new List<object>();
        foreach (int rate in new[] { 48000, 96000, 192000 })
        foreach (bool enabled in new[] { false, true })
        {
            var processor = new AudioPostProcessor();
            processor.Reset(rate, 1);
            processor.SetTargetSettings(new(Enabled: enabled, Balance: .2, Mono: true,
                EqEnabled: true, LowDb: 3, MidDb: -3, HighDb: 3, LimiterEnabled: true){DetailAmount=.5});
            float[] block = new float[rate / 100 * 2];
            for (int i = 0; i < block.Length; i++) block[i] = (float)Math.Sin(i * .13) * .5f;
            var meter = new AudioLevelMeter(); meter.Reset(1, rate, 24);
            var source=block.ToArray();
            Measure(processor,meter,source,block,1000);
            const int iterations = 3000;
            var (elapsed,allocated)=Measure(processor,meter,source,block,iterations);
            if (allocated != 0) throw new InvalidOperationException($"Steady audio processing allocated {allocated} bytes at {rate} Hz, enabled={enabled}");
            results.Add(new { rate, processing_enabled = enabled, iterations, block_frames = block.Length / 2,
                wall_ms = elapsed, audio_ms = iterations * 10, realtime_percent = elapsed / (iterations * 10) * 100,
                allocated_bytes = allocated, added_buffer_frames = processor.LatencyFrames });
        }
        string path = Path.GetFullPath(output); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { ok = true,
            scope = "Offline input copy, DSP and meter on repeated 10 ms blocks. Wall time on a warmed thread.",
            runtime = Environment.Version.ToString(), tiered_compilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"), cpu_count = Environment.ProcessorCount, results }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Audio extension benchmark: " + path);
    }
}
