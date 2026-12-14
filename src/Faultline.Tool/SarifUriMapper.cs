namespace Faultline.Tool;

internal static class SarifUriMapper
{
    public static string ResolveBaseDirectory(
        string targetPath,
        string? workingDirectory = null,
        string? workspaceRoot = null)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        var workspace = workspaceRoot ?? Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
        if (!string.IsNullOrWhiteSpace(workspace)
            && Directory.Exists(workspace)
            && IsPathWithinDirectory(fullTarget, workspace))
        {
            return Path.GetFullPath(workspace);
        }

        var cwd = workingDirectory ?? Directory.GetCurrentDirectory();
        if (!string.IsNullOrWhiteSpace(cwd)
            && Directory.Exists(cwd)
            && IsPathWithinDirectory(fullTarget, cwd))
        {
            return Path.GetFullPath(cwd);
        }

        if (Directory.Exists(fullTarget))
        {
            return fullTarget;
        }

        return Path.GetDirectoryName(fullTarget) ?? cwd;
    }

    public static string NormalizeArtifactUri(string filePath, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return string.Empty;
        }

        if (IsWindowsDrivePath(filePath) && !OperatingSystem.IsWindows())
        {
            return FormatFileUri(filePath);
        }

        try
        {
            var fullFile = Path.GetFullPath(filePath);
            var fullBase = Path.GetFullPath(baseDirectory);
            var relative = Path.GetRelativePath(fullBase, fullFile);
            if (!IsParentTraversal(relative) && !Path.IsPathRooted(relative))
            {
                return EncodePathSegments(relative.Replace('\\', '/'));
            }

            return FormatFileUri(fullFile);
        }
        catch (ArgumentException)
        {
            return FormatFileUri(filePath);
        }
    }

    public static bool IsPathWithinDirectory(string candidatePath, string rootDirectory)
    {
        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath);
            var fullRoot = Path.GetFullPath(rootDirectory);
            var relative = Path.GetRelativePath(fullRoot, fullCandidate);
            return !Path.IsPathRooted(relative) && !IsParentTraversal(relative);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool IsParentTraversal(string relativePath)
        => string.Equals(relativePath, "..", StringComparison.Ordinal)
            || relativePath.StartsWith("../", StringComparison.Ordinal)
            || relativePath.StartsWith("..\\", StringComparison.Ordinal);

    public static string FormatFileUri(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (IsWindowsDrivePath(normalized))
        {
            var drive = normalized[..2];
            return $"file:///{drive}{EncodePathSegments(normalized[2..])}";
        }

        if (normalized.StartsWith("//", StringComparison.Ordinal))
        {
            var withoutSlashes = normalized[2..];
            var slashIndex = withoutSlashes.IndexOf('/');
            if (slashIndex > 0)
            {
                return $"file://{withoutSlashes[..slashIndex]}{EncodePathSegments(withoutSlashes[slashIndex..])}";
            }
        }

        if (normalized.StartsWith('/'))
        {
            return $"file://{EncodePathSegments(normalized)}";
        }

        return EncodePathSegments(normalized);
    }

    public static string NormalizeBaselineUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return string.Empty;
        }

        var normalized = uri.Trim().Replace('\\', '/');
        if (normalized.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            var remainder = normalized["file:///".Length..];
            if (IsWindowsDrivePath(remainder))
            {
                return $"file:///{remainder[..2]}{CanonicalizeSegments(remainder[2..])}";
            }

            return $"file:///{CanonicalizeSegments(remainder)}";
        }

        if (normalized.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var remainder = normalized["file://".Length..];
            var slashIndex = remainder.IndexOf('/');
            return slashIndex > 0
                ? $"file://{remainder[..slashIndex]}{CanonicalizeSegments(remainder[slashIndex..])}"
                : normalized;
        }

        if (IsWindowsDrivePath(normalized))
        {
            return $"file:///{normalized[..2]}{CanonicalizeSegments(normalized[2..])}";
        }

        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return CanonicalizeSegments(normalized);
    }

    private static bool IsWindowsDrivePath(string path)
        => path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\' || path[2] == '/');

    private static string EncodePathSegments(string slashNormalizedPath)
    {
        var segments = slashNormalizedPath.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i] = Uri.EscapeDataString(segments[i]);
        }

        return string.Join('/', segments);
    }

    private static string CanonicalizeSegments(string slashNormalizedPath)
    {
        var segments = slashNormalizedPath.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i] = Uri.EscapeDataString(Uri.UnescapeDataString(segments[i]));
        }

        return string.Join('/', segments);
    }
}
