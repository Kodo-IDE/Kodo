// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace Kodo.Insight;

internal static class InsightKaleTasks
{
    public const string QuickActions = "quick-actions";
    public const string PaletteCommands = "palette-commands";
    public const string PaletteFiles = "palette-files";
    public const string PaletteSymbols = "palette-symbols";
    public const string PaletteQuery = "palette-query";
    public const string Completion = "completion";
    public const string Hints = "hints";
    public const string HintText = "hint-text";

    public static readonly string[] All =
    [
        QuickActions,
        PaletteCommands,
        PaletteFiles,
        PaletteSymbols,
        PaletteQuery,
        Completion,
        Hints,
        HintText,
    ];
}

internal sealed class KaleWeight
{
    public KaleWeight() { }

    public double Weight { get; set; }

    public double[]? Hidden { get; set; }

    public long UpdatedUtcTicks { get; set; }
}

internal sealed class KaleLayer
{
    public KaleLayer() { }

    public double[] Weights { get; set; } = [];

    public long UpdatedUtcTicks { get; set; }
}

internal sealed class KaleNetworkState
{
    public KaleNetworkState() { }

    public int Architecture { get; set; }

    public List<KaleLayer> Layers { get; set; } = [];

    public double[] OutputWeights { get; set; } = [];

    public long OutputUpdatedUtcTicks { get; set; }
}

internal sealed class KaleDomainState
{
    public KaleDomainState() { }

    public Dictionary<string, KaleWeight> Weights { get; set; } = new(StringComparer.Ordinal);

    public KaleNetworkState? Network { get; set; }

    public double[] HiddenBias { get; set; } = [];

    public double[] OutputWeights { get; set; } = [];

    public long LayerUpdatedUtcTicks { get; set; }

    public int Updates { get; set; }

    public int Decisions { get; set; }

    public int CorrectTop { get; set; }

    public int Dismissals { get; set; }

    public long LastUpdatedUtcTicks { get; set; }
}

public sealed record InsightKaleModelStats(
    int Domains,
    int Parameters,
    int Updates,
    int Decisions,
    int CorrectTop,
    int Dismissals,
    double TopOneAccuracy,
    IReadOnlyDictionary<string, int> UpdatesByTask);

internal sealed class InsightKaleModel
{
    private const int NetworkVersion = 2;
    private const int FirstHiddenSize = 16;
    private const int OutputSize = 4;
    private const int DenseLayerCount = 3;
    private const int HiddenLayerCount = 4;
    private const double LearningRate = 0.24;
    private const double HalfLifeDays = 90;
    private const double Regularization = 0.01;
    private const double MaximumWeight = 3;
    private const double MaximumDelta = 1;
    private const double DismissalScale = 0.35;
    private const int MaximumFeaturesPerCandidate = 40;
    private const int MaximumAlternatives = 6;
    private const int MaximumFeaturesPerDomain = 2048;
    private const int MaximumFeatures = 4096;
    private const int MaximumDomains = 16;
    private const int MinimumRampUpdates = 3;
    private static readonly int[] HiddenLayerSizes = [FirstHiddenSize, 12, 8, OutputSize];
    private static readonly int DenseParameterCount = ComputeDenseParameterCount();
    private static readonly Lazy<Dictionary<string, KaleDomainState>> HintTextSeed = new(CreateHintTextSeed);
    private readonly Dictionary<string, KaleDomainState> _domains = new(StringComparer.Ordinal);

    internal Dictionary<string, KaleDomainState> Export() => _domains;

