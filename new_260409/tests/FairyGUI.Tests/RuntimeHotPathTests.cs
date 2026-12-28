using System.Drawing;
using FairyGUI;
using FairyGUI.Render;
using Xunit;

namespace FairyGUI.Tests;

[CollectionDefinition("FGUI runtime", DisableParallelization = true)]
public class RuntimeCollection { }

[Collection("FGUI runtime")]
public class RuntimeHotPathTests : IDisposable
{
    private readonly ISCEAdapter? _previousAdapter = UIRuntime.Adapter;

    public RuntimeHotPathTests() => UIRuntime.Adapter = null;

    public void Dispose()
    {
        GTween.KillAll();
        GTween.Update(0);
        UIRuntime.Adapter = _previousAdapter;
    }

    [Fact]
    public void Listener_ReusesSnapshotUntilSubscriptionsChange()
    {
        var listener = new EventListener();
        var context = new EventContext();
        int calls = 0;
        listener.Add(_ => calls++);
        listener.Add(_ => calls++);
        listener.Call(context);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            listener.Call(context);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(2002, calls);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Listener_NestedCallSeesChangesButOuterCallKeepsOriginalOrder()
    {
        int firstAdds = 0;
        var listener = new EventListener(() => firstAdds++);
        var calls = new List<string>();
        EventCallback second = _ => calls.Add("second");
        EventCallback first = context =>
        {
            calls.Add("first");
            listener.Remove(second);
            listener.Clear();
            listener.Add(_ => calls.Add("new"));
            listener.Call(context);
        };
        listener.Add(first);
        listener.Add(first);
        listener.Add(second);
        listener.Call(new EventContext());
        listener.Call(new EventContext());
        Assert.Equal(["first", "new", "second", "new"], calls);
        Assert.Equal(2, firstAdds);
    }

    [Fact]
    public void Listener_RemoveInvalidatesSnapshot()
    {
        var listener = new EventListener();
        var context = new EventContext();
        int calls = 0;
        EventCallback callback = _ => calls++;
        listener.Add(callback);
        listener.Call(context);
        listener.Remove(callback);
        listener.Call(context);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void List_ReadOnlyViewsStayLiveAndKeepSelectionOrder()
    {
        var list = new GList { SelectionMode = ListSelectionMode.Multiple };
        var children = list.Children;
        var selected = list.SelectedIndices;
        for (int i = 0; i < 4; i++)
            list.AddChild(new GButton { Mode = ButtonMode.Check });
        list.AddSelection(3);
        list.AddSelection(1);
        list.AddSelection(3);
        Assert.Equal([3, 1], selected);
        list.RemoveSelection(3);
        list.AddSelection(3);
        Assert.Equal([1, 3], selected);
        list.SelectReverse();
        Assert.Equal([0, 2], selected);
        Assert.True(((GButton)children[0]).Selected);
        Assert.False(((GButton)children[1]).Selected);
        list.SelectAll();
        Assert.Equal([0, 1, 2, 3], selected);
        list.ClearSelection();
        Assert.Empty(selected);
        Assert.Same(children, list.Children);
        Assert.Same(selected, list.SelectedIndices);
    }

    [Fact]
    public void VirtualList_RepeatedSelectAllDoesNotCopyIndices()
    {
        var list = new GList { SelectionMode = ListSelectionMode.Multiple };
        list.SetVirtual();
        list.NumItems = 10000;
        list.SelectAll();
        long before = GC.GetAllocatedBytesForCurrentThread();
        list.SelectAll();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(10000, list.SelectedIndices.Count);
        list.SelectReverse();
        Assert.Empty(list.SelectedIndices);
    }

    [Fact]
    public void Tween_ReleasesTargetAfterCompletionAndResetsPooledValues()
    {
        var target = new object();
        object? completedTarget = null;
        var tween = GTween.To(PointF.Empty, new PointF(90, 10), 1)
            .SetTarget(target).OnComplete(t => completedTarget = t.Target);
        GTween.Update(1);
        Assert.Same(target, completedTarget);
        Assert.True(tween.Killed);
        Assert.Null(tween.Target);
    }

    [Fact]
    public void Tween_ScalarAfterVectorHasNoStaleDeltaOrComponents()
    {
        GTween.To(PointF.Empty, new PointF(90, 10), 1);
        GTween.Update(1);
        var next = GTween.To(0, 8, 1).SetEase(EaseType.Linear);
        GTween.Update(0.5f);
        Assert.Equal(4, next.DeltaValue.X);
        Assert.Equal(0, next.Value.Y);
        Assert.Equal(0, next.EndValue.Y);
        GTween.Update(0.5f);
    }

    [Fact]
    public void Tween_KillAtStartSkipsUpdate()
    {
        int updates = 0;
        GTween.To(0, 1, 1).OnStart(t => t.Kill()).OnUpdate(_ => updates++);
        GTween.Update(0.5f);
        Assert.Equal(0, updates);
    }

    [Fact]
    public void Tween_YoyoCountsAdditionalRoundsAndCompletesAtTheStart()
    {
        var tween = GTween.To(10, 20, 1).SetEase(EaseType.Linear).SetRepeat(1, true);
        GTween.Update(1.25f);
        Assert.False(tween.Killed);
        Assert.Equal(17.5f, tween.Value.X);
        GTween.Update(0.75f);
        Assert.True(tween.Killed);
        Assert.Equal(10, tween.Value.X);
    }

    [Fact]
    public void Tween_CompletionScheduledDuringUpdateStartsOnTheNextTick()
    {
        int updates = 0;
        GTween.To(0, 1, 1).OnComplete(_ => GTween.To(0, 1, 1).OnUpdate(_ => updates++));
        GTween.Update(1);
        Assert.Equal(0, updates);
        GTween.Update(1);
        Assert.Equal(1, updates);
    }

    [Fact]
    public void Tween_ForcedCompletionPublishesFinalValueBeforeCallback()
    {
        float updated = 0, completed = 0;
        var tween = GTween.To(10, 35, 1).OnUpdate(t => updated = t.Value.X)
            .OnComplete(t => completed = t.Value.X);
        GTween.Update(0.2f);
        tween.Kill(true);
        Assert.Equal(35, updated);
        Assert.Equal(35, completed);
    }

    [Fact]
    public void Tween_NestedUpdateDoesNotAdvanceOrRecycleTwice()
    {
        int calls = 0;
        GTween.To(0, 1, 1).OnComplete(_ =>
        {
            calls++;
            GTween.Update(1);
        });
        GTween.Update(1);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ByteBuffer_NumericReadsPreserveBitsWithoutAllocating(bool littleEndian)
    {
        byte[] bytes = new byte[12000];
        var single = BitConverter.GetBytes(-1.25f);
        var number = BitConverter.GetBytes(0.125);
        if (BitConverter.IsLittleEndian != littleEndian)
        {
            Array.Reverse(single);
            Array.Reverse(number);
        }
        for (int i = 0; i < bytes.Length; i += 12)
        {
            single.CopyTo(bytes, i);
            number.CopyTo(bytes, i + 4);
        }
        var buffer = new Utils.ByteBuffer(bytes) { LittleEndian = littleEndian };
        double sum = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) sum += buffer.ReadFloat() + buffer.ReadDouble();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(-1125, sum);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Tween_KillDuringFinalUpdateCompletesOnlyOnce()
    {
        int completed = 0;
        GTween.To(0, 1, 1).OnUpdate(t => t.Kill()).OnComplete(_ => completed++);
        GTween.Update(1);
        Assert.Equal(1, completed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Tween_KillAllowsCompletionToScheduleNewTween(bool all)
    {
        var target = new object();
        GTween.To(0, 1, 1).SetTarget(target)
            .OnComplete(_ => GTween.To(1, 2, 1).SetTarget(target));
        if (all)
            GTween.KillAll();
        else
            GTween.Kill(target);
        Assert.True(GTween.IsTweening(target));
        GTween.Update(1);
        Assert.False(GTween.IsTweening(target));
    }
}
