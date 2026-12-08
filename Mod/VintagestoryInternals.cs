using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace ConnectedTextures.Mod;

/// <summary>
/// Pre-bound zero-overhead accessors for internal VintagestoryLib tessellator, atlas, and worldmap members.
/// </summary>
internal static class VintagestoryInternals
{
    internal static readonly AccessTools.FieldRef<ChunkTesselator, ClientMain> TctGame =
        AccessTools.FieldRefAccess<ChunkTesselator, ClientMain>("game");

    internal static readonly AccessTools.FieldRef<ChunkTesselator, Block[]> TctChunkBlocksExt =
        AccessTools.FieldRefAccess<ChunkTesselator, Block[]>("currentChunkBlocksExt");

    internal static readonly System.Func<TCTCache, int, int, long> CalcBlockFaceLight = BuildCalcBlockFaceLightDelegate();

    internal static readonly FieldInfo AtlasCurrentAtlas = RequireField(typeof(TextureAtlasManager), "currentAtlas");

    internal static readonly FieldInfo AtlasTextureSubId = RequireField(typeof(TextureAtlasManager), "textureSubId");

    internal static readonly AccessTools.FieldRef<ClientWorldMap, Dictionary<long, ClientChunk>> ClientWorldMapChunks =
        AccessTools.FieldRefAccess<ClientWorldMap, Dictionary<long, ClientChunk>>("chunks");

    internal static readonly AccessTools.FieldRef<ClientWorldMap, object> ClientWorldMapChunksLock =
        AccessTools.FieldRefAccess<ClientWorldMap, object>("chunksLock");

    private static FieldInfo RequireField(Type type, string name)
    {
        return AccessTools.Field(type, name)
            ?? throw new MissingFieldException(type.FullName, name);
    }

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
