using System.Numerics;
using System.Text.Json;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using ImGuiNET;

namespace RemnantRunes;

public sealed class RemnantRunesCore : PCore<RemnantRuneSettings>
{
    private const string RemnantEntityPath = "Metadata/MiscellaneousObjects/Expedition2/Expedition2Encounter";
    private readonly GameHelperRemnantMemory memory = new();
    private readonly RuneUiReader reader;
    private List<RemnantBar> bars = [];
    private readonly Dictionary<uint, RemnantState?> states = [];
    private readonly Dictionary<uint, RemnantPlan> choices = [];
    private RemnantBar? focusedBar;
    private RemnantPlan focusedPlan = RemnantPlan.Unresolved;
    private bool focusedLive;
    private List<RecipeRuneMarker> recipeMarkers = [];
    private bool recipeOpen;
    private long nextRecipeScan;
    private readonly List<string> diagnostics = [];
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true, WriteIndented = true };
    private string SettingsPath => Path.Combine(DllDirectory, "config", "settings.json");
    private string? lastSaved;
    private nint areaAddress, uiRoot;
    private long nextScan;
    private string status = "Waiting for an Expedition.";

    public RemnantRunesCore() => reader = new(memory);

    public override string GetDescription() => "Fubgun rune tiers and reroll advice from GameHelper's Remnant UI data.";

    public override void OnEnable(bool isGameOpened)
    {
        Settings = new();
        lastSaved = null;
        try
        {
            if (File.Exists(SettingsPath))
            {
                lastSaved = File.ReadAllText(SettingsPath);
                Settings = JsonSerializer.Deserialize<RemnantRuneSettings>(lastSaved, JsonOptions) ?? new();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[RemnantRunes] Settings: {ex.Message}");
        }
        Settings.Normalize();
        ClearMarkers();
    }

    public override void OnDisable() => ClearMarkers();

    public override void SaveSettings()
    {
        try
        {
            Settings.Normalize();
            string json = JsonSerializer.Serialize(Settings, JsonOptions);
            if (json == lastSaved) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            string temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, SettingsPath, overwrite: true);
            lastSaved = json;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[RemnantRunes] Settings: {ex.Message}");
        }
    }

    public override void DrawSettings()
    {
        ImGui.TextUnformatted("Expedition rune priorities");
        ImGui.Checkbox("SS##RemnantRunes", ref Settings.ShowSS); ImGui.SameLine(); ImGui.ColorEdit4("##SSColor", ref Settings.SSColor, ImGuiColorEditFlags.NoInputs);
        ImGui.Checkbox("S##RemnantRunes", ref Settings.ShowS); ImGui.SameLine(); ImGui.ColorEdit4("##SColor", ref Settings.SColor, ImGuiColorEditFlags.NoInputs);
        ImGui.Checkbox("A##RemnantRunes", ref Settings.ShowA); ImGui.SameLine(); ImGui.ColorEdit4("##AColor", ref Settings.AColor, ImGuiColorEditFlags.NoInputs);
        ImGui.Checkbox("B##RemnantRunes", ref Settings.ShowB); ImGui.SameLine(); ImGui.ColorEdit4("##BColor", ref Settings.BColor, ImGuiColorEditFlags.NoInputs);
        ImGui.Checkbox("C##RemnantRunes", ref Settings.ShowC); ImGui.SameLine(); ImGui.ColorEdit4("##CColor", ref Settings.CColor, ImGuiColorEditFlags.NoInputs);
        ImGui.Checkbox("Show rune names##RemnantRunes", ref Settings.ShowNames);
        ImGui.Checkbox("Draw extra gold outline##RemnantRunes", ref Settings.ShowGoldSocket);
        ImGui.Checkbox("Show compatible recipe guide##RemnantRunes", ref Settings.ShowRecipeGuide);
        ImGui.Checkbox("Highlight gold rune in recipe list##RemnantRunes", ref Settings.HighlightRecipeRows);
        ImGui.Checkbox("Show socket and mod counts##RemnantRunes", ref Settings.ShowSocketCount);
        ImGui.SliderFloat("Minimum ring radius##RemnantRunes", ref Settings.Radius, 8, 60);
        ImGui.SliderFloat("Label position##RemnantRunes", ref Settings.LabelOffset, -100, 100);
        ImGui.SliderInt("Data scan interval (ms)##RemnantRunes", ref Settings.ScanIntervalMs, 50, 1000);
        ImGui.Separator();
        ImGui.Checkbox("Show keep / reroll advice##RemnantRunes", ref Settings.ShowAdvice);
        ImGui.Checkbox("Show mod weight##RemnantRunes", ref Settings.ShowWeight);
        ImGui.ColorEdit4("Keep color##RemnantRunes", ref Settings.KeepColor, ImGuiColorEditFlags.NoInputs);
        ImGui.ColorEdit4("Reroll color##RemnantRunes", ref Settings.RerollColor, ImGuiColorEditFlags.NoInputs);
        ImGui.ColorEdit4("Review color##RemnantRunes", ref Settings.ReviewColor, ImGuiColorEditFlags.NoInputs);
        if (ImGui.TreeNode("Gold rune weights##RemnantRunes"))
        {
            ImGui.SliderInt("SS weight", ref Settings.SSWeight, 0, 200);
            ImGui.SliderInt("S weight", ref Settings.SWeight, 0, 200);
            ImGui.SliderInt("A weight", ref Settings.AWeight, 0, 200);
            ImGui.SliderInt("B weight", ref Settings.BWeight, 0, 200);
            ImGui.SliderInt("C weight", ref Settings.CWeight, 0, 200);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Individual rune tiers and weights##RemnantRunes"))
        {
            foreach (var rune in RuneCatalog.All.Where(rune => rune.Id != "Bait").OrderBy(Settings.TierFor).ThenBy(r => r.Name))
            {
                ImGui.PushID(rune.Id);
                RuneTier tier = Settings.TierFor(rune);
                if (ImGui.BeginCombo(rune.Name, tier.ToString()))
                {
                    foreach (RuneTier option in Enum.GetValues<RuneTier>())
                        if (ImGui.Selectable(option.ToString(), option == tier))
                        {
                            if (option == rune.Tier) Settings.TierOverrides.Remove(rune.Id);
                            else Settings.TierOverrides[rune.Id] = option;
                        }
                    ImGui.EndCombo();
                }
                int weight = Settings.Weight(rune);
                if (ImGui.SliderInt("Weight##rune", ref weight, 0, 200)) Settings.WeightOverrides[rune.Id] = weight;
                if (Settings.WeightOverrides.ContainsKey(rune.Id))
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Reset##weight")) Settings.WeightOverrides.Remove(rune.Id);
                }
                ImGui.PopID();
            }
            if (ImGui.Button("Reset original Fubgun tiers")) { Settings.TierOverrides.Clear(); Settings.WeightOverrides.Clear(); }
            if (ImGui.Button("Fubgun 1.0 tiers (Oath A)")) { Settings.TierOverrides.Clear(); Settings.TierOverrides["Oath"] = RuneTier.A; }
            ImGui.TreePop();
        }
        ImGui.Separator();
        ImGui.Checkbox("Show diagnostics overlay##RemnantRunes", ref Settings.ShowDiagnostics);
        ImGui.TextWrapped(status);
        foreach (string diagnostic in diagnostics) ImGui.TextWrapped(diagnostic);
    }

    public override void DrawUI()
    {
        if (Core.States.GameCurrentState != GameStateTypes.InGameState)
        {
            if (areaAddress != 0) ClearMarkers();
            return;
        }
        if (!Core.Process.Foreground && !Core.IsSettingsMenuOpen) return;
        var game = Core.States.InGameStateObject;
        var area = game.CurrentAreaInstance;
        nint root = game.GameUi.Address;
        if (area.Address == 0 || root == 0)
        {
            ClearMarkers();
            return;
        }
        if (area.Address != areaAddress || root != uiRoot)
        {
            ClearMarkers();
            areaAddress = area.Address;
            uiRoot = root;
        }
        bool largePanel = game.GameUi.IsAnyLargePanelOpen;
        if ((Settings.ShowRecipeGuide || Settings.HighlightRecipeRows) && (focusedBar != null || (largePanel && bars.Count > 0)) && Environment.TickCount64 >= nextRecipeScan)
        {
            nextRecipeScan = Environment.TickCount64 + 600;
            try { recipeMarkers = reader.ScanRecipeGold(root, out recipeOpen); }
            catch { recipeMarkers.Clear(); recipeOpen = false; }
        }
        if (recipeOpen)
        {
            focusedLive = false;
            focusedPlan = focusedBar == null ? RemnantPlan.Unresolved : choices.GetValueOrDefault(focusedBar.EntityId) ?? RemnantPlan.Unresolved;
            if (focusedBar != null && recipeMarkers.Count > 0)
            {
                var liveOptions = recipeMarkers.Where(marker => IsRecipeForFocusedBar(marker))
                    .Select(marker => RuneshapePlanner.Recipes.FirstOrDefault(recipe => recipe.Runes.SequenceEqual(marker.Runes)
                        && area.CurrentAreaLevel >= recipe.Level && area.CurrentAreaLevel <= recipe.MaxLevel)
                        ?? new Runeshape("Visible recipe", 0, 100, marker.Runes))
                    .DistinctBy(recipe => (recipe.Name, string.Join(",", recipe.Runes.Select(rune => rune.Id))))
                    .Select(recipe => RuneshapePlanner.CreateOption(focusedBar, recipe, Settings)).ToArray();
                if (liveOptions.Length > 0)
                {
                    focusedPlan = RuneshapePlanner.FromOptions(liveOptions, Settings, true);
                    focusedLive = true;
                }
            }
            if (Settings.HighlightRecipeRows) DrawRecipeMarkers();
            if (Settings.ShowRecipeGuide && focusedBar != null) DrawRecipeGuide();
            return;
        }
        if (largePanel) return;
        if (Environment.TickCount64 >= nextScan)
        {
            nextScan = Environment.TickCount64 + Math.Clamp(Settings.ScanIntervalMs, 50, 1000);
            try { Scan(area, root); }
            catch (Exception ex)
            {
                bars.Clear();
                diagnostics.Clear();
                status = $"UI data read failed: {ex.GetType().Name}";
            }
        }
        DrawMarkers();
        bool hovered = false;
        var cursor = ImGui.GetIO().MousePos;
        foreach (var bar in bars)
        {
            if (!reader.IsCurrent(bar) || !PluginUiElementReflection.TryGetAbsoluteRect(bar.Address, out Vector2 pos, out Vector2 size)) continue;
            bool mouseOnBar = cursor.X >= pos.X - 20 && cursor.X <= pos.X + size.X + 35 && cursor.Y >= pos.Y - 15 && cursor.Y <= pos.Y + size.Y + 20;
            if (!mouseOnBar && game.MouseOverEntity.Id != bar.EntityId) continue;
            focusedBar = bar;
            focusedPlan = choices.GetValueOrDefault(bar.EntityId) ?? RemnantPlan.Unresolved;
            focusedLive = false;
            hovered = true;
            break;
        }
        if (hovered && Settings.ShowRecipeGuide) DrawRecipeGuide();
        if (Settings.ShowDiagnostics) DrawDiagnostics();
    }

    private static RemnantState? ReadState(Entity entity)
    {
        if (!entity.TryGetComponent<StateMachine>(out var machine)) return null;
        var activated = machine.States.FirstOrDefault(state => state.Name == "activated");
        var rerolled = machine.States.FirstOrDefault(state => state.Name == "is_rerolled");
        return activated == null || rerolled == null ? null : new(activated.Value, rerolled.Value != 0);
    }

    private void Scan(AreaInstance area, nint root)
    {
        diagnostics.Clear();
        states.Clear();
        if (!memory.Bind())
        {
            bars.Clear();
            status = "GameHelper memory reader unavailable.";
            return;
        }
        foreach (Entity entity in area.AwakeEntities.Values)
            if (entity.IsValid && entity.Address != 0 && entity.Path.StartsWith(RemnantEntityPath, StringComparison.OrdinalIgnoreCase))
                states[entity.Id] = ReadState(entity);
        bars = reader.Scan(root);
        choices.Clear();
        foreach (var bar in bars)
        {
            RemnantState? state = states.GetValueOrDefault(bar.EntityId);
            choices[bar.EntityId] = state is { Activated: >= 2 }
                ? RemnantPlan.Unresolved : RuneshapePlanner.Plan(bar, area.CurrentAreaLevel, Settings);
        }
        int matchedStates = bars.Count(bar => states.GetValueOrDefault(bar.EntityId) != null);
        status = $"GameHelper UI data · {bars.Count} Remnants · {matchedStates} entity states · DB {RuneshapePlanner.Recipes.Length} recipes / {RuneshapePlanner.FamilyCount} seed entries";
        foreach (var bar in bars.Take(12))
        {
            RemnantState? state = states.GetValueOrDefault(bar.EntityId);
            RuneAdvice advice = RuneRecommendation.Evaluate(bar, state, Settings, choices.GetValueOrDefault(bar.EntityId));
            string runes = string.Join(", ", bar.Sockets.Where(slot => slot.Rune != null).Select(slot => slot.Rune!.Name + (slot.Propagates ? "+" : "")));
            var plan = choices[bar.EntityId];
            string gold = string.Join(",", bar.Sockets.Select((slot, index) => (slot, index)).Where(pair => pair.slot.Propagates).Select(pair => pair.index + 1));
            diagnostics.Add($"#{bar.EntityId} · {advice.Filled}/{bar.Sockets.Count} · gold {gold} · {plan.Preferred.Length}/{plan.Available.Length} recipes · {advice.Decision} · {runes}");
        }
    }

    private void DrawMarkers()
    {
        var draw = ImGui.GetBackgroundDrawList();
        Vector2 display = ImGui.GetIO().DisplaySize;
        foreach (var bar in bars)
        {
            if (!reader.IsCurrent(bar) || !PluginUiElementReflection.TryGetAbsoluteRect(bar.Address, out Vector2 barPos, out Vector2 barSize)
                || barPos.X + barSize.X < 0 || barPos.Y + barSize.Y < 0 || barPos.X > display.X || barPos.Y > display.Y) continue;
            RemnantState? state = states.GetValueOrDefault(bar.EntityId);
            if (state is { Activated: >= 3 }) continue;
            var plan = choices.GetValueOrDefault(bar.EntityId) ?? RemnantPlan.Unresolved;
            var best = plan.Preferred.FirstOrDefault();
            for (int index = 0; index < bar.Sockets.Count; index++)
            {
                var socket = bar.Sockets[index];
                if (socket.Unresolved || !socket.Propagates) continue;
                RuneDefinition? predicted = socket.Rune ?? (best != null && index < best.Recipe.Runes.Length ? best.Recipe.Runes[index] : null);
                if (predicted == null || !Settings.IsPreferred(predicted)) continue;
                RuneTier tier = Settings.TierFor(predicted);
                if (socket.Rune != null && !reader.IsCurrent(socket)) continue;
                nint element = socket.Rune == null ? socket.Address : socket.IconAddress;
                if (!PluginUiElementReflection.TryGetAbsoluteRect(element, out Vector2 position, out Vector2 size)) continue;
                Vector2 center = position + size / 2;
                uint color = ImGui.ColorConvertFloat4ToU32(Settings.Color(tier));
                float radius = Math.Max(Settings.Radius, Math.Min(size.X, size.Y) / 2 + 1);
                draw.AddCircle(center, radius, 0xD0000000, 32, 4);
                draw.AddCircle(center, radius, color, 32, 2.5f);
                if (Settings.ShowGoldSocket) draw.AddCircle(center, radius + 3, 0xFF42DAFFu, 32, 2);
                if (Settings.ShowNames)
                {
                    string label = socket.Rune == null
                        ? $"{tier} {predicted.Name} → {best!.Recipe.Name}"
                        : $"{tier} {predicted.Name} · GOLD";
                    if (!Settings.ShowAdvice && Settings.ShowSocketCount) label += $" · {bar.Sockets.Count}";
                    Vector2 textSize = ImGui.CalcTextSize(label);
                    DrawLabel(draw, center - new Vector2(textSize.X / 2, radius + textSize.Y + 5 - Settings.LabelOffset), label, color);
                }
            }
            if (Settings.ShowAdvice)
            {
                RuneAdvice advice = RuneRecommendation.Evaluate(bar, state, Settings, plan);
                DrawAdvice(draw, barPos, barSize, advice, bar.Sockets.Count, best != null && bar.Sockets.Any(socket => socket.Propagates && socket.Rune == null));
            }
        }
    }

    private void DrawRecipeGuide()
    {
        if (focusedBar == null) return;
        ImGui.SetNextWindowBgAlpha(.94f);
        ImGui.SetNextWindowPos(new Vector2(Math.Max(10, ImGui.GetIO().DisplaySize.X - 460), 180), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Runeshape propagation guide", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs))
        {
            var goldSlots = focusedBar.Sockets.Select((socket, index) => (socket, index)).Where(pair => pair.socket.Propagates).ToArray();
            ImGui.TextUnformatted($"Remnant #{focusedBar.EntityId} · {focusedBar.Sockets.Count} slots");
            ImGui.TextColored(Settings.SSColor, "Gold slot: " + string.Join(", ", goldSlots.Select(pair => $"#{pair.index + 1} {pair.socket.Rune?.Name ?? "empty"}")));
            if (recipeOpen) ImGui.TextUnformatted($"Gold runes read in game: {recipeMarkers.Count}");
            ImGui.TextUnformatted($"{(focusedLive ? "Visible recipe rows" : "Preferred family recipes")}: {focusedPlan.Preferred.Length}/{focusedPlan.Available.Length}");
            foreach (var option in focusedPlan.Preferred.Take(6))
            {
                var preferredRunes = option.Propagated.Where(Settings.IsPreferred).OrderBy(Settings.TierFor).ThenByDescending(Settings.Weight).ToArray();
                if (preferredRunes.Length == 0) continue;
                string propagation = string.Join(", ", preferredRunes.Select(rune => $"{Settings.TierFor(rune)} {rune.Name}"));
                Vector4 color = Settings.Color(Settings.TierFor(preferredRunes[0]));
                ImGui.TextColored(color, $"{propagation} · {option.Weight}");
                ImGui.SameLine(); ImGui.TextUnformatted($"{option.Recipe.Name} ({option.Recipe.Runes.Length})");
            }
            if (focusedPlan.Preferred.Length == 0) ImGui.TextUnformatted(focusedPlan.Resolved ? "No enabled tier can occupy the gold slot." : "Recipe family not confirmed. Open the Remnant list.");
        }
        ImGui.End();
    }

    private void DrawRecipeMarkers()
    {
        var draw = ImGui.GetBackgroundDrawList();
        foreach (var marker in recipeMarkers)
        {
            if (focusedBar == null || !IsRecipeForFocusedBar(marker)) continue;
            if (!reader.IsCurrent(marker) || !PluginUiElementReflection.TryGetAbsoluteRect(marker.Address, out Vector2 pos, out Vector2 size)) continue;
            RuneTier tier = Settings.TierFor(marker.Rune);
            if (!Settings.Shows(tier)) continue;
            uint color = ImGui.ColorConvertFloat4ToU32(Settings.Color(tier));
            draw.AddRect(pos - new Vector2(2), pos + size + new Vector2(2), color, 4, ImDrawFlags.None, 3);
            DrawLabel(draw, pos - new Vector2(0, ImGui.GetTextLineHeight() + 2), $"{tier} {marker.Rune.Name} · GOLD", color);
        }
    }

    private bool IsRecipeForFocusedBar(RecipeRuneMarker marker) => focusedBar != null
        && marker.GoldIndex >= 0 && marker.GoldIndex < focusedBar.Sockets.Count
        && focusedBar.Sockets[marker.GoldIndex].Propagates
        && marker.GoldIndex < marker.Runes.Length && marker.Runes[marker.GoldIndex] == marker.Rune
        && RuneshapePlanner.MatchesSockets(focusedBar, marker.Runes);

    private void DrawAdvice(ImDrawListPtr draw, Vector2 position, Vector2 size, RuneAdvice advice, int sockets, bool predicted)
    {
        string label = advice.Decision switch
        {
            RuneDecision.Keep => "KEEP", RuneDecision.Reroll => "REROLL",
            RuneDecision.Rerolled => advice.Preferred ? "KEEP" : "PASS",
            RuneDecision.Selected => advice.Preferred ? "KEEP" : "CHANGE / PASS",
            RuneDecision.Active => "ACTIVE", _ => "CHECK"
        };
        if (predicted && advice.Decision == RuneDecision.Keep) label = "PLAN: KEEP";
        Vector4 tint = advice.Decision switch
        {
            RuneDecision.Keep => Settings.KeepColor, RuneDecision.Reroll => Settings.RerollColor,
            RuneDecision.Rerolled or RuneDecision.Selected => advice.Preferred ? Settings.KeepColor : Settings.ReviewColor,
            _ => Settings.ReviewColor
        };
        if (Settings.ShowWeight) label += $"  {advice.Score}";
        if (Settings.ShowSocketCount) label += $"  {advice.Filled}/{sockets}  P{advice.Propagating}/{advice.PropagationSlots}";
        if (advice.Unknown > 0) label += "  ?";
        uint color = ImGui.ColorConvertFloat4ToU32(tint);
        DrawLabel(draw, position + new Vector2(9, size.Y + 4), label, color);
    }

    private static void DrawLabel(ImDrawListPtr draw, Vector2 position, string label, uint color)
    {
        Vector2 size = ImGui.CalcTextSize(label);
        draw.AddRectFilled(position - new Vector2(4, 2), position + size + new Vector2(4, 2), 0xE8080B11, 3);
        draw.AddText(position, color, label);
    }

    private void DrawDiagnostics()
    {
        ImGui.SetNextWindowBgAlpha(.85f);
        if (ImGui.Begin("RemnantRunes diagnostics", ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.TextUnformatted(status);
            foreach (string diagnostic in diagnostics) ImGui.TextUnformatted(diagnostic);
        }
        ImGui.End();
    }

    private void ClearMarkers()
    {
        bars.Clear();
        states.Clear();
        choices.Clear();
        focusedBar = null;
        focusedPlan = RemnantPlan.Unresolved;
        focusedLive = false;
        recipeMarkers.Clear();
        recipeOpen = false;
        nextRecipeScan = 0;
        diagnostics.Clear();
        areaAddress = uiRoot = 0;
        nextScan = 0;
        status = "Waiting for an Expedition.";
    }
}
