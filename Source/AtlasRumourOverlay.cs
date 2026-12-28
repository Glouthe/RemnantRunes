using System.Numerics;
using GameHelper;
using GameHelper.Plugin;
using GameOffsets.Natives;
using GameHelper.RemoteObjects.UiElement;
using ImGuiNET;

namespace RemnantRunes;

internal sealed record RumourRow(nint Address, string Text, IslandRumour Entry, int Index, int Count, int Field);

internal sealed partial class RuneUiReader
{
    // GH 3.0.12 reads +0x358 first and only uses +0x490 if that string is empty.
    // Some widgets use a generic primary label and a distinct display string.
    private string RumourField(nint address, int field)
    {
        if (field == 0) return UiElementBase.ReadLabelText(address);
        if (!memory.TryRead(address + field, out StdWString data) || data.Length is < 6 or > 1024
            || data.Capacity < data.Length || data.Capacity > 8192) return "";
        return memory.ReadId(data) ?? "";
    }

    // The ship, Logbook panel and floating tooltip may live in separate UI branches.
    internal List<RumourRow> ReadRumours(nint root, nint atlas, nint world, nint chat, IEnumerable<nint> ships, out int scanned, out int labels, out bool title)
    {
        var found = new List<RumourRow>();
        var seen = new HashSet<nint>();
        int texts = 0;
        bool header = false;
        bool ReadField(nint address, int field)
        {
            string label = RumourField(address, field);
            if (string.IsNullOrEmpty(label)) return field == 0;
            if (label.Length < 6) return false;
            texts++;
            header |= label.Contains("Island Rumour", StringComparison.OrdinalIgnoreCase)
                || label.Contains("Island Rumor", StringComparison.OrdinalIgnoreCase);
            int before = found.Count;
            foreach (var hit in IslandRumours.ReadLines(label))
                found.Add(new(address, label, hit.Entry, hit.Row, hit.Count, field));
            return found.Count > before;
        }

        void Inspect(nint address)
        {
            if (!seen.Add(address)) return;
            if (ReadField(address, 0)) return;
            // Retry a non-empty but unrecognised primary label against the alternate field.
            if (!ReadField(address, 0x490)) ReadField(address, 0x358);
        }

        // Limit work on very large atlases. The ship controls are already indexed by GameHelper.
        foreach (var ship in ships.Take(64))
        {
            if (!TryElement(ship, out _)) continue;
            foreach (var address in VisibleTree(ship, 72)) Inspect(address);
        }
        if (world != 0)
            foreach (var address in VisibleTree(world, 1800, atlas)) Inspect(address);
        if (found.Count == 0 && atlas != 0)
            foreach (var address in VisibleTree(atlas, 4000)) Inspect(address);
        if (found.Count == 0)
            foreach (var address in VisibleTree(root, 6500, chat)) Inspect(address);
        scanned = seen.Count;
        labels = texts;
        title = header;
        return found;
    }

    // Only descendants of this indexed ship are eligible for pre-hover hints.
    // Skip pooled option lists that contain the entire catalogue.
    internal IslandRumour[] ShipHints(nint ship)
    {
        if (!TryElement(ship, out _)) return [];
        var pending = new Queue<nint>();
        var visited = new HashSet<nint>();
        var rows = new List<IslandRumour>();
        pending.Enqueue(ship);
        while (pending.TryDequeue(out var widget) && visited.Count < 180)
        {
            if (!visited.Add(widget) || !TryRawElement(widget, out var data)) continue;
            string label = UiElementBase.ReadLabelText(widget);
            if (!string.IsNullOrWhiteSpace(label))
                foreach (var line in IslandRumours.ReadLines(label)) rows.Add(line.Entry);
            if (rows.Count > 5) return [];
            foreach (var address in Children(data.ChildrensPtr, 256))
                if (TryRawElement(address, out var child) && child.ParentPtr == widget) pending.Enqueue(address);
        }
        return rows.ToArray();
    }

    internal bool InShip(nint address, nint ship)
    {
        for (int level = 0; level < 20 && address != 0 && ship != 0; level++)
        {
            if (address == ship) return true;
            if (!TryElement(address, out var data)) break;
            address = data.ParentPtr;
        }
        return false;
    }

