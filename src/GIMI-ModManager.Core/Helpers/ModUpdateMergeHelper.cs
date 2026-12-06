using System.Text;
using System.Text.RegularExpressions;
using GIMI_ModManager.Core.Entities.Mods.FileModels;
using Serilog;

namespace GIMI_ModManager.Core.Helpers;

public static partial class ModUpdateMergeHelper
{
    [GeneratedRegex(@"^\s*(?<keywords>(?:global\s+|persist\s+)*)(?<dollar>\$?)(?<key>\w+)\s*=\s*(?<value>.*?)\s*(?<comment>(?:;|//).*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GetVariableRegex();

    public static async Task MergeModConfigurationsAsync(DirectoryInfo existingModFolder, DirectoryInfo newModFolder, CancellationToken cancellationToken = default)
    {
        if (!existingModFolder.Exists || !newModFolder.Exists)
            return;

        var existingIniFiles = existingModFolder.GetFiles("*.ini", SearchOption.AllDirectories);
        if (existingIniFiles.Length == 0)
            return;

        foreach (var oldIniFile in existingIniFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativePath = Path.GetRelativePath(existingModFolder.FullName, oldIniFile.FullName);
            var newIniPath = Path.Combine(newModFolder.FullName, relativePath);

            if (!File.Exists(newIniPath))
                continue;

            try
            {
                await MergeSingleIniAsync(oldIniFile.FullName, newIniPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to merge mod configuration for {RelativePath}", relativePath);
            }
        }
    }

    public static async Task<bool> MergeSingleIniAsync(string oldIniPath, string newIniPath, CancellationToken cancellationToken = default)
    {
        var oldEncoding = DetectEncoding(oldIniPath);
        var newEncoding = DetectEncoding(newIniPath);

        string[] oldLines;
        using (var oldStream = new FileStream(oldIniPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(oldStream, oldEncoding))
        {
            var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            oldLines = content.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
        }

        List<string> newLines;
        string newLine;
        using (var newStream = new FileStream(newIniPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(newStream, newEncoding))
        {
            var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            newLine = content.Contains("\r\n") ? "\r\n" : (content.Contains('\n') ? "\n" : Environment.NewLine);
            newLines = content.Split(["\r\n", "\r", "\n"], StringSplitOptions.None).ToList();
        }

        var oldKeySwaps = ExtractKeySwaps(oldLines);
        var oldPersistDefaults = ExtractPersistVariables(oldLines);

        if (oldKeySwaps.Count == 0 && oldPersistDefaults.Count == 0)
            return false;

        var modified = false;

        if (oldKeySwaps.Count > 0)
        {
            if (ApplyKeySwaps(newLines, oldKeySwaps))
                modified = true;
        }

        if (oldPersistDefaults.Count > 0)
        {
            if (ApplyPersistDefaults(newLines, oldPersistDefaults))
                modified = true;
        }

        if (modified)
        {
            using (var writeStream = new FileStream(newIniPath, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(writeStream, newEncoding) { NewLine = newLine })
            {
                for (var i = 0; i < newLines.Count; i++)
                {
                    if (i == newLines.Count - 1 && string.IsNullOrEmpty(newLines[i]))
                        break;
                    await writer.WriteLineAsync(newLines[i].AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }
            return true;
        }

        return false;
    }

    private static Dictionary<string, KeySwapBinding> ExtractKeySwaps(IReadOnlyList<string> lines)
    {
        var keySwaps = new Dictionary<string, KeySwapBinding>(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;
        List<string>? currentSectionLines = null;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (IniConfigHelpers.IsSection(line))
            {
                if (currentSection != null && currentSectionLines != null)
                {
                    ProcessKeySwapSection(currentSection, currentSectionLines, keySwaps);
                }

                currentSection = line.Trim();
                currentSectionLines = new List<string>();
                continue;
            }

            currentSectionLines?.Add(line);
        }

        if (currentSection != null && currentSectionLines != null)
        {
            ProcessKeySwapSection(currentSection, currentSectionLines, keySwaps);
        }

        return keySwaps;
    }

    private static void ProcessKeySwapSection(string sectionHeader, List<string> lines, Dictionary<string, KeySwapBinding> keySwaps)
    {
        var cleanHeader = NormalizeSectionHeader(sectionHeader);
        var forwardKeys = new List<string>();
        var backwardKeys = new List<string>();

        foreach (var line in lines)
        {
            if (!TryGetKeySwapDirective(line, out var isForward, out var value) || string.IsNullOrEmpty(value))
                continue;

            if (isForward)
                forwardKeys.Add(value);
            else
                backwardKeys.Add(value);
        }

        if (forwardKeys.Count > 0 || backwardKeys.Count > 0)
        {
            keySwaps[cleanHeader] = new KeySwapBinding(forwardKeys, backwardKeys);
        }
    }

    private static Dictionary<string, string> ExtractPersistVariables(IReadOnlyList<string> lines)
    {
        var persistVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inConstants = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (IniConfigHelpers.IsSection(trimmed))
            {
                inConstants = NormalizeSectionHeader(trimmed).Equals("[Constants]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inConstants)
                continue;

            var match = GetVariableRegex().Match(line);
            if (!match.Success)
                continue;

            var keywords = match.Groups["keywords"].Value;
            if (!keywords.Contains("persist", StringComparison.OrdinalIgnoreCase))
                continue;

            var key = match.Groups["key"].Value;
            var value = match.Groups["value"].Value.Trim();

            persistVariables[key] = value;
        }

        return persistVariables;
    }

    private static bool ApplyKeySwaps(List<string> lines, Dictionary<string, KeySwapBinding> oldKeySwaps)
    {
        var modified = false;
        var i = 0;

        while (i < lines.Count)
        {
            var line = lines[i];
            if (!IniConfigHelpers.IsSection(line))
            {
                i++;
                continue;
            }

            var cleanHeader = NormalizeSectionHeader(line.Trim());
            if (!oldKeySwaps.TryGetValue(cleanHeader, out var binding))
            {
                i++;
                continue;
            }

            var sectionStart = i;
            var sectionEnd = lines.Count;
            for (var j = i + 1; j < lines.Count; j++)
            {
                if (IniConfigHelpers.IsSection(lines[j]))
                {
                    sectionEnd = j;
                    break;
                }
            }

            var matchedIndices = new List<int>();
            var existingForwardKeys = new List<string>();
            var existingBackwardKeys = new List<string>();

            for (var j = sectionStart + 1; j < sectionEnd; j++)
            {
                if (!TryGetKeySwapDirective(lines[j], out var isForward, out var value))
                    continue;

                matchedIndices.Add(j);
                if (!string.IsNullOrEmpty(value))
                {
                    if (isForward)
                        existingForwardKeys.Add(value);
                    else
                        existingBackwardKeys.Add(value);
                }
            }

            if (existingForwardKeys.SequenceEqual(binding.ForwardKeys, StringComparer.OrdinalIgnoreCase) &&
                existingBackwardKeys.SequenceEqual(binding.BackwardKeys, StringComparer.OrdinalIgnoreCase))
            {
                i = sectionEnd;
                continue;
            }

            var insertIndex = matchedIndices.Count > 0 ? matchedIndices[0] : sectionEnd;

            // Remove only matched key/back lines in reverse order so interleaved section directives are preserved.
            for (var k = matchedIndices.Count - 1; k >= 0; k--)
            {
                lines.RemoveAt(matchedIndices[k]);
            }

            var newKeyLines = new List<string>(binding.ForwardKeys.Count + binding.BackwardKeys.Count);
            foreach (var key in binding.ForwardKeys)
            {
                newKeyLines.Add($"{IniKeySwapSection.ForwardIniKey} = {key}");
            }
            foreach (var backKey in binding.BackwardKeys)
            {
                newKeyLines.Add($"{IniKeySwapSection.BackwardIniKey} = {backKey}");
            }

            if (newKeyLines.Count > 0)
            {
                lines.InsertRange(insertIndex, newKeyLines);
            }

            i = sectionEnd - matchedIndices.Count + newKeyLines.Count;
            modified = true;
        }

        return modified;
    }

    private static bool ApplyPersistDefaults(List<string> lines, Dictionary<string, string> oldPersistDefaults)
    {
        var modified = false;
        var inConstants = false;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (IniConfigHelpers.IsSection(trimmed))
            {
                inConstants = NormalizeSectionHeader(trimmed).Equals("[Constants]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inConstants)
                continue;

            var match = GetVariableRegex().Match(line);
            if (!match.Success)
                continue;

            var keywords = match.Groups["keywords"].Value;
            if (!keywords.Contains("persist", StringComparison.OrdinalIgnoreCase))
                continue;

            var key = match.Groups["key"].Value;
            if (!oldPersistDefaults.TryGetValue(key, out var oldValue))
                continue;

            var currentValue = match.Groups["value"].Value.Trim();
            if (string.Equals(currentValue, oldValue, StringComparison.OrdinalIgnoreCase))
                continue;

            var indent = new string(line.TakeWhile(char.IsWhiteSpace).ToArray());
            var dollar = match.Groups["dollar"].Value;
            var comment = match.Groups["comment"].Value;

            var updatedLine = $"{indent}{keywords}{dollar}{key} = {oldValue}";
            if (!string.IsNullOrEmpty(comment))
            {
                updatedLine += $" {comment}";
            }

            lines[i] = updatedLine;
            modified = true;
        }

        return modified;
    }

    private static bool TryGetKeySwapDirective(string line, out bool isForward, out string? value)
    {
        isForward = false;
        value = null;

        var trimmed = line.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(';') || trimmed.StartsWith("//") || !trimmed.Contains('='))
            return false;

        var key = IniConfigHelpers.GetIniKey(trimmed);
        if (string.Equals(key, IniKeySwapSection.ForwardIniKey, StringComparison.OrdinalIgnoreCase))
        {
            isForward = true;
        }
        else if (string.Equals(key, IniKeySwapSection.BackwardIniKey, StringComparison.OrdinalIgnoreCase))
        {
            isForward = false;
        }
        else
        {
            return false;
        }

        value = IniConfigHelpers.GetIniValue(trimmed);
        return value is not null;
    }

    private static string NormalizeSectionHeader(string header)
    {
        var trimmed = header.Trim();
        var commentIndex = trimmed.IndexOf(';');
        if (commentIndex >= 0)
        {
            trimmed = trimmed[..commentIndex].Trim();
        }
        return trimmed;
    }

    private static Encoding DetectEncoding(string filename)
    {
        using var stream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.Default, true);
        reader.Peek();
        return reader.CurrentEncoding;
    }

    public record KeySwapBinding(IReadOnlyList<string> ForwardKeys, IReadOnlyList<string> BackwardKeys);
}
