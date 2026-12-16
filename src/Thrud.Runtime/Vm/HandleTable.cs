namespace Thrud.Runtime;

/// <summary>
/// Gives engine objects the identifiers that scripts see: a 32-bit index and, in the high half, a 32-bit
/// generation. A handle kept after <see cref="Remove"/> is detected, even if its index is in use again.
/// 0 is never a valid handle: it means no object.
/// </summary>
public sealed class HandleTable<T> where T : class
{
    private readonly Stack<int> _free = new();
    private (T? Value, uint Generation)[] _entries = new (T?, uint)[16];
    private int _count;

    public ulong Add(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!_free.TryPop(out int index))
        {
            if (_count == _entries.Length)
            {
                Array.Resize(ref _entries, _count * 2);
            }

            index = _count++;
        }

        ref (T? Value, uint Generation) entry = ref _entries[index];
        entry.Value = value;
        entry.Generation = entry.Generation == uint.MaxValue ? 1 : entry.Generation + 1;
        return ((ulong)entry.Generation << 32) | (uint)index;
    }

    /// <returns>The object, or null if the handle is stale or was never valid.</returns>
    public T? Get(ulong handle)
    {
        uint index = (uint)handle;
        (T?, uint)[] entries = _entries;
        if (index >= (uint)entries.Length)
        {
            return null;
        }

        (T? value, uint generation) = entries[index];
        return generation == (uint)(handle >> 32) ? value : null;
    }

    public bool Remove(ulong handle)
    {
        if (Get(handle) is null)
        {
            return false;
        }

        _entries[(uint)handle].Value = null;
        _free.Push((int)(uint)handle);
        return true;
    }
}
