namespace WisprLocal.Core.Models;

public sealed record WhisperModelInfo(
    string FileName,
    string DisplayName,
    string SizeLabel,
    string DownloadUrl,
    string Language = "en",
    string? InitialPrompt = null)
{
    public override string ToString() => DisplayName;
}

public sealed class WhisperModelManager
{
    public const string DefaultModelFileName = "ggml-base.en-q5_1.bin";

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    public static IReadOnlyList<WhisperModelInfo> AvailableModels { get; } =
    [
        new(
            "ggml-tiny.en-q5_1.bin",
            "Tiny English (Q5_1) — Fastest",
            "~32 MB",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-tiny.en-q5_1.bin"),
        new(
            DefaultModelFileName,
            "Base English (Q5_1) — Recommended",
            "~60 MB",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en-q5_1.bin"),
        new(
            "ggml-small.en-q5_1.bin",
            "Small English (Q5_1) — Best CPU Accuracy",
            "~190 MB",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en-q5_1.bin"),
        new(
            "ggml-base-q5_1.bin",
            "Hinglish / Hindi (Base Multilingual, Q5_1) — Faster",
            "~60 MB",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base-q5_1.bin",
            Language: "auto",
            InitialPrompt: "Hinglish conversation written in Roman English script. Example: kal meeting 3 baje rakhte hain, ok done."),
        new(
            "ggml-small-q5_1.bin",
            "Hinglish / Hindi (Small Multilingual, Q5_1) — Higher Accuracy",
            "~190 MB",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin",
            Language: "auto",
            InitialPrompt: "Hinglish conversation written in Roman English script. Example: kal meeting 3 baje rakhte hain, ok done.")
    ];

    public string ModelsDirectory { get; }

    public WhisperModelManager(string? modelsDirectory = null)
    {
        ModelsDirectory = string.IsNullOrWhiteSpace(modelsDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WisprLocal",
                "models")
            : modelsDirectory;
    }

    public string GetModelPath(string modelFileName) => Path.Combine(ModelsDirectory, modelFileName);

    public bool IsModelDownloaded(string modelFileName)
    {
        var path = GetModelPath(modelFileName);
        return File.Exists(path) && new FileInfo(path).Length > 1_000_000;
    }

    public async Task<string> DownloadModelAsync(
        string modelFileName,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var model = AvailableModels.FirstOrDefault(
            m => string.Equals(m.FileName, modelFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown Whisper model: {modelFileName}", nameof(modelFileName));

        Directory.CreateDirectory(ModelsDirectory);
        var destinationPath = GetModelPath(model.FileName);
        var tempPath = destinationPath + ".part";

        using var response = await SharedHttpClient
            .GetAsync(model.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;

        try
        {
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;

                while ((bytesRead = await remoteStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    totalRead += bytesRead;

                    if (totalBytes is > 0)
                    {
                        progress?.Report((double)totalRead / totalBytes.Value * 100.0);
                    }
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            progress?.Report(100.0);
            return destinationPath;
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }

            throw;
        }
    }
}
