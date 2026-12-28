using System.Reflection;
using FairyGUI.Render;
using Xunit;

namespace FairyGUI.Tests;

[Collection("FGUI runtime")]
public class VirtualListTests : IDisposable
{
    private readonly ISCEAdapter? _previous = UIRuntime.Adapter;
    private readonly TestList _list = new();
    private int _renders;

    private sealed class TestList : GList
    {
        public TestList()
        {
            _scrollPane = new ScrollPane { Owner = this };
            SetSize(200, 100);
            _scrollPane.SetViewSize(200, 100);
            var pkg = new UIPackage();
            PackageItem = new PackageItem { Owner = pkg };
            var items = (Dictionary<string, PackageItem>)typeof(UIPackage)
                .GetField("_itemsById", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pkg)!;
            foreach (var id in new[] { "row", "other" })
            {
                items[id] = new PackageItem
                {
                    Owner = pkg, Type = PackageItemType.Component, ObjectType = ObjectType.Button,
                    Id = id, Width = 100, Height = 25
                };
            }
            DefaultItem = "row";
        }
    }

    public VirtualListTests()
    {
        UIRuntime.Adapter = null;
        _list.ItemRenderer = (index, item) =>
        {
            _renders++;
            item.Data = index;
            item.SetSize(100, 25);
            ((GButton)item).Mode = ButtonMode.Check;
        };
    }

    public void Dispose()
    {
        _list.Dispose();
        UIRuntime.Adapter = _previous;
    }

    [Fact]
    public void Scroll_ReusesWindowAndOnlyBindsNewRows()
    {
        _list.SetVirtual();
        _list.NumItems = 1000;
        var pane = _list.ScrollPane!;
        Assert.Equal(25000, pane.ContentHeight);
        Assert.InRange(_list.NumChildren, 4, 7);
        var original = _list.Children.ToArray();
        int before = _renders;
        pane.PosY = 1;
        Assert.Equal(before, _renders);
        _list.ScrollToView(500, false, true);
        Assert.Equal(500, _list.GetFirstChildInView());
        Assert.Equal(500, _list.GetItemAt(500).Data);
        var retained = _list.GetItemAt(501);
        before = _renders;
        pane.PosY += 25;
        Assert.Equal(before + 1, _renders);
        Assert.Same(retained, _list.GetItemAt(501));
        Assert.All(_list.Children, child => Assert.Contains(child, original));
        pane.ScrollBottom();
        Assert.Equal(999, _list.GetItemAt(999).Data);
        Assert.Equal(-1, _list.ItemIndexToChildIndex(0));
        Assert.Equal(-1, _list.ChildIndexToItemIndex(-1));
    }

    [Fact]
    public void SelectionAndClick_FollowDataIndicesAfterReuse()
    {
        _list.SetVirtual();
        _list.NumItems = 1000;
        _list.AddSelection(500, true);
        Assert.True(((GButton)_list.GetItemAt(500)).Selected);
        _list.ScrollPane!.ScrollBottom();
        Assert.All(_list.Children, item => Assert.False(((GButton)item).Selected));
        var last = _list.GetItemAt(999);
        last.DispatchEvent("onClick");
        Assert.Equal(999, _list.SelectedIndex);
        _list.NumItems = 2;
        Assert.Equal(-1, _list.SelectedIndex);
        Assert.Equal(0, _list.ScrollPane.PosY);
        Assert.Equal(2, _list.NumChildren);
        _list.NumItems = 0;
        Assert.Empty(_list.Children);
        Assert.Equal(0, _list.ScrollPane.ContentHeight);
        last.DispatchEvent("onClick");
        Assert.Equal(-1, _list.SelectedIndex);
    }

    [Fact]
    public void Dispose_ReleasesVirtualDataCallbacks()
    {
        _list.ItemHeightProvider = i => 20 + i % 3;
        _list.ItemProvider = i => i % 2 == 0 ? "row" : "other";
        _list.SetVirtual();
        _list.NumItems = 1000;
        _list.Dispose();
        Assert.Null(_list.ItemProvider);
        Assert.Null(_list.ItemRenderer);
        Assert.Null(_list.ItemHeightProvider);
        Assert.Empty(_list.Children);
    }

