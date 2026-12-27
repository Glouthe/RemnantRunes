using System.Numerics;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteObjects.UiElement;
using ImGuiNET;

namespace RemnantRunes;

internal sealed record RumourRow(nint Address, string Text, IslandRumour Entry, int Index, int Count);

internal sealed partial class RuneUiReader
{
    // The ship, Logbook panel and floating tooltip may live in separate UI branches.
    internal List<RumourRow> ReadRumours(nint root, nint atlas, nint world, nint chat, IEnumerable<nint> ships, out int scanned)
    {
        var found = new List<RumourRow>();
        var seen = new HashSet<nint>();
        void Inspect(nint address)
        {
            if (!seen.Add(address)) return;
            string label = UiElementBase.ReadLabelText(address);
            if (string.IsNullOrEmpty(label) || label.Length < 6) return;
            foreach (var hit in IslandRumours.ReadLines(label))
                found.Add(new(address, label, hit.Entry, hit.Row, hit.Count));
        }

        // Limit work on very large atlases. The ship controls are already indexed by GameHelper.
        foreach (var ship in ships.Take(64))
        {
            if (!TryElement(ship, out _)) continue;
            foreach (var address in VisibleTree(ship, 72)) Inspect(address);
        }
        foreach (var address in VisibleTree(world, 900, atlas)) Inspect(address);
        if (found.Count == 0)
            foreach (var address in VisibleTree(root, 2400, world, chat)) Inspect(address);
        if (found.Count == 0)
            foreach (var address in VisibleTree(atlas, 1800)) Inspect(address);
        scanned = seen.Count;
        return found;
    }

    internal bool CurrentRumour(nint address, string text, nint root, out Vector2 pos, out Vector2 size)
    {
        pos = size = default;
        if (!TryElement(address, out _) || UiElementBase.ReadLabelText(address) != text) return false;
        bool anchored = false;
        // An old child can retain its label and local visibility after the parent closes.
        for (int depth = 0; depth < 32; depth++)
        {
            if (address == root) return anchored;
            if (!TryElement(address, out var data)) return false;
            // A text-only widget can have a zero rect. Its enclosing row still carries the bounds.
            if (!anchored && depth <= 2 && PluginUiElementReflection.TryGetAbsoluteRect(address, out pos, out size)
                && size.X > 0 && size.Y > 0) anchored = true;
            if (data.ParentPtr == 0) return anchored;
            address = data.ParentPtr;
        }
        return false;
    }
}

public sealed partial class RemnantRunesCore
{
    private List<RumourRow> rumourRows = [];
    private long atlasRetryUntil;
    private readonly List<(Vector2 Top, Vector2 Bottom)> rumourRegions = [];
    private long nextRumourScan;
    private nint rumourAtlas;
    private string rumourStatus = "Open the Atlas and hover an ocean ship.";

    private void ResetRumours()
    {
        rumourRows.Clear();
        rumourRegions.Clear();
        nextRumourScan = 0;
        rumourAtlas = 0;
        atlasRetryUntil = 0;
        rumourStatus = "Waiting for the Atlas.";
    }

    private void DrawAtlasRumours(nint root)
    {
        try
        {
            var ui = Core.States.InGameStateObject.GameUi;
            var atlas = ui.Atlas.Address;
            long now = Environment.TickCount64;
            if (now < atlasRetryUntil) return;
            if (now >= nextRumourScan || atlas != rumourAtlas)
            {
                rumourAtlas = atlas;
                nextRumourScan = now + 260;
                if (!memory.Bind()) { rumourRows.Clear(); rumourStatus = "UI reader unavailable."; return; }
                var ships = ui.AtlasOceanButtons.Where(b => b.IsVisible).Select(b => b.Address);
                rumourRows = reader.ReadRumours(root, atlas, ui.WorldMapPanel.Address, ui.ChatParent.Address, ships, out int scanned);
                rumourStatus = $"Atlas: {scanned} elements checked, {rumourRows.Count} matching rows";
            }

            var options = Settings.AtlasRumours;
            var screen = ImGui.GetIO().DisplaySize;
            var draw = ImGui.GetBackgroundDrawList();
            if (Settings.ShowDiagnostics) DrawLabel(draw, new(16, 75), rumourStatus, 0xFF90DDFF);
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
                    live = reader.CurrentRumour(row.Address, row.Text, root, out pos, out size);
                }
                if (!live) { nextRumourScan = Math.Min(nextRumourScan, now + 60); continue; }
                float height = size.Y / row.Count;
                if (height is <= 0 or > 150) continue;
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
            }
        }
        catch (Exception ex)
        {
            rumourRows.Clear();
            nextRumourScan = atlasRetryUntil = Environment.TickCount64 + 1000;
            rumourStatus = $"Rumour read failed: {ex.GetType().Name}";
        }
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
        ImGui.TextWrapped(rumourStatus);
        ImGui.TextWrapped("Open Island Rumours on an Atlas ship. Rows appear only when the game exposes their text. Hidden rumours are not counted.");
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
