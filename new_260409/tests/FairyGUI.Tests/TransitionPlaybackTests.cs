using FairyGUI.Render;
using FairyGUI.Utils;
using Xunit;

namespace FairyGUI.Tests;

[Collection("FGUI runtime")]
public class TransitionPlaybackTests : IDisposable
{
    private readonly ISCEAdapter? _previous = UIRuntime.Adapter;
    private sealed class Host : GComponent
    {
        public void Register(Transition transition) => _transitions.Add(transition);
    }

    private readonly Host _owner = new();
    private readonly GObject _child = new();

    public TransitionPlaybackTests()
    {
        UIRuntime.Adapter = null;
        _owner.AddChild(_child);
    }

    public void Dispose()
    {
        GTween.KillAll();
        GTween.Update(0);
        _owner.Dispose();
        UIRuntime.Adapter = _previous;
    }

    [Fact]
    public void CubicPath_FollowsControlPointsAndReversesFromTheEnd()
    {
        var transition = Decode(PathMove(
            (2, [0, 0, 0, 100, 100, 100]), (3, [100, 0])));
        transition.Play();
        GTween.Update(0.5f);
        Assert.Equal(60, _child.X, 2);
        Assert.Equal(95, _child.Y, 2);
        GTween.Update(0.5f);
        Assert.Equal(110, _child.X);
        transition.PlayReverse();
        Assert.Equal(110, _child.X);
        GTween.Update(1);
        Assert.Equal(10, _child.X);
        Assert.Equal(20, _child.Y);
    }

    [Fact]
    public void QuadraticAndSplinePaths_FollowTheirCurves()
    {
        var quadratic = Decode(PathMove((1, [0, 0, 50, 100]), (3, [100, 0])));
        quadratic.Play();
        GTween.Update(0.5f);
        Assert.Equal(70, _child.Y, 2);
        quadratic.Stop(false);

        var spline = Decode(PathMove((0, [0, 0]), (0, [100, 100]), (0, [200, 100]), (3, [300, 0])));
        spline.Play();
        GTween.Update(0.5f);
        Assert.Equal(160, _child.X, 2);
        Assert.Equal(132.5f, _child.Y, 2);
    }

    [Fact]
    public void Path_SplitsTimeByDistanceAndSkipsZeroLengthSegments()
    {
        var transition = Decode(PathMove((3, [0, 0]), (3, [25, 0]), (3, [25, 0]), (3, [25, 75])));
        transition.Play();
        GTween.Update(0.5f);
        Assert.Equal(35, _child.X, 3);
        Assert.Equal(45, _child.Y, 3);
    }

    [Fact]
    public void InvalidPath_DoesNotConsumeTheNextItem()
    {
        var transition = Decode(PathMove((2, [0, 0]), (3, [100, 0])), Visible(0.5f, false));
        transition.Play();
        GTween.Update(0.5f);
        Assert.Equal(60, _child.X);
        Assert.False(_child.Visible);
    }