    internal bool CurrentRumour(RumourRow row, nint root, out Vector2 pos, out Vector2 size)
    {
        pos = size = default;
        nint address = row.Address;
        if (!TryElement(address, out _) || RumourField(address, row.Field) != row.Text) return false;
        // A missing anchor is different from a missing label. Use a list if the panel has no rectangle.
        for (int depth = 0; depth <= 2 && address != 0 && address != root; depth++)
        {
            if (!TryElement(address, out var element)) return false;
            if (PluginUiElementReflection.TryGetAbsoluteRect(address, out pos, out size)
                && size.X > 0 && size.Y > 0 && size.Y / row.Count <= 150) return true;
            address = element.ParentPtr;
        }
        pos = size = default;
        return true;
    }
}

public sealed partial class RemnantRunesCore
{
    private List<RumourRow> rumourRows = [];
    private long atlasRetryUntil;
    private int placedRumours;
    private bool atlasPanelWasVisible;
    private bool sawRumourHeader;
    private int rumourChecks;
    private string rumourMode = "Waiting for UI";
    private readonly List<(Vector2 Top, Vector2 Bottom)> rumourRegions = [];
    private long nextRumourScan;
    private long nextShipRefresh;
    private readonly Dictionary<(int X, int Y), List<IslandRumour>> oceanOffers = [];
    private readonly Dictionary<(int X, int Y), (nint Owner, IslandRumour[] Rows)> shipHints = [];
    private int visibleShips, mappedShips;
    private nint lastHoverShip;
    private long hoverSince;
    private long nextShipHints;
    private int nextShipIndex;
    private nint rumourAtlas;
    private string rumourStatus = "Open the Atlas and hover an ocean ship.";

    private void ResetRumours()
    {
        rumourRows.Clear();
        rumourRegions.Clear();
        nextRumourScan = nextShipRefresh = 0;
        oceanOffers.Clear();
        shipHints.Clear();
        lastHoverShip = 0;
        nextShipIndex = 0;
        nextShipHints = 0;
        hoveredRegion = null;
        visibleShips = mappedShips = 0;
        rumourAtlas = 0;
        atlasRetryUntil = 0;
        placedRumours = 0;
        sawRumourHeader = atlasPanelWasVisible = false;
        rumourStatus = "Waiting for the Atlas.";
    }

    // No modifier key is needed. Resolve offers from Atlas node components before
    // the game decides whether to display a tooltip. Re-read button positions as the Atlas pans.
    private void DrawOceanShips(long now)
    {
        var ui = Core.States.InGameStateObject.GameUi;
        if (rumourAtlas != ui.Atlas.Address)
        {
            oceanOffers.Clear();
            shipHints.Clear();
            nextShipRefresh = 0;
        }
        if (now >= nextShipRefresh)
        {
            nextShipRefresh = now + 400;
            oceanOffers.Clear();
            foreach (var map in ui.AtlasMaps)
            {
                if (string.IsNullOrEmpty(map.MapId) || OceanOffers.Resolve(map.MapId) is not { } entry) continue;
                var key = OceanOffers.Region(map.GridPosition.X, map.GridPosition.Y);
                if (!oceanOffers.TryGetValue(key, out var list)) oceanOffers[key] = list = [];
                list.Add(entry);
            }
        }
        // Some clients populate a ship's child labels without populating its area nodes.
        // Bound the secondary scan so opening the Atlas with many ships does not stall rendering.
        if (now >= nextShipHints && ui.AtlasOceanButtons.Count > 0 && memory.Bind())
        {
            nextShipHints = now + 140;
            int count = ui.AtlasOceanButtons.Count;
            for (int i = 0, reads = 0; i < count && reads < 4; i++)
            {
                if (nextShipIndex >= count) nextShipIndex = 0;
                var ship = ui.AtlasOceanButtons[nextShipIndex++];
                var key = OceanOffers.Region(ship.GridPosition.X, ship.GridPosition.Y);
                if (!ship.IsVisible || oceanOffers.ContainsKey(key)) continue;
                reads++;
                var entries = reader.ShipHints(ship.Address);
                if (entries.Length > 0) shipHints[key] = (ship.Address, entries);
                else if (ship.Address != lastHoverShip) shipHints.Remove(key);
            }
        }
        var opts = Settings.AtlasRumours;
        var draw = ImGui.GetBackgroundDrawList();
        var mouse = ImGui.GetIO().MousePos;
        var screen = ImGui.GetIO().DisplaySize;
        visibleShips = mappedShips = 0;
        nint hover = 0;
        (int X, int Y) hovered = default;
        Vector2 anchor = default;
        float closest = float.MaxValue;
        foreach (var button in ui.AtlasOceanButtons)
        {
            if (!button.IsVisible) continue;
            var ship = ui.Atlas[button.Index];
            if (ship == null || ship.Address != button.Address || !ship.IsVisible) continue;
            var pos = ship.Position;
            var size = ship.Size;
            if (size.X < 4 || size.Y < 4 || !float.IsFinite(pos.X + pos.Y + size.X + size.Y)) continue;
            var center = pos + size / 2;
            if (center.X < 0 || center.Y < 0 || center.X > screen.X || center.Y > screen.Y) continue;
            visibleShips++;
            var key = OceanOffers.Region(button.GridPosition.X, button.GridPosition.Y);
            float distance = Vector2.DistanceSquared(mouse, center);
            if (distance < closest && mouse.X >= pos.X && mouse.Y >= pos.Y
                && mouse.X <= pos.X + size.X && mouse.Y <= pos.Y + size.Y)
            {
                closest = distance;
                hover = button.Address;
                hovered = key;
                anchor = center;
            }
            IReadOnlyList<IslandRumour>? offers = oceanOffers.GetValueOrDefault(key);
            if (offers == null && shipHints.TryGetValue(key, out var hint) && hint.Owner == button.Address) offers = hint.Rows;
            if (offers == null) continue;
            mappedShips++;
            var best = OceanOffers.Best(offers, opts);
            if (!opts.GlowShips || best == null || opts.Tier(best) != "S+") continue;
            float radius = Math.Clamp(Math.Max(size.X, size.Y) * .56f, 15, 55);
            float pulse = .5f + .5f * MathF.Sin(now * .005f);
            draw.AddCircle(center, radius + 3 + 4 * pulse, 0x5740CBFF, 40, 5);
            draw.AddCircle(center, radius, 0xFF40DEFF, 40, 2.5f);
            DrawLabel(draw, center + new Vector2(8, -radius - 17), "S+", 0xFF40DEFF);
        }
        if (hover != lastHoverShip)
        {
            lastHoverShip = hover;
            hoverSince = now;
            nextRumourScan = 0;
            rumourRows.Clear();
        }
        hoveredRegion = hover == 0 ? null : hovered;
        hoverPoint = anchor;
    }

