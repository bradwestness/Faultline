using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Faultline.Tool;

public sealed record AuditBaselineSummary(
    int NewCount,
    int BaselinedCount,
    int ResolvedCount);

internal sealed record BaselineIndex(
    ImmutableDictionary<string, int> FingerprintCounts,
    ImmutableDictionary<string, int> FallbackKeyCounts,
    int EntryCount);

internal static class AuditSarif
{
    private const string SarifSchema = "https://json.schemastore.org/sarif-2.1.0.json";
    private const string FingerprintKey = "faultline/v1";

    public static string ComputeFingerprint(AuditFinding finding, string baseDirectory)
    {
        var relativeUri = NormalizeArtifactUri(finding.FilePath, baseDirectory);
        var lineContent = TryReadSourceLine(finding.FilePath, finding.Line) ?? finding.Message.Trim();
        var payload = $"{finding.RuleId}|{relativeUri}|{lineContent}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexStringLower(bytes)[..32];
    }

    public static string ComputeFallbackKey(string ruleId, string artifactUri, string message)
        => $"{ruleId}|{SarifUriMapper.NormalizeBaselineUri(artifactUri)}|{message.Trim()}";

    public static BaselineIndex LoadBaseline(string baselinePath)
    {
        using var stream = File.OpenRead(baselinePath);
        using var document = JsonDocument.Parse(stream);

        var fingerprints = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var fallbackKeys = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var entryCount = 0;

        if (!document.RootElement.TryGetProperty("runs", out var runs)
            || runs.ValueKind != JsonValueKind.Array)
        {
            return new BaselineIndex(fingerprints.ToImmutable(), fallbackKeys.ToImmutable(), 0);
        }

        foreach (var run in runs.EnumerateArray())
        {
            if (!run.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var result in results.EnumerateArray())
            {
                if (ExtractResultKeys(result, fingerprints, fallbackKeys))
                {
                    entryCount++;
                }
            }
        }

        return new BaselineIndex(fingerprints.ToImmutable(), fallbackKeys.ToImmutable(), entryCount);
    }

    public static (ImmutableArray<AuditFinding> ActiveFindings, AuditBaselineSummary Summary) ApplyBaseline(
        ImmutableArray<AuditFinding> allFindings,
        BaselineIndex baseline,
        string baseDirectory)
    {
        var remainingFingerprints = new Dictionary<string, int>(baseline.FingerprintCounts, StringComparer.Ordinal);
        var remainingFallbacks = new Dictionary<string, int>(baseline.FallbackKeyCounts, StringComparer.Ordinal);
        var unmatchedAfterFingerprints = new List<AuditFinding>();
        var baselinedCount = 0;

        foreach (var finding in allFindings)
        {
            var fp = ComputeFingerprint(finding, baseDirectory);
            if (TryConsume(remainingFingerprints, fp))
            {
                baselinedCount++;
            }
            else
            {
                unmatchedAfterFingerprints.Add(finding);
            }
        }

        var active = ImmutableArray.CreateBuilder<AuditFinding>();
        foreach (var finding in unmatchedAfterFingerprints)
        {
            var uri = NormalizeArtifactUri(finding.FilePath, baseDirectory);
            var fallback = ComputeFallbackKey(finding.RuleId, uri, finding.Message);
            if (TryConsume(remainingFallbacks, fallback))
            {
                baselinedCount++;
            }
            else
            {
                active.Add(finding);
            }
        }

        var resolvedCount = Math.Max(0, baseline.EntryCount - baselinedCount);
        var summary = new AuditBaselineSummary(active.Count, baselinedCount, resolvedCount);
        return (active.ToImmutable(), summary);
    }

