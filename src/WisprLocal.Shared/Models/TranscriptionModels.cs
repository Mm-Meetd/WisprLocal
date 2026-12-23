namespace WisprLocal.Shared.Models;

public sealed record TranscriptionEntry(
    long Id,
    string RawText,
    string CleanedText,
    DateTimeOffset CreatedAt,
    string? TargetApp = null,
    int DurationMs = 0);

public sealed record DictionaryEntry(string SpokenForm, string PreferredForm);

public sealed record VoiceSnippet(string TriggerPhrase, string Expansion);

public sealed class PostProcessOptions
{
    public bool RemoveFillerWords { get; set; } = true;
    public bool NormalizeWhitespace { get; set; } = true;
    public bool ApplyDictionary { get; set; } = true;
    public bool ExpandSnippets { get; set; } = true;
    public IReadOnlyList<DictionaryEntry> Dictionary { get; set; } = [];
    public IReadOnlyList<VoiceSnippet> Snippets { get; set; } = [];
}

public sealed class AppSettings
{
    public string Hotkey { get; set; } = "RightAlt";
    public string ModelFileName { get; set; } = "ggml-base.en-q5_1.bin";
    public string Language { get; set; } = "en";
    public bool AutoPaste { get; set; } = true;
    public bool RestoreClipboard { get; set; } = true;
    public string? MicrophoneDeviceId { get; set; }
    public string? MicrophoneDeviceName { get; set; }
    public bool EnableLanSync { get; set; } = false;
    public int LanSyncPort { get; set; } = 8765;
}
