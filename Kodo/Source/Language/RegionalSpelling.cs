// Licensed under the GNU GPL-v3.0
using System;

namespace Kodo;

internal static class RegionalSpelling
{
    public static string LocaleCode { get; set; } = "GB";

    public static bool IsAmericanEnglish => LocaleCode == "US";

    public static string Color => IsAmericanEnglish ? "color" : "colour";

    public static string Cancelled => IsAmericanEnglish ? "canceled" : "cancelled";

    public static string Cancelling => IsAmericanEnglish ? "canceling" : "cancelling";

    public static string Behavior => IsAmericanEnglish ? "behavior" : "behaviour";

    public static string Personalize => LocaleCode is "US" or "PH" or "CA" ? "personalize" : "personalise";

    public static string Personalization => LocaleCode is "US" or "PH" or "CA" ? "personalization" : "personalisation";

    public static string Customize => LocaleCode is "US" or "PH" or "CA" ? "customize" : "customise";

    public static string Gray => LocaleCode is "US" or "PH" ? "gray" : "grey";

    public static string Organize => LocaleCode is "US" or "PH" or "CA" ? "organize" : "organise";

    public static string Center => IsAmericanEnglish ? "center" : "centre";

    public static string ApplyTutorial(string text) => Apply(text);

    public static string Apply(string text)
    {
        text = ReplaceSpelling(text, "color", "colour", Color);
        text = ReplaceSpelling(text, "cancelled", "canceled", Cancelled);
        text = ReplaceSpelling(text, "cancelling", "canceling", Cancelling);
        text = ReplaceSpelling(text, "behavior", "behaviour", Behavior);
        text = ReplaceSpelling(text, "personalize", "personalise", Personalize);
        text = ReplaceSpelling(text, "personalization", "personalisation", Personalization);
        text = ReplaceSpelling(text, "customize", "customise", Customize);
        text = ReplaceSpelling(text, "customization", "customisation", Customize[..^1] + "ation");
        text = ReplaceSpelling(text, "gray", "grey", Gray);
        text = ReplaceSpelling(text, "organize", "organise", Organize);
        text = ReplaceSpelling(text, "organization", "organisation", Organize[..^1] + "ation");
        text = ReplaceSpelling(text, "centered", "centred", Center.EndsWith("re", StringComparison.Ordinal) ? Center[..^1] + "ed" : Center + "ed");
        text = ReplaceSpelling(text, "center", "centre", Center);
        return text;
    }

    private static string ReplaceSpelling(string text, string american, string british, string target)
    {
        var targetLower = target.ToLowerInvariant();
        var targetTitle = char.ToUpperInvariant(targetLower[0]) + targetLower[1..];
        var targetUpper = targetLower.ToUpperInvariant();
        foreach (var source in new[] { american, british })
        {
            var lower = source.ToLowerInvariant();
            var title = char.ToUpperInvariant(lower[0]) + lower[1..];
            text = text.Replace(lower, targetLower, StringComparison.Ordinal);
            text = text.Replace(title, targetTitle, StringComparison.Ordinal);
            text = text.Replace(lower.ToUpperInvariant(), targetUpper, StringComparison.Ordinal);
        }
        return text;
    }

    public static void SetFromUserCountry(string? userCountry)
    {
        LocaleCode = Normalize(userCountry);
    }

    private static string Normalize(string? userCountry) => (userCountry ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "US" => "US",
        "PH" => "US",
        "CA" => "CA",
        "GB" => "GB",
        "IE" => "GB",
        "AU" => "AU",
        "NZ" => "AU",
        "ZA" => "GB",
        "IN" => "GB",
        "SG" => "GB",
        "NG" => "GB",
        "KE" => "GB",
        "GH" => "GB",
        "PK" => "GB",
        "BD" => "GB",
        "LK" => "GB",
        "MT" => "GB",
        "CY" => "GB",
        "IL" => "GB",
        "AE" => "GB",
        "QA" => "GB",
        "KW" => "GB",
        "SA" => "GB",
        "OM" => "GB",
        "JO" => "GB",
        "LB" => "GB",
        "EG" => "GB",
        "MA" => "GB",
        "TN" => "GB",
        "DZ" => "GB",
        "LY" => "GB",
        "SD" => "GB",
        _ => "GB",
    };
}