    internal void Load(Dictionary<string, KaleDomainState>? source)
    {
        _domains.Clear();
        if (source is null) return;
        var totalFeatures = 0;
        foreach (var pair in source
                     .Where(pair => IsValidTask(pair.Key) && pair.Value is not null)
                     .OrderByDescending(pair => pair.Value!.LastUpdatedUtcTicks)
                     .Take(MaximumDomains))
        {
            var sourceState = pair.Value!;
            var state = new KaleDomainState
            {
                Updates = Math.Clamp(sourceState.Updates, 0, 1_000_000),
                Decisions = Math.Clamp(sourceState.Decisions, 0, 1_000_000),
                CorrectTop = Math.Clamp(sourceState.CorrectTop, 0, 1_000_000),
                Dismissals = Math.Clamp(sourceState.Dismissals, 0, 1_000_000),
                LastUpdatedUtcTicks = NormalizeTicks(sourceState.LastUpdatedUtcTicks),
                Network = NormalizeNetwork(sourceState),
                HiddenBias = [],
                OutputWeights = [],
                LayerUpdatedUtcTicks = 0,
            };
            state.CorrectTop = Math.Min(state.CorrectTop, state.Decisions);

            var weights = sourceState.Weights;
            if (weights is not null)
            {
                foreach (var weightPair in weights
                             .Where(weightPair => IsValidFeature(weightPair.Key) && weightPair.Value is { } weight &&
                                                  double.IsFinite(weight.Weight) &&
                                                  weight.UpdatedUtcTicks > 0 &&
                                                  weight.UpdatedUtcTicks <= DateTime.MaxValue.Ticks)
                             .OrderByDescending(weightPair => weightPair.Value.UpdatedUtcTicks)
                             .Take(MaximumFeaturesPerDomain))
                {
                    if (totalFeatures >= MaximumFeatures) break;
                    state.Weights[weightPair.Key] = new KaleWeight
                    {
                        Weight = Math.Clamp(weightPair.Value.Weight, -MaximumWeight, MaximumWeight),
                        Hidden = NormalizeFeatureHidden(weightPair.Value.Hidden),
                        UpdatedUtcTicks = weightPair.Value.UpdatedUtcTicks,
                    };
                    totalFeatures++;
                }
            }

            if (state.Updates > 0 || state.Decisions > 0 || state.Dismissals > 0 || state.Weights.Count > 0)
                _domains[pair.Key] = state;
        }
    }

    internal void Clear() => _domains.Clear();

    internal void ClearDomain(string task) => _domains.Remove(task);

    internal bool HasSignal(string task) =>
        _domains.TryGetValue(task, out var state) && state.Weights.Count > 0;

    internal int Updates(string task) =>
        _domains.TryGetValue(task, out var state) ? state.Updates : 0;

    internal int Decisions(string task) =>
        _domains.TryGetValue(task, out var state) ? state.Decisions : 0;

    internal IEnumerable<long> LastUpdatedTicks()
    {
        foreach (var state in _domains.Values)
            if (state.LastUpdatedUtcTicks > 0)
                yield return state.LastUpdatedUtcTicks;
    }

    internal string GenerateHintText(QuickAccessHintInputs inputs, DateTime utcNow, string tone = "calm")
    {
        EnsureHintTextSeed();
        return InsightKaleHintText.Generate(this, inputs, utcNow, tone);
    }

    internal double TextLogit(string task, IEnumerable<string> features, DateTime utcNow)
    {
        if (!_domains.TryGetValue(task, out var state) || state.Weights.Count == 0) return double.NegativeInfinity;
        var normalized = NormalizeFeatures(features);
        if (normalized.Length == 0) return double.NegativeInfinity;
        var score = Forward(state, normalized, utcNow, out _, out _);
        return double.IsFinite(score) ? score : double.NegativeInfinity;
    }

    internal double Adjustment(string task, IEnumerable<string> features, DateTime utcNow, double maximumAdjustment, int minimumPositiveDecisions = 0)
    {
        if (!double.IsFinite(maximumAdjustment) || maximumAdjustment <= 0) return 0;
        if (!_domains.TryGetValue(task, out var state) || state.Updates <= 0 || state.Weights.Count == 0) return 0;
        var raw = ScoreState(state, NormalizeFeatures(features), utcNow);
        if (!double.IsFinite(raw) || Math.Abs(raw) < 0.0001) return 0;
        var ramp = Math.Min(1, state.Updates / (double)MinimumRampUpdates);
        var adjustment = Math.Tanh(raw) * maximumAdjustment * ramp;
        if (adjustment <= 0 || minimumPositiveDecisions <= 0) return adjustment;
        if (Math.Abs(raw) < 0.1 || state.Decisions < minimumPositiveDecisions) return 0;
        var accuracy = state.Decisions > 0 ? state.CorrectTop / (double)state.Decisions : 0;
        if (accuracy < 0.5) return 0;
        return adjustment * Math.Clamp(accuracy, 0.5, 1);
    }

