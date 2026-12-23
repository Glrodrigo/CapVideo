using System.Diagnostics;
using CapVideo.Services;
using Microsoft.AspNetCore.StaticFiles;

namespace CapVideo;

public static class ApiEndpoints
{
    private static readonly HashSet<string> VideoExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".webm", ".mkv", ".mov", ".avi" };

    private static readonly HashSet<string> AudioExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".opus" };

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public sealed record SplitRequest(string Name, string Mode);

    public sealed record CutSegment(string Name, double Start, double End);

    public sealed record CutRequest(string Name, List<CutSegment>? Segments);

    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(async (ctx, next) =>
        {
            // Toda requisição que altera algo precisa deste cabeçalho. Isso obriga o navegador a fazer
            // uma checagem CORS, então outros sites abertos no navegador não conseguem acionar a API local.
            var request = ctx.HttpContext.Request;
            if (!HttpMethods.IsGet(request.Method) && request.Headers["X-CapVideo"] != "1")
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await next(ctx);
        });

        MapSettings(api);
        MapRecordings(api);
        MapFiles(api);
    }

    private static void MapSettings(RouteGroupBuilder api)
    {
        api.MapGet("/settings", (SettingsService settings) => new { outputFolder = settings.OutputFolder });

        api.MapPost("/settings/folder/pick", async (SettingsService settings, FolderPicker picker) =>
        {
            var picked = await picker.PickAsync(settings.OutputFolder);
            if (picked is not null) settings.SetOutputFolder(picked);
            return new { outputFolder = settings.OutputFolder, changed = picked is not null };
        });

        api.MapPost("/settings/folder/open", (SettingsService settings) =>
        {
            var folder = settings.EnsureOutputFolder();
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", ArgumentList = { folder } })?.Dispose();
            return Results.NoContent();
        });
    }

    private static void MapRecordings(RouteGroupBuilder api)
    {
        // ?mode=audio → grava só o som e salva em MP3; qualquer outro valor → vídeo + áudio em MP4.
        api.MapPost("/recordings", (RecordingStore store, string? mode) =>
            new { id = store.Start(mode == "audio" ? RecordingMode.Audio : RecordingMode.Video) });

        api.MapPost("/recordings/{id:guid}/chunks/{index:int}",
            async (Guid id, int index, HttpRequest request, RecordingStore store, CancellationToken ct) =>
                await store.AppendAsync(id, index, request.Body, ct) switch
                {
                    AppendResult.Ok => Results.NoContent(),
                    AppendResult.NotFound => Results.Problem("Gravação não encontrada.", statusCode: 404),
                    _ => Results.Problem("Pedaço da gravação fora de ordem.", statusCode: 409),
                });

        api.MapPost("/recordings/{id:guid}/finish",
            async (Guid id, RecordingStore store, SettingsService settings, FFmpegService ffmpeg) =>
            {
                var recording = await store.CompleteAsync(id);
                if (recording is null) return Results.Problem("Gravação não encontrada.", statusCode: 404);
                var tempWebm = recording.Path;

                if (new FileInfo(tempWebm).Length == 0)
                {
                    File.Delete(tempWebm);
                    return Results.Problem("Nenhum dado foi gravado.", statusCode: 400);
                }

                var folder = settings.EnsureOutputFolder();
                var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                var audioOnly = recording.Mode == RecordingMode.Audio;
                var baseName = audioOnly ? $"audio_{stamp}" : $"gravacao_{stamp}";
                var output = UniquePath(folder, baseName, audioOnly ? ".mp3" : ".mp4");

                // A conversão continua mesmo se a aba for fechada no meio (sem CancellationToken da requisição).
                var result = audioOnly
                    ? await ffmpeg.ExtractAudioOnlyAsync(tempWebm, output)
                    : await ffmpeg.ConvertToMp4Async(tempWebm, output);
                if (result.Success)
                {
                    File.Delete(tempWebm);
                    return Results.Ok(new { file = Path.GetFileName(output) });
                }

                // Nunca perder a gravação: se a conversão falhar, guarda o WebM original na pasta.
                if (File.Exists(output)) File.Delete(output);
                var fallback = UniquePath(folder, baseName, ".webm");
                File.Move(tempWebm, fallback);
                return Results.Problem(
                    $"{result.Error} A gravação original foi salva como {Path.GetFileName(fallback)}.",
                    statusCode: 500);
            });
    }

    private static void MapFiles(RouteGroupBuilder api)
    {
        api.MapGet("/files", (SettingsService settings) =>
        {
            var folder = settings.EnsureOutputFolder();
            var files = new DirectoryInfo(folder).EnumerateFiles()
                .Select(f => new { file = f, kind = KindOf(f.Name) })
                .Where(x => x.kind is not null)
                .OrderByDescending(x => x.file.LastWriteTime)
                .Select(x => new
                {
                    name = x.file.Name,
                    kind = x.kind,
                    size = x.file.Length,
                    modified = x.file.LastWriteTime,
                });
            return new { folder, files };
        });

        api.MapGet("/files/{name}", (string name, SettingsService settings) =>
        {
            var path = ResolveFile(settings.OutputFolder, name);
            if (path is null) return Results.NotFound();
            var contentType = ContentTypes.TryGetContentType(path, out var ct) ? ct : "application/octet-stream";
            return Results.File(path, contentType, enableRangeProcessing: true);
        });

        api.MapPost("/files/split", async (SplitRequest request, SettingsService settings, FFmpegService ffmpeg) =>
        {
            var folder = settings.EnsureOutputFolder();
            var input = ResolveFile(folder, request.Name);
            if (input is null || KindOf(request.Name) != "video")
                return Results.Problem("Vídeo não encontrado na pasta de destino.", statusCode: 404);

            var baseName = Path.GetFileNameWithoutExtension(input);
            string output;
            FFmpegResult result;
            switch (request.Mode)
            {
                case "video":
                    output = UniquePath(folder, $"{baseName}_somente-video", Path.GetExtension(input));
                    result = await ffmpeg.ExtractVideoOnlyAsync(input, output);
                    break;
                case "audio":
                    output = UniquePath(folder, $"{baseName}_somente-audio", ".mp3");
                    result = await ffmpeg.ExtractAudioOnlyAsync(input, output);
                    break;
                default:
                    return Results.Problem("Modo inválido: use 'video' ou 'audio'.", statusCode: 400);
            }

            if (result.Success) return Results.Ok(new { file = Path.GetFileName(output) });

            if (File.Exists(output)) File.Delete(output);
            return Results.Problem(result.Error, statusCode: 422);
        });

        // ----- Editor de áudio -----

        api.MapGet("/files/{name}/waveform",
            async (string name, SettingsService settings, FFmpegService ffmpeg, CancellationToken ct) =>
            {
                var path = ResolveFile(settings.OutputFolder, name);
                if (path is null || KindOf(name) is null) return Results.NotFound();

                var (waveform, error) = await ffmpeg.GetWaveformAsync(path, ct);
                return waveform is null
                    ? Results.Problem(error, statusCode: 422)
                    : Results.Ok(new
                    {
                        duration = waveform.Duration,
                        peaksPerSecond = waveform.PeaksPerSecond,
                        peaks = waveform.Peaks,
                    });
            });

        api.MapPost("/files/cut", async (CutRequest request, SettingsService settings, FFmpegService ffmpeg) =>
        {
            var folder = settings.EnsureOutputFolder();
            var input = ResolveFile(folder, request.Name);
            if (input is null || KindOf(request.Name) is null)
                return Results.Problem("Arquivo não encontrado na pasta de destino.", statusCode: 404);

            if (request.Segments is not { Count: > 0 })
                return Results.Problem("Adicione pelo menos um trecho.", statusCode: 400);
            if (request.Segments.Count > MaxSegments)
                return Results.Problem($"No máximo {MaxSegments} trechos por vez.", statusCode: 400);

            // Valida tudo antes de gerar qualquer arquivo.
            var jobs = new List<(string SafeName, CutSegment Segment)>();
            foreach (var (segment, i) in request.Segments.Select((s, i) => (s, i + 1)))
            {
                var safeName = SanitizeFileName(segment.Name);
                if (safeName is null)
                    return Results.Problem($"O trecho {i} está sem nome.", statusCode: 400);
                if (!double.IsFinite(segment.Start) || !double.IsFinite(segment.End)
                    || segment.Start < 0 || segment.End - segment.Start < 0.01)
                    return Results.Problem($"O trecho \"{segment.Name}\" tem início/fim inválidos.", statusCode: 400);
                jobs.Add((safeName, segment));
            }

            var created = new List<string>();
            foreach (var (safeName, segment) in jobs)
            {
                var output = UniquePath(folder, safeName, ".mp3");
                var result = await ffmpeg.CutAudioAsync(input, output, segment.Start, segment.End - segment.Start);
                if (!result.Success)
                {
                    if (File.Exists(output)) File.Delete(output);
                    var already = created.Count > 0 ? $" Já criados: {string.Join(", ", created)}." : "";
                    return Results.Problem($"Falha no trecho \"{segment.Name}\": {result.Error}{already}",
                        statusCode: 422);
                }
                created.Add(Path.GetFileName(output));
            }

            return Results.Ok(new { files = created });
        });
    }

    private const int MaxSegments = 200;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Transforma o nome digitado num nome de arquivo válido no Windows (sem extensão).</summary>
    private static string? SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        var clean = name.Trim();
        if (clean.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4];

        var invalid = Path.GetInvalidFileNameChars();
        clean = new string(clean.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (clean.Length > 120) clean = clean[..120].TrimEnd('.', ' ');
        if (ReservedNames.Contains(clean)) clean = "_" + clean;

        return clean.Length == 0 ? null : clean;
    }

    private static string? KindOf(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (VideoExtensions.Contains(ext)) return "video";
        if (AudioExtensions.Contains(ext)) return "audio";
        return null;
    }

    /// <summary>Aceita só um nome de arquivo simples dentro da pasta (bloqueia "..\" e caminhos absolutos).</summary>
    private static string? ResolveFile(string folder, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name)) return null;
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? path : null;
    }

    private static string UniquePath(string folder, string baseName, string extension)
    {
        var path = Path.Combine(folder, baseName + extension);
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{baseName} ({i}){extension}");
        return path;
    }
}
