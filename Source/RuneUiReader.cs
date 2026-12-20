using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GameHelper;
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
internal sealed record RecipeRuneMarker(nint Address, RuneDefinition Rune, int GoldIndex, RuneDefinition[] Runes, nint GoldFrameAddress);

internal sealed class RuneUiReader(IRemnantMemory memory)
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

    internal List<RecipeRuneMarker> ScanRecipeGold(nint root, out bool recipeOpen)
    {
        recipeOpen = false;
        var result = new Dictionary<nint, RecipeRuneMarker>();
        var panels = new HashSet<nint>();
        foreach (nint address in VisibleTree(root, 6500))
        {
            if (!TryRawElement(address, out var node)) continue;
            string id = ReadElementId(node);
            string title = Regex.Replace(UiElementBase.ReadLabelText(address), "<[^>]*>", "").Trim();
            bool byId = id.Contains("runeshape") && (id.Contains("combination") || id.Contains("recipe") || id.Contains("tome"))
                || id.Contains("expeditiontome") || id.Contains("expedition2tome");
            bool byTitle = title.Equals("Runeshape Combinations", StringComparison.OrdinalIgnoreCase)
                || title.Equals("Runeshape Recipes", StringComparison.OrdinalIgnoreCase)
                || title.Equals("Available Runeshapes", StringComparison.OrdinalIgnoreCase)
                || title.Equals("Runeshape Tome", StringComparison.OrdinalIgnoreCase);
            if (!byId && !byTitle) continue;
            recipeOpen = true;
            nint panel = address;
            for (int depth = 0; depth < 8 && panel != root && TryRawElement(panel, out var element); depth++)
            {
                if (!panels.Add(panel)) { panel = element.ParentPtr; continue; }
                foreach (nint candidate in VisibleTree(panel, 5000))
                {
                    if (!TryElement(candidate, out var slot) || !IsGoldTexture(ReadTexture(candidate, out _))) continue;
                    nint parent = candidate;
                    for (int depth2 = 0; depth2 < 3 && parent != panel && TryElement(parent, out var slotParent); depth2++)
                    {
                    var children = VisibleTree(parent, 32).ToArray();
                    bool gold = false;
                    var icons = new List<(nint Address, RuneDefinition Rune)>();
                    foreach (nint child in children)
                    {
                        if (!TryElement(child, out _)) continue;
                        string texture = ReadTexture(child, out _);
                        if (IsGoldTexture(texture)) gold = true;
                        if (RuneCatalog.FromIcon(texture) is { } rune) icons.Add(new(child, rune));
                    }
                    // Only associate a gold frame with a single rune in its own UI slot.
                    if (gold && icons.Count == 1 && TryReadRecipeSequence(parent, out var sequence, out int goldIndex)
                        && sequence[goldIndex] == icons[0].Rune)
                    {
                        result.TryAdd(icons[0].Address, new(icons[0].Address, icons[0].Rune, goldIndex, sequence, candidate));
                        break;
                    }
                    parent = slotParent.ParentPtr;
                    }
                }
                panel = element.ParentPtr;
            }
            if (result.Count > 0) break;
        }
        return result.Values.ToList();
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
            if (!id.Contains("expeditionplacedcount") && !label.Contains("Explosives placed", StringComparison.OrdinalIgnoreCase)) continue;
            var match = Regex.Match(label, @"(\d+)\s*/\s*(\d+)");
            if (match.Success && int.TryParse(match.Groups[1].Value, out placed) && int.TryParse(match.Groups[2].Value, out total)
                && total is > 0 and <= 60 && placed >= 0 && placed <= total) return true;
        }
        return false;
    }

    internal bool IsCurrent(RecipeRuneMarker marker) => TryElement(marker.Address, out _)
        && RuneCatalog.FromIcon(ReadTexture(marker.Address, out _)) == marker.Rune
        && TryElement(marker.GoldFrameAddress, out _) && IsGoldTexture(ReadTexture(marker.GoldFrameAddress, out _));

    private bool TryReadRecipeSequence(nint goldSlot, out RuneDefinition[] sequence, out int goldIndex)
    {
        sequence = [];
        goldIndex = -1;
        if (!TryElement(goldSlot, out var gold)) return false;
        nint branch = goldSlot;
        nint parent = gold.ParentPtr;
        for (int depth = 0; depth < 3 && TryElement(parent, out var row); depth++)
        {
            var runes = new List<RuneDefinition>();
            int index = -1;
            bool incomplete = false;
            foreach (nint child in Children(row.ChildrensPtr, 32))
            {
                var icons = VisibleTree(child, 24).Select(address => RuneCatalog.FromIcon(ReadTexture(address, out _)))
                    .Where(rune => rune != null).ToArray();
                if (icons.Length != 1)
                {
                    if (ReadTexture(child, out _).StartsWith("RuneBg", StringComparison.OrdinalIgnoreCase)) incomplete = true;
                    continue;
                }
                if (child == branch) index = runes.Count;
                runes.Add(icons[0]!);
            }
            if (!incomplete && index >= 0 && runes.Count is >= 2 and <= 10 && runes.Count > sequence.Length)
            {
                sequence = runes.ToArray();
                goldIndex = index;
            }
            branch = parent;
            parent = row.ParentPtr;
        }
        return goldIndex >= 0;
    }

    private IEnumerable<nint> VisibleTree(nint root, int limit)
    {
        var pending = new Queue<nint>();
        var visited = new HashSet<nint>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out nint address) && visited.Count < limit)
        {
            if (!visited.Add(address) || !TryRawElement(address, out var element)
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
        if (!tome && !text.StartsWith(TexturePrefix, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        int end = text.IndexOf(".dds", StringComparison.OrdinalIgnoreCase);
        if (end <= prefixLength) return string.Empty;
        string texture = text[prefixLength..end];
        return tome && texture.StartsWith("Tome", StringComparison.OrdinalIgnoreCase) ? "Remnant" + texture[4..] : texture;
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
