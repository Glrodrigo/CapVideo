using System.Collections.Concurrent;

namespace CapVideo.Services;

public enum AppendResult { Ok, NotFound, OutOfOrder }

public enum RecordingMode { Video, Audio }

public sealed record CompletedRecording(string Path, RecordingMode Mode);

/// <summary>
/// Recebe a gravação em pedaços enquanto ela acontece (o navegador envia um pedaço por segundo),
/// gravando direto num arquivo temporário. Assim gravações longas não ficam presas na memória do navegador.
/// </summary>
public sealed class RecordingStore
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "CapVideo");
    private readonly ConcurrentDictionary<Guid, Session> _sessions = new();

    public RecordingStore() => Directory.CreateDirectory(_tempDir);

    public Guid Start(RecordingMode mode)
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(_tempDir, $"{id:N}.webm");
        File.Create(path).Dispose();
        _sessions[id] = new Session(path, mode);
        return id;
    }

    public async Task<AppendResult> AppendAsync(Guid id, int index, Stream data, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(id, out var session)) return AppendResult.NotFound;

        await session.Gate.WaitAsync(ct);
        try
        {
            // Reenvio de um pedaço já gravado (retentativa do navegador): ignora.
            if (index < session.NextIndex) return AppendResult.Ok;
            if (index > session.NextIndex) return AppendResult.OutOfOrder;

            await using var file = new FileStream(session.Path, FileMode.Open, FileAccess.Write, FileShare.Read,
                bufferSize: 81920, useAsync: true);
            file.Seek(session.Length, SeekOrigin.Begin);
            try
            {
                await data.CopyToAsync(file, ct);
                await file.FlushAsync(ct);
            }
            catch
            {
                // Descarta o pedaço incompleto para que uma retentativa não corrompa o arquivo.
                file.SetLength(session.Length);
                throw;
            }

            session.Length = file.Position;
            session.NextIndex++;
            return AppendResult.Ok;
        }
        finally
        {
            session.Gate.Release();
        }
    }

    /// <summary>Encerra a sessão e devolve o WebM temporário (ou null se a sessão não existe).</summary>
    public async Task<CompletedRecording?> CompleteAsync(Guid id)
    {
        if (!_sessions.TryRemove(id, out var session)) return null;

        // Espera algum pedaço que ainda esteja sendo gravado.
        await session.Gate.WaitAsync();
        session.Gate.Release();
        return new CompletedRecording(session.Path, session.Mode);
    }

    private sealed class Session(string path, RecordingMode mode)
    {
        public string Path { get; } = path;
        public RecordingMode Mode { get; } = mode;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int NextIndex { get; set; }
        public long Length { get; set; }
    }
}
