// Licensed under the GNU GPL-v3.0
using Kodo.Insight;
using Kodo.Kale;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using Xunit;

namespace Kodo.Tests;

public sealed class KaleLanguageModelTests
{
    [Fact]
    public void CharTokenizer_RoundTripsAndMapsUnknownCharacters()
    {
        var model = KaleTestModels.CreateCharModel();
        var tokenizer = model.Tokenizer;

        var ids = tokenizer.Encode(" a.z");
        var decoded = tokenizer.Decode(ids);

        Assert.Equal("char", tokenizer.Type);
        Assert.Equal(" a.", decoded);
        Assert.Equal(tokenizer.UnkId, ids[^1]);
        Assert.Contains(tokenizer.UnkId, tokenizer.Encode("!"));
        Assert.Equal(3, tokenizer.Encode("aaaaaa", 3).Length);
    }

    [Fact]
    public void BpeTokenizer_AppliesMergesAndRoundTrips()
    {
        var model = KaleTestModels.CreateBpeModel();
        var tokenizer = model.Tokenizer;

        var ids = tokenizer.Encode("ab a");

        Assert.Equal("bpe", tokenizer.Type);
        Assert.Equal("ab a", tokenizer.Decode(ids));
        Assert.Contains(ids, id => tokenizer.Tokens[id] == "ab");
        Assert.Empty(tokenizer.Encode("", 8));
    }

    [Fact]
    public void ModelLoad_ReadsVersionedArchitectureAndValidationMetadata()
    {
        var package = KaleTestModels.CreateBpePackage([0f, 0f, 0f, 0f, 0f, 0f], embedding: 2, hidden: 3);

        var model = KaleTestModels.Load(package);

        Assert.Equal("kale-lm-1.0.0", model.ModelVersion);
        Assert.Equal("gru-bpe", model.Architecture);
        Assert.Equal("bpe", model.Tokenizer.Type);
        Assert.Equal(package.Vocabulary, model.VocabSize);
        Assert.Equal(2, model.EmbeddingSize);
        Assert.Equal(3, model.HiddenSize);
        Assert.Equal(1.25, model.ValidationLoss);
        Assert.True(model.ParameterCount > 0);
    }

    [Fact]
    public void ModelLoad_RejectsMissingInvalidAndIncompatibleAssets()
    {
        var valid = KaleTestModels.CreateCharPackage();
        Assert.Throws<InvalidDataException>(() => KaleTestModels.Load(valid with { Metadata = "{\"format\":\"other\"}" }));

        AssertRejects(valid, root => root["format"] = "other");
        AssertRejects(valid, root => root["formatVersion"] = 2);
        AssertRejects(valid, root => root["modelVersion"] = "kale-lm-2.0.0");
        AssertRejects(valid, root => root["architecture"] = "gru-bpe");
        AssertRejects(valid, root => root["dimensions"]!["hidden"] = 0);
        AssertRejects(valid, root => root["weightsSha256"] = new string('0', 64));
        AssertRejects(valid, root => root["tokenizer"]!["vocabSize"] = 99);
        AssertRejects(valid, root => root["tokenizer"]!["tokens"] = new JsonArray("<unk>", "a"));
        AssertRejects(valid, root => root["tokenizer"]!["unkId"] = 3);

        var tamperedWeights = (byte[])valid.Weights.Clone();
        tamperedWeights[^1] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => KaleLanguageModel.Load(
            new MemoryStream(KaleTestModels.Bytes(valid.Metadata)),
            new MemoryStream(tamperedWeights)));

