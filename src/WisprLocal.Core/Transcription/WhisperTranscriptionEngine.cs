using System.Text;
using Whisper.net;
using WisprLocal.Core.Interfaces;

namespace WisprLocal.Core.Transcription;

public sealed class WhisperTranscriptionEngine : ITranscriptionEngine
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;
    private string? _loadedModelPath;

    public bool IsLoaded => _factory is not null;
    public string? LoadedModelPath => _loadedModelPath;

    public async Task LoadModelAsync(string modelPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("Whisper model file not found.", modelPath);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_factory is not null && string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _factory?.Dispose();
            _factory = null;
            _loadedModelPath = null;

            _factory = await Task.Run(() => WhisperFactory.FromPath(modelPath), cancellationToken)
                .ConfigureAwait(false);
            _loadedModelPath = modelPath;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> TranscribeAsync(
        Stream wavStream,
        string language = "en",
        string? initialPrompt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wavStream);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_factory is null)
            {
                throw new InvalidOperationException("No Whisper model is loaded. Call LoadModelAsync first.");
            }

            if (wavStream.CanSeek)
            {
                wavStream.Position = 0;
            }

            var threadCount = Math.Max(1, Math.Min(Environment.ProcessorCount, 6));
            var builder = _factory.CreateBuilder()
                .WithThreads(threadCount);

            if (!string.IsNullOrWhiteSpace(language))
            {
                builder.WithLanguage(language);
            }

            if (!string.IsNullOrWhiteSpace(initialPrompt))
            {
                builder.WithPrompt(initialPrompt);
            }

            await using var processor = builder.Build();
            var sb = new StringBuilder();

            await foreach (var segment in processor.ProcessAsync(wavStream, cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(' ');
                    }

                    sb.Append(segment.Text.Trim());
                }
            }

            return sb.ToString().Trim();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _factory?.Dispose();
            _factory = null;
            _loadedModelPath = null;
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}
