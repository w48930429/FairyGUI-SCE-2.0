#if CLIENT
namespace FairyGUI.Render;

// 渲染上下文和适配器各自记录挂载关系；适配器还管理虚拟面板等非 GObject 节点。
internal sealed class NativeHierarchy
{
    private readonly Dictionary<object, object> _parents = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, HashSet<object>> _children = new(ReferenceEqualityComparer.Instance);

    public object? ParentOf(object child) => _parents.GetValueOrDefault(child);
    public bool HasChildren(object parent) => _children.ContainsKey(parent);

    public void Attach(object parent, object child)
    {
        if (ReferenceEquals(ParentOf(child), parent)) return;
        Detach(child);
        if (!_children.TryGetValue(parent, out var children))
            _children[parent] = children = new(ReferenceEqualityComparer.Instance);
        children.Add(child);
        _parents[child] = parent;
    }

    public void Detach(object child)
    {
        if (!_parents.Remove(child, out var parent)) return;
        var siblings = _children[parent];
        siblings.Remove(child);
        if (siblings.Count == 0) _children.Remove(parent);
    }

    public HashSet<object>? DetachChildren(object parent)
    {
        if (!_children.Remove(parent, out var children)) return null;
        foreach (var child in children)
            _parents.Remove(child);
        return children;
    }

    public List<object> CollectSubtree(object root)
    {
        var nodes = new List<object> { root };
        for (int i = 0; i < nodes.Count; i++)
        {
            if (!_children.TryGetValue(nodes[i], out var children)) continue;
            // 每个节点只有一个父级，异常环路只能回到本次遍历的根。
            foreach (var child in children)
                if (!ReferenceEquals(child, root)) nodes.Add(child);
        }
        return nodes;
    }
}
#endif
