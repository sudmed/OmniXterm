namespace OmniXterm.Terminal.Core.Scrollback;

internal sealed class DiskSpillLruCache
{
    private readonly int _capacity;
    private readonly Dictionary<long, LinkedListNode<CachedBlock>> _map = [];
    private readonly LinkedList<CachedBlock> _order = new();

    public DiskSpillLruCache(int capacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    public bool TryGet(long blockId, out ScrollbackLine[] lines)
    {
        if (_map.TryGetValue(blockId, out LinkedListNode<CachedBlock>? node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            lines = node.Value.Lines;
            return true;
        }

        lines = [];
        return false;
    }

    public void Put(long blockId, ScrollbackLine[] lines)
    {
        if (_map.TryGetValue(blockId, out LinkedListNode<CachedBlock>? existing))
        {
            _order.Remove(existing);
            _map.Remove(blockId);
        }

        var node = new LinkedListNode<CachedBlock>(new CachedBlock(blockId, lines));
        _order.AddFirst(node);
        _map[blockId] = node;

        while (_order.Count > _capacity && _order.Last is not null)
        {
            LinkedListNode<CachedBlock> evicted = _order.Last;
            _order.RemoveLast();
            _map.Remove(evicted.Value.BlockId);
        }
    }

    public void Remove(long blockId)
    {
        if (_map.Remove(blockId, out LinkedListNode<CachedBlock>? node))
        {
            _order.Remove(node);
        }
    }

    public void Clear()
    {
        _map.Clear();
        _order.Clear();
    }

    private readonly record struct CachedBlock(long BlockId, ScrollbackLine[] Lines);
}
