using System;

namespace ConnectedTextures.Api;

/// <summary>
/// How a connected texture rule matches neighboring blocks.
/// </summary>
public enum ConnectMatchKind
{
    SameBlock,
    SameBaseCode,
    SameMaterial,
    Composite,
    CustomPredicate
}

/// <summary>
/// Declarative specification for which neighboring blocks connect to a face.
/// </summary>
public sealed class ConnectPredicateSpec
{
    public ConnectMatchKind Kind { get; set; } = ConnectMatchKind.SameBlock;

    public string[] Match { get; set; } = Array.Empty<string>();

    public string[] Exclude { get; set; } = Array.Empty<string>();

    public string? Group { get; set; }

    public string? Tag { get; set; }

    public string? AttributeKey { get; set; }

    public string? AttributeValue { get; set; }

    public string? PredicateId { get; set; }

    /// <summary>
    /// When true, breaks connections to a neighbor if the block directly in front of that neighbor matches this predicate.
    /// </summary>
    public bool InnerSeams { get; set; }

    public static ConnectPredicateSpec SameBlock() => new() { Kind = ConnectMatchKind.SameBlock };
}
