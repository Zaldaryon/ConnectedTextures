using System.Runtime.CompilerServices;

namespace ConnectedTextures.Core.Runtime;

/// <summary>
/// Dense O(1) bitset indexed by BlockId for zero-allocation neighbor matching on the tessellation thread.
/// </summary>
internal sealed class BlockIdBitset
{
    private readonly ulong[] words;
    private readonly int capacity;

    internal BlockIdBitset(int blockCount)
    {
        capacity = blockCount > 0 ? blockCount : 0;
        words = new ulong[(capacity + 63) >> 6];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Set(int blockId)
    {
        if ((uint)blockId < (uint)capacity)
        {
            words[blockId >> 6] |= 1UL << (blockId & 63);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Clear(int blockId)
    {
        if ((uint)blockId < (uint)capacity)
        {
            words[blockId >> 6] &= ~(1UL << (blockId & 63));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Contains(int blockId)
    {
        if ((uint)blockId >= (uint)capacity)
        {
            return false;
        }
        return (words[blockId >> 6] & (1UL << (blockId & 63))) != 0;
    }
}
