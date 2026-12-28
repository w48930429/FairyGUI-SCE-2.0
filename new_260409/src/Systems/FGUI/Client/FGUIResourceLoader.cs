#if CLIENT
namespace GameEntry;

public static class FGUIResourceLoader
{
    private const string PackageDescSuffix = "_fui.bytes";
    private static readonly Lazy<string[]> EmbeddedResources = new(() => typeof(FGUIResourceLoader).Assembly.GetManifestResourceNames());

    private sealed record SearchRoots(string WorkingDirectory, string BaseDirectory, string[] Paths);
    private static volatile SearchRoots? _searchRoots;

    private static readonly string[] SearchPrefixes =
    [
        "ui/",
        "ui/image/",
        "ui/image/fgui/scatter/",
        "ui/image/fgui/",
        "AppBundle/",
        "ui/AppBundle/",
    ];

    public static byte[]? LoadBytes(string name, string extension)
    {
        var normalizedName = NormalizePath(name);
        var normalizedExtension = extension ?? string.Empty;
        List<string>? sample = null;
        foreach (var candidate in EnumerateCandidates(normalizedName, normalizedExtension))
        {
            if (File.Exists(candidate))
            {
                try
                {
                    return File.ReadAllBytes(candidate);
                }
                catch (Exception ex)
                {
                    LogReadError(candidate, ex);
                }
            }

            sample ??= new List<string>(12);
            if (sample.Count < 12) sample.Add(candidate);
        }

        var embeddedData = LoadEmbeddedBytes(normalizedName, normalizedExtension);
        if (embeddedData == null && sample != null)
            LogMissing(normalizedName, normalizedExtension, sample);
        return embeddedData;
    }

    private static void LogReadError(string path, Exception ex) =>
        Game.Logger.LogWarning(ex, "[FGUI] Failed to read resource bytes: {Path}", path);

    private static void LogMissing(string name, string extension, List<string> sample) =>
        Game.Logger.LogWarning(
            "[FGUI] Resource not found: name={Name} ext={Ext} cwd={Cwd} appBase={AppBase} checked={Sample}",
            name, extension, Directory.GetCurrentDirectory(), AppContext.BaseDirectory, string.Join(" | ", sample));

    public static string DescribeCandidates(string name, string extension, int maxCount = 12)
    {
        var candidates = EnumerateCandidates(NormalizePath(name), extension ?? string.Empty);
        return string.Join(" | ", candidates.Take(maxCount));
    }

    public static string? ResolvePackagePath(string packagePath)
    {
        var normalizedPackagePath = NormalizePath(packagePath).TrimEnd('/');
        if (string.IsNullOrEmpty(normalizedPackagePath))
        {
            return null;
        }

        foreach (var candidate in EnumerateCandidates(normalizedPackagePath, PackageDescSuffix))
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            if (!candidate.EndsWith(PackageDescSuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var resolvedPath = candidate.Substring(0, candidate.Length - PackageDescSuffix.Length);
            try
            {
                return Path.GetFullPath(resolvedPath);
            }
            catch
            {
                return resolvedPath;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCandidates(string normalizedName, string normalizedExtension)
    {
        // 命中直接路径时，不创建前缀列表，也不探测工作目录和祖先目录。
        var direct = normalizedName + normalizedExtension;
        yield return direct;
        if (Path.IsPathRooted(direct)) yield break;

        var relativePaths = new List<string>(SearchPrefixes.Length + 1) { direct };
        foreach (var prefix in SearchPrefixes)
        {
            if (normalizedName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = prefix + direct;
            yield return candidate;
            relativePaths.Add(candidate);
        }

        for (int i = 0; i < relativePaths.Count; i++)
            relativePaths[i] = relativePaths[i].Replace('/', Path.DirectorySeparatorChar);
        foreach (var root in GetSearchRoots())
            foreach (var path in relativePaths)
                yield return Path.Combine(root, path);
    }

    private static string[] GetSearchRoots()
    {
        // 仅缓存目录前缀；文件仍按优先级实时检查，支持重新发布、删除和切换工作目录。
        var cwd = Directory.GetCurrentDirectory();
        var appBase = AppContext.BaseDirectory;
        var cached = _searchRoots;
        if (cached != null && cached.WorkingDirectory == cwd && cached.BaseDirectory == appBase)
            return cached.Paths;

        var roots = new List<string>(16);
        foreach (var start in new[] { cwd, appBase })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(start));
            for (int i = 0; i < 8; i++)
            {
                if (!roots.Contains(current, StringComparer.OrdinalIgnoreCase))
                    roots.Add(current);
                var parent = Directory.GetParent(current);
                if (parent == null) break;
                current = parent.FullName;
            }
        }

        var snapshot = new SearchRoots(cwd, appBase, roots.ToArray());
        _searchRoots = snapshot;
        return snapshot.Paths;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return path.Replace('\\', '/').TrimStart('/');
    }

    private static byte[]? LoadEmbeddedBytes(string normalizedName, string normalizedExtension)
    {
        var relativeKey = (normalizedName + normalizedExtension).Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(relativeKey))
        {
            return null;
        }

        var resourceName = FindEmbeddedResource(relativeKey, EmbeddedResources.Value);
        if (resourceName == null) return null;
        try
        {
            using var stream = typeof(FGUIResourceLoader).Assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex)
        {
            LogReadError(resourceName, ex);
            return null;
        }
    }

    internal static string? FindEmbeddedResource(string relativeKey, string[] resources)
    {
        // 先匹配完整路径，再按目录段逐级回退。manifest.bytes 不能匹配 movieclip-manifest.bytes。
        var dotKey = relativeKey.Replace('/', '.');
        int start = 0;
        while (start < relativeKey.Length)
        {
            foreach (var name in resources)
            {
                int offset = name.Length - (relativeKey.Length - start);
                if (offset < 0 || (offset > 0 && name[offset - 1] is not ('.' or '/'))) continue;
                var suffix = name.AsSpan(offset);
                if (suffix.Equals(dotKey.AsSpan(start), StringComparison.OrdinalIgnoreCase) ||
                    suffix.Equals(relativeKey.AsSpan(start), StringComparison.OrdinalIgnoreCase))
                    return name;
            }
            int slash = relativeKey.IndexOf('/', start);
            if (slash < 0) break;
            start = slash + 1;
        }
        return null;
    }
}
#endif
