namespace ConnectedTextures.Core.Runtime;

internal sealed class CompiledBlockEntry
{
    internal CompiledFaceRule[] Rules { get; }
    internal bool NeedsDiagonalDirty { get; }

    internal CompiledBlockEntry(CompiledFaceRule[] rules, bool needsDiagonalDirty)
    {
        Rules = rules;
        NeedsDiagonalDirty = needsDiagonalDirty;
    }
}
