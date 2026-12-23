using System.ComponentModel;
using System.Diagnostics;

namespace CapVideo.Services;

public sealed record FFmpegResult(bool Success, string Error);

public sealed class FFmpegService(IConfiguration config, ILogger<FFmpegService> logger)
{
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

    private async Task<FFmpegResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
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

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start retornou null.");
        }
        catch (Win32Exception ex)
        {
            logger.LogError(ex, "FFmpeg não encontrado em '{Exe}'.", Executable);
            return new FFmpegResult(false,
                $"FFmpeg não encontrado ('{Executable}'). Instale-o ou ajuste CapVideo:FFmpegPath no appsettings.json.");
        }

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
                try { process.Kill(entireProcessTree: true); } catch { /* já terminou */ }
                throw;
            }

            await stdout;
            var log = await stderr;
            if (process.ExitCode == 0) return new FFmpegResult(true, "");

            logger.LogWarning("FFmpeg saiu com código {Code}: {Log}", process.ExitCode, log);
            return new FFmpegResult(false, FriendlyError(log));
        }
    }

    private static string FriendlyError(string log)
    {
        if (log.Contains("0:a:0") && log.Contains("matches no streams"))
            return "Este vídeo não possui faixa de áudio.";
        if (log.Contains("0:v:0") && log.Contains("matches no streams"))
            return "Este arquivo não possui faixa de vídeo.";

        var lastLines = log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3);
        return "Falha no FFmpeg: " + string.Join(" | ", lastLines);
    }
}
