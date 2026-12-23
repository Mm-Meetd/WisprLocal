using WisprLocal.Core.Processing;
using WisprLocal.Shared.Models;

namespace WisprLocal.Core.Tests;

public sealed class RuleTextPostProcessorTests
{
    private readonly RuleTextPostProcessor _processor = new();

    [Fact]
    public async Task ProcessAsync_RemovesFillerWordsAndCapitalizes()
    {
        var result = await _processor.ProcessAsync(
            "um, I think uh we should ship this, hmm today.",
            new PostProcessOptions());

        Assert.Equal("I think we should ship this, today.", result);
    }

    [Fact]
    public async Task ProcessAsync_AppliesDictionaryReplacements()
    {
        var options = new PostProcessOptions
        {
            Dictionary =
            [
                new DictionaryEntry("whisper local", "WisprLocal"),
                new DictionaryEntry("dot net", ".NET")
            ]
        };

        var result = await _processor.ProcessAsync(
            "building whisper local with dot net.",
            options);

        Assert.Equal("Building WisprLocal with .NET.", result);
    }

    [Fact]
    public async Task ProcessAsync_ExpandsVoiceSnippets()
    {
        var options = new PostProcessOptions
        {
            Snippets =
            [
                new VoiceSnippet("my email", "dev@example.com")
            ]
        };

        var result = await _processor.ProcessAsync(
            "please send it to my email.",
            options);

        Assert.Equal("Please send it to dev@example.com.", result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ProcessAsync_ReturnsEmptyForWhitespace(string input)
    {
        var result = await _processor.ProcessAsync(input, new PostProcessOptions());
        Assert.Equal(string.Empty, result);
    }
}