    internal void TrainChoice(
        string task,
        IEnumerable<string> chosenFeatures,
        IEnumerable<IEnumerable<string>>? alternativeFeatures,
        DateTime utcNow,
        double scale = 1)
    {
        if (!IsValidTask(task)) return;
        var chosen = NormalizeFeatures(chosenFeatures);
        if (chosen.Length == 0) return;

        var alternatives = new List<string[]>();
        if (alternativeFeatures is not null)
        {
            foreach (var alternative in alternativeFeatures)
            {
                if (alternatives.Count >= MaximumAlternatives) break;
                var normalized = NormalizeFeatures(alternative);
                if (normalized.Length > 0) alternatives.Add(normalized);
            }
        }

        var state = GetOrCreate(task);
        if (state is null) return;
        var ticks = utcNow.ToUniversalTime().Ticks;
        var clampedScale = double.IsFinite(scale) ? Math.Clamp(scale, 0, 2) : 1;
        if (clampedScale <= 0) return;

        var chosenScore = ScoreState(state, chosen, utcNow);
        if (alternatives.Count == 0)
        {
            state.Updates = Math.Min(1_000_000, state.Updates + 1);
            state.LastUpdatedUtcTicks = ticks;
            Backpropagate(state, chosen, LearningRate * clampedScale, utcNow);
            return;
        }

        var alternativeScores = alternatives.Select(alternative => ScoreState(state, alternative, utcNow)).ToArray();
        var bestAlternative = alternativeScores.Max();
        state.Updates = Math.Min(1_000_000, state.Updates + 1);
        state.Decisions = Math.Min(1_000_000, state.Decisions + 1);
        if (chosenScore >= bestAlternative) state.CorrectTop = Math.Min(1_000_000, state.CorrectTop + 1);
        state.LastUpdatedUtcTicks = ticks;

        for (var index = 0; index < alternatives.Count; index++)
        {
            var difference = chosenScore - alternativeScores[index];
            var probability = Sigmoid(difference);
            var gradient = (1 - probability) * LearningRate * clampedScale;
            if (gradient < 0.0005) continue;
            Backpropagate(state, chosen, gradient, utcNow);
            Backpropagate(state, alternatives[index], -gradient, utcNow);
        }
    }

    internal void TrainRejection(
        string task,
        IEnumerable<IEnumerable<string>>? rejectedFeatures,
        DateTime utcNow,
        double scale = 1)
    {
        if (!IsValidTask(task) || rejectedFeatures is null) return;
        var state = GetOrCreate(task);
        if (state is null) return;
        var clampedScale = double.IsFinite(scale) ? Math.Clamp(scale, 0, 1) : 1;
        if (clampedScale <= 0) return;

        var rejected = new List<string[]>();
        foreach (var candidate in rejectedFeatures)
        {
            if (rejected.Count >= 3) break;
            var normalized = NormalizeFeatures(candidate);
            if (normalized.Length > 0) rejected.Add(normalized);
        }
        if (rejected.Count == 0) return;

        state.Updates = Math.Min(1_000_000, state.Updates + 1);
        state.Dismissals = Math.Min(1_000_000, state.Dismissals + 1);
        state.LastUpdatedUtcTicks = utcNow.ToUniversalTime().Ticks;
        var gradient = LearningRate * DismissalScale * clampedScale;
        foreach (var features in rejected)
            Backpropagate(state, features, -gradient, utcNow);
    }

