using System.Text.Json;
using GameEntry;
using Xunit;

namespace FairyGUI.Tests;

public class ResourceLoaderTests
{
    [Fact]
    public void Candidates_PreservePrefixOrderAndStopAtLimit()
    {
        const string name = "VirtualList/VirtualList_fui";
        string[] expected =
        [
            "VirtualList/VirtualList_fui.bytes",
            "ui/VirtualList/VirtualList_fui.bytes",
            "ui/image/VirtualList/VirtualList_fui.bytes",
            "ui/image/fgui/scatter/VirtualList/VirtualList_fui.bytes",
            "ui/image/fgui/VirtualList/VirtualList_fui.bytes",
            "AppBundle/VirtualList/VirtualList_fui.bytes",
            "ui/AppBundle/VirtualList/VirtualList_fui.bytes"
        ];
        Assert.Equal(expected, FGUIResourceLoader.DescribeCandidates(name, ".bytes", 7).Split(" | "));
        Assert.Empty(FGUIResourceLoader.DescribeCandidates(name, ".bytes", 0));
        var paths = FGUIResourceLoader.DescribeCandidates("ui/image/a", ".bytes", 200).Split(" | ");
        Assert.Equal(paths.Length, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(Path.Combine(Directory.GetCurrentDirectory(), "ui", "image", "a.bytes"), paths);
    }

    [Fact]
    public void DirectHit_DoesNotBuildAncestorCandidates()
    {
        const string name = "ui/image/fgui/scatter/manifest";
        FGUIResourceLoader.DescribeCandidates(name, ".bytes", 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            FGUIResourceLoader.DescribeCandidates(name, ".bytes", 1);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.InRange(allocated, 0, 100 * 2048);
    }

    [Fact]
    public void Republish_UsesLatestFileAndFallsBackToEmbeddedWhenDeleted()
    {
        var dir = Directory.CreateTempSubdirectory("fgui-resource-");
        var path = Path.Combine(dir.FullName, "VirtualList");
        var descriptor = path + "_fui.bytes";
        try
        {
            Assert.Null(FGUIResourceLoader.ResolvePackagePath(path));
            File.WriteAllBytes(descriptor, [1, 2, 3]);
            Assert.Equal(path, FGUIResourceLoader.ResolvePackagePath(path));
            Assert.Equal(new byte[] { 1, 2, 3 }, FGUIResourceLoader.LoadBytes(path + "_fui", ".bytes"));
            File.WriteAllBytes(descriptor, [4, 5, 6]);
            Assert.Equal(new byte[] { 4, 5, 6 }, FGUIResourceLoader.LoadBytes(path + "_fui", ".bytes"));
            File.Delete(descriptor);
            Assert.Null(FGUIResourceLoader.ResolvePackagePath(path));
            var embedded = FGUIResourceLoader.LoadBytes(path + "_fui", ".bytes");
            Assert.NotNull(embedded);
            Assert.Equal("FGUI"u8.ToArray(), embedded[..4]);
            embedded[0] = 0;
            Assert.Equal((byte)'F', FGUIResourceLoader.LoadBytes(path + "_fui", ".bytes")![0]);
        }
        finally
        {
            File.Delete(descriptor);
            dir.Delete();
        }
    }

    [Theory]
    [InlineData("manifest.bytes", "GameEntry.scatter.manifest.bytes")]
    [InlineData("ui/image/fgui/scatter/Bag/Bag_fui.bytes", "GameEntry.scatter.Bag.Bag_fui.bytes")]
    [InlineData("List_fui.bytes", null)]
    public void EmbeddedLookup_PrefersPathAndRequiresWholeFileName(string key, string? expected)
    {
        string[] names =
        [
            "GameEntry.scatter.movieclip-manifest.bytes",
            "GameEntry.scatter.manifest.bytes",
            "GameEntry.Other.Bag_fui.bytes",
            "GameEntry.scatter.Bag.Bag_fui.bytes",
            "GameEntry.scatter.VirtualList.VirtualList_fui.bytes"
        ];
        Assert.Equal(expected, FGUIResourceLoader.FindEmbeddedResource(key, names));
    }

    [Theory]
    [InlineData("manifest", "ItemId")]
    [InlineData("movieclip-manifest", "ClipItemId")]
    public void EmbeddedManifests_AreNotInterchangeable(string name, string key)
    {
        var bytes = FGUIResourceLoader.LoadBytes($"fallback/{name}", ".bytes");
        Assert.NotNull(bytes);
        using var doc = JsonDocument.Parse(bytes);
        Assert.True(doc.RootElement.GetProperty("Entries")[0].TryGetProperty(key, out _));
    }
}