    private (int X, int Y)? hoveredRegion;
    private Vector2 hoverPoint;

    private void DrawShipPreview()
    {
        if (hoveredRegion is not { } key) return;
        if (rumourRows.Count > 0)
        {
            // Only associate a live tooltip with its ship if the label belongs to that ship.
            var direct = rumourRows.Where(r => reader.InShip(r.Address, lastHoverShip)).Select(r => r.Entry).ToArray();
            if (direct.Length is > 0 and <= 5) shipHints[key] = (lastHoverShip, direct);
            return;
        }
        if (!Settings.AtlasRumours.ShipPreview) return;
        IReadOnlyList<IslandRumour>? offers = oceanOffers.GetValueOrDefault(key);
        bool fromRegion = offers != null;
        if (!fromRegion && shipHints.TryGetValue(key, out var hint) && hint.Owner == lastHoverShip) offers = hint.Rows;
        if (offers == null)
        {
            if (Environment.TickCount64 - hoverSince > 450)
                DrawLabel(ImGui.GetBackgroundDrawList(), new(22, 124), "Ship: no known islands yet - open Island Rumours once", 0xFF90DDFF);
            return;
        }
        var display = ImGui.GetIO().DisplaySize;
        var draw = ImGui.GetBackgroundDrawList();
        var opts = Settings.AtlasRumours;
        var entries = fromRegion ? OceanOffers.GroupRegion(offers, opts)
            : offers.Where(opts.Show).Select(entry => (Entry: entry, Nodes: 1)).ToArray();
        if (entries.Length == 0) return;
        var lines = entries.Select(row => (row.Entry, Text: $"{row.Entry.Hint}  {opts.Label(row.Entry)}"
            + (row.Nodes > 1 ? $"  [{row.Nodes} nodes]" : ""))).ToArray();
        string title = fromRegion ? $"ATLAS REGION  |  {entries.Length} types / {entries.Sum(x => x.Nodes)} nodes"
            : "SHIP  |  Island Rumours";
        float width = Math.Max(ImGui.CalcTextSize(title).X, lines.Max(row => ImGui.CalcTextSize(row.Text).X));
        float pitch = ImGui.GetTextLineHeight() + 8;
        float x = hoverPoint.X + 65;
        if (x + width > display.X - 10) x = hoverPoint.X - width - 65;
        x = Math.Max(7, x);
        float top = Math.Clamp(hoverPoint.Y - 64, 20, Math.Max(20, display.Y - 10 - pitch * (lines.Length + 1)));
        DrawLabel(draw, new(x, top), title, 0xFFECD9BF);
        int i = 0;
        foreach (var (entry, line) in lines)
        {
            float y = top + ++i * pitch;
            if (y + pitch > display.Y) break;
            DrawLabel(draw, new(x, y), line, ImGui.ColorConvertFloat4ToU32(RumourColor(opts.Tier(entry))));
        }
    }

