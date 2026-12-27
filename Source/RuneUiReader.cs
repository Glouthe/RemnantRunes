using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteObjects.UiElement;
using GameOffsets.Natives;
using GameOffsets.Objects.UiElement;

namespace RemnantRunes;

internal interface IRemnantMemory
{
    bool TryRead<T>(nint address, out T value) where T : unmanaged;
    T[] ReadArray<T>(nint address, int count) where T : unmanaged;
    string ReadId(StdWString value);
}

internal sealed class GameHelperRemnantMemory : IRemnantMemory
{
    private readonly PropertyInfo handleProperty = typeof(GameProcess).GetProperty("Handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private readonly Dictionary<Type, Delegate> arrayReaders = [];
    private readonly Dictionary<Type, Delegate> readers = [];
    private delegate bool NativeRead<T>(nint address, out T value) where T : unmanaged;
    private object? handle;
    private MethodInfo? arrayMethod;
    private MethodInfo? readMethod;
    private Func<StdWString, string>? readString;

    internal bool Bind()
    {
        object? current = handleProperty.GetValue(Core.Process);
        if (current == null) return false;
        if (ReferenceEquals(handle, current)) return arrayMethod != null && readMethod != null;
        handle = current;
        arrayReaders.Clear();
        readers.Clear();
        arrayMethod = current.GetType().GetMethod("ReadMemoryArray", BindingFlags.Instance | BindingFlags.NonPublic);
        readMethod = current.GetType().GetMethod("TryReadMemory", BindingFlags.Instance | BindingFlags.NonPublic);
        readString = current.GetType().GetMethod("ReadStdWString", BindingFlags.Instance | BindingFlags.NonPublic)?.CreateDelegate<Func<StdWString, string>>(handle);
        return arrayMethod != null && readMethod != null;
    }

    public bool TryRead<T>(nint address, out T value) where T : unmanaged
    {
        value = default;
        if (readMethod == null) return false;
        if (!readers.TryGetValue(typeof(T), out Delegate? reader))
            readers[typeof(T)] = reader = readMethod.MakeGenericMethod(typeof(T)).CreateDelegate<NativeRead<T>>(handle);
        return ((NativeRead<T>)reader)(address, out value);
    }

    public T[] ReadArray<T>(nint address, int count) where T : unmanaged
    {
        if (arrayMethod == null || count <= 0) return [];
        if (!arrayReaders.TryGetValue(typeof(T), out Delegate? reader))
            arrayReaders[typeof(T)] = reader = arrayMethod.MakeGenericMethod(typeof(T)).CreateDelegate<Func<nint, int, T[]>>(handle);
        return ((Func<nint, int, T[]>)reader)(address, count);
    }
    public string ReadId(StdWString value) => readString?.Invoke(value) ?? "";
}

internal sealed record RuneSocket(nint Address, nint IconAddress, RuneDefinition? Rune, bool Propagates, bool Unresolved);
internal sealed record RemnantBar(nint Address, uint EntityId, IReadOnlyList<RuneSocket> Sockets);
internal sealed record RecipeRuneMarker(nint Address, RuneDefinition Rune, int GoldIndex, nint RewardAddress, string RewardText);

internal sealed partial class RuneUiReader(IRemnantMemory memory)
{
    // Verified on GameHelper 3.0.8 with live Remnant rows and the user's F10 UI tree.
    private static readonly int[] WorldLabelPath = [8, 0, 0];
    private const int TextureResourceOffset = 0x240;
    private const int TextureKeyOffset = 0x08;
    private const int ElementNameOffset = 0x98;
    private const int BarEntityIdOffset = 0x2C8;
    private const int SocketRowIndex = 3;
    private const string TexturePrefix = "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Expedition/Remnant/";
    private const string TomeTexturePrefix = "Art/Textures/Interface/2D/2DArt/UIImages/InGame/Expedition/Tome/";
    private nint lastBarContainer;
    private long nextWorldFallback;
    internal void Reset() { lastBarContainer = 0; nextWorldFallback = 0; }

