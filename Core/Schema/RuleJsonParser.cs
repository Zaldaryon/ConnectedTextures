using System;
using System.Collections.Generic;
using System.Text;
using ConnectedTextures.Api;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace ConnectedTextures.Core.Schema;

internal static class RuleJsonParser
{
    internal const int InlineDefaultPriority = 0;
    internal const int ApiDefaultPriority = 50;
    internal const int ExternalDefaultPriority = 100;

    internal const byte AllFacesMask = 0x3F;
    internal const byte SidesFacesMask = 0x0F;

    internal static IReadOnlyList<ConnectedTextureRuleSpec> ParseInlineAttributes(
        JsonObject? blockAttributes,
        string blockCode,
        IDictionary<string, string>? variant,
        Action<string> logWarning)
    {
        if (blockAttributes == null || !blockAttributes.KeyExists("connectedTextures"))
        {
            return Array.Empty<ConnectedTextureRuleSpec>();
        }

        JToken? root = blockAttributes["connectedTextures"]?.Token;
        if (root is not JObject obj)
        {
            logWarning($"[ConnectedTextures] Block '{blockCode}' has non-object attributes.connectedTextures; ignoring.");
            return Array.Empty<ConnectedTextureRuleSpec>();
        }

        var results = new List<ConnectedTextureRuleSpec>();
        string source = $"block:{blockCode}";

        if (IsSingleRuleObject(obj))
        {
            TryParseRuleObjectSafe(obj, source, InlineDefaultPriority, blockCode, "*", variant, logWarning, results);
            return results;
        }

        foreach (JProperty prop in obj.Properties())
        {
            if (prop.Value is not JObject slotObj)
            {
                logWarning($"[ConnectedTextures] Block '{blockCode}' texture slot '{prop.Name}' must be a JSON object; skipping.");
                continue;
            }

            TryParseRuleObjectSafe(slotObj, $"{source}#{prop.Name}", InlineDefaultPriority, blockCode, prop.Name, variant, logWarning, results);
        }

        return results;
    }

