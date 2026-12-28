#if CLIENT
using System.Drawing;
using FairyGUI;
using FairyGUI.Utils;

namespace FairyGUI;

public delegate void PlayCompleteCallback();

public class Transition
{
    public string Name { get; set; } = "";
    public GComponent? Owner { get; set; }

    private readonly List<TransitionItem> _items = new();
    private int _totalTimes;
    private GTweener? _clock;
    private Action<GTweener>? _advanceCallback, _endCallback;
    private int _revision;
    private float _lastTime;
    private bool _hasInfiniteTrack;
    private bool _hasNestedTracks;
    private bool _resolving;
    private TransitionItem? _driver;
    private bool _playing;
    private bool _paused;
    private float _ownerBaseX;
    private float _ownerBaseY;
    private PlayCompleteCallback? _onComplete;
    private bool _reversed;
    private float _totalDuration;
    private bool _autoPlay;
    private int _autoPlayTimes = 1;
    private float _autoPlayDelay;
    private float _timeScale = 1;
    private int _decodeDiagLogCount;
    private int _relationDiagLogCount;
    private const int DecodeDiagLogLimit = 24;
    private const int RelationDiagLogLimit = 64;

    public bool Playing => _playing;
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            if (_clock != null) _clock.Paused = value;
        }
    }

    public float TimeScale
    {
        get => _timeScale;
        set
        {
            _timeScale = value;
            _clock?.SetTimeScale(value);
        }
    }

    public void ChangePlayTimes(int value)
    {
        _totalTimes = value;
    }

    public void Play(PlayCompleteCallback? onComplete = null, int times = 1, float delay = 0) =>
        PlayInternal(times, delay, onComplete, false);

    public void PlayReverse(PlayCompleteCallback? onComplete = null, int times = 1, float delay = 0) =>
        PlayInternal(times, delay, onComplete, true);

    // 示例面板依赖结束回调恢复按钮，无限轨道在预览时只展示一个时间轴周期。
    internal void PlayPreview(PlayCompleteCallback onComplete) =>
        PlayInternal(1, 0, onComplete, false, preview: true);

    private void PlayInternal(int times, float delay, PlayCompleteCallback? onComplete, bool reversed, bool preview = false)
    {
        Stop(false);
        // 同一组件的后续动效在 Setup 期间可能还未注册，因此播放时才解析引用。
        if (_hasNestedTracks) ResolveTimeline();
        _revision++;
        _totalTimes = times;
        _reversed = reversed;
        _playing = true;
        _paused = false;
        _onComplete = onComplete;
        _ownerBaseX = Owner?.X ?? 0;
        _ownerBaseY = Owner?.Y ?? 0;
        StartCycle(Math.Max(0, delay), preview);
    }

    private void StartCycle(float delay, bool preview = false)
    {
        _lastTime = -1;
        if (delay == 0 && _totalDuration == 0)
        {
            // 空动效和纯即时动作没有可推进的时间，不能递归重播。
            int revision = _revision;
            ApplyFrame(0);
            if (revision == _revision) Finish(true);
            return;
        }

        // 整段动效只持有一个时钟，延迟、暂停和取消不会遗漏单独的动作。
        _clock = GTween.To(0, 1, _hasInfiniteTrack && !preview ? float.PositiveInfinity : _totalDuration)
            .SetTarget(this).SetDelay(delay).SetTimeScale(_timeScale).SetEase(EaseType.Linear)
            .OnUpdate(_advanceCallback ??= Advance).OnComplete(_endCallback ??= OnClockEnd);
        _clock.Paused = _paused;
        if (delay == 0) ApplyFrame(0);
    }

    private void Advance(GTweener clock)
    {
        if (!ReferenceEquals(clock, _clock)) return;
        ApplyFrame(clock.ElapsedTime, clock.Killed || clock.ElapsedTime >= clock.Duration);
    }

    private void OnClockEnd(GTweener clock)
    {
        if (!ReferenceEquals(clock, _clock)) return;
        _clock = null;
        if (_lastTime < clock.Duration)
        {
            Finish(false);
            return;
        }

        if (_totalDuration > 0 && (_totalTimes < 0 || --_totalTimes > 0))
            StartCycle(0);
        else
            Finish(true);
    }

    private void ApplyFrame(float time, bool complete = false)
    {
        int revision = _revision;
        float previous = _lastTime;
        _lastTime = time;
        for (int i = 0; i < _items.Count && revision == _revision; i++)
        {
            var item = _items[_reversed ? _items.Count - 1 - i : i];
            if (item.Target == null || item.Target.Disposed) continue;

            var config = item.TweenConfig;
            float start = _reversed ? _totalDuration - (item.Time + item.Duration) : item.Time;
            // 无限轨道在正播终点仍在运行，反播时应立即参与，而不是等到最后一个周期。
            if (_reversed && item.Infinite) start = 0;
            if (!complete && time < start) continue;
            if (!item.Infinite && previous >= start + item.Duration) continue;

            if (item.Type == TransitionActionType.Transition)
            {
                ApplyNested(item, time - start, previous < start, complete);
                continue;
            }

            if (previous < start)
            {
                item.InitialX = item.Target.X;
                item.InitialY = item.Target.Y;
            }

            float ratio = 1;
            if (config != null)
            {
                ratio = complete
                    ? (config.Yoyo && config.Repeat > 0 && (config.Repeat & 1) != 0 ? 0 : 1)
                    : GTweener.Progress(time - start, config.Duration, config.EaseType, config.Repeat, config.Yoyo, out _);
                if (_reversed) ratio = 1 - ratio;
            }
            ApplyValue(item, ratio);
        }
    }

    private void ApplyNested(TransitionItem item, float elapsed, bool entering, bool complete)
    {
        var child = item.Nested;
        if (child == null || child.Owner == null) return;
        // 停止标记已在 ResolveTimeline 中截断所属轨道，不能再停止后来独立播放的动效。
        if (item.StartValue.I == 0) return;

        if (entering)
        {
            child.Stop(false);
            child._revision++;
            child._driver = item;
            child._playing = true;
            child._reversed = _reversed;
            child._ownerBaseX = child.Owner.X;
            child._ownerBaseY = child.Owner.Y;
            child._lastTime = -1;
            item.Iteration = 0;
        }

        // 子动效独立重播或停止后，父时间轴不再改写其状态。
        if (child._driver != item) return;
        bool ended = complete || (!item.Infinite && elapsed >= item.Duration);
        // 一帧跨过停止标记时，保留标记处的值，而不是把子动画强制推进到终点。
        bool finishAtEnd = ended && !item.NestedClipped;
        if (ended && item.NestedClipped) elapsed = item.Duration;
        float duration = child._totalDuration;
        if (!child._hasInfiniteTrack && duration > 0)
        {
            int iteration = finishAtEnd ? Math.Max(0, item.StartValue.I - 1) : (int)(elapsed / duration);
            if (iteration != item.Iteration)
            {
                item.Iteration = iteration;
                child._lastTime = -1;
            }
            elapsed = finishAtEnd ? duration : elapsed - iteration * duration;
        }
        // 使用父级已经扣除延迟、应用倍速的时间，避免再次注册时钟或丢掉跨帧余量。
        child.ApplyFrame(elapsed, finishAtEnd);
        if (ended && child._driver == item) child.Finish(false);
    }

    private void ApplyValue(TransitionItem item, float ratio)
    {
        var target = item.Target!;
        var start = item.StartValue;
        // 非缓动动作在二进制中只有一个值，存放在起始块。
        var end = item.TweenConfig == null ? start : item.EndValue;
        float x = start.X + (end.X - start.X) * ratio;
        float y = start.Y + (end.Y - start.Y) * ratio;
        switch (item.Type)
        {
            case TransitionActionType.XY:
                // 容器自身的坐标相对于本次播放的起点，未指定的轴不覆盖当前布局。
                bool owner = ReferenceEquals(target, Owner);
                float baseX = owner ? _ownerBaseX : 0;
                float baseY = owner ? _ownerBaseY : 0;
                float sx = start.B1 ? baseX + start.X * (start.B3 && !owner ? Owner!.Width : 1) : item.InitialX;
                float sy = start.B2 ? baseY + start.Y * (start.B3 && !owner ? Owner!.Height : 1) : item.InitialY;
                if (item.TweenConfig?.Path is { } path)
                {
                    var offset = path.GetPoint(ratio);
                    target.SetXY(sx + offset.X, sy + offset.Y);
                    break;
                }
                float ex = end.B1 ? baseX + end.X * (end.B3 && !owner ? Owner!.Width : 1) : sx;
                float ey = end.B2 ? baseY + end.Y * (end.B3 && !owner ? Owner!.Height : 1) : sy;
                target.SetXY(start.B1 || end.B1 ? sx + (ex - sx) * ratio : target.X,
                    start.B2 || end.B2 ? sy + (ey - sy) * ratio : target.Y);
                break;
            case TransitionActionType.Size:
                target.SetSize(start.B1 || end.B1 ? x : target.Width, start.B2 || end.B2 ? y : target.Height);
                break;
            case TransitionActionType.Scale:
                target.SetScale(x, y);
                break;
            case TransitionActionType.Alpha:
                target.Alpha = x;
                break;
            case TransitionActionType.Rotation:
                target.Rotation = x;
                break;
            case TransitionActionType.Visible:
                target.Visible = end.B1;
                break;
            case TransitionActionType.Color:
                if (target is IColorGear cg)
                {
                    var from = start.C;
                    var to = end.C;
                    int Channel(int a, int b) => Math.Clamp((int)(a + (b - a) * ratio), 0, 255);
                    cg.Color = Color.FromArgb(Channel(from.A, to.A), Channel(from.R, to.R),
                        Channel(from.G, to.G), Channel(from.B, to.B));
                }
                break;
            case TransitionActionType.Animation:
                if (target is GMovieClip clip)
                {
                    if (start.X >= 0) clip.Frame = (int)start.X;
                    clip.Playing = start.B1;
                }
                break;
            case TransitionActionType.Pivot:
                target.SetPivot(x, y, target.PivotAsAnchor);
                break;
            case TransitionActionType.Text:
                target.Text = end.S;
                break;
            case TransitionActionType.Icon:
                target.Icon = end.S;
                break;
        }
    }

    public void Stop(bool setToComplete = true, bool processCallback = false)
    {
        if (!_playing) return;
        int revision = ++_revision;
        var clock = _clock;
        _clock = null;
        clock?.Kill();
        var callback = _onComplete;
        _playing = false;
        _onComplete = null;
        if (setToComplete) ApplyFrame(_totalDuration, true);
        if (revision == _revision) Finish(false);
        if (processCallback) callback?.Invoke();
    }

    private void Finish(bool notify)
    {
        var callback = _onComplete;
        _onComplete = null;
        _playing = false;
        _paused = false;
        _driver = null;
        if (_hasNestedTracks)
        {
            foreach (var item in _items)
                if (item.Nested?._driver == item) item.Nested.Stop(false);
        }
        if (notify) callback?.Invoke();
    }

    internal void UpdateFromRelations(GObject target, float dx, float dy)
    {
        if (_items.Count == 0 || target == null)
        {
            return;
        }

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.Type != TransitionActionType.XY || !ReferenceEquals(item.Target, target))
            {
                continue;
            }

            if (item.TweenConfig != null)
            {
                var appliedStart = false;
                var appliedEnd = false;
                if (!item.StartValue.B3)
                {
                    item.StartValue.X += dx;
                    item.StartValue.Y += dy;
                    appliedStart = true;
                }

                if (!item.EndValue.B3)
                {
                    item.EndValue.X += dx;
                    item.EndValue.Y += dy;
                    appliedEnd = true;
                }

                EmitRelationDiag(target, dx, dy, appliedStart, appliedEnd);
            }
            else if (!item.StartValue.B3)
            {
                item.StartValue.X += dx;
                item.StartValue.Y += dy;
                EmitRelationDiag(target, dx, dy, true, false);
            }
            else
            {
                EmitRelationDiag(target, dx, dy, false, false);
            }
        }
    }

    public void SetValue(string label, params object[] aParams)
    {
        foreach (var item in _items)
        {
            if (item.Label == label || item.Label2 == label)
            {
                if (aParams.Length == 0) continue;
                var value = item.TweenConfig != null && item.Label2 == label ? item.EndValue : item.StartValue;
                switch (item.Type)
                {
                    case TransitionActionType.XY:
                    case TransitionActionType.Size:
                    case TransitionActionType.Scale:
                    case TransitionActionType.Pivot:
                    case TransitionActionType.Skew:
                        if (aParams.Length < 2) break;
                        value.X = Convert.ToSingle(aParams[0]);
                        value.Y = Convert.ToSingle(aParams[1]);
                        value.B1 = value.B2 = true;
                        break;
                    case TransitionActionType.Alpha:
                    case TransitionActionType.Rotation:
                        value.X = Convert.ToSingle(aParams[0]);
                        break;
                    case TransitionActionType.Color:
                        if (aParams[0] is Color c) value.C = c;
                        break;
                    case TransitionActionType.Visible:
                        value.B1 = Convert.ToBoolean(aParams[0]);
                        break;
                    case TransitionActionType.Text:
                    case TransitionActionType.Icon:
                        value.S = aParams[0]?.ToString();
                        break;
                }
            }
        }
    }

    public void Setup(ByteBuffer buffer)
    {
        Stop(false);
        Name = buffer.ReadS() ?? "";
        _ = buffer.ReadInt();
        _autoPlay = buffer.ReadBool();
        _autoPlayTimes = buffer.ReadInt();
        _autoPlayDelay = buffer.ReadFloat();

        int cnt = buffer.ReadShort();
        _items.Clear();
        _hasNestedTracks = false;
        for (int i = 0; i < cnt; i++)
        {
            int dataLen = buffer.ReadShort();
            int curPos = buffer.Position;
            var item = new TransitionItem();
            item.TweenConfig = null;

            if (buffer.Seek(curPos, 0))
            {
                item.Type = (TransitionActionType)buffer.ReadByte();
                item.Time = buffer.ReadFloat();
                int targetId = buffer.ReadShort();
                if (targetId < 0)
                {
                    item.Target = Owner;
                }
                else
                {
                    item.Target = Owner?.GetChildAt(targetId);
                }

                item.Label = buffer.ReadS();
                var hasTween = buffer.ReadBool();
                if (hasTween)
                {
                    if (buffer.Seek(curPos, 1))
                    {
                        item.TweenConfig = new TweenConfig
                        {
                            Duration = buffer.ReadFloat(),
                            EaseType = (EaseType)buffer.ReadByte()
                        };
                        item.TweenConfig.Repeat = buffer.ReadInt();
                        item.TweenConfig.Yoyo = buffer.ReadBool();
                        item.Label2 = buffer.ReadS();
                    }

                    if (buffer.Seek(curPos, 2))
                    {
                        DecodeTransitionValue(item.Type, buffer, item.StartValue);
                    }

                    if (buffer.Seek(curPos, 3))
                    {
                        DecodeTransitionValue(item.Type, buffer, item.EndValue);
                        if (buffer.Version >= 2 && item.Type == TransitionActionType.XY && item.TweenConfig != null)
                            item.TweenConfig.Path = TransitionPath.Read(buffer, curPos + dataLen);
                    }
                }
                else if (buffer.Seek(curPos, 2))
                {
                    DecodeTransitionValue(item.Type, buffer, item.StartValue);
                }

                EmitDecodeDiag(item, buffer.Version);
            }

            _items.Add(item);
            if (item.Type == TransitionActionType.Transition) _hasNestedTracks = true;
            buffer.Position = curPos + dataLen;
        }

        if (!_hasNestedTracks) ResolveTimeline();
    }

    private void ResolveTimeline()
    {
        _resolving = true;
        try
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item.Type != TransitionActionType.Transition) continue;
                item.Nested = null;
                item.NestedDuration = 0;
                item.NestedInfinite = false;
                item.NestedClipped = false;
                if (item.Target is not GComponent target || item.StartValue.S is not string name) continue;
                var child = target.GetTransition(name);
                // 跳过当前解析栈上的引用，避免自引用或 A→B→A 递归。
                if (child == null || child._resolving || child.Owner == null) continue;
                item.Nested = child;
                if (item.StartValue.I == 0)
                {
                    // 同一子动效的停止标记也限定父时间轴的持续时间。
                    for (int j = i - 1; j >= 0; j--)
                    {
                        var start = _items[j];
                        if (start.Nested != child) continue;
                        float limit = Math.Max(0, item.Time - start.Time);
                        if (start.NestedInfinite || start.NestedDuration > limit)
                        {
                            start.NestedDuration = limit;
                            start.NestedClipped = true;
                        }
                        start.NestedInfinite = false;
                        break;
                    }
                    continue;
                }
                if (child._hasNestedTracks) child.ResolveTimeline();
                item.NestedDuration = child._totalDuration * Math.Max(1, item.StartValue.I);
                item.NestedInfinite = child._totalDuration > 0 && (item.StartValue.I < 0 || child._hasInfiniteTrack);
            }
        }
        finally
        {
            _resolving = false;
        }

        _totalDuration = 0;
        _hasInfiniteTrack = false;
        foreach (var item in _items)
        {
            if (item.Target == null) continue;
            if (item.Infinite) _hasInfiniteTrack = true;
            _totalDuration = Math.Max(_totalDuration, item.Time + item.Duration);
        }
    }

    public void Dispose()
    {
        Stop(false);
        _items.Clear();
        Owner = null;
    }

    private static void DecodeTransitionValue(TransitionActionType type, ByteBuffer buffer, TransitionValue value)
    {
        switch (type)
        {
            case TransitionActionType.XY:
            case TransitionActionType.Size:
            case TransitionActionType.Pivot:
            case TransitionActionType.Skew:
                value.B1 = buffer.ReadBool();
                value.B2 = buffer.ReadBool();
                value.X = buffer.ReadFloat();
                value.Y = buffer.ReadFloat();
                if (buffer.Version >= 2 && type == TransitionActionType.XY)
                {
                    value.B3 = buffer.ReadBool();
                }
                break;

            case TransitionActionType.Scale:
                value.X = buffer.ReadFloat();
                value.Y = buffer.ReadFloat();
                break;

            case TransitionActionType.Alpha:
            case TransitionActionType.Rotation:
                value.X = buffer.ReadFloat();
                break;

            case TransitionActionType.Color:
                value.C = buffer.ReadColor();
                break;

            case TransitionActionType.Animation:
                value.B1 = buffer.ReadBool();
                value.X = buffer.ReadInt();
                break;

            case TransitionActionType.Visible:
                value.B1 = buffer.ReadBool();
                break;

            case TransitionActionType.Sound:
                value.S = buffer.ReadS();
                value.X = buffer.ReadFloat();
                break;

            case TransitionActionType.Transition:
                value.S = buffer.ReadS();
                value.I = buffer.ReadInt();
                break;

            case TransitionActionType.Shake:
                value.X = buffer.ReadFloat();
                value.Y = buffer.ReadFloat();
                break;

            case TransitionActionType.ColorFilter:
                value.X = buffer.ReadFloat();
                value.Y = buffer.ReadFloat();
                value.Z = buffer.ReadFloat();
                value.W = buffer.ReadFloat();
                break;

            case TransitionActionType.Text:
            case TransitionActionType.Icon:
                value.S = buffer.ReadS();
                break;
        }
    }

    [System.Diagnostics.Conditional("FGUI_TRACE_COMPONENTS")]
    private void EmitDecodeDiag(TransitionItem item, int version)
    {
        if (_decodeDiagLogCount >= DecodeDiagLogLimit)
        {
            return;
        }

        _decodeDiagLogCount++;
        Game.Logger.LogInformation(
            "[FGUI][T11][DECODE] idx={Idx} type={Type} hasTween={HasTween} startB3={StartB3} endB3={EndB3} version={Version} label={Label} endLabel={EndLabel}",
            _decodeDiagLogCount,
            item.Type,
            item.TweenConfig != null,
            item.StartValue.B3,
            item.EndValue.B3,
            version,
            item.Label ?? string.Empty,
            item.Label2 ?? string.Empty);
    }

    [System.Diagnostics.Conditional("FGUI_TRACE_COMPONENTS")]
    private void EmitRelationDiag(GObject target, float dx, float dy, bool appliedStart, bool appliedEnd)
    {
        if (_relationDiagLogCount >= RelationDiagLogLimit)
        {
            return;
        }

        _relationDiagLogCount++;
        Game.Logger.LogInformation(
            "[FGUI][T11][REL] idx={Idx} target={Target} dx={Dx} dy={Dy} appliedStart={AppliedStart} appliedEnd={AppliedEnd}",
            _relationDiagLogCount,
            target.Name,
            dx,
            dy,
            appliedStart,
            appliedEnd);
    }
}

class TransitionValue
{
    public float X, Y, Z, W;
    public bool B1, B2, B3, B4;
    public Color C = Color.White;
    public string? S;
    public int I;
}

class TweenConfig
{
    public float Duration;
    public EaseType EaseType = EaseType.QuadOut;
    public int Repeat;
    public bool Yoyo;
    public TransitionPath? Path;
}

class TransitionItem
{
    public float Time;
    public float InitialX, InitialY;
    public Transition? Nested;
    public float NestedDuration;
    public bool NestedInfinite;
    public bool NestedClipped;
    public int Iteration;
    public bool Infinite => NestedInfinite || TweenConfig is { Repeat: < 0, Duration: > 0 };
    public float Duration => TweenConfig == null ? NestedDuration : TweenConfig.Duration * (Math.Max(0, TweenConfig.Repeat) + 1f);
    public GObject? Target;
    public TransitionActionType Type;
    public TweenConfig? TweenConfig;
    public string? Label;
    public string? Label2;
    public TransitionValue StartValue = new();
    public TransitionValue EndValue = new();
}
#endif