    internal List<LiveRecipeRow> ScanRecipeRows(nint root, out bool recipeOpen, out bool complete)
    {
        recipeOpen = complete = false;
        var nodes = VisibleTree(root, 9000).ToArray();
        var panels = new HashSet<nint>();
        List<LiveRecipeRow> best = [];
        foreach (nint address in nodes)
        {
            if (!TryRawElement(address, out var node)) continue;
            string id = ReadElementId(node);
            string title = LiveRecipeResolver.Clean(UiElementBase.ReadLabelText(address));
            bool byTitle = title.Equals("Runeshape Combinations", StringComparison.OrdinalIgnoreCase)
                || title.Equals("Available Runeshapes", StringComparison.OrdinalIgnoreCase)
                || title.Equals("Runeshape Recipes", StringComparison.OrdinalIgnoreCase);
            bool byId = id.Contains("runeshape") && (id.Contains("combination") || id.Contains("recipe") || id.Contains("list"));
            if (!byTitle && !byId) continue;
            recipeOpen = true;
            nint panel = byTitle ? node.ParentPtr : address;
            for (int depth = 0; depth < 8 && panel != 0 && panel != root && TryRawElement(panel, out var element); depth++)
            {
                if (panels.Add(panel) && PluginUiElementReflection.TryGetAbsoluteRect(panel, out var p, out var size))
                {
                    var rows = new List<LiveRecipeRow>();
                    bool scrollable = false;
                    foreach (nint candidate in VisibleTree(panel, 5000))
                    {
                        if (!TryRawElement(candidate, out var data)) continue;
                        string text = UiElementBase.ReadLabelText(candidate);
                        var recipes = LiveRecipeResolver.Candidates(text);
                        if (recipes.Length == 0)
                        {
                            string control = ReadElementId(data);
                            if (control.Contains("scrollbar") && PluginUiElementReflection.TryGetAbsoluteRect(candidate, out _, out var scrollSize) && scrollSize.Y > 20) scrollable = true;
                            continue;
                        }
                        if (!PluginUiElementReflection.TryGetAbsoluteRect(candidate, out var pos, out var rect) || rect.X <= 0 || rect.Y <= 0) continue;
                        var center = pos + rect / 2;
                        if (center.X < p.X || center.X > p.X + size.X || center.Y < p.Y || center.Y > p.Y + size.Y) { scrollable = true; continue; }
                        if (rows.Any(row => LiveRecipeResolver.Clean(row.Text) == LiveRecipeResolver.Clean(text)
                            && PluginUiElementReflection.TryGetAbsoluteRect(row.Address, out var old, out _) && System.Numerics.Vector2.DistanceSquared(old, pos) < 16)) continue;
                        var slots = ReadRecipeSlots(candidate, panel, pos, rect);
                        if (slots.Length > 0)
                        {
                            var observed = slots.Select(slot => RuneCatalog.FromIcon(ReadTexture(slot, out _))).ToArray();
                            var exact = recipes.Where(recipe => recipe.Runes.Length == slots.Length && observed.Select((rune, index) => (rune, index))
                                .All(pair => pair.rune == null || pair.rune == recipe.Runes[pair.index])).ToArray();
                            if (observed.Any(rune => rune != null))
                            {
                                if (exact.Length == 0) { scrollable = true; continue; }
                                recipes = exact;
                            }
                        }
                        if (slots.Length == 0) scrollable = true; // Text alone cannot certify a full reroll decision.
                        rows.Add(new(candidate, text, recipes, slots));
                    }
                    if (rows.Count > best.Count)
                    {
                        best = rows;
                        complete = !scrollable;
                    }
                    else if (scrollable && rows.Count == best.Count && rows.Count > 0 && rows.All(row => best.Any(previous => previous.Address == row.Address)))
                        complete = false;
                }
                panel = element.ParentPtr;
            }
        }
        return best;
    }

