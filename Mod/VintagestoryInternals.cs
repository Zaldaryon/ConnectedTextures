using System;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod;

/// <summary>
/// Pre-bound zero-overhead accessors for internal VintagestoryLib tessellator fields and methods.
/// </summary>
internal static class VintagestoryInternals
{
    internal static readonly AccessTools.FieldRef<ChunkTesselator, ClientMain> TctGame =
        AccessTools.FieldRefAccess<ChunkTesselator, ClientMain>("game");

    internal static readonly AccessTools.FieldRef<ChunkTesselator, Block[]> TctChunkBlocksExt =
        AccessTools.FieldRefAccess<ChunkTesselator, Block[]>("currentChunkBlocksExt");

    internal static readonly System.Func<TCTCache, int, int, long> CalcBlockFaceLight = BuildCalcBlockFaceLightDelegate();

    private static System.Func<TCTCache, int, int, long> BuildCalcBlockFaceLightDelegate()
    {
        MethodInfo? mi = AccessTools.Method(typeof(TCTCache), "CalcBlockFaceLight", new[] { typeof(int), typeof(int) });
        if (mi == null)
        {
            throw new MissingMethodException(nameof(TCTCache), "CalcBlockFaceLight(int, int)");
        }
        return (System.Func<TCTCache, int, int, long>)Delegate.CreateDelegate(typeof(System.Func<TCTCache, int, int, long>), mi);
    }
}
