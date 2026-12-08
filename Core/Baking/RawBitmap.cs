using System;

namespace ConnectedTextures.Core.Baking;

/// <summary>
/// Pure managed BGRA/ARGB 32-bit pixel buffer matching Vintage Story's BitmapRef.Pixels layout.
/// </summary>
internal sealed class RawBitmap
{
    internal int Width { get; }
    internal int Height { get; }
    internal int[] Pixels { get; }

    internal RawBitmap(int width, int height, int[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    internal bool IsFullyTransparent()
    {
        int[] pixels = Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (((uint)pixels[i] >> 24) != 0)
            {
                return false;
            }
        }
        return true;
    }

    internal ulong ComputeContentHash()
    {
        // FNV-1a 64-bit over dimensions and pixel words
        ulong hash = 14695981039346656037UL;
        hash = (hash ^ (uint)Width) * 1099511628211UL;
        hash = (hash ^ (uint)Height) * 1099511628211UL;

        int[] pixels = Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            hash = (hash ^ (uint)pixels[i]) * 1099511628211UL;
        }
        return hash;
    }

    internal bool PixelsEqual(RawBitmap other)
    {
        if (Width != other.Width || Height != other.Height || Pixels.Length != other.Pixels.Length)
        {
            return false;
        }
        return Pixels.AsSpan().SequenceEqual(other.Pixels);
    }
}