        var nonFinite = (byte[])valid.Weights.Clone();
        nonFinite[^1] = 0x7F;
        nonFinite[^2] = 0xC0;
        var nonFiniteMeta = WithMetadata(valid.Metadata, root =>
            root["weightsSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(nonFinite)).ToLowerInvariant());
        Assert.Throws<InvalidDataException>(() => KaleLanguageModel.Load(
            new MemoryStream(KaleTestModels.Bytes(nonFiniteMeta)),
            new MemoryStream(nonFinite)));

        Assert.Throws<InvalidDataException>(() => KaleLanguageModel.Load(
            new MemoryStream(KaleTestModels.Bytes(valid.Metadata)),
            new MemoryStream(valid.Weights[..^4])));
        Assert.Throws<ArgumentException>(() => KaleLanguageModel.LoadFiles("", ""));
        Assert.Throws<FileNotFoundException>(() => KaleLanguageModel.LoadFiles(
            Path.Combine(Path.GetTempPath(), "missing-kale-meta-" + Guid.NewGuid().ToString("N")),
            Path.Combine(Path.GetTempPath(), "missing-kale-weights-" + Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public void AssetDirectoryLoader_HandlesValidMissingAndCorruptAssets()
    {
        using var temp = new TempDirectory();
        var directory = temp.CreateDirectory("assets");
        Assert.Null(KaleLanguageModelAssets.TryLoadFromDirectory(directory));
        Assert.Null(KaleLanguageModelAssets.TryLoadFromDirectory(""));
        Assert.Null(KaleLanguageModelAssets.TryLoadFromDirectory(Path.Combine(temp.Path, "missing")));

        var package = KaleTestModels.CreateBpePackage();
        KaleTestModels.WritePackage(directory, package);
        var loaded = KaleLanguageModelAssets.TryLoadFromDirectory(directory);
        Assert.NotNull(loaded);
        Assert.Equal("bpe", loaded!.Tokenizer.Type);

        File.WriteAllText(Path.Combine(directory, "kale-lm.meta.json"), "not json");
        Assert.Null(KaleLanguageModelAssets.TryLoadFromDirectory(directory));

        var cached = KaleLanguageModelAssets.TryGetModel();
        KaleLanguageModelAssets.ResetForTests();
        var reloaded = KaleLanguageModelAssets.TryGetModel();
        if (cached is not null) Assert.NotNull(reloaded);
        KaleLanguageModelAssets.ResetForTests();
    }

    [Fact]
    public void Generation_IsDeterministicWithFixedSeedAndDeterministicMode()
    {
        var model = KaleTestModels.CreateCharModel([0f, 0f, 1.0f, 2.0f, -10f]);
        var options = new KaleGenerationOptions
        {
            MaxTokens = 24,
            MaxCharacters = 100,
            Temperature = 0.7f,
            TopK = 8,
            TopP = 0.95f,
            Seed = 4242,
        };

        var first = KaleTextGenerator.Generate(model, "a ", options, CancellationToken.None);
        var second = KaleTextGenerator.Generate(model, "a ", options, CancellationToken.None);
        var deterministic = KaleTextGenerator.Generate(model, "a ", options with { Deterministic = true }, CancellationToken.None);
        var deterministicAgain = KaleTextGenerator.Generate(model, "a ", options with { Deterministic = true, Seed = 99 }, CancellationToken.None);

        Assert.Equal(first.Text, second.Text);
        Assert.Equal(first.TokensGenerated, second.TokensGenerated);
        Assert.NotEmpty(deterministic.Text);
        Assert.Equal(deterministic.Text, deterministicAgain.Text);
        Assert.Equal(deterministic.TokensGenerated, deterministicAgain.TokensGenerated);
    }

    [Fact]
    public void Generation_RespectsTokenAndCharacterLimits()
    {
        var model = KaleTestModels.CreateCharModel([0f, 0f, 0f, 10f, 0f]);
        var tokenLimited = KaleTextGenerator.Generate(model, "a", new KaleGenerationOptions
        {
            MaxTokens = 3,
            MaxCharacters = 100,
            Deterministic = true,
            RepetitionPenalty = 1f,
            RepetitionWindow = 0,
        }, CancellationToken.None);
        var characterLimited = KaleTextGenerator.Generate(model, "a", new KaleGenerationOptions
        {
            MaxTokens = 100,
            MaxCharacters = 16,
            Deterministic = true,
            RepetitionPenalty = 1f,
            RepetitionWindow = 0,
        }, CancellationToken.None);

        Assert.Equal("...", tokenLimited.Text);
        Assert.Equal(3, tokenLimited.TokensGenerated);
        Assert.False(tokenLimited.StoppedOnEndToken);
        Assert.Equal(16, characterLimited.Text.Length);
        Assert.Equal(16, characterLimited.TokensGenerated);
        Assert.Equal(new string('.', 16), characterLimited.Text);
    }

    [Fact]
    public void Generation_StopsOnNewlineAndEmptyPromptReturnsEmpty()
    {
        var newlineModel = KaleTestModels.CreateCharModel([0f, 0f, 0f, 0f, 10f]);
        var result = KaleTextGenerator.Generate(newlineModel, "a", new KaleGenerationOptions
        {
            MaxTokens = 10,
            MaxCharacters = 50,
            Deterministic = true,
        }, CancellationToken.None);
        var empty = KaleTextGenerator.Generate(newlineModel, "", KaleGenerationOptions.DeterministicTest, CancellationToken.None);
        var tooLong = KaleTextGenerator.Generate(newlineModel, new string('a', 300), KaleGenerationOptions.DeterministicTest, CancellationToken.None);

        Assert.True(result.StoppedOnEndToken);
        Assert.Equal(0, result.TokensGenerated);
        Assert.Equal(string.Empty, result.Text);
        Assert.Equal(string.Empty, empty.Text);
        Assert.Equal(string.Empty, tooLong.Text);
    }

    [Fact]
    public void Generation_SupportsCancellationAndReturnsNullOrEmptySafely()
    {
        var model = KaleTestModels.CreateCharModel([0f, 0f, 0f, 10f, 0f]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            KaleTextGenerator.Generate(model, "a", KaleGenerationOptions.DeterministicTest, cancellation.Token));
        Assert.Null(KaleTextGenerator.TryGenerate(model, "a", KaleGenerationOptions.DeterministicTest, cancellation.Token));
        Assert.Null(KaleTextGenerator.TryGenerate(null, "a", KaleGenerationOptions.DeterministicTest, CancellationToken.None));
        Assert.Throws<ArgumentNullException>(() =>
            KaleTextGenerator.Generate(null!, "a", KaleGenerationOptions.DeterministicTest, CancellationToken.None));
    }

    [Fact]
    public void Generation_AppliesRepetitionPenaltyInsideBoundedWindow()
    {
        var model = KaleTestModels.CreateCharModel([0f, 0f, 0f, 3f, 2.7f]);
        var withoutPenalty = KaleTextGenerator.Generate(model, "a", new KaleGenerationOptions
        {
            MaxTokens = 2,
            MaxCharacters = 20,
            Deterministic = true,
            RepetitionPenalty = 1f,
            RepetitionWindow = 0,
        }, CancellationToken.None);
        var withPenalty = KaleTextGenerator.Generate(model, "a", new KaleGenerationOptions
        {
            MaxTokens = 2,
            MaxCharacters = 20,
            Deterministic = true,
            RepetitionPenalty = 2f,
            RepetitionWindow = 8,
        }, CancellationToken.None);

        Assert.Equal("..", withoutPenalty.Text);
        Assert.Equal(".", withPenalty.Text[..1]);
        Assert.NotEqual(withoutPenalty.Text, withPenalty.Text);
    }

    [Fact]
    public void LanguageModel_IsSeparateFromPreferenceRankingNetwork()
    {
        Assert.False(typeof(InsightKaleModel).IsAssignableFrom(typeof(KaleLanguageModel)));
        Assert.False(typeof(KaleLanguageModel).IsAssignableFrom(typeof(InsightKaleModel)));
        Assert.False(typeof(KaleTokenizer).IsAssignableFrom(typeof(InsightKaleModel)));
        Assert.True(InsightKaleTasks.All.Contains(InsightKaleTasks.HintText));
    }

    private static void AssertRejects(KaleTestPackage package, Action<JsonNode> mutate)
    {
        var metadata = WithMetadata(package.Metadata, mutate);
        Assert.Throws<InvalidDataException>(() => KaleLanguageModel.Load(
            new MemoryStream(KaleTestModels.Bytes(metadata)),
            new MemoryStream(package.Weights)));
    }

    private static string WithMetadata(string metadata, Action<JsonNode> mutate)
    {
        var root = JsonNode.Parse(metadata)!;
        mutate(root);
        return root.ToJsonString();
    }
}