    private void DrawAtlasRumours(nint root, bool panelKnown)
    {
        try
        {
            var ui = Core.States.InGameStateObject.GameUi;
            var atlas = ui.Atlas.Address;
            var map = ui.WorldMapPanel.Address;
            long now = Environment.TickCount64;
            if (now < atlasRetryUntil) return;
            DrawOceanShips(now);
            if (now >= nextRumourScan || atlas != rumourAtlas || panelKnown != atlasPanelWasVisible)
            {
                rumourAtlas = atlas;
                atlasPanelWasVisible = panelKnown;
                sawRumourHeader = false;
                nextRumourScan = now + (panelKnown ? 300 : 1200);
                rumourChecks++;
                if (!memory.Bind())
                {
                    rumourRows.Clear();
                    placedRumours = 0;
                    DrawShipPreview();
                    rumourStatus = "GameHelper UI reader unavailable.";
                    return;
                }
                var ships = ui.AtlasOceanButtons.Where(b => b.IsVisible).OrderByDescending(b => b.Address == lastHoverShip).Select(b => b.Address).ToArray();
                rumourRows = reader.ReadRumours(root, atlas, map, ui.ChatParent.Address, ships,
                    out int scanned, out int labels, out bool header);
                sawRumourHeader = header;
                rumourMode = panelKnown ? "Atlas" : "UI fallback";
                rumourStatus = $"{rumourMode} #{rumourChecks}: ships {ships.Length}, UI {scanned}, text {labels}, title {(header ? "yes" : "no")}, matched {rumourRows.Count}";
                if (rumourRows.Count != 0) nextRumourScan = now + 190;
            }

            var options = Settings.AtlasRumours;
            var screen = ImGui.GetIO().DisplaySize;
            var draw = ImGui.GetBackgroundDrawList();
            placedRumours = 0;
            rumourRegions.Clear();
            nint previous = 0;
            Vector2 pos = default, size = default;
            bool live = false;
            foreach (var row in rumourRows)
            {
                if (!options.Show(row.Entry)) continue;
                if (previous != row.Address)
                {
                    previous = row.Address;
                    live = reader.CurrentRumour(row, root, out pos, out size);
                }
                if (!live) { nextRumourScan = Math.Min(nextRumourScan, now + 60); continue; }
                if (size == Vector2.Zero)
                {
                    var fallback = new Vector2(24, 124 + placedRumours * (ImGui.GetTextLineHeight() + 10));
                    string line = $"{row.Entry.Hint}  {options.Label(row.Entry)}";
                    DrawLabel(draw, fallback, line, ImGui.ColorConvertFloat4ToU32(RumourColor(options.Tier(row.Entry))));
                    placedRumours++;
                    continue;
                }
                float height = size.Y / row.Count;
                var origin = pos + new Vector2(0, height * row.Index);
                string label = options.Label(row.Entry);
                var measured = ImGui.CalcTextSize(label);
                // The parchment extends beyond short text labels and includes pin controls at both edges.
                float width = Math.Max(size.X, screen.Y * .32f);
                var start = new Vector2(origin.X - (width - size.X) / 2, origin.Y);
                var point = RumourLayout.Place(start, new(width, height), measured, screen, rumourRegions, options);
                if (point == null) continue;
                var color = RumourColor(options.Tier(row.Entry));
                DrawLabel(draw, point.Value, label, ImGui.ColorConvertFloat4ToU32(color));
                rumourRegions.Add((point.Value, point.Value + measured));
                placedRumours++;
            }
            DrawShipPreview();
        }
        catch (Exception ex)
        {
            rumourRows.Clear();
            placedRumours = 0;
            nextRumourScan = atlasRetryUntil = Environment.TickCount64 + 1000;
            rumourStatus = $"Rumour read failed: {ex.GetType().Name}";
        }
    }