    public static void WriteSarif(
        string sarifPath,
        ImmutableArray<AuditFinding> findings,
        IReadOnlyList<DiagnosticDescriptor> descriptors,
        string baseDirectory)
    {
        var fullPath = Path.GetFullPath(sarifPath);
        if (Path.GetDirectoryName(fullPath) is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
        }

        using var stream = File.Create(fullPath);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });

        writer.WriteStartObject();
        writer.WriteString("$schema", SarifSchema);
        writer.WriteString("version", "2.1.0");
        writer.WriteStartArray("runs");
        writer.WriteStartObject();

        WriteToolSection(writer, descriptors);
        WriteResultsSection(writer, findings, baseDirectory);

        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static string NormalizeArtifactUri(string filePath, string baseDirectory)
        => SarifUriMapper.NormalizeArtifactUri(filePath, baseDirectory);

    private static void WriteToolSection(Utf8JsonWriter writer, IReadOnlyList<DiagnosticDescriptor> descriptors)
    {
        writer.WriteStartObject("tool");
        writer.WriteStartObject("driver");
        writer.WriteString("name", "Faultline");
        writer.WriteString("informationUri", "https://faultline.westness.cc");

        var version = typeof(AuditSarif).Assembly.GetName().Version?.ToString() ?? "1.0.0";
        writer.WriteString("version", version);

        writer.WriteStartArray("rules");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            if (!seen.Add(descriptor.Id))
            {
                continue;
            }

            writer.WriteStartObject();
            writer.WriteString("id", descriptor.Id);
            writer.WriteStartObject("shortDescription");
            writer.WriteString("text", descriptor.Title.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndObject();
            writer.WriteString("helpUri", "https://github.com/bradwestness/Faultline/wiki/Analyzers");
            writer.WriteStartObject("defaultConfiguration");
            writer.WriteString("level", MapSeverityToSarifLevel(descriptor.DefaultSeverity));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteResultsSection(
        Utf8JsonWriter writer,
        ImmutableArray<AuditFinding> findings,
        string baseDirectory)
    {
        writer.WriteStartArray("results");
        foreach (var finding in findings)
        {
            var uri = NormalizeArtifactUri(finding.FilePath, baseDirectory);
            var fingerprint = ComputeFingerprint(finding, baseDirectory);

            writer.WriteStartObject();
            writer.WriteString("ruleId", finding.RuleId);
            writer.WriteString("level", finding.Severity);
            writer.WriteStartObject("message");
            writer.WriteString("text", finding.Message);
            writer.WriteEndObject();

            writer.WriteStartObject("partialFingerprints");
            writer.WriteString(FingerprintKey, fingerprint);
            writer.WriteEndObject();

            if (!string.IsNullOrEmpty(uri))
            {
                writer.WriteStartArray("locations");
                writer.WriteStartObject();
                writer.WriteStartObject("physicalLocation");
                writer.WriteStartObject("artifactLocation");
                writer.WriteString("uri", uri);
                writer.WriteEndObject();
                writer.WriteStartObject("region");
                writer.WriteNumber("startLine", Math.Max(1, finding.Line));
                writer.WriteNumber("startColumn", Math.Max(1, finding.Column));
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static bool ExtractResultKeys(
        JsonElement result,
        ImmutableDictionary<string, int>.Builder fingerprints,
        ImmutableDictionary<string, int>.Builder fallbackKeys)
    {
        if (result.TryGetProperty("partialFingerprints", out var partial)
            && partial.ValueKind == JsonValueKind.Object
            && partial.TryGetProperty(FingerprintKey, out var fpElement)
            && fpElement.ValueKind == JsonValueKind.String
            && fpElement.GetString() is { Length: > 0 } fp)
        {
            IncrementCount(fingerprints, fp);
            return true;
        }

        var ruleId = result.TryGetProperty("ruleId", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString() ?? string.Empty
            : string.Empty;
        if (string.IsNullOrEmpty(ruleId))
        {
            return false;
        }

        var message = result.TryGetProperty("message", out var m)
            && m.ValueKind == JsonValueKind.Object
            && m.TryGetProperty("text", out var t)
            && t.ValueKind == JsonValueKind.String
            ? t.GetString() ?? string.Empty
            : string.Empty;
        var uri = ExtractFirstArtifactUri(result);
        IncrementCount(fallbackKeys, ComputeFallbackKey(ruleId, uri, message));
        return true;
    }

    private static void IncrementCount(ImmutableDictionary<string, int>.Builder counts, string key)
    {
        counts.TryGetValue(key, out var existing);
        counts[key] = existing + 1;
    }

    private static bool TryConsume(Dictionary<string, int> counts, string key)
    {
        if (counts.TryGetValue(key, out var remaining) && remaining > 0)
        {
            counts[key] = remaining - 1;
            return true;
        }

        return false;
    }

    private static string ExtractFirstArtifactUri(JsonElement result)
    {
        if (!result.TryGetProperty("locations", out var locs)
            || locs.ValueKind != JsonValueKind.Array
            || locs.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        var first = locs[0];
        if (first.TryGetProperty("physicalLocation", out var phys)
            && phys.ValueKind == JsonValueKind.Object
            && phys.TryGetProperty("artifactLocation", out var art)
            && art.ValueKind == JsonValueKind.Object
            && art.TryGetProperty("uri", out var uri)
            && uri.ValueKind == JsonValueKind.String)
        {
            return uri.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    public static string MapSeverityToSarifLevel(DiagnosticSeverity severity)
        => severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            _ => "note",
        };

    private static string? TryReadSourceLine(string filePath, int oneBasedLine)
    {
        if (oneBasedLine <= 0 || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        var current = 0;
        foreach (var line in File.ReadLines(filePath))
        {
            current++;
            if (current == oneBasedLine)
            {
                return line.Trim();
            }
        }

        return null;
    }
}
