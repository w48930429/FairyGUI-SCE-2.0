using FairyGUI.Render;
using Xunit;

namespace FairyGUI.Tests;

public class MovieClipFrameCacheTests
{
    private static MovieClipScatterManifestEntry Frame(int index, string path) => new()
    {
        PackageId = " Pkg ",
        ClipItemId = "Clip",
        FrameIndex = index,
        ImagePath = path
    };

    [Fact]
    public void MissingManifest_RetriesOncePerSecondAcrossClipsAndRecovers()
    {
        int reads = 0;
        var cache = new MovieClipFrameCache(() => ++reads == 1 ? null :
            new MovieClipScatterManifestFile { Entries = [Frame(0, "ok.png")] });
        Assert.False(cache.TryResolve("pkg", "clip", 0, 0, out _, out _));
        Assert.False(cache.TryResolve("pkg", "other", 5, 999, out _, out _));
        Assert.Equal(1, reads);
        Assert.True(cache.TryResolve("pkg", "clip", 0, 1000, out var path, out _));
        Assert.Equal("ok.png", path);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void SparseFrames_KeepSortedFallbackOnFailedReloadThenPickUpExactFrame()
    {
        int reads = 0;
        var cache = new MovieClipFrameCache(() => ++reads switch
        {
            1 => new() { Entries = [Frame(7, "seven.png"), Frame(2, @"/dir\two.png"), Frame(2, "duplicate")] },
            2 => new() { Entries = [Frame(-1, "invalid")] },
            _ => new() { Entries = [Frame(4, "four.png")] }
        });
        Assert.True(cache.TryResolve("PKG", "clip", 4, 0, out var path, out var actual));
        Assert.Equal("dir/two.png", path);
        Assert.Equal(2, actual);
        Assert.True(cache.TryResolve("pkg", "clip", 5, 1000, out path, out actual));
        Assert.Equal("seven.png", path);
        Assert.Equal(7, actual);
        Assert.True(cache.TryResolve("pkg", "clip", 4, 2000, out path, out actual));
        Assert.Equal("four.png", path);
        Assert.Equal(4, actual);
        Assert.Equal(3, reads);
    }

    [Fact]
    public void Hits_DoNotAllocateFrameKeysOrReload()
    {
        int reads = 0;
        var cache = new MovieClipFrameCache(() =>
        {
            reads++;
            return new() { Entries = [Frame(0, "ok.png")] };
        });
        Assert.True(cache.TryResolve("pkg", "clip", 0, 0, out _, out _));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i <= 1000; i++)
            cache.TryResolve("pkg", "clip", 0, i * 1000L, out _, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1, reads);
    }
}
