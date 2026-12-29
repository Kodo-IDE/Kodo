// Licensed under the GNU GPL-v3.0
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kodo.Kale;

public sealed record KaleTokenMerge(string Left, string Right);

public sealed class KaleTokenizer
{
    private static readonly Regex PieceRegex = new(@"\n|[ -~]+", RegexOptions.Compiled);
    private readonly Dictionary<string, int> _tokenToId;
    private readonly Dictionary<(string Left, string Right), int> _mergeRanks;

    internal KaleTokenizer(
        string type,
        IReadOnlyList<string> tokens,
        int unkId,
        int newlineId,
        IReadOnlyList<KaleTokenMerge> merges)
    {
        Type = type;
        Tokens = tokens;
        UnkId = unkId;
        NewlineId = newlineId;
        Merges = merges;
        _tokenToId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < tokens.Count; index++)
            _tokenToId[tokens[index]] = index;
        _mergeRanks = new Dictionary<(string, string), int>();
        for (var index = 0; index < merges.Count; index++)
            _mergeRanks[(merges[index].Left, merges[index].Right)] = index;
    }

    public string Type { get; }

    public IReadOnlyList<string> Tokens { get; }

    public int VocabSize => Tokens.Count;

    public int UnkId { get; }

    public int NewlineId { get; }

    public IReadOnlyList<KaleTokenMerge> Merges { get; }

    public int[] Encode(string text, int maximumTokens = 256)
    {
        if (string.IsNullOrEmpty(text) || maximumTokens <= 0) return [];
        var ids = Type == "bpe" ? EncodeBpe(text) : EncodeChars(text);
        if (ids.Count <= maximumTokens) return ids.ToArray();
        return ids.Take(maximumTokens).ToArray();
    }

    public string Decode(IEnumerable<int> ids)
    {
        var builder = new StringBuilder();
        foreach (var id in ids)
        {
            if (id < 0 || id >= Tokens.Count) continue;
            var token = Tokens[id];
            if (string.Equals(token, "<unk>", StringComparison.Ordinal)) continue;
            builder.Append(token);
        }
        return builder.ToString();
    }

    private List<int> EncodeChars(string text)
    {
        var ids = new List<int>(text.Length);
        foreach (var character in text)
        {
            var key = character.ToString();
            ids.Add(_tokenToId.TryGetValue(key, out var id) ? id : UnkId);
        }
        return ids;
    }

    private List<int> EncodeBpe(string text)
    {
        var ids = new List<int>(text.Length);
        foreach (Match match in PieceRegex.Matches(text))
        {
            var piece = match.Value;
            var parts = new List<string>(piece.Length);
            foreach (var character in piece)
            {
                var key = character.ToString();
                parts.Add(_tokenToId.ContainsKey(key) ? key : Tokens[UnkId]);
            }
            while (parts.Count > 1)
            {
                var bestRank = int.MaxValue;
                var bestIndex = -1;
                for (var index = 0; index < parts.Count - 1; index++)
                {
                    if (!_mergeRanks.TryGetValue((parts[index], parts[index + 1]), out var rank)) continue;
                    if (rank >= bestRank) continue;
                    bestRank = rank;
                    bestIndex = index;
                }
                if (bestIndex < 0) break;
                var merged = parts[bestIndex] + parts[bestIndex + 1];
                if (!_tokenToId.ContainsKey(merged)) break;
                parts[bestIndex] = merged;
                parts.RemoveAt(bestIndex + 1);
            }
            foreach (var token in parts)
                ids.Add(_tokenToId.TryGetValue(token, out var id) ? id : UnkId);
        }
        return ids;
    }
}

public sealed class KaleLanguageModel
{
    private const string ExpectedFormat = "kodo-kale-lm";
    private const int SupportedFormatVersion = 1;
    private const int SupportedModelMajorVersion = 1;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("KALELM01");
    private readonly float[] _embedding;
    private readonly float[] _wx;
    private readonly float[] _wh;
    private readonly float[] _wc;
    private readonly float[] _bh;
    private readonly float[] _wo;
    private readonly float[] _bo;

    private KaleLanguageModel(
        string modelVersion,
        string architecture,
        KaleTokenizer tokenizer,
        int embeddingSize,
        int hiddenSize,
        int parameterCount,
        double? validationLoss,
        float[] embedding,
        float[] wx,
        float[] wh,
        float[] wc,
        float[] bh,
        float[] wo,
        float[] bo)
    {
        ModelVersion = modelVersion;
        Architecture = architecture;
        Tokenizer = tokenizer;
        EmbeddingSize = embeddingSize;
        HiddenSize = hiddenSize;
        ParameterCount = parameterCount;
        ValidationLoss = validationLoss;
        _embedding = embedding;
        _wx = wx;
        _wh = wh;
        _wc = wc;
        _bh = bh;
        _wo = wo;
        _bo = bo;
    }

