namespace ConnectedTextures.Core.Math;

/// <summary>
/// Remaps vertex UVs relative to a source TextureAtlasPosition rectangle so partial-UV JSON faces
/// (slabs, stairs, inset panels) preserve exact 1:1 texel density on connected tiles.
/// </summary>
internal static class SourceRectUvRemapper
{
    internal static void Remap(
        float srcU,
        float srcV,
        float srcMinU,
        float srcMaxU,
        float srcMinV,
        float srcMaxV,
        float dstMinU,
        float dstMaxU,
        float dstMinV,
        float dstMaxV,
        out float dstU,
        out float dstV)
    {
        float spanU = srcMaxU - srcMinU;
        float spanV = srcMaxV - srcMinV;

        float tu = spanU > 0.0001f || spanU < -0.0001f ? (srcU - srcMinU) / spanU : 0f;
        float tv = spanV > 0.0001f || spanV < -0.0001f ? (srcV - srcMinV) / spanV : 0f;

        if (tu < 0f) tu = 0f;
        else if (tu > 1f) tu = 1f;

        if (tv < 0f) tv = 0f;
        else if (tv > 1f) tv = 1f;

        dstU = dstMinU + tu * (dstMaxU - dstMinU);
        dstV = dstMinV + tv * (dstMaxV - dstMinV);
    }
}
