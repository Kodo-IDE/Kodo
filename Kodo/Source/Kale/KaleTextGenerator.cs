// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace Kodo.Kale;

public sealed record KaleGenerationOptions
{
    public int MaxTokens { get; init; } = 96;

    public int MaxCharacters { get; init; } = 220;

    public float Temperature { get; init; } = 0.55f;

    public int TopK { get; init; } = 40;

    public float TopP { get; init; } = 0.95f;

    public float RepetitionPenalty { get; init; } = 1.15f;

    public int RepetitionWindow { get; init; } = 48;

    public int Seed { get; init; } = 2606;

    public bool Deterministic { get; init; }

    public static KaleGenerationOptions Default { get; } = new();

    public static KaleGenerationOptions DeterministicTest { get; } = new()
    {
        Deterministic = true,
        Temperature = 0f,
        MaxTokens = 96,
        MaxCharacters = 220,
    };

    internal KaleGenerationOptions Clamped() => this with
    {
        MaxTokens = Math.Clamp(MaxTokens, 1, 512),
        MaxCharacters = Math.Clamp(MaxCharacters, 16, 1024),
        Temperature = float.IsFinite(Temperature) ? Math.Clamp(Temperature, 0f, 2f) : 0f,
        TopK = Math.Clamp(TopK, 0, 4096),
        TopP = float.IsFinite(TopP) ? Math.Clamp(TopP, 0.05f, 1f) : 1f,
        RepetitionPenalty = float.IsFinite(RepetitionPenalty) ? Math.Clamp(RepetitionPenalty, 1f, 2f) : 1f,
        RepetitionWindow = Math.Clamp(RepetitionWindow, 0, 512),
    };
}

public sealed record KaleGenerationResult(string Text, int TokensGenerated, bool StoppedOnEndToken);

public static class KaleTextGenerator
{
    private const int MaximumPromptCharacters = 256;

    public static KaleGenerationResult Generate(
        KaleLanguageModel model,
        string prompt,
        KaleGenerationOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(prompt) || prompt.Length > MaximumPromptCharacters)
            return new KaleGenerationResult(string.Empty, 0, false);
        var settings = (options ?? KaleGenerationOptions.Default).Clamped();
        var promptTokens = model.Tokenizer.Encode(prompt, 192);
        if (promptTokens.Length == 0)
            return new KaleGenerationResult(string.Empty, 0, false);
        var session = model.CreateSession();
        session.Reset();
        foreach (var token in promptTokens)
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.AdvancePrompt(token);
        }
        session.CaptureContext();

        var generated = new List<int>(settings.MaxTokens);
        var recent = new Queue<int>(Math.Max(1, settings.RepetitionWindow));
        var random = new Random(settings.Seed);
        var output = new StringBuilder();
        var stoppedOnEnd = false;
        var newlineId = model.Tokenizer.NewlineId;
        for (var step = 0; step < settings.MaxTokens; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var logits = session.Logits;
            var candidate = ChooseToken(logits, settings, recent, random, cancellationToken);
            if (candidate == newlineId)
            {
                stoppedOnEnd = true;
                break;
            }
            var piece = model.Tokenizer.Decode([candidate]);
            if (piece.Length == 0) continue;
            if (output.Length + piece.Length > settings.MaxCharacters)
                break;
            output.Append(piece);
            generated.Add(candidate);
            if (settings.RepetitionWindow > 0)
            {
                recent.Enqueue(candidate);
                while (recent.Count > settings.RepetitionWindow)
                    recent.Dequeue();
            }
            cancellationToken.ThrowIfCancellationRequested();
            session.AdvanceResponse(candidate);
        }
        return new KaleGenerationResult(output.ToString(), generated.Count, stoppedOnEnd);
    }

    public static string? GenerateAccepted(
        KaleLanguageModel? model,
        string prompt,
        KaleGenerationOptions? options,
        int maximumAttempts,
        Func<string, string?> accept,
        CancellationToken cancellationToken = default)
    {
        if (model is null) return null;
        var settings = (options ?? KaleGenerationOptions.Default).Clamped();
        var attempts = settings.Deterministic || settings.Temperature <= 0f
            ? 1
            : Math.Clamp(maximumAttempts, 1, 8);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (cancellationToken.IsCancellationRequested) return null;
            var attemptOptions = attempt == 0
                ? settings
                : settings with { Seed = unchecked(settings.Seed + attempt * 7919) };
            var result = TryGenerate(model, prompt, attemptOptions, cancellationToken);
            if (result is null || string.IsNullOrWhiteSpace(result.Text)) continue;
            if (cancellationToken.IsCancellationRequested) return null;
            var accepted = accept(result.Text);
            if (!string.IsNullOrWhiteSpace(accepted)) return accepted;
        }
        return null;
    }

    public static KaleGenerationResult? TryGenerate(
        KaleLanguageModel? model,
        string prompt,
        KaleGenerationOptions? options,
        CancellationToken cancellationToken)
    {
        if (model is null) return null;
        try
        {
            return Generate(model, prompt, options, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static int ChooseToken(
        ReadOnlySpan<float> logits,
        KaleGenerationOptions settings,
        Queue<int> recent,
        Random random,
        CancellationToken cancellationToken)
    {
        var vocabulary = logits.Length;
        var values = new float[vocabulary];
        for (var index = 0; index < vocabulary; index++)
            values[index] = float.IsFinite(logits[index]) ? logits[index] : -1e9f;
        if (settings.RepetitionPenalty > 1f && recent.Count > 0)
        {
            foreach (var token in recent)
            {
                if (token < 0 || token >= vocabulary) continue;
                values[token] = values[token] > 0f
                    ? values[token] / settings.RepetitionPenalty
                    : values[token] * settings.RepetitionPenalty;
            }
        }
        if (settings.Deterministic || settings.Temperature <= 0f)
        {
            var best = 0;
            var bestValue = values[0];
            for (var index = 1; index < vocabulary; index++)
            {
                if (values[index] <= bestValue) continue;
                best = index;
                bestValue = values[index];
            }
            return best;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var order = new int[vocabulary];
        for (var index = 0; index < vocabulary; index++) order[index] = index;
        Array.Sort(order, (left, right) =>
        {
            var comparison = values[right].CompareTo(values[left]);
            return comparison != 0 ? comparison : left.CompareTo(right);
        });
        var limit = settings.TopK > 0 ? Math.Min(settings.TopK, vocabulary) : vocabulary;
        var scaled = new float[limit];
        var maximum = values[order[0]];
        for (var index = 0; index < limit; index++)
            scaled[index] = (values[order[index]] - maximum) / settings.Temperature;
        var total = 0d;
        var probabilities = new double[limit];
        for (var index = 0; index < limit; index++)
        {
            var probability = Math.Exp(Math.Clamp(scaled[index], -60d, 0d));
            probabilities[index] = probability;
            total += probability;
        }
        if (total <= 0d || !double.IsFinite(total)) return order[0];
        var cumulative = 0d;
        var cutoff = limit;
        for (var index = 0; index < limit; index++)
        {
            cumulative += probabilities[index] / total;
            if (cumulative >= settings.TopP)
            {
                cutoff = index + 1;
                break;
            }
        }
        var mass = 0d;
        for (var index = 0; index < cutoff; index++) mass += probabilities[index];
        if (mass <= 0d || !double.IsFinite(mass)) return order[0];
        var draw = random.NextDouble() * mass;
        cumulative = 0d;
        for (var index = 0; index < cutoff; index++)
        {
            cumulative += probabilities[index];
            if (draw <= cumulative) return order[index];
        }
        return order[cutoff - 1];
    }
}
