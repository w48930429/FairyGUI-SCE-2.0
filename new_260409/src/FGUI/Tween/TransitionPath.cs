#if CLIENT
using FairyGUI.Utils;
using Vector2 = System.Numerics.Vector2;

namespace FairyGUI;

/// <summary>FGUI 导出路径使用相对于动作起点的坐标，控制点属于出发节点。</summary>
internal sealed class TransitionPath
{
    private enum Curve : byte { Spline, Bezier, CubicBezier, Straight }
    private readonly record struct Node(Curve Kind, Vector2 Point, Vector2 Control1, Vector2 Control2);
    private const int SamplesPerSegment = 32;
    private readonly Node[] _nodes;
    private readonly float[] _lengths;

    public static TransitionPath? Read(ByteBuffer buffer, int itemEnd)
    {
        // 老版本和部分导出器不写路径。损坏的控制点不能越界读到下一条动作。
        if (itemEnd > buffer.Length || itemEnd - buffer.Position < 4) return null;
        int count = buffer.ReadInt();
        if (count < 2 || count > (itemEnd - buffer.Position) / 9) return null;
        var nodes = new Node[count];
        for (int i = 0; i < count; i++)
        {
            if (buffer.Position >= itemEnd) return null;
            var kind = (Curve)buffer.ReadByte();
            int controls = kind switch
            {
                Curve.Spline or Curve.Straight => 0,
                Curve.Bezier => 1,
                Curve.CubicBezier => 2,
                _ => -1
            };
            if (controls < 0 || itemEnd - buffer.Position < 8 * (1 + controls)) return null;
            var point = ReadPoint(buffer);
            var c1 = controls >= 1 ? ReadPoint(buffer) : default;
            var c2 = controls == 2 ? ReadPoint(buffer) : default;
            nodes[i] = new Node(kind, point, c1, c2);
        }
        var path = new TransitionPath(nodes);
        return float.IsFinite(path._lengths[^1]) && path._lengths[^1] > 0 ? path : null;
    }

    private static Vector2 ReadPoint(ByteBuffer buffer) => new(buffer.ReadFloat(), buffer.ReadFloat());

    private TransitionPath(Node[] nodes)
    {
        _nodes = nodes;
        // 只在解码时采样弧长。每帧二分定位后在原曲线上求值，不创建采样点集合。
        _lengths = new float[(nodes.Length - 1) * SamplesPerSegment + 1];
        Vector2 previous = nodes[0].Point;
        int sample = 0;
        for (int segment = 0; segment < nodes.Length - 1; segment++)
        {
            for (int step = 1; step <= SamplesPerSegment; step++)
            {
                var point = Evaluate(segment, (float)step / SamplesPerSegment);
                _lengths[sample + 1] = _lengths[sample] + Vector2.Distance(previous, point);
                sample++;
                previous = point;
            }
        }
    }

    public Vector2 GetPoint(float ratio)
    {
        if (ratio <= 0) return _nodes[0].Point;
        if (ratio >= 1) return _nodes[^1].Point;
        float distance = ratio * _lengths[^1];
        int low = 0, high = _lengths.Length - 1;
        while (high - low > 1)
        {
            int middle = low + (high - low) / 2;
            if (_lengths[middle] <= distance) low = middle;
            else high = middle;
        }
        float span = _lengths[high] - _lengths[low];
        float fraction = span > 0 ? (distance - _lengths[low]) / span : 0;
        return Evaluate(low / SamplesPerSegment, (low % SamplesPerSegment + fraction) / SamplesPerSegment);
    }

    private Vector2 Evaluate(int index, float t)
    {
        var node = _nodes[index];
        var next = _nodes[index + 1];
        var a = node.Point;
        var b = next.Point;
        float u = 1 - t;
        switch (node.Kind)
        {
            case Curve.Bezier:
                return u * u * a + 2 * u * t * node.Control1 + t * t * b;
            case Curve.CubicBezier:
                return u * u * u * a + 3 * u * u * t * node.Control1 +
                    3 * u * t * t * node.Control2 + t * t * t * b;
            case Curve.Spline:
                // Catmull-Rom：只在连续样条段之间共享切线。
                var p = index > 0 && _nodes[index - 1].Kind == Curve.Spline ? _nodes[index - 1].Point : a;
                var q = next.Kind == Curve.Spline && index + 2 < _nodes.Length ? _nodes[index + 2].Point : b;
                return 0.5f * (2 * a + (b - p) * t + (2 * p - 5 * a + 4 * b - q) * t * t +
                    (3 * (a - b) + q - p) * t * t * t);
            default:
                return Vector2.Lerp(a, b, t);
        }
    }
}
#endif
