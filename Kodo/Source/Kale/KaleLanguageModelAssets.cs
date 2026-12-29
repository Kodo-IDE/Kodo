// Licensed under the GNU GPL-v3.0
using Avalonia.Platform;
using System;
using System.IO;

namespace Kodo.Kale;

public static class KaleLanguageModelAssets
{
    private const string MetadataResource = "avares://Kodo/Assets/Kale/kale-lm.meta.json";
    private const string WeightsResource = "avares://Kodo/Assets/Kale/kale-lm.weights.bin";
    private static readonly object Gate = new();
    private static bool Loaded;
    private static KaleLanguageModel? Model;

    public static KaleLanguageModel? TryGetModel()
    {
        if (Loaded) return Model;
        lock (Gate)
        {
            if (Loaded) return Model;
            Model = LoadEmbedded();
            Loaded = true;
            return Model;
        }
    }

    public static void ResetForTests()
    {
        lock (Gate)
        {
            Loaded = false;
            Model = null;
        }
    }

    public static KaleLanguageModel? TryLoadFromDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        try
        {
            var metadataPath = Path.Combine(directory, "kale-lm.meta.json");
            var weightsPath = Path.Combine(directory, "kale-lm.weights.bin");
            if (!File.Exists(metadataPath) || !File.Exists(weightsPath)) return null;
            return KaleLanguageModel.LoadFiles(metadataPath, weightsPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static KaleLanguageModel? LoadEmbedded()
    {
        try
        {
            using var metadata = AssetLoader.Open(new Uri(MetadataResource));
            using var weights = AssetLoader.Open(new Uri(WeightsResource));
            return KaleLanguageModel.Load(metadata, weights);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return TryLoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "Assets", "Kale"));
        }
    }
}
