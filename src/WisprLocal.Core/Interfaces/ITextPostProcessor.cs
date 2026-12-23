using WisprLocal.Shared.Models;

namespace WisprLocal.Core.Interfaces;

/// <summary>
/// Pluggable post-processing step for raw STT transcripts.
/// Phase 1 uses <see cref="Processing.RuleTextPostProcessor"/>;
/// Phase 2 can layer optional Ollama / LLamaSharp / BYOK API implementations.
/// </summary>
public interface ITextPostProcessor
{
    Task<string> ProcessAsync(
        string rawText,
        PostProcessOptions options,
        CancellationToken cancellationToken = default);
}
