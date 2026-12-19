using System.Reflection;
using System.Text;
using GameHelper;
using GameHelper.RemoteObjects.UiElement;
using GameOffsets.Natives;
using GameOffsets.Objects.UiElement;

namespace RemnantRunes;

internal interface IRemnantMemory
{
    bool TryRead<T>(nint address, out T value) where T : unmanaged;
    T[] ReadArray<T>(nint address, int count) where T : unmanaged;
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
}

internal sealed record RuneSocket(nint Address, nint IconAddress, RuneDefinition? Rune, bool Propagates, bool Unresolved);
internal sealed record RemnantBar(nint Address, uint EntityId, IReadOnlyList<RuneSocket> Sockets);
internal sealed record RecipeRuneMarker(nint Address, RuneDefinition Rune, int GoldIndex, RuneDefinition[] Runes);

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

    internal List<RecipeRuneMarker> ScanRecipeGold(nint root, out bool recipeOpen)
    {
        recipeOpen = false;
        var result = new Dictionary<nint, RecipeRuneMarker>();
        foreach (nint address in VisibleTree(root, 3000))
        {
            string title = UiElementBase.ReadLabelText(address).Trim();
            if (!title.Equals("Runeshape Combinations", StringComparison.OrdinalIgnoreCase)
                && !title.Equals("Runeshape Recipes", StringComparison.OrdinalIgnoreCase)
                && !title.Equals("Available Runeshapes", StringComparison.OrdinalIgnoreCase)) continue;
            recipeOpen = true;
            nint panel = address;
            for (int depth = 0; depth < 5 && TryElement(panel, out var element); depth++)
            {
                panel = element.ParentPtr;
                if (panel == 0 || panel == root) break;
                foreach (nint candidate in VisibleTree(panel, 1200))
                {
                    if (!TryElement(candidate, out var slot)) continue;
                    var children = Children(slot.ChildrensPtr, 16);
                    if (children.Length < 2) continue;
                    bool gold = false;
                    var icons = new List<(nint Address, RuneDefinition Rune)>();
                    foreach (nint child in children)
                    {
                        if (!TryElement(child, out _)) continue;
                        string texture = ReadTexture(child, out _);
                        if (texture == "RunePropagation") gold = true;
                        if (RuneCatalog.FromIcon(texture) is { } rune) icons.Add(new(child, rune));
                    }
                    // Only associate a gold frame with a single rune in its own UI slot.
                    if (gold && icons.Count == 1 && TryReadRecipeSequence(candidate, out var sequence, out int goldIndex))
                        result.TryAdd(icons[0].Address, new(icons[0].Address, icons[0].Rune, goldIndex, sequence));
                }
                if (result.Count > 0) break;
            }
            if (result.Count > 0) break;
        }
        return result.Values.ToList();
    }

    internal bool IsCurrent(RecipeRuneMarker marker) => TryElement(marker.Address, out _)
        && RuneCatalog.FromIcon(ReadTexture(marker.Address, out _)) == marker.Rune;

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
            foreach (nint child in Children(row.ChildrensPtr, 32))
            {
                var icons = VisibleTree(child, 24).Select(address => RuneCatalog.FromIcon(ReadTexture(address, out _)))
                    .Where(rune => rune != null).ToArray();
                if (icons.Length != 1) continue;
                if (child == branch) index = runes.Count;
                runes.Add(icons[0]!);
            }
            if (index >= 0 && runes.Count is >= 2 and <= 10)
            {
                sequence = runes.ToArray();
                goldIndex = index;
                return true;
            }
            branch = parent;
            parent = row.ParentPtr;
        }
        return false;
    }

    private IEnumerable<nint> VisibleTree(nint root, int limit)
    {
        var pending = new Queue<nint>();
        var visited = new HashSet<nint>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out nint address) && visited.Count < limit)
        {
            if (!visited.Add(address) || !TryElement(address, out var element)) continue;
            yield return address;
            foreach (nint child in Children(element.ChildrensPtr, 512)) pending.Enqueue(child);
        }
    }

    internal List<RemnantBar> Scan(nint root)
    {
        List<RemnantBar> bars = [];
        nint branch = root;
        foreach (int index in WorldLabelPath)
        {
            if (!TryElement(branch, out var element)) return bars;
            nint[] children = Children(element.ChildrensPtr, 512);
            if (children.Length <= index) return bars;
            branch = children[index];
        }
        if (!TryElement(branch, out var labelContainer)) return bars;
        foreach (nint address in Children(labelContainer.ChildrensPtr, 4096))
            if (TryReadBar(address, branch, out var bar)) bars.Add(bar);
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
        if (children.Length != 5 || !TryElement(children[SocketRowIndex], out var row) || row.ParentPtr != address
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
                if (texture == "RunePropagation")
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
        return ValidPointer(address) && memory.TryRead(address, out data) && data.Self == address;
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
        return tome && texture.StartsWith("Tome", StringComparison.Ordinal) ? "Remnant" + texture[4..] : texture;
    }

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
