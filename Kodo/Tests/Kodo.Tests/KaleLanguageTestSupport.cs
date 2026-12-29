// Licensed under the GNU GPL-v3.0
using Kodo.Kale;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kodo.Tests;

internal sealed record KaleTestPackage(string Metadata, byte[] Weights, int Vocabulary, int Embedding, int Hidden);

internal static class KaleTestModels
{
    public static readonly string[] CharTokens = ["<unk>", " ", "a", ".", "\n"];
    public static readonly string[] BpeTokens = ["<unk>", " ", "a", "b", "ab", "\n"];

    public static KaleTestPackage CreateCharPackage(float[]? outputBias = null, int embedding = 1, int hidden = 1)
    {
        return CreatePackage("char", CharTokens, [], outputBias, embedding, hidden);
    }

    public static KaleTestPackage CreateBpePackage(float[]? outputBias = null, int embedding = 1, int hidden = 1)
    {
        return CreatePackage("bpe", BpeTokens, [("a", "b")], outputBias, embedding, hidden);
    }

    public static KaleTestPackage CreatePackage(
        string tokenizerType,
        IReadOnlyList<string> tokens,
        IReadOnlyList<(string Left, string Right)> merges,
        float[]? outputBias,
        int embedding = 1,
        int hidden = 1)
    {
        var vocabulary = tokens.Count;
        var parameterCount = vocabulary * embedding
                             + embedding * hidden * 3
                             + hidden * hidden * 3
                             + hidden * hidden * 3
                             + hidden * 3
                             + hidden * vocabulary
                             + vocabulary;
        var weights = new byte[16 + parameterCount * 4];
        Encoding.ASCII.GetBytes("KALELM01").CopyTo(weights, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(weights.AsSpan(8, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(weights.AsSpan(12, 4), (uint)parameterCount);
        var offset = 16;
        var biasOffset = parameterCount - vocabulary;
        for (var index = 0; index < parameterCount; index++)
        {
            var value = index >= biasOffset && outputBias is not null && index - biasOffset < outputBias.Length
                ? outputBias[index - biasOffset]
                : 0f;
            BinaryPrimitives.WriteSingleLittleEndian(weights.AsSpan(offset + index * 4, 4), value);
        }
        var tokensJson = JsonSerializer.Serialize(tokens);
        var mergesJson = JsonSerializer.Serialize(merges.Select(pair => new[] { pair.Left, pair.Right }));
        var unkId = Array.IndexOf(tokens.ToArray(), "<unk>");
        var newlineId = Array.IndexOf(tokens.ToArray(), "\n");
        var hash = Convert.ToHexString(SHA256.HashData(weights)).ToLowerInvariant();
        var metadata = $$"""
        {
          "format": "kodo-kale-lm",
          "formatVersion": 1,
          "modelVersion": "kale-lm-1.0.0",
          "architecture": "gru-{{tokenizerType}}",
          "tokenizer": {
            "type": "{{tokenizerType}}",
            "vocabSize": {{vocabulary}},
            "tokens": {{tokensJson}},
            "unkId": {{unkId}},
            "newlineId": {{newlineId}},
            "merges": {{mergesJson}}
          },
          "dimensions": {
            "embedding": {{embedding}},
            "hidden": {{hidden}},
            "vocabulary": {{vocabulary}},
            "parameters": {{parameterCount}}
          },
          "weightsSha256": "{{hash}}",
          "validation": {
            "validationLoss": 1.25
          }
        }
        """;
        return new KaleTestPackage(metadata, weights, vocabulary, embedding, hidden);
    }

    public static KaleLanguageModel Load(KaleTestPackage package) =>
        KaleLanguageModel.Load(
            new MemoryStream(Encoding.UTF8.GetBytes(package.Metadata)),
            new MemoryStream(package.Weights));

    public static KaleLanguageModel CreateCharModel(params float[] outputBias) =>
        Load(CreateCharPackage(outputBias));

    public static KaleLanguageModel CreateBpeModel(params float[] outputBias) =>
        Load(CreateBpePackage(outputBias));

    public static byte[] Bytes(string metadata) => Encoding.UTF8.GetBytes(metadata);

    public static void WritePackage(string directory, KaleTestPackage package)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "kale-lm.meta.json"), package.Metadata, new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(directory, "kale-lm.weights.bin"), package.Weights);
    }
}
