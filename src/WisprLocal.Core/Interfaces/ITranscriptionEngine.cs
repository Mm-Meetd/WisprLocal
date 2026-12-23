namespace WisprLocal.Core.Interfaces;

public interface ITranscriptionEngine : IAsyncDisposable
{
    bool IsLoaded { get; }
    Task LoadModelAsync(string modelPath, CancellationToken cancellationToken = default);
    Task<string> TranscribeAsync(Stream wavStream, string language = "en", CancellationToken cancellationToken = default);
}
