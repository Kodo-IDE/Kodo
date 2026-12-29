// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodo.Kale;

public static class KaleTextValidation
{
    private static readonly Regex PlaceholderPattern = new(@"<[A-Z0-9_]+>", RegexOptions.Compiled);
    private static readonly Regex DigitPattern = new(@"[0-9]", RegexOptions.Compiled);
    private static readonly Regex ControlPattern = new(@"[\u0000-\u001F\u007F]", RegexOptions.Compiled);
    private static readonly Regex MultiSpacePattern = new(@"\s+", RegexOptions.Compiled);
    private static readonly string[] UnsuitableWords =
    [
        "fuck", "fucking", "shit", "bitch", "bastard", "cunt", "dick", "piss", "slut", "whore",
    ];
    private static readonly string[] BannedMarkupTokens = ["<html", "</", "```", "http://", "https://", "www."];

    public static bool HasRunawayRepetition(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var normalized = text.Trim().ToLowerInvariant();
        var words = Regex.Matches(normalized, @"[a-z0-9<>_]+")
            .Select(match => match.Value)
            .ToArray();
        if (words.Length == 0) return true;
        for (var period = 1; period <= 4; period++)
        {
            var consecutive = 0;
            var threshold = period == 1 ? 3 : period * 2;
            for (var index = period; index < words.Length; index++)
            {
                if (string.Equals(words[index], words[index - period], StringComparison.Ordinal))
                {
                    consecutive++;
                    if (consecutive >= threshold) return true;
                }
                else
                {
                    consecutive = 0;
                }
            }
        }
        var characterRun = 1;
        for (var index = 1; index < normalized.Length; index++)
        {
            if (normalized[index] == normalized[index - 1])
            {
                characterRun++;
                if (characterRun >= 5 && normalized[index] != ' ') return true;
            }
            else
            {
                characterRun = 1;
            }
        }
        return false;
    }

    public static bool HasUnsafeCharacters(string text, out bool containsDigit)
    {
        containsDigit = DigitPattern.IsMatch(text);
        return ControlPattern.IsMatch(text);
    }

    public static bool ContainsUnsuitableContent(string text)
    {
        var lower = text.ToLowerInvariant();
        if (UnsuitableWords.Any(word => Regex.IsMatch(lower, $@"\b{Regex.Escape(word)}\b"))) return true;
        if (Regex.IsMatch(lower, @"\ba\s+(?:symbols|files|commits|changes|updates|extensions|compilers|preferences|associations|problems|days|lines)\b"))
            return true;
        if (Regex.IsMatch(lower, @"(?<![0-9])1\s+(?:(?:new|existing|unpushed|unstaged|staged|learning|active|extension|compiler|learned|training)\s+)?(?:files|commits|changes|updates|extensions|compilers|preferences|associations|symbols|problems|days|lines)\b"))
            return true;
        return BannedMarkupTokens.Any(token => lower.Contains(token, StringComparison.Ordinal));
    }

    public static bool HasOnlyAllowedPlaceholders(string text, IReadOnlySet<string> allowed, out IReadOnlyList<string> placeholders)
    {
        var found = PlaceholderPattern.Matches(text).Select(match => match.Value).ToList();
        placeholders = found;
        return found.All(allowed.Contains);
    }

    public static bool HasLeftoverPlaceholder(string text) =>
        PlaceholderPattern.IsMatch(text) || text.Contains('<') || text.Contains('>');

    public static bool HasSingleWordSentence(string text)
    {
        foreach (Match match in Regex.Matches(text, @"[^.!?]+[.!?]?"))
        {
            var sentence = match.Value.Trim();
            if (sentence.Length == 0) continue;
            if (PlaceholderPattern.IsMatch(sentence)) continue;
            if (Regex.Matches(sentence, @"[A-Za-z0-9<>_@#]+").Count <= 1) return true;
        }
        return false;
    }

    public static string CollapseWhitespace(string text) =>
        MultiSpacePattern.Replace(text, " ").Trim();

    public static bool EndsWithSentencePunctuation(string text)
    {
        var trimmed = text.TrimEnd();
        return trimmed.Length > 0 && trimmed[^1] is '.' or '!' or '?';
    }

    public static bool ContainsWord(string text, string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return false;
        return Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(word)}(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool ContainsPhrase(string text, string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return false;
        return Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(phrase)}(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool IsAsciiPrintable(string text) =>
        text.All(character => character == ' ' || character is >= '!' and <= '~');

    public static string FormatNumber(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string ReplacePlaceholder(string text, string placeholder, string value) =>
        text.Replace(placeholder, value, StringComparison.Ordinal);

    public static bool HasBalancedParenthesesAndQuotes(string text)
    {
        var parentheses = 0;
        foreach (var character in text)
        {
            if (character == '(') parentheses++;
            else if (character == ')')
            {
                parentheses--;
                if (parentheses < 0) return false;
            }
        }
        if (parentheses != 0) return false;
        if (text.Count(character => character == '"') % 2 != 0) return false;
        return true;
    }

    public static bool HasUnexpectedNumbers(string text, params int[] allowedNumbers)
    {
        foreach (Match match in Regex.Matches(text, @"[0-9]+"))
        {
            if (!int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) return true;
            if (allowedNumbers.All(number => number != value)) return true;
        }
        return false;
    }
}
