#if CLIENT
namespace FairyGUI.Render;

internal sealed class MovieClipFrameCache(Func<MovieClipScatterManifestFile?> load)
{
    private const long RetryIntervalMs = 1000;
    private long _nextRetry;
    private Dictionary<string, Dictionary<string, SortedList<int, string>>> _packages = new(StringComparer.OrdinalIgnoreCase);

    public bool TryResolve(string packageId, string clipId, int frame, long now,
        out string path, out int actualFrame)
    {
        actualFrame = frame;
        var frames = FindFrames(packageId, clipId);
        if (frames != null && frames.TryGetValue(frame, out path!))
            return true;

        // 整份清单由所有动画共用，缺帧时不能逐帧、逐动画重复访问文件系统。
        if (now >= _nextRetry)
        {
            _nextRetry = now + RetryIntervalMs;
            Reload();
            frames = FindFrames(packageId, clipId);
            if (frames != null && frames.TryGetValue(frame, out path!))
                return true;
        }

        if (frames == null)
        {
            path = string.Empty;
            return false;
        }

        // 按帧号排序后取模，兼容旧清单中不连续的帧号。
        int slot = frame % frames.Count;
        actualFrame = frames.GetKeyAtIndex(slot);
        path = frames.GetValueAtIndex(slot);
        return true;
    }

    private SortedList<int, string>? FindFrames(string packageId, string clipId) =>
        _packages.TryGetValue(packageId, out var clips) ? clips.GetValueOrDefault(clipId) : null;

    private void Reload()
    {
        var entries = load()?.Entries;
        if (entries == null || entries.Count == 0) return;

        var packages = new Dictionary<string, Dictionary<string, SortedList<int, string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var packageId = entry?.PackageId?.Trim();
            var clipId = entry?.ClipItemId?.Trim();
            if (entry == null || string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(clipId) ||
                string.IsNullOrWhiteSpace(entry.ImagePath) || entry.FrameIndex < 0)
                continue;

            if (!packages.TryGetValue(packageId, out var clips))
                packages[packageId] = clips = new(StringComparer.OrdinalIgnoreCase);
            if (!clips.TryGetValue(clipId, out var frames))
                clips[clipId] = frames = new();
            frames.TryAdd(entry.FrameIndex, FGUIScatterManifest.NormalizeImagePath(entry.ImagePath));
        }

        // 发布过程中可能暂时读到空文件或无效清单；成功构建新索引后再替换。
        if (packages.Count > 0) _packages = packages;
    }
}
#endif
