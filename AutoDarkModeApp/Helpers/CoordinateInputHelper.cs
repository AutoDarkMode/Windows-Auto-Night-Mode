using System.Globalization;

namespace AutoDarkModeApp.Helpers;

/// <summary>
/// Validates and parses the latitude and longitude text boxes, shared by every page that edits the custom coordinates
/// </summary>
public static class CoordinateInputHelper
{
    public const double MaxLatitude = 90;
    public const double MaxLongitude = 180;

    /// <summary>
    /// Whether the text may be typed into a coordinate text box
    /// </summary>
    public static bool IsAllowedInput(string text)
    {
        var decimalSeparator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        char decimalSeparatorChar = decimalSeparator[0];

        // Check for invalid characters
        bool hasInvalidChars = !text.All(c => char.IsDigit(c) || c == decimalSeparatorChar || c == '.' || c == '-');

        // Check for multiple special characters
        bool hasMultipleDots = text.Count(c => c == '.') > 1;
        bool hasMultipleSeparators = text.Count(c => c == decimalSeparatorChar) > 1;
        bool hasMultipleMinuses = text.Count(c => c == '-') > 1;

        // Check for valid minus sign position (only first character)
        bool hasInvalidMinus = text.Contains('-') && !text.StartsWith('-');

        // Check for valid decimal separator position (not first character)
        bool hasInvalidSeparatorStart = (text.StartsWith(decimalSeparatorChar) || text.StartsWith('.')) && text.Length > 1;

        // Check decimal precision
        bool exceedsPrecision = false;
        string[] dotParts = text.Split('.');
        string[] separatorParts = text.Split(decimalSeparatorChar);

        if (dotParts.Length >= 2 && dotParts[1].Length > 6)
            exceedsPrecision = true;

        if (separatorParts.Length >= 2 && separatorParts[1].Length > 6)
            exceedsPrecision = true;

        // Combine all checks
        return !(hasInvalidChars || hasMultipleDots || hasMultipleSeparators || hasMultipleMinuses || hasInvalidMinus || hasInvalidSeparatorStart || exceedsPrecision);
    }

    /// <summary>
    /// Parses a coordinate and clamps it to +-limit, text that is no number counts as 0.
    /// The normalized text is what the text box should show afterwards.
    /// </summary>
    public static double Parse(string? text, double limit, out string normalizedText)
    {
        if (!double.TryParse(text?.Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out double value))
        {
            normalizedText = "0";
            return 0;
        }

        value = Math.Clamp(value, -limit, limit);
        normalizedText = Format(value);
        return value;
    }

    public static string Format(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