    [Fact]
    public void VariableRows_AcrossWindowChangesMatchReferenceLayout()
    {
        var random = new Random(135);
        var heights = Enumerable.Range(0, 200).Select(_ => random.Next(8, 160)).ToArray();
        var tops = new int[heights.Length];
        for (int i = 1; i < tops.Length; i++) tops[i] = tops[i - 1] + heights[i - 1] + 2;
        _list.ItemHeightProvider = i => heights[i];
        _list.ItemProvider = i => i % 2 == 0 ? "row" : "other";
        _list.LineGap = 2;
        _list.SetVirtual();
        _list.NumItems = heights.Length;
        var pane = _list.ScrollPane!;
        for (int step = 0; step < 300; step++)
        {
            pane.PosY = step % 15 == 0 ? random.Next((int)pane.ContentHeight) :
                pane.PosY + random.Next(-90, 90);
            int first = Array.FindIndex(tops, top => top >= pane.PosY);
            if (first < 0) first = tops.Length;
            if (first > 0 && tops[first - 1] + heights[first - 1] > pane.PosY) first--;
            Assert.Equal(first, _list.GetFirstChildInView());
            for (int i = first; i < tops.Length && tops[i] < pane.PosY + pane.ViewHeight; i++)
            {
                var child = _list.GetItemAt(i);
                Assert.Equal(i, child.Data);
                Assert.Equal(tops[i], child.Y);
                Assert.Equal(heights[i], child.Height);
                Assert.Equal(i % 2 == 0 ? "row" : "other", child.PackageItem!.Id);
            }
        }
    }

    [Fact]
    public void ChatMessages_FitShortTextAndWrapLongOrMultilineText()
    {
        var shortText = GameEntry.EmojiUILogic.MeasureMessage("Latest");
        var longText = GameEntry.EmojiUILogic.MeasureMessage(new string('中', 50));
        var twoLines = GameEntry.EmojiUILogic.MeasureMessage("第一行\r\n第二行");
        Assert.InRange(shortText.Width, 70, 150);
        Assert.Equal(28, shortText.Height);
        Assert.Equal(663, longText.Width);
        Assert.Equal(61, longText.Height);
        Assert.Equal(61, twoLines.Height);
        Assert.True(twoLines.Width < longText.Width);
    }

    [Fact]
    public void VariableRows_JumpByMeasuredExtentWithoutMeasuringOnScroll()
    {
        int measurements = 0;
        _list.LineGap = 3;
        _list.ItemHeightProvider = i =>
        {
            measurements++;
            return i % 2 == 0 ? 20 : 60;
        };
        _list.SetVirtual();
        _list.NumItems = 10000;
        var pane = _list.ScrollPane!;
        Assert.Equal(429997, pane.ContentHeight);
        Assert.Equal(10000, measurements);
        _list.ScrollToView(8001, false, true);
        Assert.Equal(344023, pane.PosY);
        Assert.Equal(8001, _list.GetFirstChildInView());
        var item = _list.GetItemAt(8001);
        Assert.Equal(60, item.Height);
        Assert.Equal(344086, _list.GetItemAt(8002).Y);
        Assert.InRange(_list.NumChildren, 3, 7);
        pane.ScrollBottom();
        Assert.Equal(9999, _list.GetItemAt(9999).Data);
        Assert.Equal(pane.ContentHeight - pane.ViewHeight, pane.PosY);
        pane.ScrollTop();
        Assert.Equal(10000, measurements);
        _list.ResizeToFit(3);
        Assert.Equal(106, _list.Height);
    }

    [Fact]
    public void VariableRows_ReflowKeepsVisibleRowAndItsOffset()
    {
        float leadingHeight = 25;
        _list.ItemHeightProvider = i => i == 0 ? leadingHeight : 25;
        _list.SetVirtual();
        _list.NumItems = 50;
        var pane = _list.ScrollPane!;
        pane.PosY = 207;
        leadingHeight = 150;
        _list.RefreshVirtualList();
        Assert.Equal(8, _list.GetFirstChildInView());
        Assert.Equal(7, pane.PosY - _list.GetItemAt(8).Y);
        _list.LineGap = 2;
        Assert.Equal(1473, pane.ContentHeight);
        Assert.Equal(7, pane.PosY - _list.GetItemAt(8).Y);
        _list.NumItems = 1;
        Assert.Equal(50, pane.PosY);
        Assert.Single(_list.Children);
        _list.NumItems = 0;
        Assert.Empty(_list.Children);
        Assert.Equal(0, pane.PosY);
        Assert.Equal(0, pane.ContentHeight);
    }

