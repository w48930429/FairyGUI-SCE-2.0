#if CLIENT
namespace FairyGUI;

/// <summary>变高单列的行坐标索引。刷新时测量一次，滚动时仅做二分查找。</summary>
internal sealed class VirtualRowLayout
{
    private readonly (float Top, float Height)[] _rows;

    public VirtualRowLayout(int count, Func<int, float> measure, float fallbackHeight, int gap)
    {
        _rows = new (float, float)[count];
        float top = 0;
        for (int i = 0; i < count; i++)
        {
            float height = measure(i);
            if (!float.IsFinite(height) || height <= 0) height = fallbackHeight;
            _rows[i] = (top, height);
            top += Math.Max(1, height + gap);
        }
    }

    public int Count => _rows.Length;
    public float Top(int index) => _rows[index].Top;
    public float Height(int index) => _rows[index].Height;
    public float Bottom(int index) => Top(index) + Height(index);

    public int RowAt(float y)
    {
        int low = 0, high = Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (Top(mid) <= y) low = mid + 1;
            else high = mid;
        }
        return Math.Max(0, low - 1);
    }

    public (int First, int Count) Window(float position, float viewHeight)
    {
        if (Count == 0 || viewHeight <= 0) return (0, 0);
        float y = Math.Clamp(position, 0, Math.Max(0, Bottom(Count - 1) - viewHeight));
        int first = Math.Max(0, RowAt(y) - 1);
        int end = Math.Min(Count, RowAt(y + viewHeight) + 2);
        return (first, end - first);
    }
}
#endif
