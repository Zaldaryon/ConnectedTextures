using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Baking;

internal static class PixelBlender
{
    internal static int BlendPixel(int dst, int src, EnumColorBlendMode mode)
    {
        int srcA = (src >> 24) & 0xFF;
        if (srcA == 0)
        {
            return dst;
        }

        if (mode == EnumColorBlendMode.Normal && srcA == 255)
        {
            return src;
        }

        return ColorBlend.Blend(mode, dst, src);
    }
}