    [Fact]
    public void VariableRows_WindowCanGrowAndShrinkWithoutRebindingOverlap()
    {
        _list.ItemHeightProvider = i => i % 5 == 0 ? 100 : 10;
        _list.SetVirtual();
        _list.NumItems = 100;
        var pane = _list.ScrollPane!;
        pane.PosY = 100;
        var retained = _list.GetItemAt(5);
        var before = _renders;
        pane.PosY = 140;
        Assert.Same(retained, _list.GetItemAt(5));
        Assert.InRange(_renders - before, 0, 1);
        pane.PosY = 100;
        Assert.Same(retained, _list.GetItemAt(5));
        foreach (var child in _list.Children)
            Assert.Equal(_list.ChildIndexToItemIndex(_list.GetChildIndex(child)), child.Data);
    }

    [Fact]
    public void VariableRows_InvalidHeightsFallBackAndFixedModeCanBeRestored()
    {
        _list.ItemHeightProvider = i => i switch { 0 => float.NaN, 1 => -1, 2 => float.PositiveInfinity, _ => 50 };
        _list.SetVirtual();
        _list.NumItems = 4;
        Assert.Equal(125, _list.ScrollPane!.ContentHeight);
        Assert.Equal(50, _list.GetItemAt(3).Height);
        _list.ItemHeightProvider = null;
        Assert.Equal(100, _list.ScrollPane.ContentHeight);
        Assert.All(_list.Children, item => Assert.Equal(25, item.Height));
    }

    [Fact]
    public void Horizontal_ClampsOverscrollAndReusesSlotsOnReverse()
    {
        var pane = _list.ScrollPane!;
        typeof(ScrollPane).GetField("_scrollType", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(pane, ScrollType.Horizontal);
        _list.Layout = ListLayoutType.SingleRow;
        _list.ColumnGap = 5;
        _list.SetVirtual();
        _list.NumItems = 1000;
        Assert.Equal(104995, pane.ContentWidth);
        pane.ScrollRight();
        Assert.Equal(999, _list.GetItemAt(999).Data);
        var previous = _list.GetItemAt(998);
        pane.PosX -= 210;
        Assert.Same(previous, _list.GetItemAt(998));
        pane.ScrollLeft();
        pane.OnTouchBegin(0, 0);
        pane.OnTouchMove(800, 0);
        Assert.Equal(0, _list.GetItemAt(0).Data);
        Assert.InRange(_list.NumChildren, 2, 4);
    }

    [Fact]
    public void Refresh_RebindsVisibleDataWithoutCreatingNewRows()
    {
        _list.SetVirtual();
        _list.NumItems = 10000;
        _list.ScrollToView(9000, false, true);
        var rows = _list.Children.ToArray();
        _list.ItemRenderer = (index, child) => child.Data = index + 1;
        _list.RefreshVirtualList();
        Assert.Equal(9001, _list.GetItemAt(9000).Data);
        Assert.Equal(rows, _list.Children);
    }

    [Fact]
    public void Flow_ResizesAndScrollsByRowWithMixedTemplates()
    {
        _list.Layout = ListLayoutType.FlowHorizontal;
        _list.ItemProvider = i => i % 2 == 0 ? "row" : "other";
        _list.SetVirtual();
        _list.NumItems = 101;
        Assert.Equal(51 * 25, _list.ScrollPane!.ContentHeight);
        _list.ScrollToView(41, false, true);
        Assert.Equal(500, _list.ScrollPane.PosY);
        Assert.Equal(40, _list.GetFirstChildInView());
        _list.SetSize(300, 150);
        Assert.Equal(34 * 25, _list.ScrollPane.ContentHeight);
        Assert.InRange(_list.NumChildren, 18, 24);
        _list.ScrollPane.ScrollBottom();
        Assert.Equal(100, _list.GetItemAt(100).Data);
        Assert.All(_list.Children, item =>
            Assert.Equal((int)item.Data! % 2 == 0 ? "row" : "other", item.PackageItem!.Id));
    }
}