    // The label and the rune cells share a row. Use UI element coordinates to locate the cells,
    // even when a patch renames the texture resources on this panel.
    private nint[] ReadRecipeSlots(nint label, nint panel, System.Numerics.Vector2 labelPos, System.Numerics.Vector2 labelSize)
    {
        if (!TryRawElement(label, out var labelData)) return [];
        var centerY = labelPos.Y + labelSize.Y / 2;
        nint parent = labelData.ParentPtr;
        var best = Array.Empty<nint>();
        for (int depth = 0; depth < 5 && parent != panel && TryRawElement(parent, out var data); depth++)
        {
            var cells = new List<(nint Address, float X, float Size, bool Icon)>();
            foreach (nint element in VisibleTree(parent, 180))
            {
                if (element == parent || element == label || !PluginUiElementReflection.TryGetAbsoluteRect(element, out var pos, out var size)) continue;
                bool icon = RuneCatalog.FromIcon(ReadTexture(element, out _)) != null;
                if (!icon && !string.IsNullOrWhiteSpace(UiElementBase.ReadLabelText(element))) continue;
                if (size.X < 14 || size.Y < 14 || size.X / size.Y is < .72f or > 1.38f || size.Y > Math.Max(65, labelSize.Y * 3.5f)) continue;
                float x = pos.X + size.X / 2;
                float rewardStart = labelPos.X + Math.Max(0, labelSize.X - 80);
                if (x >= rewardStart || Math.Abs(pos.Y + size.Y / 2 - centerY) > Math.Max(8, size.Y * .28f)) continue;
                int duplicate = cells.FindIndex(cell => Math.Abs(cell.X - x) <= Math.Max(5, size.X * .27f));
                if (duplicate < 0) cells.Add((element, x, size.X, icon));
                else if (icon && !cells[duplicate].Icon || icon == cells[duplicate].Icon && size.X > cells[duplicate].Size) cells[duplicate] = (element, x, size.X, icon);
            }
            if (cells.Count is >= 2 and <= 10 && cells.Any(cell => cell.Icon) && cells.Count > best.Length)
                best = cells.OrderBy(cell => cell.X).Select(cell => cell.Address).ToArray();
            parent = data.ParentPtr;
        }
        return best;
    }
    private string ReadElementId(UiElementBaseOffset data) => data.StringIdPtr.Length is > 0 and <= 160 && data.StringIdPtr.Capacity >= data.StringIdPtr.Length
        ? new string(memory.ReadId(data.StringIdPtr).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray()) : "";

    internal bool TryReadExplosiveCount(nint root, out int placed, out int total)
    {
        placed = total = 0;
        foreach (nint address in VisibleTree(root, 6500))
        {
            if (!TryRawElement(address, out var node)) continue;
            string id = ReadElementId(node);
            string label = UiElementBase.ReadLabelText(address);
            if (!id.Contains("expeditionplacedcount") && !(id.Contains("expedition") && id.Contains("explosive"))
                && !label.Contains("Explosives placed", StringComparison.OrdinalIgnoreCase)) continue;
            if (TryParseCount(label, out placed, out total)) return true;
            // Some HUD layouts split the title and numerical counter across sibling elements.
            foreach (nint related in VisibleTree(node.ParentPtr, 40))
                if (TryParseCount(UiElementBase.ReadLabelText(related), out placed, out total)) return true;
        }
        return false;
    }

