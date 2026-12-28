using System.Reflection;
using FairyGUI.Render;
using Xunit;

namespace FairyGUI.Tests;

[Collection("FGUI runtime")]
public class NativeLifecycleTests : IDisposable
{
    private readonly ISCEAdapter? _previous = UIRuntime.Adapter;
    private readonly NativeRecorder _recorder;
    private readonly GList _list = new() { NativeObject = new object() };

    public NativeLifecycleTests()
    {
        var adapter = DispatchProxy.Create<ISCEAdapter, NativeRecorder>();
        _recorder = (NativeRecorder)(object)adapter;
        UIRuntime.Adapter = adapter;
    }

    public void Dispose()
    {
        _list.Dispose();
        UIRuntime.Adapter = _previous;
    }

    [Fact]
    public void NestedBatch_WritesFinalOrderOncePerVisibleChild()
    {
        _list.BeginUpdate();
        _list.BeginUpdate();
        for (int i = 0; i < 100; i++)
            _list.AddChild(new GObject { NativeObject = new object() });
        _list.EndUpdate();
        Assert.Empty(_recorder.Order);
        _list.GetChildAt(1).Visible = false;
        _list.RemoveChildAt(2, dispose: true);
        _list.SetChildIndex(_list.GetChildAt(3), 0);
        _list.EndUpdate();

        var visible = _list.Children.Where(c => c.Visible).Select(c => c.NativeObject).ToArray();
        Assert.Equal(98, visible.Length);
        Assert.Equal(visible, _recorder.Order.Select(item => item.Native));
        Assert.Equal(Enumerable.Range(0, visible.Length), _recorder.Order.Select(item => item.Z));
        Assert.All(visible, child => Assert.Same(_list.NativeObject, _recorder.Parents[child!]));
        _list.BeginUpdate();
        _list.EndUpdate();
        Assert.Equal(98, _recorder.Order.Count);
    }

    [Fact]
    public void ReorderAndReparent_KeepNativeOrderWithoutRecreatingChildren()
    {
        var first = _list.AddChild(new GObject { NativeObject = new object() });
        var second = _list.AddChild(new GObject { NativeObject = new object() });
        _recorder.Order.Clear();
        _list.SetChildIndex(second, 0);
        Assert.Equal([(second.NativeObject!, 0), (first.NativeObject!, 1)], _recorder.Order);
        var other = new GComponent { NativeObject = new object() };
        var native = second.NativeObject!;
        other.AddChild(second);
        Assert.Same(other.NativeObject, _recorder.Parents[native]);
        Assert.DoesNotContain(native, _recorder.Disposed);
        other.Dispose();
        other.Dispose();
        Assert.Null(second.NativeObject);
        Assert.Single(_recorder.Disposed, item => ReferenceEquals(item, native));
        Assert.Same(_list.NativeObject, _recorder.Parents[first.NativeObject!]);
    }

    [Fact]
    public void Label_OnlyWritesChangesAndReappliesStyleOnRecreation()
    {
        var label = new GTextField { Text = "first" };
        Assert.Equal(7, _recorder.TextWrites.Count);
        _recorder.TextWrites.Clear();
        label.Text = "first";
        label.FontSize = label.FontSize;
        Assert.Empty(_recorder.TextWrites);
        label.Text = "second";
        label.Bold = true;
        Assert.Equal(["SetText", "SetBold"], _recorder.TextWrites);
        _recorder.TextWrites.Clear();
        SCERenderContext.Instance.DisposeNative(label);
        label.CreateDisplay();
        Assert.Equal(7, _recorder.TextWrites.Count);
        label.Dispose();
    }

    [Fact]
    public void Template_ReevaluatesWhenVariablesChangeWithoutRewritingStyle()
    {
        var label = new GTextField();
        label.SetVar("name", "first");
        label.Text = "{name}";
        _recorder.TextWrites.Clear();
        label.SetVar("name", "second").FlushVars();
        Assert.Equal("second", _recorder.LastText);
        Assert.Equal(["SetText"], _recorder.TextWrites);
        label.Dispose();
    }