    private void DrawRumourDiagnostics()
    {
        if (sawRumourHeader && rumourRows.Count == 0 && !hoveredRegion.HasValue)
            DrawLabel(ImGui.GetBackgroundDrawList(), new(16, 101), "Island Rumours: panel found, no English entries matched", 0xFF90DDFF);
        if ((Settings.ShowDiagnostics || Settings.AtlasRumours.Trace) && Settings.AtlasRumours.Enabled)
            DrawLabel(ImGui.GetBackgroundDrawList(), new(16, 75), $"{rumourStatus} | drawn: {placedRumours} | ships: {mappedShips}/{visibleShips}", 0xFF90DDFF);
    }

    private static Vector4 RumourColor(string tier) => tier switch
    {
        "S+" => new(1f, .79f, .24f, 1),
        "A" => new(.38f, 1f, .60f, 1),
        "B" => new(.50f, .79f, 1f, 1),
        "C" => new(.82f, .73f, 1f, 1),
        _ => new(1f, .47f, .42f, 1)
    };

    private void DrawRumourOptions()
    {
        var options = Settings.AtlasRumours;
        ImGui.Checkbox("Atlas: Island Rumours", ref options.Enabled);
        ImGui.Checkbox("Glow S+ ships", ref options.GlowShips);
        ImGui.Checkbox("Preview known islands on hover", ref options.ShipPreview);
        ImGui.TextUnformatted($"Ships: {visibleShips} on screen / {mappedShips} matched");
        ImGui.TextWrapped($"{rumourStatus} | drawn: {placedRumours} | ships: {mappedShips}/{visibleShips}");
        ImGui.Checkbox("Show Atlas scan status", ref options.Trace);
        if (!ImGui.TreeNode("Rumour tiers and rewards##island-rumours")) return;
        ImGui.PushID("island-rumours");
        ImGui.Combo("Goal", ref options.Focus, new[] { "All", "Grand Expeditions", "Bosses", "Gold and XP", "Rune farm + reveals" }, 5);
        ImGui.Checkbox("S+ and A only", ref options.OnlyTop);
        ImGui.Checkbox("Grand Expeditions", ref options.ShowGrand);
        ImGui.SameLine(); ImGui.Checkbox("Unique maps", ref options.ShowUnique);
        ImGui.SameLine(); ImGui.Checkbox("Bosses", ref options.ShowBoss);
        ImGui.Checkbox("Show island", ref options.ShowIsland);
        ImGui.SameLine(); ImGui.Checkbox("Show reward", ref options.ShowReward);
        ImGui.Checkbox("Compact (omit island name)", ref options.Compact);
        ImGui.Combo("Position", ref options.Side, new[] { "Auto", "Left", "Right", "Above" }, 4);
        ImGui.SliderInt("Gap (px)", ref options.Gap, 0, 100);
        ImGui.SliderInt("Vertical offset (px)", ref options.OffsetY, -120, 120);

        ImGui.TextWrapped("Atlas Region shows mapped nodes, including repeats. Only the game list confirms visible rumours.");
        ImGui.TextWrapped("Rune farm + reveals: the rune island, classic Expedition drops and the three leylines. Your tier overrides are kept.");
        if (ImGui.Button("Reset island tiers")) options.Overrides.Clear();
        ImGui.SameLine();
        if (ImGui.Button("Reset Atlas options")) Settings.AtlasRumours = options = new();
        foreach (var section in IslandRumours.All.GroupBy(e => e.Kind))
        {
            ImGui.Separator();
            ImGui.TextUnformatted(section.Key.ToString());
            foreach (var entry in section)
            {
                ImGui.PushID(entry.Key);
                string tier = options.Tier(entry);
                ImGui.SetNextItemWidth(82);
                if (ImGui.BeginCombo("##grade", tier))
                {
                    foreach (string value in IslandRumours.Tiers)
                        if (ImGui.Selectable(value, value == tier))
                        {
                            if (value == entry.Tier) options.Overrides.Remove(entry.Key);
                            else options.Overrides[entry.Key] = value;
                        }
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                ImGui.TextColored(RumourColor(tier), entry.Hint);
                ImGui.SameLine();
                ImGui.TextUnformatted(" - " + entry.Island);
                ImGui.TextDisabled(entry.Reward);
                ImGui.PopID();
            }
        }
        ImGui.PopID();
        ImGui.TreePop();
    }
}