    private static bool TryParseCount(string label, out int placed, out int total)
    {
        placed = total = 0;
        var match = Regex.Match(LiveRecipeResolver.Clean(label), @"(\d+)\s*/\s*(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out placed) && int.TryParse(match.Groups[2].Value, out total)
            && total is > 0 and <= 60 && placed >= 0 && placed <= total;
    }

    internal bool IsCurrent(RecipeRuneMarker marker) => marker.Address != marker.RewardAddress && TryElement(marker.Address, out _)
        && RuneCatalog.FromIcon(ReadTexture(marker.Address, out _)) == marker.Rune
        && TryElement(marker.RewardAddress, out _) && UiElementBase.ReadLabelText(marker.RewardAddress) == marker.RewardText;
    private IEnumerable<nint> VisibleTree(nint root, int limit, nint skip = 0, nint skipBranch = 0)
    {
        var pending = new Queue<nint>();
        var visited = new HashSet<nint>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out nint address) && visited.Count < limit)
        {
            if (address == skip || address == skipBranch || !visited.Add(address) || !TryRawElement(address, out var element)
                || (address != root && !UiElementBaseFuncs.IsVisibleChecker(element.Flags))) continue;
            yield return address;
            foreach (nint child in Children(element.ChildrensPtr, 4096)) pending.Enqueue(child);
        }
    }

    internal List<RemnantBar> Scan(nint root, bool allowFallback)
    {
        List<RemnantBar> bars = [];
        nint branch = root;
        foreach (int index in WorldLabelPath)
        {
            if (!TryRawElement(branch, out var element)) break;
            nint[] children = Children(element.ChildrensPtr, 512);
            if (children.Length <= index) break;
            branch = children[index];
        }
        if (TryRawElement(branch, out var labelContainer))
            foreach (nint address in Children(labelContainer.ChildrensPtr, 4096))
                if (TryReadBar(address, branch, out var bar)) bars.Add(bar);
        if (bars.Count == 0 && lastBarContainer != 0 && TryRawElement(lastBarContainer, out var cached))
            foreach (nint address in Children(cached.ChildrensPtr, 4096))
                if (TryReadBar(address, lastBarContainer, out var bar)) bars.Add(bar);
        if (bars.Count == 0 && allowFallback && Environment.TickCount64 >= nextWorldFallback)
        {
            nextWorldFallback = Environment.TickCount64 + 750;
            foreach (nint address in VisibleTree(root, 8000))
                if (TryRawElement(address, out var node) && TryReadBar(address, node.ParentPtr, out var bar)) { bars.Add(bar); lastBarContainer = node.ParentPtr; }
        }
        return bars;
    }

    internal bool IsCurrent(RemnantBar bar) => TryElement(bar.Address, out _)
        && memory.TryRead(bar.Address + BarEntityIdOffset, out uint id) && id == bar.EntityId
        && ReadTexture(bar.Address, out _) == "RunewordBg";

    internal bool IsCurrent(RuneSocket socket) => socket.Rune != null
        && TryElement(socket.IconAddress, out var icon) && icon.ParentPtr == socket.Address
        && RuneCatalog.FromIcon(ReadTexture(socket.IconAddress, out _)) == socket.Rune;

    private bool TryReadBar(nint address, nint parent, out RemnantBar bar)
    {
        bar = null!;
        if (!TryElement(address, out var data) || data.ParentPtr != parent || ReadTexture(address, out _) != "RunewordBg") return false;
        nint[] children = Children(data.ChildrensPtr, 16);
        if (children.Length <= SocketRowIndex || !TryElement(children[SocketRowIndex], out var row) || row.ParentPtr != address
            || !memory.TryRead(address + BarEntityIdOffset, out uint id) || id == 0) return false;
        nint[] slots = Children(row.ChildrensPtr, 10);
        if (slots.Length is < 2 or > 10) return false;
        var sockets = new List<RuneSocket>(slots.Length);
        foreach (nint slot in slots)
        {
            if (!TryElement(slot, out var slotData) || slotData.ParentPtr != children[SocketRowIndex]
                || !ReadTexture(slot, out _).StartsWith("RuneBg", StringComparison.Ordinal)) return false;
            RuneDefinition? rune = null;
            nint iconAddress = 0;
            nint[] parts = Children(slotData.ChildrensPtr, 16);
            bool propagates = false, unresolved = slotData.ChildrensPtr.TotalElements(8) != parts.Length;
            foreach (nint child in parts)
            {
                if (!TryRawElement(child, out var childData) || childData.ParentPtr != slot)
                {
                    unresolved = true;
                    continue;
                }
                // The client retains hidden rune icons and frames in empty socket elements.
                if (!UiElementBaseFuncs.IsVisibleChecker(childData.Flags)) continue;
                string texture = ReadTexture(child, out bool hasResource);
                if (IsGoldTexture(texture))
                {
                    propagates = true;
                    continue;
                }
                if (RuneCatalog.FromIcon(texture) is { } definition)
                {
                    if (rune != null && rune != definition) unresolved = true;
                    rune = definition;
                    iconAddress = child;
                    continue;
                }
                // A gold propagation slot may contain a rune_icon placeholder with a null texture.
                if (hasResource && texture.StartsWith("Remnant", StringComparison.Ordinal)
                    && memory.TryRead(child + ElementNameOffset, out nint name) && ReadWideString(name, 32) == "rune_icon") unresolved = true;
            }
            sockets.Add(new(slot, iconAddress, rune, propagates, unresolved));
        }
        bar = new(address, id, sockets);
        return true;
    }

