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
    private readonly Dictionary<uint, (string Signature, List<Runeshape> Recipes)> observedRecipes = [];
    private RemnantBar? focusedBar;
    private RemnantPlan focusedPlan = RemnantPlan.Unresolved;
    private bool focusedLive;
    private List<RecipeRuneMarker> recipeMarkers = [];
    private bool recipeOpen;
    private long nextRecipeScan;
    private long lastFocusTime, nextRouteScan;
    private RouteStep[] explosiveRoute = [];
    private string routeStatus = "Waiting for expedition explosives.";
    private readonly HashSet<uint> placedChargeIds = [];
    private uint lastPlacedCharge;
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
        ImGui.Checkbox("Experimental explosive route##RemnantRunes", ref Settings.ShowExplosiveRoute);
        if (Settings.ShowExplosiveRoute)
        {
            ImGui.Checkbox("Grand Expedition ranges##RemnantRunes", ref Settings.RouteGrandExpedition);
            ImGui.SliderInt("Remaining charges override (0 = HUD)", ref Settings.RouteManualRemaining, 0, 60);
            ImGui.SliderFloat("Placement range modifier (%)", ref Settings.RouteRangeModifier, -80, 300);
            ImGui.SliderFloat("Blast radius modifier (%)", ref Settings.RouteRadiusModifier, -80, 300);
            ImGui.SliderInt("Late remnant socket preference", ref Settings.RouteLateSockets, 5, 10);
            ImGui.TextWrapped("Suggested charge positions are estimates. The game validates actual placement and terrain. No input is sent.");
            ImGui.TextWrapped(routeStatus);
        }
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
        if ((Settings.ShowRecipeGuide || Settings.HighlightRecipeRows) && (largePanel || Environment.TickCount64 - lastFocusTime < 3000 || recipeOpen) && Environment.TickCount64 >= nextRecipeScan)
        {
            nextRecipeScan = Environment.TickCount64 + 350;
            try { if (memory.Bind()) recipeMarkers = reader.ScanRecipeGold(root, out recipeOpen); }
            catch { recipeMarkers.Clear(); recipeOpen = false; }
        }
        if (recipeOpen)
        {
            if (recipeMarkers.Count > 0)
            {
                var matches = bars.Where(bar => recipeMarkers.All(marker => IsRecipeForBar(bar, marker))).ToArray();
                if (matches.Length == 1) focusedBar = matches[0];
                else if (focusedBar == null || !matches.Any(bar => bar.EntityId == focusedBar.EntityId)) focusedBar = null;
            }
            focusedLive = false;
            focusedPlan = focusedBar == null ? RemnantPlan.Unresolved : choices.GetValueOrDefault(focusedBar.EntityId) ?? RemnantPlan.Unresolved;
            if (focusedBar != null && recipeMarkers.Count > 0)
            {
                var liveOptions = recipeMarkers.Where(marker => IsRecipeForBar(focusedBar, marker))
                    .Where(reader.IsCurrent)
                    .Select(marker => RuneshapePlanner.Recipes.FirstOrDefault(recipe => recipe.Runes.SequenceEqual(marker.Runes)
                        && area.CurrentAreaLevel >= recipe.Level && area.CurrentAreaLevel <= recipe.MaxLevel)
                        ?? new Runeshape("Visible recipe", 0, 100, marker.Runes))
                    .DistinctBy(recipe => (recipe.Name, string.Join(",", recipe.Runes.Select(rune => rune.Id))))
                    .Select(recipe => RuneshapePlanner.CreateOption(focusedBar, recipe, Settings)).ToArray();
                if (liveOptions.Length > 0)
                {
                    focusedPlan = RuneshapePlanner.FromOptions(liveOptions, Settings, false);
                    focusedLive = true;
                    if (bars.Count(bar => recipeMarkers.All(marker => IsRecipeForBar(bar, marker))) == 1)
                    {
                        string signature = Signature(focusedBar);
                        if (!observedRecipes.TryGetValue(focusedBar.EntityId, out var observed) || observed.Signature != signature)
                            observed = (signature, []);
                        foreach (var option in liveOptions)
                            if (!observed.Recipes.Any(recipe => recipe.Runes.SequenceEqual(option.Recipe.Runes))) observed.Recipes.Add(option.Recipe);
                        observedRecipes[focusedBar.EntityId] = observed;
                    }
                }
            }
            if (Settings.HighlightRecipeRows) DrawRecipeMarkers();
            if (Settings.ShowRecipeGuide && focusedBar != null) DrawRecipeGuide();
            status = $"Runeshape panel: {recipeMarkers.Count} gold rune rows · {(focusedBar == null ? "no unique Remnant match" : $"Remnant #{focusedBar.EntityId}")}";
            if (Settings.ShowDiagnostics) DrawDiagnostics();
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
        if (Settings.ShowExplosiveRoute)
        {
            if (Environment.TickCount64 >= nextRouteScan)
            {
                nextRouteScan = Environment.TickCount64 + 800;
                try { UpdateExplosiveRoute(area, root); }
                catch (Exception ex) { explosiveRoute = []; routeStatus = $"Route unavailable: {ex.GetType().Name}"; }
            }
            DrawExplosiveRoute(area);
        }
        bool hovered = false;
        var cursor = ImGui.GetIO().MousePos;
        foreach (var bar in bars)
        {
            if (!reader.IsCurrent(bar) || !PluginUiElementReflection.TryGetAbsoluteRect(bar.Address, out Vector2 pos, out Vector2 size)) continue;
            bool mouseOnBar = cursor.X >= pos.X - 20 && cursor.X <= pos.X + size.X + 35 && cursor.Y >= pos.Y - 15 && cursor.Y <= pos.Y + size.Y + 20;
            if (!mouseOnBar && game.MouseOverEntity.Id != bar.EntityId) continue;
            focusedBar = bar;
            lastFocusTime = Environment.TickCount64;
            focusedPlan = choices.GetValueOrDefault(bar.EntityId) ?? RemnantPlan.Unresolved;
            focusedLive = false;
            hovered = true;
            break;
        }
        if (hovered && Settings.ShowRecipeGuide) DrawRecipeGuide();
        if (Settings.ShowDiagnostics) DrawDiagnostics();
    }

    private static bool TryGrid(Entity entity, out Vector2 position)
    {
        position = default;
        if (entity.TryGetComponent<Positioned>(out var positioned) && positioned.TryReadGridPosition(out var grid))
            position = new(grid.X, grid.Y);
        else if (entity.TryGetComponent<Render>(out var render)) position = new(render.GridPosition.X, render.GridPosition.Y);
        return float.IsFinite(position.X) && float.IsFinite(position.Y) && position != Vector2.Zero;
    }

    private void UpdateExplosiveRoute(AreaInstance area, nint root)
    {
        explosiveRoute = [];
        var entities = area.AwakeEntities.Values.Where(e => e.IsValid && e.Address != 0).ToArray();
        var detonator = entities.FirstOrDefault(e => e.Path.StartsWith("Metadata/MiscellaneousObjects/Expedition/ExpeditionDetonator", StringComparison.OrdinalIgnoreCase));
        if (detonator == null || !TryGrid(detonator, out Vector2 start)) { routeStatus = "Waiting for detonator and placement data."; return; }
        if (detonator.TryGetComponent<StateMachine>(out var machine) && machine.States.Any(s => s.Name == "activated" && s.Value != 0))
        { routeStatus = "Expedition already detonated."; return; }
        var charges = entities.Where(e => e.Path.Equals("Metadata/MiscellaneousObjects/Expedition/ExpeditionExplosive", StringComparison.OrdinalIgnoreCase)).ToArray();
        var newCharges = charges.Where(e => !placedChargeIds.Contains(e.Id)).ToArray();
        if (newCharges.Length == 1) lastPlacedCharge = newCharges[0].Id;
        placedChargeIds.Clear(); foreach (var charge in charges) placedChargeIds.Add(charge.Id);
        bool automatic = reader.TryReadExplosiveCount(root, out int placed, out int total);
        int budget = Settings.RouteManualRemaining > 0 ? Settings.RouteManualRemaining : automatic ? total - placed : 0;
        if (budget <= 0) { routeStatus = automatic && total == placed ? "All charges placed." : "Charge count not read. Set remaining charges override."; return; }
        bool uncertainStart = false;
        if (charges.Length > 0 || (automatic && placed > 0))
        {
            var last = charges.FirstOrDefault(e => e.Id == lastPlacedCharge);
            if (last == null || !TryGrid(last, out start))
            {
                if (!TryGrid(area.Player, out start)) { routeStatus = "Cannot locate last charge."; return; }
                uncertainStart = true;
            }
        }
        float radius = (Settings.RouteGrandExpedition ? 34 : 28) * (100 + Settings.RouteRadiusModifier) / 100;
        float range = (Settings.RouteGrandExpedition ? 108 : 90) * (100 + Settings.RouteRangeModifier) / 100;
        var placedPositions = charges.Select(e => TryGrid(e, out var p) ? p : (Vector2?)null).OfType<Vector2>().ToArray();
        var targets = new List<RouteTarget>();
        foreach (var bar in bars)
        {
            if (states.GetValueOrDefault(bar.EntityId) is { Activated: >= 3 }) continue;
            var entity = entities.FirstOrDefault(e => e.Id == bar.EntityId);
            if (entity == null || !TryGrid(entity, out var position) || placedPositions.Any(p => Vector2.Distance(p, position) <= radius)) continue;
            var plan = choices.GetValueOrDefault(bar.EntityId);
            var runes = bar.Sockets.Where(s => s.Propagates && s.Rune != null).Select(s => s.Rune!).ToList();
            if (plan is { Estimated: false } && plan.Preferred.FirstOrDefault() is { } best) runes.AddRange(best.Propagated);
            targets.Add(new(bar.EntityId, position, bar.Sockets.Count, runes.DistinctBy(r => r.Id).ToArray()));
        }
        explosiveRoute = ExplosiveRoutePlanner.Plan(start, targets, budget, range, radius, Settings);
        routeStatus = $"Estimated route · {explosiveRoute.Length}/{budget} charges · {explosiveRoute.Sum(s => s.Covered.Length)} remnants" + (uncertainStart ? " · player start estimate" : "") + (automatic ? " · HUD count" : " · manual count");
    }

    private void DrawExplosiveRoute(AreaInstance area)
    {
        var draw = ImGui.GetBackgroundDrawList();
        var world = Core.States.InGameStateObject.CurrentWorldInstance;
        Vector2? last = null;
        int index = 0;
        foreach (var step in explosiveRoute)
        {
            index++;
            int x = (int)step.Position.X, y = (int)step.Position.Y;
            if (y < 0 || y >= area.GridHeightData.Length || x < 0 || x >= area.GridHeightData[y].Length) { last = null; continue; }
            var screen = world.WorldToScreen(step.Position * (250f / 23f), area.GridHeightData[y][x]);
            if (!float.IsFinite(screen.X) || !float.IsFinite(screen.Y) || screen.X < 0 || screen.Y < 0 || screen.X > ImGui.GetIO().DisplaySize.X || screen.Y > ImGui.GetIO().DisplaySize.Y) { last = null; continue; }
            if (last is { } p) draw.AddLine(p, screen, 0xCCFFBB55, 2);
            draw.AddCircleFilled(screen, 13, 0xCC17212C, 20);
            draw.AddCircle(screen, 13, 0xFF55CCFF, 20, 2);
            DrawLabel(draw, screen - new Vector2(7, 28), $"#{index}  ({step.Covered.Length})", 0xFF55CCFF);
            last = screen;
        }
        if (bars.Count > 0) DrawLabel(draw, new Vector2(20, 115), routeStatus, 0xFF55CCFF);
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
        bars = reader.Scan(root, states.Count > 0);
        choices.Clear();
        foreach (var bar in bars)
        {
            RemnantState? state = states.GetValueOrDefault(bar.EntityId);
            var plan = state is { Activated: >= 2 } ? RemnantPlan.Unresolved : RuneshapePlanner.Plan(bar, area.CurrentAreaLevel, Settings);
            if (state is not { Activated: >= 2 } && observedRecipes.TryGetValue(bar.EntityId, out var observed) && observed.Signature == Signature(bar))
            {
                var verified = observed.Recipes.Where(recipe => RuneshapePlanner.MatchesSockets(bar, recipe.Runes))
                    .Select(recipe => RuneshapePlanner.CreateOption(bar, recipe, Settings)).ToArray();
                if (verified.Length > 0) plan = RuneshapePlanner.FromOptions(verified, Settings, false);
            }
            choices[bar.EntityId] = plan;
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
            var best = plan.Estimated ? null : plan.Preferred.FirstOrDefault();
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
            ImGui.TextUnformatted($"{(focusedLive ? "Visible recipe rows" : focusedPlan.Estimated ? "Possible recipes (unverified)" : "Preferred family recipes")}: {focusedPlan.Preferred.Length}/{focusedPlan.Available.Length}");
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
            if (!reader.IsCurrent(marker) || !PluginUiElementReflection.TryGetAbsoluteRect(marker.Address, out Vector2 pos, out Vector2 size)) continue;
            RuneTier tier = Settings.TierFor(marker.Rune);
            if (!Settings.Shows(tier)) continue;
            uint color = ImGui.ColorConvertFloat4ToU32(Settings.Color(tier));
            draw.AddRect(pos - new Vector2(2), pos + size + new Vector2(2), color, 4, ImDrawFlags.None, 3);
            DrawLabel(draw, pos - new Vector2(0, ImGui.GetTextLineHeight() + 2), $"{tier} {marker.Rune.Name} · GOLD", color);
        }
    }

    private static string Signature(RemnantBar bar) => string.Join("|", bar.Sockets.Select(s => $"{s.Rune?.Id}:{s.Propagates}:{s.Unresolved}"));
    private static bool IsRecipeForBar(RemnantBar bar, RecipeRuneMarker marker) =>
        marker.GoldIndex >= 0 && marker.GoldIndex < bar.Sockets.Count
        && bar.Sockets[marker.GoldIndex].Propagates
        && marker.GoldIndex < marker.Runes.Length && marker.Runes[marker.GoldIndex] == marker.Rune
        && RuneshapePlanner.MatchesSockets(bar, marker.Runes);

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
        reader.Reset();
        states.Clear();
        choices.Clear();
        observedRecipes.Clear();
        focusedBar = null;
        focusedPlan = RemnantPlan.Unresolved;
        focusedLive = false;
        recipeMarkers.Clear();
        recipeOpen = false;
        nextRecipeScan = 0;
        lastFocusTime = nextRouteScan = 0;
        explosiveRoute = [];
        placedChargeIds.Clear(); lastPlacedCharge = 0;
        diagnostics.Clear();
        areaAddress = uiRoot = 0;
        nextScan = 0;
        status = "Waiting for an Expedition.";
    }
}
