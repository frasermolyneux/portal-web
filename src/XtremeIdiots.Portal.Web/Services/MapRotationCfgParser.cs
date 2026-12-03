using System.Text.RegularExpressions;

namespace XtremeIdiots.Portal.Web.Services;

public record ParsedRotation(
    string Title,
    string GameMode,
    List<string> MapNames,
    string ConfigVariableName,
    bool IsActive,
    string? Author,
    string? DateText,
    string? RawComment)
{
    public List<ParsedRotationEntry> Entries { get; init; } = [];
}

public record ParsedRotationEntry(string MapName, string? GameMode);

public static partial class MapRotationCfgParser
{
    public static bool HasWritableVariable(string content, string variableName)
    {
        return Regex.IsMatch(content, $@"^(\s*set\s+{Regex.Escape(variableName)}\s+)""([^""]*)""",
            RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan.FromSeconds(1));
    }

    // Matches: set sv_maprotation "..." or //set sv_maprotation "..."
    // Captures: optional comment prefix, variable name, quoted value
    [GeneratedRegex(@"^(\s*//\s*)?set\s+(\S+)\s+""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex SetLineRegex();

    private readonly static string[] standardRotationVariables =
    [
        "sv_maprotation",
        "scr_small_rotation",
        "scr_med_rotation",
        "scr_large_rotation"
    ];

    [GeneratedRegex(@"(Rotation\s*#?\d+\w?)", RegexOptions.IgnoreCase)]
    private static partial Regex RotationNameRegex();

    [GeneratedRegex(@"(?:by|BY)\s+(\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorRegex();

    [GeneratedRegex(@"(\d{1,2}/\d{1,2}/\d{2,4}|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}\s+\d{1,2}\s+\d{2,4})")]
    private static partial Regex DateRegex();

    public static List<ParsedRotation> Parse(string cfgContent, string? additionalVariable = null, bool activeOnly = false)
    {
        var lines = cfgContent.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var declaredVariables = lines.Select(line => SetLineRegex().Match(line))
            .Where(match => match.Success)
            .Select(match => match.Groups[2].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rotations = new List<ParsedRotation>();
        var continuationParts = new Dictionary<string, List<(int Index, string Value, bool IsActive)>>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var match = SetLineRegex().Match(line);
            if (!match.Success)
                continue;

            var isCommented = !string.IsNullOrEmpty(match.Groups[1].Value);
            if (activeOnly && isCommented)
                continue;
            var varName = match.Groups[2].Value;
            var value = match.Groups[3].Value;

            if (!IsRotationVariable(varName) && !string.Equals(varName, additionalVariable, StringComparison.OrdinalIgnoreCase)
                && !(additionalVariable is not null && varName.StartsWith(additionalVariable + "_", StringComparison.OrdinalIgnoreCase)))
                continue;

            // Check if this is a continuation variable (e.g., sv_maprotation_1, _2)
            var (baseVar, suffixIndex) = ParseVariableSuffix(varName);
            if ((IsContinuationVariable(baseVar, suffixIndex) || suffixIndex > 0 && string.Equals(baseVar, additionalVariable, StringComparison.OrdinalIgnoreCase))
                && declaredVariables.Contains(baseVar))
            {
                if (!continuationParts.ContainsKey(baseVar))
                    continuationParts[baseVar] = [];
                continuationParts[baseVar].Add((suffixIndex, value, !isCommented));
                continue;
            }

            // Extract metadata from preceding comments
            var (title, author, dateText, rawComment) = ExtractMetadata(lines, i);

            // Parse the rotation value
            var (gameMode, entries) = ParseRotationValue(varName, value);

            if (string.IsNullOrEmpty(title))
            {
                title = $"{varName} rotation";
            }

            rotations.Add(new ParsedRotation(
                title, gameMode, entries.Select(entry => entry.MapName).ToList(), varName,
                IsActive: !isCommented, author, dateText, rawComment)
            { Entries = entries });
        }

        // Merge continuation parts into their parent rotations
        for (var i = 0; i < rotations.Count; i++)
        {
            var rotation = rotations[i];
            if (continuationParts.TryGetValue(rotation.ConfigVariableName, out var parts))
            {
                if (activeOnly && parts.GroupBy(part => part.Index).Any(group => group.Count() > 1))
                {
                    rotations.RemoveAt(i--);
                    continue;
                }

                var currentGameMode = rotation.GameMode;
                foreach (var part in parts.OrderBy(p => p.Index))
                {
                    var (gameMode, additionalEntries) = ParseRotationValue(rotation.ConfigVariableName, part.Value, currentGameMode);
                    if (string.IsNullOrEmpty(rotation.GameMode) && !string.IsNullOrEmpty(gameMode))
                        rotation = rotation with { GameMode = gameMode };

                    currentGameMode = gameMode;
                    rotation.Entries.AddRange(additionalEntries);
                    rotation.MapNames.AddRange(additionalEntries.Select(entry => entry.MapName));
                }

                rotations[i] = rotation;
            }
        }

        return [.. rotations.Where(rotation => rotation.MapNames.Count > 0)];
    }

    private static bool IsRotationVariable(string varName)
    {
        return IsStandardRotationVariable(varName) ||
            (varName.StartsWith("scr_aacp_maps_", StringComparison.OrdinalIgnoreCase) &&
                varName.Length > "scr_aacp_maps_".Length);
    }

    private static bool IsStandardRotationVariable(string varName)
    {
        return standardRotationVariables.Any(variable =>
            varName.Equals(variable, StringComparison.OrdinalIgnoreCase) ||
            varName.StartsWith($"{variable}_", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsContinuationVariable(string baseVar, int suffixIndex)
    {
        // sv_maprotation_1, sv_maprotation_2 are continuations of sv_maprotation
        // But scr_aacp_maps_1 is NOT a continuation — it's the base variable
        return suffixIndex > 0 && standardRotationVariables.Contains(baseVar, StringComparer.OrdinalIgnoreCase);
    }

    private static (string BaseVar, int SuffixIndex) ParseVariableSuffix(string varName)
    {
        var lastUnderscore = varName.LastIndexOf('_');
        if (lastUnderscore > 0 && lastUnderscore < varName.Length - 1)
        {
            var suffix = varName[(lastUnderscore + 1)..];
            if (int.TryParse(suffix, out var index))
            {
                return (varName[..lastUnderscore], index);
            }
        }

        return (varName, 0);
    }

    private static (string GameMode, List<ParsedRotationEntry> Entries) ParseRotationValue(
        string varName, string value, string initialGameMode = "")
    {
        if (string.IsNullOrWhiteSpace(value))
            return (initialGameMode, []);

        // AACP format: semicolon-separated map names
        if (varName.StartsWith("scr_aacp_maps_", StringComparison.OrdinalIgnoreCase))
        {
            var maps = value.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(m => m.Trim())
                .Where(m => !string.IsNullOrEmpty(m))
                .ToList();
            return ("", maps.Select(map => new ParsedRotationEntry(map, null)).ToList());
        }

        // Standard format: gametype {mode} map {map1} map {map2} ...
        var gameMode = initialGameMode;
        var entries = new List<ParsedRotationEntry>();
        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        for (var j = 0; j < tokens.Length; j++)
        {
            if (j + 1 >= tokens.Length ||
                tokens[j + 1].Equals("map", StringComparison.OrdinalIgnoreCase) ||
                tokens[j + 1].Equals("gametype", StringComparison.OrdinalIgnoreCase))
                continue;

            if (tokens[j].Equals("gametype", StringComparison.OrdinalIgnoreCase))
            {
                gameMode = tokens[j + 1];
                j++;
            }
            else if (tokens[j].Equals("map", StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(new ParsedRotationEntry(tokens[j + 1], string.IsNullOrEmpty(gameMode) ? null : gameMode));
                j++;
            }
        }

        return (gameMode, entries);
    }

    private static (string Title, string? Author, string? DateText, string? RawComment) ExtractMetadata(string[] lines, int rotationLineIndex)
    {
        // Look at up to 3 preceding lines for metadata comments
        var title = "";
        string? author = null;
        string? dateText = null;
        string? rawComment = null;

        for (var offset = 1; offset <= 3 && rotationLineIndex - offset >= 0; offset++)
        {
            var commentLine = lines[rotationLineIndex - offset].Trim();
            if (!commentLine.StartsWith("//"))
                break;
            if (commentLine.StartsWith("//***"))
                break; // Section divider

            var commentText = commentLine.TrimStart('/').Trim();
            if (string.IsNullOrEmpty(commentText))
                continue;

            rawComment = commentText;

            // Try to extract rotation name: "Rotation #17" or "Rotation 6"
            var rotationMatch = RotationNameRegex().Match(commentText);
            if (rotationMatch.Success && string.IsNullOrEmpty(title))
            {
                title = rotationMatch.Groups[1].Value.Trim();
            }

            // Try to extract author: "by Pengy" or "pengy" at end
            var authorMatch = AuthorRegex().Match(commentText);
            if (authorMatch.Success && author == null)
            {
                author = authorMatch.Groups[1].Value;
            }

            // Try to extract date: various formats
            var dateMatch = DateRegex().Match(commentText);
            if (dateMatch.Success && dateText == null)
            {
                dateText = dateMatch.Groups[1].Value;
            }

            // If we found a rotation identifier, use the full comment as title context
            if (rotationMatch.Success && string.IsNullOrEmpty(title))
            {
                title = commentText;
            }
        }

        return (title, author, dateText, rawComment);
    }
}