    public string ModelVersion { get; }

    public string Architecture { get; }

    public KaleTokenizer Tokenizer { get; }

    public int EmbeddingSize { get; }

    public int HiddenSize { get; }

    public int VocabSize => Tokenizer.VocabSize;

    public int ParameterCount { get; }

    public double? ValidationLoss { get; }

    public static KaleLanguageModel Load(Stream metadataStream, Stream weightsStream)
    {
        ArgumentNullException.ThrowIfNull(metadataStream);
        ArgumentNullException.ThrowIfNull(weightsStream);
        using var metadataDocument = JsonDocument.Parse(metadataStream);
        var root = metadataDocument.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Model metadata is not a JSON object.");
        if (!TryGetString(root, "format", out var format) || !string.Equals(format, ExpectedFormat, StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported model metadata format.");
        if (!TryGetInt(root, "formatVersion", out var formatVersion) || formatVersion != SupportedFormatVersion)
            throw new InvalidDataException("Unsupported model format version.");
        if (!TryGetString(root, "modelVersion", out var modelVersion) || !IsSupportedModelVersion(modelVersion))
            throw new InvalidDataException("Unsupported model version.");
        if (!TryGetString(root, "architecture", out var architecture) ||
            architecture is not ("gru-char" or "gru-bpe"))
            throw new InvalidDataException("Unsupported model architecture.");
        if (!root.TryGetProperty("dimensions", out var dimensions) || dimensions.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Model dimensions are missing.");
        if (!TryGetInt(dimensions, "embedding", out var embeddingSize) ||
            !TryGetInt(dimensions, "hidden", out var hiddenSize) ||
            !TryGetInt(dimensions, "vocabulary", out var vocabularySize))
            throw new InvalidDataException("Model dimensions are incomplete.");
        if (embeddingSize is <= 0 or > 256 || hiddenSize is <= 0 or > 512 || vocabularySize is <= 0 or > 4096)
            throw new InvalidDataException("Model dimensions are out of range.");
        var tokenizer = LoadTokenizer(root, vocabularySize, architecture);
        double? validationLoss = null;
        if (root.TryGetProperty("validation", out var validation) && validation.ValueKind == JsonValueKind.Object &&
            validation.TryGetProperty("validationLoss", out var lossElement) &&
            lossElement.ValueKind == JsonValueKind.Number && lossElement.TryGetDouble(out var loss) &&
            double.IsFinite(loss))
            validationLoss = loss;

        using var weightsBytes = new MemoryStream();
        weightsStream.CopyTo(weightsBytes);
        var weightBuffer = weightsBytes.ToArray();
        if (TryGetString(root, "weightsSha256", out var expectedHash) && expectedHash.Length > 0)
        {
            var actualHash = Convert.ToHexString(SHA256.HashData(weightBuffer)).ToLowerInvariant();
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Model weight checksum does not match metadata.");
        }
        if (weightBuffer.Length < Magic.Length + 8 || !weightBuffer.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Model weights have an invalid header.");
        var offset = Magic.Length;
        var binaryVersion = BinaryPrimitives.ReadUInt32LittleEndian(weightBuffer.AsSpan(offset, 4));
        offset += 4;
        if (binaryVersion != SupportedFormatVersion)
            throw new InvalidDataException("Unsupported model weight version.");
        var parameterCountValue = BinaryPrimitives.ReadUInt32LittleEndian(weightBuffer.AsSpan(offset, 4));
        offset += 4;
        var expectedCount = CheckedParameterCount(vocabularySize, embeddingSize, hiddenSize);
        if (parameterCountValue != (uint)expectedCount)
            throw new InvalidDataException("Model parameter count does not match dimensions.");
        var parameterCount = expectedCount;
        var expectedLength = (long)offset + (long)parameterCount * 4L;
        if (weightBuffer.Length != expectedLength)
            throw new InvalidDataException("Model weight data has an unexpected length.");

        var all = new float[parameterCount];
        for (var index = 0; index < parameterCount; index++)
        {
            var value = BinaryPrimitives.ReadSingleLittleEndian(weightBuffer.AsSpan(offset + index * 4, 4));
            if (!float.IsFinite(value))
                throw new InvalidDataException("Model weights contain a non-finite value.");
            all[index] = value;
        }

        var cursor = 0;
        float[] Take(int count)
        {
            var result = all.AsSpan(cursor, count).ToArray();
            cursor += count;
            return result;
        }

        var embedding = Take(vocabularySize * embeddingSize);
        var wx = Take(embeddingSize * hiddenSize * 3);
        var wh = Take(hiddenSize * hiddenSize * 3);
        var wc = Take(hiddenSize * hiddenSize * 3);
        var bh = Take(hiddenSize * 3);
        var wo = Take(hiddenSize * vocabularySize);
        var bo = Take(vocabularySize);
        return new KaleLanguageModel(
            modelVersion,
            architecture,
            tokenizer,
            embeddingSize,
            hiddenSize,
            parameterCount,
            validationLoss,
            embedding,
            wx,
            wh,
            wc,
            bh,
            wo,
            bo);
    }

    public static KaleLanguageModel LoadFiles(string metadataPath, string weightsPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(weightsPath);
        using var metadata = File.OpenRead(metadataPath);
        using var weights = File.OpenRead(weightsPath);
        return Load(metadata, weights);
    }

    internal KaleInferenceSession CreateSession() => new(this);

    internal float[] Embedding => _embedding;
    internal float[] InputWeights => _wx;
    internal float[] HiddenWeights => _wh;
    internal float[] ContextWeights => _wc;
    internal float[] HiddenBias => _bh;
    internal float[] OutputWeights => _wo;
    internal float[] OutputBias => _bo;

    private static KaleTokenizer LoadTokenizer(JsonElement root, int vocabularySize, string architecture)
    {
        if (!root.TryGetProperty("tokenizer", out var tokenizer) || tokenizer.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Tokenizer metadata is missing.");
        if (!TryGetString(tokenizer, "type", out var type) || type is not ("char" or "bpe"))
            throw new InvalidDataException("Unsupported tokenizer type.");
        var expectedType = architecture == "gru-bpe" ? "bpe" : "char";
        if (!string.Equals(type, expectedType, StringComparison.Ordinal))
            throw new InvalidDataException("Tokenizer type does not match architecture.");
        if (!TryGetInt(tokenizer, "vocabSize", out var tokenizerVocab) || tokenizerVocab != vocabularySize)
            throw new InvalidDataException("Tokenizer vocabulary size does not match dimensions.");
        if (!tokenizer.TryGetProperty("tokens", out var tokenArray) || tokenArray.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Tokenizer tokens are missing.");
        var tokens = new List<string>(vocabularySize);
        foreach (var element in tokenArray.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Tokenizer token is not a string.");
            var token = element.GetString();
            if (string.IsNullOrEmpty(token) || token.Length > 64)
                throw new InvalidDataException("Tokenizer token is invalid.");
            tokens.Add(token);
        }
        if (tokens.Count != vocabularySize || tokens.Distinct(StringComparer.Ordinal).Count() != tokens.Count)
            throw new InvalidDataException("Tokenizer tokens are invalid or duplicated.");
        if (!TryGetInt(tokenizer, "unkId", out var unkId) || unkId < 0 || unkId >= tokens.Count ||
            !string.Equals(tokens[unkId], "<unk>", StringComparison.Ordinal))
            throw new InvalidDataException("Tokenizer unknown token is invalid.");
        if (!TryGetInt(tokenizer, "newlineId", out var newlineId) || newlineId < 0 || newlineId >= tokens.Count)
            throw new InvalidDataException("Tokenizer newline token is invalid.");
        if (type == "char")
        {
            if (tokens.Any(token => token.Length != 1 && !string.Equals(token, "<unk>", StringComparison.Ordinal)))
                throw new InvalidDataException("Character tokenizer contains a multi-character token.");
            return new KaleTokenizer(type, tokens, unkId, newlineId, []);
        }
        var merges = new List<KaleTokenMerge>();
        if (tokenizer.TryGetProperty("merges", out var mergeArray) && mergeArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var merge in mergeArray.EnumerateArray())
            {
                if (merge.ValueKind != JsonValueKind.Array || merge.GetArrayLength() != 2)
                    throw new InvalidDataException("Tokenizer merge entry is invalid.");
                var left = merge[0].GetString();
                var right = merge[1].GetString();
                if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
                    throw new InvalidDataException("Tokenizer merge entry is empty.");
                merges.Add(new KaleTokenMerge(left, right));
            }
        }
        return new KaleTokenizer(type, tokens, unkId, newlineId, merges);
    }

    private static int CheckedParameterCount(int vocabulary, int embedding, int hidden)
    {
        long count = (long)vocabulary * embedding
                     + (long)embedding * hidden * 3
                     + (long)hidden * hidden * 3
                     + (long)hidden * hidden * 3
                     + hidden * 3
                     + (long)hidden * vocabulary
                     + vocabulary;
        if (count <= 0 || count > int.MaxValue)
            throw new InvalidDataException("Model parameter count is out of range.");
        return (int)count;
    }

    private static bool IsSupportedModelVersion(string version)
    {
        const string prefix = "kale-lm-";
        if (!version.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var remaining = version[prefix.Length..];
        var dot = remaining.IndexOf('.');
        if (dot <= 0) return false;
        return int.TryParse(remaining[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out var major) &&
               major == SupportedModelMajorVersion;
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryGetInt(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetInt32(out value);
    }
}

internal sealed class KaleInferenceSession
{
    private readonly KaleLanguageModel _model;
    private readonly float[] _hidden;
    private readonly float[] _hiddenNext;
    private readonly float[] _context;
    private readonly float[] _promptSum;
    private readonly float[] _gx;
    private readonly float[] _gh;
    private readonly float[] _logits;
    private bool _hasContext;
    private int _promptCount;

    internal KaleInferenceSession(KaleLanguageModel model)
    {
        _model = model;
        _hidden = new float[model.HiddenSize];
        _hiddenNext = new float[model.HiddenSize];
        _context = new float[model.HiddenSize];
        _promptSum = new float[model.HiddenSize];
        _gx = new float[model.HiddenSize * 3];
        _gh = new float[model.HiddenSize * 3];
        _logits = new float[model.VocabSize];
    }

    internal ReadOnlySpan<float> Logits => _logits;

    internal void Reset()
    {
        Array.Clear(_hidden, 0, _hidden.Length);
        Array.Clear(_context, 0, _context.Length);
        Array.Clear(_promptSum, 0, _promptSum.Length);
        Array.Clear(_logits, 0, _logits.Length);
        _hasContext = false;
        _promptCount = 0;
    }

    internal void AdvancePrompt(int tokenId)
    {
        _hasContext = false;
        Advance(tokenId);
        for (var index = 0; index < _hidden.Length; index++)
            _promptSum[index] += _hidden[index];
        _promptCount++;
    }

    internal void CaptureContext()
    {
        if (_promptCount <= 0) return;
        var inverse = 1f / _promptCount;
        for (var index = 0; index < _context.Length; index++)
            _context[index] = _promptSum[index] * inverse;
        _hasContext = true;
    }

    internal void AdvanceResponse(int tokenId)
    {
        _hasContext = true;
        Advance(tokenId);
    }

    private void Advance(int tokenId)
    {
        var hiddenSize = _model.HiddenSize;
        var gates = hiddenSize * 3;
        Array.Clear(_gx, 0, gates);
        Array.Clear(_gh, 0, gates);
        var embeddingOffset = tokenId * _model.EmbeddingSize;
        for (var input = 0; input < _model.EmbeddingSize; input++)
        {
            var value = _model.Embedding[embeddingOffset + input];
            if (value == 0) continue;
            var row = input * gates;
            for (var gate = 0; gate < gates; gate++)
                _gx[gate] += value * _model.InputWeights[row + gate];
        }
        if (_hasContext)
        {
            for (var contextIndex = 0; contextIndex < hiddenSize; contextIndex++)
            {
                var value = _context[contextIndex];
                if (value == 0) continue;
                var row = contextIndex * gates;
                for (var gate = 0; gate < gates; gate++)
                    _gx[gate] += value * _model.ContextWeights[row + gate];
            }
        }
        for (var hidden = 0; hidden < hiddenSize; hidden++)
        {
            var value = _hidden[hidden];
            if (value == 0) continue;
            var row = hidden * gates;
            for (var gate = 0; gate < gates; gate++)
                _gh[gate] += value * _model.HiddenWeights[row + gate];
        }
        for (var unit = 0; unit < hiddenSize; unit++)
        {
            var z = Sigmoid(_gx[unit] + _gh[unit] + _model.HiddenBias[unit]);
            var r = Sigmoid(_gx[hiddenSize + unit] + _gh[hiddenSize + unit] + _model.HiddenBias[hiddenSize + unit]);
            var n = MathF.Tanh(_gx[2 * hiddenSize + unit] +
                               r * (_gh[2 * hiddenSize + unit] + _model.HiddenBias[2 * hiddenSize + unit]));
            _hiddenNext[unit] = (1f - z) * n + z * _hidden[unit];
        }
        Array.Copy(_hiddenNext, _hidden, hiddenSize);
        var vocabulary = _model.VocabSize;
        for (var token = 0; token < vocabulary; token++)
            _logits[token] = _model.OutputBias[token];
        for (var hidden = 0; hidden < hiddenSize; hidden++)
        {
            var value = _hidden[hidden];
            if (value == 0) continue;
            var row = hidden * vocabulary;
            for (var token = 0; token < vocabulary; token++)
                _logits[token] += value * _model.OutputWeights[row + token];
        }
    }

    private static float Sigmoid(float value)
    {
        if (value < -30f) return 0f;
        if (value > 30f) return 1f;
        return 1f / (1f + MathF.Exp(-value));
    }
}
