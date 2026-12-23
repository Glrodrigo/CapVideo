using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace CapVideo.Services;

public sealed record FFmpegResult(bool Success, string Error);

/// <summary>Forma de onda resumida: picos de 0 a 1000, <see cref="PeaksPerSecond"/> picos por segundo.</summary>
public sealed record Waveform(double Duration, double PeaksPerSecond, int[] Peaks);

public sealed class FFmpegService(IConfiguration config, ILogger<FFmpegService> logger)
{
    private const int WaveformSampleRate = 8000;
    private const int WaveformBucket = 80;          // 8000 / 80 = 100 picos por segundo
    private const int MaxWaveformPeaks = 100_000;   // áudios longos são reduzidos para caber nisso

    private string Executable => config["CapVideo:FFmpegPath"] is { Length: > 0 } path ? path : "ffmpeg";

    /// <summary>WebM gravado pelo navegador → MP4 (H.264 + AAC), compatível com qualquer player.</summary>
    public Task<FFmpegResult> ConvertToMp4Async(string input, string output, CancellationToken ct = default) =>
        RunAsync(
        [
            "-i", input,
            // H.264 com yuv420p exige largura/altura pares (janelas capturadas podem ter tamanho ímpar).
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "192k",
            "-movflags", "+faststart",
            output,
        ], ct);

    /// <summary>Mantém só a faixa de vídeo, sem recodificar.</summary>
    public Task<FFmpegResult> ExtractVideoOnlyAsync(string input, string output, CancellationToken ct = default) =>
        RunAsync(["-i", input, "-map", "0:v:0", "-c:v", "copy", "-an", "-movflags", "+faststart", output], ct);

    /// <summary>Mantém só a faixa de áudio, em MP3 (VBR alta qualidade).</summary>
    public Task<FFmpegResult> ExtractAudioOnlyAsync(string input, string output, CancellationToken ct = default) =>
        RunAsync(["-i", input, "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-q:a", "2", output], ct);

    /// <summary>Recorta um trecho do áudio (em segundos) para MP3. Funciona com arquivos de áudio ou de vídeo.</summary>
    public Task<FFmpegResult> CutAudioAsync(string input, string output, double start, double duration,
        CancellationToken ct = default) =>
        RunAsync(
        [
            "-ss", Seconds(start), "-i", input, "-t", Seconds(duration),
            "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-q:a", "2",
            output,
        ], ct);

    /// <summary>
    /// Decodifica o áudio (mono, 8 kHz) e devolve o pico de cada bloco de 10 ms, para desenhar a forma de onda.
    /// Feito no servidor para não precisar carregar o arquivo inteiro na memória do navegador.
    /// </summary>
    public async Task<(Waveform? Waveform, string Error)> GetWaveformAsync(string input, CancellationToken ct)
    {
        var (process, startError) = Start(
        [
            "-i", input, "-map", "0:a:0", "-ac", "1", "-ar", WaveformSampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1",
        ]);
        if (process is null) return (null, startError);

        using (process)
        {
            var stderr = process.StandardError.ReadToEndAsync(ct);
            var peaks = new List<int>();
            long samples = 0;
            int bucketMax = 0, inBucket = 0;

            try
            {
                var stdout = process.StandardOutput.BaseStream;
                var buffer = new byte[64 * 1024];
                int carry = 0; // um byte que sobrou quando a leitura terminou no meio de uma amostra de 16 bits
                int read;
                while ((read = await stdout.ReadAsync(buffer.AsMemory(carry), ct)) > 0)
                {
                    var total = carry + read;
                    var even = total & ~1;
                    for (var i = 0; i < even; i += 2)
                    {
                        var sample = (short)(buffer[i] | (buffer[i + 1] << 8));
                        var amplitude = sample == short.MinValue ? short.MaxValue : Math.Abs(sample);
                        if (amplitude > bucketMax) bucketMax = amplitude;
                        samples++;
                        if (++inBucket == WaveformBucket)
                        {
                            peaks.Add(bucketMax * 1000 / short.MaxValue);
                            bucketMax = 0;
                            inBucket = 0;
                        }
                    }
                    carry = total - even;
                    if (carry == 1) buffer[0] = buffer[total - 1];
                }
                if (inBucket > 0) peaks.Add(bucketMax * 1000 / short.MaxValue);

                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                throw;
            }

            var log = await stderr;
            if (process.ExitCode != 0)
            {
                logger.LogWarning("FFmpeg (forma de onda) saiu com código {Code}: {Log}", process.ExitCode, log);
                return (null, FriendlyError(log));
            }

            double peaksPerSecond = (double)WaveformSampleRate / WaveformBucket;
            var result = peaks.ToArray();
            if (result.Length > MaxWaveformPeaks)
            {
                var factor = (int)Math.Ceiling((double)result.Length / MaxWaveformPeaks);
                result = result.Chunk(factor).Select(chunk => chunk.Max()).ToArray();
                peaksPerSecond /= factor;
            }

            return (new Waveform((double)samples / WaveformSampleRate, peaksPerSecond, result), "");
        }
    }

    private async Task<FFmpegResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var (process, startError) = Start(args);
        if (process is null) return new FFmpegResult(false, startError);

        using (process)
        {
            var stderr = process.StandardError.ReadToEndAsync(ct);
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                throw;
            }

            await stdout;
            var log = await stderr;
            if (process.ExitCode == 0) return new FFmpegResult(true, "");

            logger.LogWarning("FFmpeg saiu com código {Code}: {Log}", process.ExitCode, log);
            return new FFmpegResult(false, FriendlyError(log));
        }
    }

    private (Process? Process, string Error) Start(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-y");
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        try
        {
            return (Process.Start(psi) ?? throw new InvalidOperationException("Process.Start retornou null."), "");
        }
        catch (Win32Exception ex)
        {
            logger.LogError(ex, "FFmpeg não encontrado em '{Exe}'.", Executable);
            return (null,
                $"FFmpeg não encontrado ('{Executable}'). Instale-o ou ajuste CapVideo:FFmpegPath no appsettings.json.");
        }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { /* já terminou */ }
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FriendlyError(string log)
    {
        if (log.Contains("0:a:0") && log.Contains("matches no streams"))
            return "Este arquivo não possui faixa de áudio.";
        if (log.Contains("0:v:0") && log.Contains("matches no streams"))
            return "Este arquivo não possui faixa de vídeo.";

        var lastLines = log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3);
        return "Falha no FFmpeg: " + string.Join(" | ", lastLines);
    }
}