    [Fact]
    public void NestedTimeline_UsesParentTimeAndWaitsForAllChildCycles()
    {
        var parent = Decode(Nested(0.5f, times: 2));
        var child = RegisterChild(Move(0, 0, 100));
        int completed = 0;
        parent.Play(() => completed++);
        GTween.Update(0.25f);
        Assert.False(child.Playing);
        GTween.Update(0.5f);
        Assert.True(child.Playing);
        Assert.Equal(25, _child.X);
        parent.Paused = true;
        GTween.Update(2);
        Assert.Equal(25, _child.X);
        parent.Paused = false;
        parent.TimeScale = 2;
        GTween.Update(0.625f);
        Assert.Equal(50, _child.X);
        Assert.True(parent.Playing);
        GTween.Update(0.25f);
        Assert.Equal(100, _child.X);
        Assert.False(child.Playing);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void NestedTimeline_ReverseStopAndIndependentReplayHaveSeparateOwnership()
    {
        var child = RegisterChild(Move(0, 0, 100));
        var parent = Decode(Nested(0));
        parent.PlayReverse();
        GTween.Update(0.25f);
        Assert.Equal(75, _child.X);
        parent.Stop(false);
        Assert.False(child.Playing);
        parent.Play();
        child.Play();
        parent.Dispose();
        GTween.Update(0.5f);
        Assert.True(child.Playing);
        Assert.Equal(50, _child.X);
    }

    [Fact]
    public void NestedLoop_StopsAtExplicitMarkerAndCannotOutlivePreview()
    {
        var child = RegisterChild(Move(0, 0, 100, repeat: -1));
        var parent = Decode(Nested(0), Nested(1.5f, times: 0));
        parent.Play();
        GTween.Update(1.25f);
        Assert.Equal(25, _child.X);
        GTween.Update(0.25f);
        Assert.False(child.Playing);
        Assert.False(parent.Playing);
        Assert.Equal(50, _child.X);
        var preview = Decode(Nested(0));
        preview.PlayPreview(() => { });
        Assert.True(child.Playing);
        GTween.Update(2);
        Assert.False(child.Playing);
        Assert.False(preview.Playing);
    }

    [Fact]
    public void NestedStopMarker_ClampsALargeTickToTheMarkerInsteadOfTheEnd()
    {
        var child = RegisterChild(Move(0, 0, 100));
        var parent = Decode(Nested(0), Nested(0.25f, times: 0));
        parent.Play();
        GTween.Update(2);
        Assert.False(child.Playing);
        Assert.False(parent.Playing);
        Assert.Equal(25, _child.X);
    }

    [Fact]
    public void ReverseTimeline_InfiniteChildIsActiveAtTheOuterEndpoint()
    {
        var child = RegisterChild(Move(0, 0, 100, repeat: -1));
        var parent = Decode(Nested(0), Visible(5, true));
        parent.PlayReverse();
        Assert.True(child.Playing);
        GTween.Update(0.25f);
        Assert.Equal(75, _child.X);
        parent.Stop(false);
        Assert.False(child.Playing);
    }

    [Fact]
    public void NestedStopMarker_DoesNotStopAnIndependentReplay()
    {
        var child = RegisterChild(Move(0, 0, 100, repeat: -1));
        var parent = Decode(Nested(0), Nested(1, times: 0));
        parent.Play();
        GTween.Update(0.5f);
        child.Play();
        GTween.Update(0.5f);
        Assert.True(child.Playing);
        Assert.Equal(50, _child.X);
    }

    [Fact]
    public void PathAndNestedTimeline_ReplayAndSampleWithoutAllocating()
    {
        RegisterChild(PathMove((2, [0, 0, 0, 100, 100, 100]), (3, [100, 0])));
        var parent = Decode(Nested(0));
        for (int i = 0; i < 2; i++)
        {
            parent.Play();
            GTween.Update(1);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            parent.Play();
            for (int tick = 0; tick < 16; tick++) GTween.Update(1f / 16);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void NestedCycle_IsIgnoredWithoutSkippingOtherTracks()
    {
        var parent = Decode(Nested(0), Move(0, 0, 100));
        _owner.Register(parent);
        RegisterChild(Nested(0, nameIndex: 0));
        parent.Play();
        GTween.Update(1);
        Assert.False(parent.Playing);
        Assert.Equal(100, _child.X);
    }

    private Transition RegisterChild(params byte[][] items)
    {
        var child = Decode(items);
        child.Name = "nested";
        _owner.Register(child);
        return child;
    }

    private static byte[] Nested(float time, int times = 1, ushort nameIndex = 1) =>
        Item(TransitionActionType.Transition, time, [.. BitConverter.GetBytes(nameIndex), .. BitConverter.GetBytes(times)], target: -1);

    private static byte[] PathMove(params (byte Kind, float[] Values)[] points)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write((byte)1);
        writer.Write((byte)1);
        writer.Write(110f);
        writer.Write(20f);
        writer.Write(false);
        writer.Write(points.Length);
        foreach (var point in points)
        {
            writer.Write(point.Kind);
            foreach (float coordinate in point.Values) writer.Write(coordinate);
        }
        return Item(TransitionActionType.XY, 0,
            [1, 1, .. BitConverter.GetBytes(10f), .. BitConverter.GetBytes(20f), 0], data.ToArray());
    }

    [Fact]
    public void DisposeBeforeDelay_DoesNotAccessClearedItems()
    {
        var transition = Decode(Visible(0, false));
        transition.Play(delay: 1);
        transition.Dispose();
        GTween.Update(2);
        Assert.True(_child.Visible);
        Assert.False(transition.Playing);
    }

    [Fact]
    public void Replay_DiscardsDelayedActionsFromPreviousRun()
    {
        int completed = 0;
        var transition = Decode(Visible(1, false));
        transition.Play(() => completed++);
        GTween.Update(0.75f);
        transition.Play(() => completed++);
        GTween.Update(0.25f);
        Assert.True(_child.Visible);
        Assert.True(transition.Playing);
        Assert.Equal(0, completed);
        GTween.Update(0.75f);
        Assert.False(_child.Visible);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void InstantTrack_UsesDecodedValueAndCompletesWithoutATick()
    {
        int completed = 0;
        _child.Visible = false;
        var transition = Decode(Visible(0, true));
        transition.Play(() => completed++);
        Assert.True(_child.Visible);
        Assert.False(transition.Playing);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void PauseAndSpeed_IncludeInitialDelayAndRespectUnspecifiedAxis()
    {
        _child.Y = 42;
        var transition = Decode(Move(0, 0, 100));
        transition.Play(delay: 0.5f);
        transition.Paused = true;
        GTween.Update(2);
        Assert.Equal(0, _child.X);
        transition.Paused = false;
        transition.TimeScale = 2;
        GTween.Update(0.5f);
        Assert.Equal(50, _child.X);
        Assert.Equal(42, _child.Y);
        transition.Stop(false);
        GTween.Update(2);
        Assert.Equal(50, _child.X);
    }

    [Fact]
    public void ReverseAndStop_ApplyCorrectEndpointOnlyOnce()
    {
        int completed = 0;
        var transition = Decode(Move(0, 10, 110));
        transition.PlayReverse(() => completed++);
        GTween.Update(0.25f);
        Assert.Equal(85, _child.X);
        transition.Stop(true, true);
        transition.Stop(true, true);
        Assert.Equal(10, _child.X);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void RepeatAndYoyo_KeepExportedCountAndFinishAtStart()
    {
        var transition = Decode(Move(0, -29, -9, repeat: 11, yoyo: true));
        transition.Play();
        GTween.Update(1.25f);
        Assert.True(transition.Playing);
        Assert.Equal(-14, _child.X);
        GTween.Update(10.75f);
        Assert.Equal(-29, _child.X);
        Assert.False(transition.Playing);
    }

    [Fact]
    public void ExportedScale_ContainsTwoFloatsWithoutAxisFlags()
    {
        var transition = Decode(Item(TransitionActionType.Scale, 0,
            [.. BitConverter.GetBytes(1.5f), .. BitConverter.GetBytes(1.5f)],
            [.. BitConverter.GetBytes(1f), .. BitConverter.GetBytes(1f)]));
        transition.Play();
        GTween.Update(0.5f);
        Assert.Equal(1.25f, _child.ScaleX);
        Assert.Equal(1.25f, _child.ScaleY);
    }

    [Fact]
    public void ExportedAnimation_ReadsPlayingBeforeFrame()
    {
        _owner.RemoveChild(_child);
        var clip = new GMovieClip { Playing = false };
        _owner.AddChild(clip);
        Decode(Item(TransitionActionType.Animation, 0, [1, 0, 0, 0, 0])).Play();
        Assert.True(clip.Playing);
    }

    [Fact]
    public void RepeatedOwnerMovement_IsRelativeToOriginalPlacement()
    {
        _owner.SetXY(30, 60);
        var move = Move(0, 0, 100);
        move[15] = move[16] = 0xff;
        var transition = Decode(move);
        int completed = 0;
        transition.Play(() => completed++, times: 2);
        GTween.Update(1);
        GTween.Update(1);
        Assert.Equal(130, _owner.X);
        Assert.Equal(60, _owner.Y);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void LargeTick_AppliesSuccessiveSegmentsInTimelineOrder()
    {
        var transition = Decode(Move(0, 0, 100), Move(1, 100, 200));
        transition.Play();
        GTween.Update(1.5f);
        Assert.Equal(150, _child.X);
    }

    [Fact]
    public void ReplayingWarmTimeline_DoesNotAllocatePerActionOrPerCycle()
    {
        var transition = Decode(Visible(0.5f, false), Visible(1, true));
        for (int i = 0; i < 3; i++)
        {
            transition.Play();
            GTween.Update(1);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            transition.Play();
            GTween.Update(1);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Preview_EndsInfiniteTrackWithoutChangingSubsequentPlayback()
    {
        var transition = Decode(Move(0, 0, 100, repeat: -1));
        int completed = 0;
        transition.PlayPreview(() => completed++);
        GTween.Update(1);
        Assert.Equal(1, completed);
        Assert.False(transition.Playing);
        transition.Play();
        GTween.Update(1);
        Assert.True(transition.Playing);
        transition.Stop(false);
    }

    [Fact]
    public void InfiniteTrack_CanBeStoppedAndDoesNotInvokeCompletion()
    {
        var transition = Decode(Move(0, 0, 100, repeat: -1));
        int completed = 0;
        transition.Play(() => completed++);
        GTween.Update(3.5f);
        Assert.True(transition.Playing);
        Assert.Equal(50, _child.X);
        transition.Stop(false);
        GTween.Update(1);
        Assert.False(transition.Playing);
        Assert.Equal(0, completed);
    }

    [Fact]
    public void CompletionCanReplayWithoutBeingKilledByThePreviousRun()
    {
        var transition = Decode(Move(0, 0, 100));
        int completed = 0;
        transition.Play(() => transition.Play(() => completed++));
        GTween.Update(1);
        Assert.True(transition.Playing);
        GTween.Update(1);
        Assert.Equal(1, completed);
        Assert.False(transition.Playing);
    }

    // 按 FGUI 动效的分块格式构造最小包数据，连同解码路径一起验证。
    private Transition Decode(params byte[][] items)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write(0);
        writer.Write(false);
        writer.Write(1);
        writer.Write(0f);
        writer.Write((short)items.Length);
        foreach (var item in items)
        {
            writer.Write((short)item.Length);
            writer.Write(item);
        }
        var transition = new Transition { Owner = _owner };
        transition.Setup(new ByteBuffer(stream.ToArray()) { LittleEndian = true, Version = 2, StringTable = ["t0", "nested"] });
        return transition;
    }

    private static byte[] Visible(float time, bool visible) =>
        Item(TransitionActionType.Visible, time, [visible ? (byte)1 : (byte)0]);

    private static byte[] Move(float time, float start, float end, int repeat = 0, bool yoyo = false)
    {
        static byte[] Point(float x) => [1, 0, .. BitConverter.GetBytes(x), .. BitConverter.GetBytes(0f), 0];
        return Item(TransitionActionType.XY, time, Point(start), Point(end), repeat, yoyo);
    }

    private static byte[] Item(TransitionActionType type, float time, byte[] start, byte[]? end = null,
        int repeat = 0, bool yoyo = false, short target = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        bool tween = end != null;
        writer.Write((byte)4);
        writer.Write((byte)1);
        writer.Write((short)10);
        writer.Write((short)(tween ? 20 : 0));
        writer.Write((short)(tween ? 32 : 20));
        writer.Write((short)(tween ? 32 + start.Length : 0));
        writer.Write((byte)type);
        writer.Write(time);
        writer.Write(target);
        writer.Write((ushort)65534);
        writer.Write(tween);
        if (tween)
        {
            writer.Write(1f);
            writer.Write((byte)EaseType.Linear);
            writer.Write(repeat);
            writer.Write(yoyo);
            writer.Write((ushort)65534);
        }
        writer.Write(start);
        if (end != null) writer.Write(end);
        return stream.ToArray();
    }
}
