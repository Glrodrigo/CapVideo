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
        api.MapPost("/recordings", (RecordingStore store) => new { id = store.Start() });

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
                var tempWebm = await store.CompleteAsync(id);
                if (tempWebm is null) return Results.Problem("Gravação não encontrada.", statusCode: 404);

                if (new FileInfo(tempWebm).Length == 0)
                {
                    File.Delete(tempWebm);
                    return Results.Problem("Nenhum dado foi gravado.", statusCode: 400);
                }

                var folder = settings.EnsureOutputFolder();
                var baseName = $"gravacao_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
                var mp4 = UniquePath(folder, baseName, ".mp4");

                // A conversão continua mesmo se a aba for fechada no meio (sem CancellationToken da requisição).
                var result = await ffmpeg.ConvertToMp4Async(tempWebm, mp4);
                if (result.Success)
                {
                    File.Delete(tempWebm);
                    return Results.Ok(new { file = Path.GetFileName(mp4) });
                }

                // Nunca perder a gravação: se a conversão falhar, guarda o WebM original na pasta.
                if (File.Exists(mp4)) File.Delete(mp4);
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
