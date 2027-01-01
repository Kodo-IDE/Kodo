// Licensed under the GNU GPL-v3.0
using System;
using System.IO;

namespace Kodo;

internal static class SettingsFileRecovery
{
    public static string? TryPreserve(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;

        try
        {
            var directory = Path.GetDirectoryName(sourcePath);
            if (string.IsNullOrWhiteSpace(directory))
                return null;

            var baseName = Path.GetFileNameWithoutExtension(sourcePath);
            var extension = Path.GetExtension(sourcePath);
            var copyPath = Path.Combine(
                directory,
                $"{baseName}.corrupt-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}{extension}");
            File.Copy(sourcePath, copyPath, overwrite: false);
            return copyPath;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"The unreadable settings file at '{sourcePath}' could not be preserved.", ex);
            return null;
        }
    }
}