    private bool TryElement(nint address, out UiElementBaseOffset data)
    {
        return TryRawElement(address, out data) && UiElementBaseFuncs.IsVisibleChecker(data.Flags);
    }

    private bool TryRawElement(nint address, out UiElementBaseOffset data)
    {
        data = default;
        return ValidPointer(address) && memory.TryRead(address, out data) && (data.Self == address || data.Self == 0);
    }

    private nint[] Children(StdVector vector, int limit)
    {
        long bytes = vector.Last.ToInt64() - vector.First.ToInt64();
        return ValidPointer(vector.First) && bytes > 0 && bytes % 8 == 0 && bytes / 8 <= limit
            ? memory.ReadArray<nint>(vector.First, (int)(bytes / 8)) : [];
    }

    private string ReadTexture(nint address, out bool hasResource)
    {
        hasResource = memory.TryRead(address + TextureResourceOffset, out nint resource) && ValidPointer(resource);
        if (!hasResource || !memory.TryRead(resource + TextureKeyOffset, out nint key)) return string.Empty;
        string text = ReadWideString(key, 180);
        bool tome = text.StartsWith(TomeTexturePrefix, StringComparison.OrdinalIgnoreCase);
        int prefixLength = tome ? TomeTexturePrefix.Length : TexturePrefix.Length;
        if (!tome && !text.StartsWith(TexturePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (!text.Contains("/Expedition/", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            prefixLength = text.LastIndexOf('/') + 1;
        }
        int end = text.IndexOf(".dds", StringComparison.OrdinalIgnoreCase);
        if (end <= prefixLength) return string.Empty;
        string texture = text[prefixLength..end];
        if (texture.StartsWith("Tome", StringComparison.OrdinalIgnoreCase)) return "Remnant" + texture[4..];
        if (texture.StartsWith("Runeshape", StringComparison.OrdinalIgnoreCase)) return "Remnant" + texture[9..];
        return texture;
    }

    private static bool IsGoldTexture(string texture) => texture.Equals("RunePropagation", StringComparison.OrdinalIgnoreCase)
        || texture.Equals("RemnantRunePropagation", StringComparison.OrdinalIgnoreCase);

    private string ReadWideString(nint address, int maxCharacters)
    {
        if (!ValidPointer(address)) return string.Empty;
        byte[] bytes = memory.ReadArray<byte>(address, maxCharacters * 2);
        if (bytes.Length == 0 && maxCharacters > 128) bytes = memory.ReadArray<byte>(address, 256);
        for (int i = 0; i + 1 < bytes.Length; i += 2)
            if (bytes[i] == 0 && bytes[i + 1] == 0) return Encoding.Unicode.GetString(bytes, 0, i);
        return string.Empty;
    }

    private static bool ValidPointer(nint address) => address.ToInt64() is >= 65536 and <= 140737488355327L;
}