    internal InsightKaleModelStats GetStats(DateTime utcNow)
    {
        var domains = 0;
        var parameters = 0;
        var updates = 0;
        var decisions = 0;
        var correct = 0;
        var dismissals = 0;
        var taskUpdates = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in _domains)
        {
            var state = pair.Value;
            if (state.Updates <= 0 && state.Decisions <= 0 && state.Dismissals <= 0 && state.Weights.Count == 0) continue;
            domains++;
            parameters += state.Weights.Count > 0
                ? state.Weights.Count * (FirstHiddenSize + 1) + DenseParameterCount + OutputSize
                : 0;
            updates += state.Updates;
            decisions += state.Decisions;
            correct += state.CorrectTop;
            dismissals += state.Dismissals;
            taskUpdates[pair.Key] = state.Updates;
        }
        return new InsightKaleModelStats(
            domains,
            parameters,
            updates,
            decisions,
            correct,
            dismissals,
            decisions > 0 ? Math.Clamp(correct / (double)decisions, 0, 1) : 0,
            taskUpdates);
    }

    private void EnsureHintTextSeed()
    {
        if (_domains.TryGetValue(InsightKaleTasks.HintText, out var existing) && existing.Weights.Count > 0 && CoversHintTextSeeds(existing)) return;
        if (!_domains.ContainsKey(InsightKaleTasks.HintText) && _domains.Count >= MaximumDomains) return;
        var seeded = new InsightKaleModel();
        seeded.Load(HintTextSeed.Value);
        if (seeded._domains.TryGetValue(InsightKaleTasks.HintText, out var state))
            _domains[InsightKaleTasks.HintText] = state;
    }

    private static bool CoversHintTextSeeds(KaleDomainState state)
    {
        foreach (var feature in InsightKaleHintText.RequiredFeatureKeys())
            if (!state.Weights.ContainsKey(feature)) return false;
        return true;
    }

    private static Dictionary<string, KaleDomainState> CreateHintTextSeed()
    {
        var model = new InsightKaleModel();
        InsightKaleHintText.TrainSeed(model, DateTime.UtcNow);
        return model.Export();
    }

    private KaleDomainState? GetOrCreate(string task)
    {
        if (_domains.TryGetValue(task, out var existing)) return existing;
        if (_domains.Count >= MaximumDomains) return null;
        var state = new KaleDomainState
        {
            Network = CreateInitialNetwork(),
        };
        _domains[task] = state;
        return state;
    }

    private static double ScoreState(KaleDomainState state, string[] features, DateTime utcNow)
    {
        var score = Forward(state, features, utcNow, out _, out _);
        return Math.Clamp(score, -12, 12);
    }

    private static double Forward(
        KaleDomainState state,
        string[] features,
        DateTime utcNow,
        out double[][] hidden,
        out double[] outputWeights)
    {
        var network = EnsureNetwork(state);
        hidden = new double[HiddenLayerCount][];
        var first = new double[FirstHiddenSize];
        var skip = 0d;
        foreach (var feature in features)
        {
            if (!state.Weights.TryGetValue(feature, out var weight) || weight.UpdatedUtcTicks <= 0) continue;
            skip += DecayValue(weight.Weight, weight.UpdatedUtcTicks, utcNow);
            if (weight.Hidden is null) continue;
            for (var unit = 0; unit < FirstHiddenSize && unit < weight.Hidden.Length; unit++)
                first[unit] += DecayValue(weight.Hidden[unit], weight.UpdatedUtcTicks, utcNow);
        }
        for (var unit = 0; unit < FirstHiddenSize; unit++)
            first[unit] = Math.Tanh(first[unit]);
        hidden[0] = first;

        var current = first;
        for (var layerIndex = 0; layerIndex < DenseLayerCount; layerIndex++)
        {
            var inputSize = HiddenLayerSizes[layerIndex];
            var outputSize = HiddenLayerSizes[layerIndex + 1];
            var weights = ReadDenseWeights(network.Layers[layerIndex], inputSize, outputSize, utcNow);
            var next = new double[outputSize];
            for (var output = 0; output < outputSize; output++)
            {
                var sum = 0d;
                var offset = output * inputSize;
                for (var input = 0; input < inputSize; input++)
                    sum += weights[offset + input] * current[input];
                next[output] = Math.Tanh(sum);
            }
            hidden[layerIndex + 1] = next;
            current = next;
        }

        outputWeights = ReadDenseOutputWeights(network, utcNow);
        var score = skip;
        for (var output = 0; output < OutputSize; output++)
            score += outputWeights[output] * current[output];
        return score;
    }

    private static void Backpropagate(KaleDomainState state, string[] features, double gradient, DateTime utcNow)
    {
        if (!double.IsFinite(gradient) || gradient == 0) return;
        var network = EnsureNetwork(state);
        var ticks = utcNow.ToUniversalTime().Ticks;
        Forward(state, features, utcNow, out var hidden, out var outputWeights);

        var outputDelta = new double[OutputSize];
        var delta = new double[OutputSize];
        for (var output = 0; output < OutputSize; output++)
        {
            var activation = hidden[HiddenLayerCount - 1][output];
            outputDelta[output] = gradient * activation;
            delta[output] = ClipDelta(gradient * outputWeights[output] * (1 - activation * activation));
        }

        for (var output = 0; output < OutputSize; output++)
            network.OutputWeights[output] = StepWeight(outputWeights[output], outputDelta[output]);
        network.OutputUpdatedUtcTicks = ticks;

        for (var layerIndex = DenseLayerCount - 1; layerIndex >= 0; layerIndex--)
        {
            var layer = network.Layers[layerIndex];
            var inputSize = HiddenLayerSizes[layerIndex];
            var outputSize = HiddenLayerSizes[layerIndex + 1];
            var weights = ReadDenseWeights(layer, inputSize, outputSize, utcNow);
            var weightGradients = new double[outputSize * inputSize];
            var previousDelta = new double[inputSize];
            for (var output = 0; output < outputSize; output++)
            {
                var change = delta[output];
                if (change == 0) continue;
                var offset = output * inputSize;
                for (var input = 0; input < inputSize; input++)
                {
                    weightGradients[offset + input] = change * hidden[layerIndex][input];
                    previousDelta[input] += change * weights[offset + input];
                }
            }
            for (var input = 0; input < inputSize; input++)
            {
                var activation = hidden[layerIndex][input];
                previousDelta[input] = ClipDelta(previousDelta[input] * (1 - activation * activation));
            }
            for (var index = 0; index < weights.Length; index++)
                layer.Weights[index] = StepWeight(weights[index], weightGradients[index]);
            layer.UpdatedUtcTicks = ticks;
            delta = previousDelta;
        }

        foreach (var feature in features)
        {
            if (!state.Weights.TryGetValue(feature, out var weight))
            {
                if (state.Weights.Count >= MaximumFeaturesPerDomain)
                {
                    var weakest = state.Weights.MinBy(pair => WeightMagnitude(pair.Value));
                    if (!string.IsNullOrEmpty(weakest.Key)) state.Weights.Remove(weakest.Key);
                }
                weight = new KaleWeight
                {
                    Hidden = new double[FirstHiddenSize],
                    UpdatedUtcTicks = 0,
                };
                state.Weights[feature] = weight;
            }

            if (weight.Hidden is null || weight.Hidden.Length != FirstHiddenSize)
                weight.Hidden = NormalizeFeatureHidden(weight.Hidden);
            var updatedTicks = weight.UpdatedUtcTicks;
            var currentWeight = updatedTicks > 0 ? DecayValue(weight.Weight, updatedTicks, utcNow) : 0;
            weight.Weight = StepWeight(currentWeight, gradient);
            for (var unit = 0; unit < FirstHiddenSize; unit++)
            {
                var currentHidden = updatedTicks > 0 ? DecayValue(weight.Hidden[unit], updatedTicks, utcNow) : 0;
                weight.Hidden[unit] = StepWeight(currentHidden, delta[unit]);
            }
            weight.UpdatedUtcTicks = ticks;
        }
    }

    private static KaleNetworkState EnsureNetwork(KaleDomainState state)
    {
        if (state.Network is null || state.Network.Architecture != NetworkVersion)
            state.Network = CreateInitialNetwork();
        return state.Network;
    }

    private static KaleNetworkState CreateInitialNetwork()
    {
        var network = new KaleNetworkState
        {
            Architecture = NetworkVersion,
            OutputWeights = new double[OutputSize],
        };
        for (var layerIndex = 0; layerIndex < DenseLayerCount; layerIndex++)
        {
            var inputSize = HiddenLayerSizes[layerIndex];
            var outputSize = HiddenLayerSizes[layerIndex + 1];
            var weights = new double[inputSize * outputSize];
            var seed = 1301 + layerIndex * 97;
            for (var index = 0; index < weights.Length; index++)
                weights[index] = InitialWeight(seed, index);
            network.Layers.Add(new KaleLayer { Weights = weights });
        }
        for (var output = 0; output < OutputSize; output++)
            network.OutputWeights[output] = InitialWeight(7001, output) * 2.5;
        return network;
    }

    private static KaleNetworkState NormalizeNetwork(KaleDomainState source)
    {
        var legacyOutput = NormalizeLegacyOutputWeights(source.OutputWeights);
        var legacyTicks = NormalizeTicks(source.LayerUpdatedUtcTicks);
        var sourceNetwork = source.Network;
        if (sourceNetwork is null || sourceNetwork.Architecture != NetworkVersion ||
            sourceNetwork.Layers is null || sourceNetwork.Layers.Count != DenseLayerCount ||
            sourceNetwork.OutputWeights is null || sourceNetwork.OutputWeights.Length != OutputSize)
        {
            var fallback = CreateInitialNetwork();
            if (legacyOutput is not null)
            {
                fallback.OutputWeights = legacyOutput;
                fallback.OutputUpdatedUtcTicks = legacyTicks;
            }
            return fallback;
        }

        var network = new KaleNetworkState
        {
            Architecture = NetworkVersion,
            OutputWeights = new double[OutputSize],
            OutputUpdatedUtcTicks = NormalizeTicks(sourceNetwork.OutputUpdatedUtcTicks),
        };
        for (var layerIndex = 0; layerIndex < DenseLayerCount; layerIndex++)
        {
            var sourceLayer = sourceNetwork.Layers[layerIndex];
            var inputSize = HiddenLayerSizes[layerIndex];
            var outputSize = HiddenLayerSizes[layerIndex + 1];
            var expectedSize = inputSize * outputSize;
            if (sourceLayer is null || sourceLayer.Weights is null || sourceLayer.Weights.Length != expectedSize)
            {
                var fallback = CreateInitialNetwork();
                if (legacyOutput is not null)
                {
                    fallback.OutputWeights = legacyOutput;
                    fallback.OutputUpdatedUtcTicks = legacyTicks;
                }
                return fallback;
            }
            var weights = new double[expectedSize];
            for (var index = 0; index < expectedSize; index++)
                weights[index] = NormalizeWeight(sourceLayer.Weights[index]);
            network.Layers.Add(new KaleLayer
            {
                Weights = weights,
                UpdatedUtcTicks = NormalizeTicks(sourceLayer.UpdatedUtcTicks),
            });
        }
        for (var output = 0; output < OutputSize; output++)
            network.OutputWeights[output] = NormalizeWeight(sourceNetwork.OutputWeights[output]);
        return network;
    }

    private static double[] ReadDenseWeights(KaleLayer layer, int inputSize, int outputSize, DateTime utcNow)
    {
        var expectedSize = inputSize * outputSize;
        var result = new double[expectedSize];
        if (layer.Weights is null || layer.Weights.Length != expectedSize) return result;
        if (layer.UpdatedUtcTicks <= 0)
        {
            for (var index = 0; index < expectedSize; index++)
                result[index] = NormalizeWeight(layer.Weights[index]);
            return result;
        }
        for (var index = 0; index < expectedSize; index++)
            result[index] = DecayValue(layer.Weights[index], layer.UpdatedUtcTicks, utcNow);
        return result;
    }

    private static double[] ReadDenseOutputWeights(KaleNetworkState network, DateTime utcNow)
    {
        var result = new double[OutputSize];
        if (network.OutputWeights is null || network.OutputWeights.Length != OutputSize) return result;
        if (network.OutputUpdatedUtcTicks <= 0)
        {
            for (var output = 0; output < OutputSize; output++)
                result[output] = NormalizeWeight(network.OutputWeights[output]);
            return result;
        }
        for (var output = 0; output < OutputSize; output++)
            result[output] = DecayValue(network.OutputWeights[output], network.OutputUpdatedUtcTicks, utcNow);
        return result;
    }

    private static double DecayValue(double value, long updatedTicks, DateTime utcNow)
    {
        if (!double.IsFinite(value) || updatedTicks <= 0) return 0;
        var elapsedDays = Math.Max(0, (utcNow.ToUniversalTime().Ticks - updatedTicks) / (double)TimeSpan.TicksPerDay);
        var decayed = value * Math.Pow(0.5, elapsedDays / HalfLifeDays);
        return double.IsFinite(decayed) ? Math.Clamp(decayed, -MaximumWeight, MaximumWeight) : 0;
    }

    private static double StepWeight(double current, double gradient)
    {
        var next = current + gradient;
        next -= current * Regularization;
        return double.IsFinite(next) ? Math.Clamp(next, -MaximumWeight, MaximumWeight) : 0;
    }

    private static double ClipDelta(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, -MaximumDelta, MaximumDelta) : 0;

    private static double NormalizeWeight(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, -MaximumWeight, MaximumWeight) : 0;

    private static double InitialWeight(int seed, int index)
    {
        unchecked
        {
            var hash = (uint)(seed * 73856093 ^ index * 19349663);
            hash ^= hash >> 13;
            hash *= 0x5bd1e995;
            hash ^= hash >> 15;
            var sign = (hash & 1) == 0 ? 1d : -1d;
            var magnitude = 0.08 + ((hash >> 8) & 0xFF) / 255d * 0.16;
            return sign * magnitude;
        }
    }

    private static double WeightMagnitude(KaleWeight weight)
    {
        var total = Math.Abs(weight.Weight);
        if (weight.Hidden is null) return total;
        for (var unit = 0; unit < weight.Hidden.Length; unit++)
            total += Math.Abs(weight.Hidden[unit]);
        return total;
    }

    private static double[]? NormalizeLegacyOutputWeights(double[]? weights)
    {
        if (weights is null || weights.Length != OutputSize) return null;
        var result = new double[OutputSize];
        for (var output = 0; output < OutputSize; output++)
            result[output] = NormalizeWeight(weights[output]);
        return result;
    }

    private static double[] NormalizeFeatureHidden(double[]? hidden)
    {
        var result = new double[FirstHiddenSize];
        if (hidden is null) return result;
        for (var unit = 0; unit < FirstHiddenSize && unit < hidden.Length; unit++)
            result[unit] = NormalizeWeight(hidden[unit]);
        return result;
    }

    private static int ComputeDenseParameterCount()
    {
        var total = 0;
        for (var layerIndex = 0; layerIndex < DenseLayerCount; layerIndex++)
            total += HiddenLayerSizes[layerIndex] * HiddenLayerSizes[layerIndex + 1];
        return total;
    }

    private static string[] NormalizeFeatures(IEnumerable<string>? features) => (features ?? Array.Empty<string>())
        .Where(IsValidFeature)
        .Select(feature => feature.Trim().ToLowerInvariant())
        .Distinct(StringComparer.Ordinal)
        .Take(MaximumFeaturesPerCandidate)
        .ToArray();

    private static bool IsValidTask(string? task) =>
        !string.IsNullOrWhiteSpace(task) &&
        task.Length <= 32 &&
        task.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool IsValidFeature(string? feature) =>
        !string.IsNullOrWhiteSpace(feature) &&
        feature.Length <= 80 &&
        !feature.Contains('\u001f') &&
        !feature.Contains('\\') &&
        !feature.Contains('/') &&
        feature.IndexOfAny(['\r', '\n', '\t']) < 0;

    private static long NormalizeTicks(long ticks) =>
        ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? ticks : 0;

    private static double Sigmoid(double value)
    {
        var clamped = Math.Clamp(value, -12, 12);
        return 1 / (1 + Math.Exp(-clamped));
    }
}