    internal static IReadOnlyList<ConnectedTextureRuleSpec> ParseExternalJson(
        string jsonText,
        string sourcePath,
        Action<string> logWarning)
    {
        JToken root;
        try
        {
            root = JToken.Parse(jsonText);
        }
        catch (Exception ex)
        {
            logWarning($"[ConnectedTextures] Failed to parse '{sourcePath}': {ex.Message}");
            return Array.Empty<ConnectedTextureRuleSpec>();
        }

        var results = new List<ConnectedTextureRuleSpec>();

        if (root is JArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JObject itemObj)
                {
                    logWarning($"[ConnectedTextures] Entry #{i} in '{sourcePath}' must be a JSON object; skipping.");
                    continue;
                }

                TryParseRuleObjectSafe(itemObj, $"{sourcePath}[{i}]", ExternalDefaultPriority, null, "*", null, logWarning, results);
            }
        }
        else if (root is JObject singleObj)
        {
            TryParseRuleObjectSafe(singleObj, sourcePath, ExternalDefaultPriority, null, "*", null, logWarning, results);
        }
        else
        {
            logWarning($"[ConnectedTextures] '{sourcePath}' must contain a JSON object or array.");
        }

        return results;
    }

    internal static string ExpandPlaceholders(string template, IDictionary<string, string>? variant)
    {
        if (string.IsNullOrEmpty(template) || variant == null || variant.Count == 0 || template.IndexOf('{') < 0)
        {
            return template;
        }

        var sb = new StringBuilder(template.Length + 16);
        int pos = 0;
        while (pos < template.Length)
        {
            int open = template.IndexOf('{', pos);
            if (open < 0)
            {
                sb.Append(template, pos, template.Length - pos);
                break;
            }

            sb.Append(template, pos, open - pos);
            int close = template.IndexOf('}', open + 1);
            if (close < 0)
            {
                sb.Append(template, open, template.Length - open);
                break;
            }

            string key = template.Substring(open + 1, close - open - 1);
            if (variant.TryGetValue(key, out string? value) && value != null)
            {
                sb.Append(value);
            }
            else
            {
                sb.Append(template, open, close - open + 1);
            }

            pos = close + 1;
        }

        return sb.ToString();
    }

    internal static byte ParseFaceMask(string[]? faces, ConnectedTextureMode mode, Action<string>? logWarning = null, string? source = null)
    {
        if (faces == null || faces.Length == 0)
        {
            return mode switch
            {
                ConnectedTextureMode.Top => SidesFacesMask,
                ConnectedTextureMode.Pillar => 0,
                _ => AllFacesMask
            };
        }

        byte mask = 0;
        foreach (string raw in faces)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            switch (raw.Trim().ToLowerInvariant())
            {
                case "all":
                case "*":
                    mask |= AllFacesMask;
                    break;
                case "sides":
                case "horizontal":
                    mask |= SidesFacesMask;
                    break;
                case "vertical":
                case "ends":
                    mask |= (byte)(BlockFacing.UP.Flag | BlockFacing.DOWN.Flag);
                    break;
                case "north":
                case "n":
                    mask |= BlockFacing.NORTH.Flag;
                    break;
                case "east":
                case "e":
                    mask |= BlockFacing.EAST.Flag;
                    break;
                case "south":
                case "s":
                    mask |= BlockFacing.SOUTH.Flag;
                    break;
                case "west":
                case "w":
                    mask |= BlockFacing.WEST.Flag;
                    break;
                case "up":
                case "top":
                case "u":
                    mask |= BlockFacing.UP.Flag;
                    break;
                case "down":
                case "bottom":
                case "d":
                    mask |= BlockFacing.DOWN.Flag;
                    break;
                default:
                    logWarning?.Invoke($"[ConnectedTextures] Unknown face '{raw}' in '{source}'; ignoring.");
                    break;
            }
        }

        return mask == 0 ? AllFacesMask : mask;
    }

    private static bool IsSingleRuleObject(JObject obj)
    {
        return obj.Property("mode", StringComparison.OrdinalIgnoreCase) != null
            || obj.Property("disable", StringComparison.OrdinalIgnoreCase) != null
            || obj.Property("enabled", StringComparison.OrdinalIgnoreCase) != null
            || obj.Property("overlay", StringComparison.OrdinalIgnoreCase) != null
            || obj.Property("tiles", StringComparison.OrdinalIgnoreCase) != null
            || obj.Property("tile", StringComparison.OrdinalIgnoreCase) != null;
    }

    private static void TryParseRuleObjectSafe(
        JObject obj,
        string source,
        int defaultPriority,
        string? implicitTarget,
        string defaultSlot,
        IDictionary<string, string>? variant,
        Action<string> logWarning,
        List<ConnectedTextureRuleSpec> output)
    {
        try
        {
            TryParseRuleObject(obj, source, defaultPriority, implicitTarget, defaultSlot, variant, logWarning, output);
        }
        catch (Exception ex)
        {
            logWarning($"[ConnectedTextures] Malformed rule '{source}': {ex.Message}; skipping.");
        }
    }

    private static void TryParseRuleObject(
        JObject obj,
        string source,
        int defaultPriority,
        string? implicitTarget,
        string defaultTextureSlot,
        IDictionary<string, string>? variant,
        Action<string> logWarning,
        List<ConnectedTextureRuleSpec> output)
    {
        string[] targets = ReadStringArray(obj, "targets", "target");
        if (targets.Length == 0 && implicitTarget != null)
        {
            targets = new[] { implicitTarget };
        }
        if (targets.Length == 0)
        {
            logWarning($"[ConnectedTextures] Rule '{source}' is missing 'targets'; skipping.");
            return;
        }

        string[] exclude = ReadStringArray(obj, "exclude");
        if (!TryReadTextureSlots(obj, defaultTextureSlot, source, logWarning, out string[] textureSlots))
        {
            return;
        }

        int priority = ReadInt(obj, "priority") ?? defaultPriority;
        string? packCategory = ReadString(obj, "packCategory");
        string? packCondition = ReadString(obj, "packCondition");

        bool disable = ReadBool(obj, "disable") ?? false;
        bool? enabled = ReadBool(obj, "enabled");
        if (enabled.HasValue && !enabled.Value)
        {
            disable = true;
        }

        string[]? facesRaw = ReadOptionalStringArray(obj, "faces", "face");

        if (disable)
        {
            byte disableFaceMask = ParseFaceMask(facesRaw, ConnectedTextureMode.Fixed, logWarning, source);
            for (int s = 0; s < textureSlots.Length; s++)
            {
                output.Add(new ConnectedTextureRuleSpec
                {
                    Source = source,
                    Targets = targets,
                    Exclude = exclude,
                    TextureSlot = textureSlots[s],
                    FaceMask = disableFaceMask,
                    Priority = priority,
                    Disable = true,
                    PackCategory = packCategory,
                    PackCondition = packCondition
                });
            }
            return;
        }

        string? modeStr = ReadString(obj, "mode", "layout");
        if (!TryParseMode(modeStr, out var mode))
        {
            logWarning($"[ConnectedTextures] Rule '{source}' has invalid or missing mode '{modeStr ?? "<null>"}'; skipping.");
            return;
        }

        string? tileOrderStr = ReadString(obj, "tileOrder");
        TileOrder tileOrder = TileOrder.Default;
        if (!string.IsNullOrWhiteSpace(tileOrderStr))
        {
            if (tileOrderStr.Equals("classic", StringComparison.OrdinalIgnoreCase)
                || tileOrderStr.Equals("legacy", StringComparison.OrdinalIgnoreCase))
            {
                tileOrder = TileOrder.Classic;
            }
            else if (!tileOrderStr.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                logWarning($"[ConnectedTextures] Rule '{source}' has unknown tileOrder '{tileOrderStr}'; using 'default'.");
            }
        }

        EnumColorBlendMode blendMode = EnumColorBlendMode.Normal;
        string? blendStr = ReadString(obj, "blendMode");
        if (!string.IsNullOrWhiteSpace(blendStr) && !Enum.TryParse(blendStr, true, out blendMode))
        {
            logWarning($"[ConnectedTextures] Rule '{source}' has unknown blendMode '{blendStr}'; using 'Normal'.");
            blendMode = EnumColorBlendMode.Normal;
        }

        if (!TryReadBasePaths(obj, variant, source, logWarning, out string? basePath, out string[]? baseFallbacks))
        {
            return;
        }

        string? overlayPath = ExpandNullable(ReadString(obj, "overlay"), variant);
        string? tilePath = ExpandNullable(ReadString(obj, "tile"), variant);
        string? tilesPath = null;
        string[]? tileList = null;

        JToken? tilesToken = GetPropertyIgnoreCase(obj, "tiles");
        if (tilesToken != null)
        {
            if (tilesToken.Type == JTokenType.String)
            {
                tilesPath = ExpandPlaceholders(tilesToken.Value<string>() ?? string.Empty, variant);
            }
            else if (tilesToken is JArray tileArr)
            {
                var list = new List<string>(tileArr.Count);
                foreach (JToken item in tileArr)
                {
                    if (item.Type != JTokenType.String)
                    {
                        logWarning($"[ConnectedTextures] Rule '{source}' contains non-string entry in 'tiles'; skipping rule.");
                        return;
                    }
                    string? entry = item.Value<string>();
                    if (!string.IsNullOrWhiteSpace(entry))
                    {
                        list.Add(ExpandPlaceholders(entry, variant));
                    }
                }
                tileList = list.ToArray();
            }
        }

        if (!ValidateModeAssets(mode, overlayPath, tilesPath, tileList, tilePath, obj, source, logWarning))
        {
            return;
        }

        ConnectPredicateSpec connect = ParsePredicate(GetPropertyIgnoreCase(obj, "connect"), source, logWarning);
        if (ReadBool(obj, "innerSeams") is bool topLevelInnerSeams && topLevelInnerSeams)
        {
            connect.InnerSeams = true;
        }

        ConnectPredicateSpec? overlaySource = null;
        if (mode == ConnectedTextureMode.Overlay)
        {
            JToken? srcToken = GetPropertyIgnoreCase(obj, "overlaySource");
            if (srcToken == null)
            {
                logWarning($"[ConnectedTextures] Overlay rule '{source}' is missing 'overlaySource'; skipping.");
                return;
            }
            overlaySource = ParsePredicate(srcToken, source, logWarning);
        }

        int[]? weights = null;
        if (GetPropertyIgnoreCase(obj, "weights") is JArray weightArr)
        {
            weights = new int[weightArr.Count];
            for (int i = 0; i < weightArr.Count; i++)
            {
                JToken wt = weightArr[i];
                if (wt.Type == JTokenType.Integer)
                {
                    long val = wt.Value<long>();
                    weights[i] = val <= 0 ? 0 : (val > int.MaxValue ? int.MaxValue : (int)val);
                }
                else
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' has non-integer weight at index {i}; skipping rule.");
                    return;
                }
            }
        }

        bool replaceBase = ReadBool(obj, "replaceBase") ?? false;
        bool seamlessBase = ReadBool(obj, "seamlessBase") ?? false;
        bool preserveAlternates = ReadBool(obj, "preserveAlternates") ?? false;
        byte faceMask = ParseFaceMask(facesRaw, mode, logWarning, source);
        string? connectGroup = ExpandNullable(ReadString(obj, "connectGroup"), variant);
        string axis = (ReadString(obj, "axis") ?? "auto").Trim().ToLowerInvariant();
        int repeatWidth = ReadInt(obj, "width", "repeatWidth") ?? 0;
        int repeatHeight = ReadInt(obj, "height", "repeatHeight") ?? 0;

        for (int s = 0; s < textureSlots.Length; s++)
        {
            output.Add(new ConnectedTextureRuleSpec
            {
                Source = source,
                Targets = targets,
                Exclude = exclude,
                TextureSlot = textureSlots[s],
                Mode = mode,
                TileOrder = tileOrder,
                Base = basePath,
                BaseFallbacks = baseFallbacks,
                Overlay = overlayPath,
                Tiles = tilesPath,
                TileList = tileList,
                Tile = tilePath,
                BlendMode = blendMode,
                ReplaceBase = replaceBase,
                SeamlessBase = seamlessBase,
                PreserveAlternates = preserveAlternates,
                FaceMask = faceMask,
                Connect = connect,
                ConnectGroup = connectGroup,
                OverlaySource = overlaySource,
                Axis = axis,
                RepeatWidth = repeatWidth,
                RepeatHeight = repeatHeight,
                Weights = weights,
                Priority = priority,
                Disable = false,
                PackCategory = packCategory,
                PackCondition = packCondition
            });
        }
    }

    private static bool TryReadTextureSlots(
        JObject obj,
        string defaultSlot,
        string source,
        Action<string> logWarning,
        out string[] slots)
    {
        slots = new[] { defaultSlot };
        JToken? tok = GetPropertyIgnoreCase(obj, "texture", "textureSlot");
        if (tok == null || tok.Type == JTokenType.Null)
        {
            return true;
        }

        if (tok.Type == JTokenType.String)
        {
            string? single = tok.Value<string>();
            if (!string.IsNullOrWhiteSpace(single))
            {
                slots = new[] { single };
            }
            return true;
        }

        if (tok is JArray arr)
        {
            var list = new List<string>(arr.Count);
            foreach (JToken item in arr)
            {
                if (item.Type != JTokenType.String)
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' contains non-string entry in 'texture'; skipping rule.");
                    return false;
                }
                string? s = item.Value<string>();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    list.Add(s);
                }
            }
            if (list.Count == 0)
            {
                logWarning($"[ConnectedTextures] Rule '{source}' has an empty 'texture' array; skipping rule.");
                return false;
            }
            slots = list.ToArray();
            return true;
        }

        logWarning($"[ConnectedTextures] Rule '{source}' has invalid 'texture' value; skipping rule.");
        return false;
    }

    private static bool TryReadBasePaths(
        JObject obj,
        IDictionary<string, string>? variant,
        string source,
        Action<string> logWarning,
        out string? basePath,
        out string[]? baseFallbacks)
    {
        basePath = null;
        baseFallbacks = null;
        JToken? tok = GetPropertyIgnoreCase(obj, "base");
        if (tok == null || tok.Type == JTokenType.Null)
        {
            return true;
        }

        if (tok.Type == JTokenType.String)
        {
            basePath = ExpandNullable(tok.Value<string>(), variant);
            return true;
        }

        if (tok is JArray arr)
        {
            var list = new List<string>(arr.Count);
            foreach (JToken item in arr)
            {
                if (item.Type != JTokenType.String)
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' contains non-string entry in 'base'; skipping rule.");
                    return false;
                }
                string? s = item.Value<string>();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    list.Add(ExpandPlaceholders(s, variant));
                }
            }
            if (list.Count > 0)
            {
                baseFallbacks = list.ToArray();
                basePath = baseFallbacks[0];
            }
            return true;
        }

        logWarning($"[ConnectedTextures] Rule '{source}' has invalid 'base' value; skipping rule.");
        return false;
    }

    private static bool ValidateModeAssets(
        ConnectedTextureMode mode,
        string? overlayPath,
        string? tilesPath,
        string[]? tileList,
        string? tilePath,
        JObject obj,
        string source,
        Action<string> logWarning)
    {
        bool hasTiles = !string.IsNullOrWhiteSpace(tilesPath) || (tileList != null && tileList.Length > 0);
        switch (mode)
        {
            case ConnectedTextureMode.Border:
            case ConnectedTextureMode.Overlay:
                if (string.IsNullOrWhiteSpace(overlayPath))
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' ({mode}) is missing required 'overlay'; skipping.");
                    return false;
                }
                return true;

            case ConnectedTextureMode.Top:
            case ConnectedTextureMode.Fixed:
                if (string.IsNullOrWhiteSpace(tilePath))
                {
                    if (mode == ConnectedTextureMode.Fixed && (ReadBool(obj, "seamlessBase") ?? false))
                    {
                        return true;
                    }
                    logWarning($"[ConnectedTextures] Rule '{source}' ({mode}) is missing required 'tile'; skipping.");
                    return false;
                }
                return true;

            case ConnectedTextureMode.Repeat:
                int w = ReadInt(obj, "width", "repeatWidth") ?? 0;
                int h = ReadInt(obj, "height", "repeatHeight") ?? 0;
                if (!hasTiles || w <= 0 || h <= 0)
                {
                    logWarning($"[ConnectedTextures] Repeat rule '{source}' requires 'tiles' plus positive 'width' and 'height'; skipping.");
                    return false;
                }
                return true;

            case ConnectedTextureMode.Simple:
            case ConnectedTextureMode.Horizontal:
            case ConnectedTextureMode.Vertical:
            case ConnectedTextureMode.Pillar:
                if (!hasTiles && string.IsNullOrWhiteSpace(overlayPath))
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' ({mode}) requires 'tiles' or 'overlay'; skipping.");
                    return false;
                }
                return true;

            default:
                if (!hasTiles)
                {
                    logWarning($"[ConnectedTextures] Rule '{source}' ({mode}) is missing required 'tiles'; skipping.");
                    return false;
                }
                return true;
        }
    }

    private static ConnectPredicateSpec ParsePredicate(JToken? token, string source, Action<string> logWarning)
    {
        if (token == null || token.Type == JTokenType.Null)
        {
            return ConnectPredicateSpec.SameBlock();
        }

        if (token.Type == JTokenType.String)
        {
            string val = (token.Value<string>() ?? string.Empty).Trim().ToLowerInvariant();
            return val switch
            {
                "sameblock" or "block" => new ConnectPredicateSpec { Kind = ConnectMatchKind.SameBlock },
                "samebasecode" or "samecodeprefix" => new ConnectPredicateSpec { Kind = ConnectMatchKind.SameBaseCode },
                "samematerial" or "material" => new ConnectPredicateSpec { Kind = ConnectMatchKind.SameMaterial },
                _ => WarnFallback(val, source, logWarning)
            };
        }

        if (token is JObject obj)
        {
            string? predicateId = ReadString(obj, "predicate");
            bool innerSeams = ReadBool(obj, "innerSeams") ?? false;
            if (!string.IsNullOrWhiteSpace(predicateId))
            {
                return new ConnectPredicateSpec
                {
                    Kind = ConnectMatchKind.CustomPredicate,
                    PredicateId = predicateId,
                    InnerSeams = innerSeams
                };
            }

            string[] match = ReadStringArray(obj, "match", "blocks");
            string[] exclude = ReadStringArray(obj, "exclude");
            string? group = ReadString(obj, "group");
            string? tag = ReadString(obj, "tag");
            string? attrKey = ReadString(obj, "attribute");
            string? attrVal = ReadString(obj, "value");

            bool hasComposite = match.Length > 0 || exclude.Length > 0
                || !string.IsNullOrWhiteSpace(group)
                || !string.IsNullOrWhiteSpace(tag)
                || !string.IsNullOrWhiteSpace(attrKey);

            return new ConnectPredicateSpec
            {
                Kind = hasComposite ? ConnectMatchKind.Composite : ConnectMatchKind.SameBlock,
                Match = match,
                Exclude = exclude,
                Group = group,
                Tag = tag,
                AttributeKey = attrKey,
                AttributeValue = attrVal,
                InnerSeams = innerSeams
            };
        }

        logWarning($"[ConnectedTextures] Invalid 'connect' value in '{source}'; falling back to sameBlock.");
        return ConnectPredicateSpec.SameBlock();
    }

    private static ConnectPredicateSpec WarnFallback(string val, string source, Action<string> logWarning)
    {
        logWarning($"[ConnectedTextures] Unknown connect shorthand '{val}' in '{source}'; falling back to sameBlock.");
        return ConnectPredicateSpec.SameBlock();
    }

    private static bool TryParseMode(string? modeStr, out ConnectedTextureMode mode)
    {
        mode = ConnectedTextureMode.Border;
        if (string.IsNullOrWhiteSpace(modeStr))
        {
            return false;
        }

        switch (modeStr.Trim().ToLowerInvariant())
        {
            case "border":
                mode = ConnectedTextureMode.Border;
                return true;
            case "compact":
            case "ctm_compact":
                mode = ConnectedTextureMode.Compact;
                return true;
            case "full":
            case "ctm":
                mode = ConnectedTextureMode.Full;
                return true;
            case "simple":
            case "cardinal":
                mode = ConnectedTextureMode.Simple;
                return true;
            case "horizontal":
                mode = ConnectedTextureMode.Horizontal;
                return true;
            case "vertical":
                mode = ConnectedTextureMode.Vertical;
                return true;
            case "pillar":
                mode = ConnectedTextureMode.Pillar;
                return true;
            case "horizontal+vertical":
            case "horizontalvertical":
                mode = ConnectedTextureMode.HorizontalVertical;
                return true;
            case "vertical+horizontal":
            case "verticalhorizontal":
                mode = ConnectedTextureMode.VerticalHorizontal;
                return true;
            case "top":
                mode = ConnectedTextureMode.Top;
                return true;
            case "repeat":
                mode = ConnectedTextureMode.Repeat;
                return true;
            case "random":
                mode = ConnectedTextureMode.Random;
                return true;
            case "fixed":
                mode = ConnectedTextureMode.Fixed;
                return true;
            case "overlay":
                mode = ConnectedTextureMode.Overlay;
                return true;
            default:
                return false;
        }
    }

    private static string? ExpandNullable(string? value, IDictionary<string, string>? variant)
    {
        return value == null ? null : ExpandPlaceholders(value, variant);
    }

    private static JToken? GetPropertyIgnoreCase(JObject obj, params string[] names)
    {
        foreach (string name in names)
        {
            JProperty? prop = obj.Property(name, StringComparison.OrdinalIgnoreCase);
            if (prop != null)
            {
                return prop.Value;
            }
        }
        return null;
    }

    private static string? ReadString(JObject obj, params string[] names)
    {
        JToken? tok = GetPropertyIgnoreCase(obj, names);
        return tok != null && tok.Type == JTokenType.String ? tok.Value<string>() : null;
    }

    private static int? ReadInt(JObject obj, params string[] names)
    {
        JToken? tok = GetPropertyIgnoreCase(obj, names);
        if (tok == null) return null;
        if (tok.Type == JTokenType.Integer) return tok.Value<int>();
        if (tok.Type == JTokenType.String && int.TryParse(tok.Value<string>(), out int parsed)) return parsed;
        return null;
    }

    private static bool? ReadBool(JObject obj, params string[] names)
    {
        JToken? tok = GetPropertyIgnoreCase(obj, names);
        if (tok == null) return null;
        if (tok.Type == JTokenType.Boolean) return tok.Value<bool>();
        if (tok.Type == JTokenType.String && bool.TryParse(tok.Value<string>(), out bool parsed)) return parsed;
        return null;
    }

    private static string[]? ReadOptionalStringArray(JObject obj, params string[] names)
    {
        JToken? tok = GetPropertyIgnoreCase(obj, names);
        if (tok == null || tok.Type == JTokenType.Null)
        {
            return null;
        }
        if (tok.Type == JTokenType.String)
        {
            string? val = tok.Value<string>();
            return string.IsNullOrWhiteSpace(val) ? Array.Empty<string>() : new[] { val };
        }
        if (tok is JArray arr)
        {
            var list = new List<string>(arr.Count);
            foreach (JToken item in arr)
            {
                if (item.Type != JTokenType.String)
                {
                    continue;
                }
                string? s = item.Value<string>();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    list.Add(s);
                }
            }
            return list.ToArray();
        }
        return Array.Empty<string>();
    }

    private static string[] ReadStringArray(JObject obj, params string[] names)
    {
        return ReadOptionalStringArray(obj, names) ?? Array.Empty<string>();
    }
}