    [Fact]
    public void NativeWheel_UsesPixelToleranceAndDoesNotEchoBack()
    {
        var list = new ScrollableList();
        try
        {
            list.AddChild(new GObject { Height = 125000, NativeObject = new object() });
            var pane = list.ScrollPane!;
            int before = _recorder.ScrollWrites;
            _recorder.ScrollChanged!(48f / (pane.ContentHeight - pane.ViewHeight));
            Assert.Equal(48, pane.PosY, 3);
            Assert.Equal(before, _recorder.ScrollWrites);
            pane.PosY = 1000;
            Assert.Equal(before + 1, _recorder.ScrollWrites);
            _recorder.ScrollChanged(0.75f);
            Assert.Equal(0.75f, pane.PercentY, 4);
            Assert.Equal(before + 1, _recorder.ScrollWrites);
        }
        finally
        {
            list.Dispose();
        }
    }

    [Fact]
    public void ScrollableBatch_OnlyLaysOutOnceAndEnablesScrolling()
    {
        var list = new ScrollableList();
        try
        {
            list.BeginUpdate();
            for (int i = 0; i < 100; i++)
                list.AddChild(new GObject { Height = 10, NativeObject = new object() });
            list.EndUpdate();
            Assert.Equal(1, list.LayoutCount);
            Assert.Equal(1000, list.ScrollPane!.ContentHeight);
            Assert.True(_recorder.ScrollEnabled);
        }
        finally
        {
            list.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Drag_AppliesOnlyNewMotionAndEndsOnReleaseOrDetach(bool detach)
    {
        var list = new ScrollableList();
        try
        {
            list.AddChild(new GObject { Height = 400, NativeObject = new object() });
            var pane = list.ScrollPane!;
            _recorder.Press!(0, 80);
            _recorder.Move!(0, 78);
            Assert.False(pane.IsDragging);
            _recorder.Move(0, 60);
            Assert.True(pane.IsDragging);
            _recorder.Move(0, 50);
            if (detach)
                SCERenderContext.Instance.RemoveFromParent(list);
            else
                _recorder.Release!();
            Assert.Equal(30, pane.PosY);
            Assert.False(pane.IsDragging);
        }
        finally
        {
            list.Dispose();
        }
    }

    private sealed class ScrollableList : GList
    {
        public int LayoutCount { get; private set; }

        public ScrollableList()
        {
            SetSize(100, 100);
            _scrollPane = new ScrollPane { Owner = this };
            NativeObject = new object();
            SCERenderContext.Instance.RefreshComponentScrollState(this);
            LayoutCount = 0;
        }

        protected override void UpdateBounds()
        {
            LayoutCount++;
            base.UpdateBounds();
        }
    }

    [Fact]
    public void Hierarchy_ReparentAndDetachPreserveUnrelatedBranches()
    {
        var tree = new NativeHierarchy();
        var parent = new object();
        var other = new object();
        var child = new object();
        var leaf = new object();
        tree.Attach(parent, child);
        tree.Attach(parent, child);
        tree.Attach(child, leaf);
        Assert.Equal([parent, child, leaf], tree.CollectSubtree(parent));
        tree.Attach(other, child);
        Assert.Equal([parent], tree.CollectSubtree(parent));
        Assert.Same(other, tree.ParentOf(child));
        tree.Detach(child);
        Assert.Null(tree.ParentOf(child));
        Assert.Equal([child, leaf], tree.CollectSubtree(child));
        tree.Attach(other, child);
        Assert.Single(tree.DetachChildren(other)!);
        Assert.Null(tree.ParentOf(child));
        Assert.Same(child, tree.ParentOf(leaf));
        Assert.Null(tree.DetachChildren(other));
    }

    [Fact]
    public void DirectDispose_ReleasesEmptyFullScreenHost()
    {
        var content = new GComponent();
        var root = UIRuntime.AddToFullScreenRoot(content);
        try
        {
            content.Dispose();
            Assert.False(UIRuntime.IsFullScreenContent(content));
            Assert.True(root.Disposed);
            Assert.DoesNotContain(root, UIRuntime.GetTopLevelObjectsSnapshot());
        }
        finally
        {
            UIRuntime.RemoveFromRoot(root, dispose: true);
        }
    }

    [Fact]
    public void DirectDispose_DropsContentReferenceButKeepsSibling()
    {
        var content = new GComponent();
        var root = UIRuntime.AddToFullScreenRoot(content);
        try
        {
            var sibling = root.AddChild(new GObject());
            content.Dispose();
            Assert.False(UIRuntime.IsFullScreenContent(content));
            Assert.Null(root.Content);
            Assert.False(sibling.Disposed);
            Assert.Same(root, sibling.Parent);
            Assert.Contains(root, UIRuntime.GetTopLevelObjectsSnapshot());
        }
        finally
        {
            UIRuntime.RemoveFromRoot(root, dispose: true);
        }
    }

    [Fact]
    public void DirectDispose_DoesNotKeepStageObjectsAlive()
    {
        var reference = CreateDisposedStageObject();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(reference.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference CreateDisposedStageObject()
    {
        var obj = new GComponent { NativeObject = new object() };
        UIRuntime.AddToRoot(obj);
        obj.Dispose();
        return new WeakReference(obj);
    }

    [Fact]
    public void Dispose_UnsubscribesRelationsFromLongLivedTarget()
    {
        var owner = new GObject();
        var target = new GObject();
        owner.InitRelations();
        owner.Relations!.Add(target, RelationType.Width);
        Assert.True(target.HasEventListener("onSizeChanged"));
        owner.Dispose();
        Assert.False(target.HasEventListener("onSizeChanged"));
        Assert.False(target.HasEventListener("onPositionChanged"));
        target.Width = 100;
        Assert.Equal(0, owner.Width);
    }

    private class NativeRecorder : DispatchProxy
    {
        public List<(object Native, int Z)> Order { get; } = [];
        public Dictionary<object, object> Parents { get; } = [];
        public List<object> Disposed { get; } = [];
        public List<string> TextWrites { get; } = [];
        public string? LastText { get; private set; }
        public bool ScrollEnabled { get; private set; }
        public int ScrollWrites { get; private set; }
        public Action<float>? ScrollChanged;
        public Action<float, float>? Press, Move;
        public Action? Release;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            switch (targetMethod.Name)
            {
                case nameof(ISCEAdapter.CreatePanel):
                case nameof(ISCEAdapter.CreateLabel):
                    return new object();
                case nameof(ISCEAdapter.GetScreenSize):
                    return new System.Drawing.SizeF(1136, 640);
                case nameof(ISCEAdapter.SetText):
                    LastText = (string)args![1]!;
                    goto case nameof(ISCEAdapter.SetTextColor);
                case nameof(ISCEAdapter.SetTextColor):
                case nameof(ISCEAdapter.SetFontSize):
                case nameof(ISCEAdapter.SetFontName):
                case nameof(ISCEAdapter.SetBold):
                case nameof(ISCEAdapter.SetItalic):
                case nameof(ISCEAdapter.SetTextAlign):
                case nameof(ISCEAdapter.SetTextVerticalAlign):
                    TextWrites.Add(targetMethod.Name);
                    break;
                case nameof(ISCEAdapter.OnScrollChanged):
                    ScrollChanged = (Action<float>)args![1]!;
                    break;
                case nameof(ISCEAdapter.SetScrollValue):
                    ScrollWrites++;
                    break;
                case nameof(ISCEAdapter.ConfigureScrollable):
                    ScrollEnabled = (bool)args![1]!;
                    break;
                case nameof(ISCEAdapter.OnPointerPressWithPosition):
                    Press = (Action<float, float>)args![1]!;
                    break;
                case nameof(ISCEAdapter.OnPointerCapturedMove):
                    Move = (Action<float, float>)args![1]!;
                    break;
                case nameof(ISCEAdapter.OnPointerRelease):
                    Release = (Action)args![1]!;
                    break;
                case nameof(ISCEAdapter.AddChild):
                    Parents.Add(args![1]!, args[0]!);
                    break;
                case nameof(ISCEAdapter.RemoveChild):
                    Parents.Remove(args![1]!);
                    break;
                case nameof(ISCEAdapter.Dispose):
                    Disposed.Add(args![0]!);
                    goto case nameof(ISCEAdapter.RemoveFromParent);
                case nameof(ISCEAdapter.RemoveFromParent):
                    Parents.Remove(args![0]!);
                    break;
                case nameof(ISCEAdapter.SetZIndex):
                    Order.Add((args![0]!, (int)args[1]!));
                    break;
            }
            return targetMethod.ReturnType == typeof(bool) ? false : null;
        }
    }
}
