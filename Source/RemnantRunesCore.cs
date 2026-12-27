using System.Numerics;
using System.Text.Json;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using ImGuiNET;

namespace RemnantRunes;

public sealed partial class RemnantRunesCore : PCore<RemnantRuneSettings>
{
    private const string RemnantEntityPath = "Metadata/MiscellaneousObjects/Expedition2/Expedition2Encounter";
    private readonly GameHelperRemnantMemory memory = new();
    private readonly RuneUiReader reader;
    private List<RemnantBar> bars = [];
    private readonly Dictionary<uint, RemnantState?> states = [];
    private readonly Dictionary<uint, RemnantPlan> choices = [];
    private readonly Dictionary<uint, (string Signature, List<Runeshape> Recipes, bool Complete)> observedRecipes = [];
    private RemnantBar? focusedBar;
    private RemnantPlan focusedPlan = RemnantPlan.Unresolved;
    private bool focusedLive;
    private List<RecipeRuneMarker> recipeMarkers = [];
    private bool recipeOpen;
    private int visibleRecipeCount;
    private long nextRecipeScan;
    private long lastFocusTime, nextRouteScan;
    private RouteStep[] explosiveRoute = [];
    private string routeStatus = "Waiting for expedition explosives.";
    private readonly HashSet<uint> placedChargeIds = [];
    private uint lastPlacedCharge;
    private Vector2? lastDetonatorPosition;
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
        DrawRumourOptions();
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
        // Atlas is a large panel. Read Island Rumours before skipping world-space indicators.
        var ui = game.GameUi;
        bool largePanel = game.GameUi.IsAnyLargePanelOpen;
        bool atlasOpen = (ui.Atlas.Address != 0 && (ui.Atlas.IsVisible || ui.AtlasOceanButtons.Count > 0))
            || (ui.WorldMapPanel.Address != 0 && ui.WorldMapPanel.IsVisible);
        if (Settings.AtlasRumours.Enabled && (atlasOpen || largePanel || Settings.AtlasRumours.Trace))
        {
            DrawAtlasRumours(root, atlasOpen);
            DrawRumourDiagnostics();
            if (atlasOpen || sawRumourHeader || rumourRows.Count > 0) return;
        }
        else if (nextRumourScan != 0) ResetRumours();
        bool wantsRecipes = Settings.ShowRecipeGuide || Settings.HighlightRecipeRows || Settings.ShowAdvice;
        if (wantsRecipes && (largePanel || Environment.TickCount64 - lastFocusTime < 3000 || recipeOpen) && Environment.TickCount64 >= nextRecipeScan)
        {
            nextRecipeScan = Environment.TickCount64 + 350;
            try
            {
                if (memory.Bind())
                {
                    if (!recipeOpen || bars.Count == 0) Scan(area, root);
                    else
                    {
                        // State changes while the recipe picker is open. Retain the last seed until
                        // the picker closes, but never keep advice for a newly activated encounter.
                        foreach (var entity in area.AwakeEntities.Values)
                            if (entity.IsValid && states.ContainsKey(entity.Id))
                                states[entity.Id] = ReadState(entity);
                    }
                    var rows = reader.ScanRecipeRows(root, out recipeOpen, out bool complete);
                    visibleRecipeCount = rows.Count;
                    recipeMarkers.Clear();
                    focusedLive = false;
                    if (recipeOpen && focusedBar != null && states.GetValueOrDefault(focusedBar.EntityId) is { Locked: true })
                    {
                        observedRecipes.Remove(focusedBar.EntityId);
                        focusedPlan = RemnantPlan.Unresolved;
                    }
                    else if (recipeOpen && rows.Count > 0)
                    {
                        var candidates = bars.Where(bar => states.GetValueOrDefault(bar.EntityId) is not { Locked: true })
                            .Select(bar => (Bar: bar, Result: LiveRecipeResolver.Match(bar, rows, complete)))
                            .Where(pair => pair.Result.Matches.Length > 0).ToArray();
                        int mostMatches = candidates.Select(pair => pair.Result.Matches.Length).DefaultIfEmpty(0).Max();
                        candidates = candidates.Where(pair => pair.Result.Matches.Length == mostMatches).ToArray();
                        var selected = candidates.Length == 1 ? candidates[0] : default;
                        if (selected.Bar == null && candidates.Length > 1 && focusedBar != null
                            && Environment.TickCount64 - lastFocusTime < 3000)
                            selected = candidates.FirstOrDefault(pair => pair.Bar.EntityId == focusedBar.EntityId);
                        if (selected.Bar != null && selected.Result != null)
                        {
                            focusedBar = selected.Bar;
                            var liveOptions = selected.Result.Matches.Select(match => RuneshapePlanner.CreateOption(focusedBar, match.Recipe, Settings)).ToArray();
                            focusedPlan = RuneshapePlanner.FromOptions(liveOptions, Settings, selected.Result.Complete);
                            focusedLive = true;
                            foreach (var match in selected.Result.Matches)
                            {
                                var gold = focusedBar.Sockets.Take(match.Recipe.Runes.Length).Select((socket, index) => (socket, index))
                                    .Where(pair => pair.socket.Propagates && Settings.IsPreferred(match.Recipe.Runes[pair.index])).ToArray();
                                foreach (var slot in gold)
                                {
                                    if (match.Row.Slots.Length != match.Recipe.Runes.Length) continue;
                                    recipeMarkers.Add(new(match.Row.Slots[slot.index],
                                        match.Recipe.Runes[slot.index], slot.index, match.Row.Address, match.Row.Text));
                                }
                            }
                            string signature = Signature(focusedBar);
                            if (!observedRecipes.TryGetValue(focusedBar.EntityId, out var observed) || observed.Signature != signature)
                                observed = (signature, [], false);
                            foreach (var option in liveOptions)
                                if (!observed.Recipes.Any(recipe => recipe.Runes.SequenceEqual(option.Recipe.Runes) && recipe.Name == option.Recipe.Name)) observed.Recipes.Add(option.Recipe);
                            observedRecipes[focusedBar.EntityId] = (signature, observed.Recipes, observed.Complete || selected.Result.Complete);
                            choices[focusedBar.EntityId] = focusedPlan;
                        }
                        else focusedPlan = RemnantPlan.Unresolved;
                    }
                    else if (recipeOpen) focusedPlan = RemnantPlan.Unresolved;
                }
            }
            catch (Exception ex) { recipeMarkers.Clear(); recipeOpen = false; status = $"Recipe scan: {ex.GetType().Name}"; }
        }
        if (recipeOpen)
        {
            if (Settings.HighlightRecipeRows) DrawRecipeMarkers();
            if (Settings.ShowRecipeGuide && focusedBar != null) DrawRecipeGuide();
            status = $"Runeshape panel: {visibleRecipeCount} reward rows · {recipeMarkers.Count} preferred gold slots · {(focusedLive ? $"Remnant #{focusedBar!.EntityId}" : "matching offers to Remnant")}";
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
            if (states.GetValueOrDefault(bar.EntityId) is { Locked: true }) continue;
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
        if ((position == Vector2.Zero || !float.IsFinite(position.X) || !float.IsFinite(position.Y)) && entity.TryGetComponent<Render>(out var render))
            position = new(render.GridPosition.X, render.GridPosition.Y);
        return float.IsFinite(position.X) && float.IsFinite(position.Y) && position != Vector2.Zero;
    }

    private static bool IsExpeditionObject(Entity entity, string name) => entity.Path.Contains("Expedition", StringComparison.OrdinalIgnoreCase)
        && entity.Path[(entity.Path.LastIndexOf('/') + 1)..].StartsWith(name, StringComparison.OrdinalIgnoreCase);

    private void UpdateExplosiveRoute(AreaInstance area, nint root)
    {
        explosiveRoute = [];
        var entities = area.AwakeEntities.Values.Concat(area.SleepingEntities.Values).Where(e => e.IsValid && e.Address != 0).DistinctBy(e => e.Id).ToArray();
        var detonator = entities.FirstOrDefault(e => IsExpeditionObject(e, "ExpeditionDetonator") || IsExpeditionObject(e, "Expedition2Detonator"));
        if (detonator != null && detonator.TryGetComponent<StateMachine>(out var machine))
        {
            if (machine.States.Any(s => s.Name == "activated" && s.Value != 0)) { routeStatus = "Expedition already detonated."; return; }
            if (machine.States.Any(s => s.Name == "explosives_placed" && s.Value != 0)) { routeStatus = "All charges placed: detonator ready."; return; }
        }
        if (detonator != null && TryGrid(detonator, out var origin)) lastDetonatorPosition = origin;
        var charges = entities.Where(e => (IsExpeditionObject(e, "ExpeditionExplosive") || IsExpeditionObject(e, "Expedition2Explosive"))
            && !e.Path.Contains("Fuse", StringComparison.OrdinalIgnoreCase) && !e.Path.Contains("Indicator", StringComparison.OrdinalIgnoreCase)).ToArray();
        var newCharges = charges.Where(e => !placedChargeIds.Contains(e.Id)).ToArray();
        if (newCharges.Length == 1) lastPlacedCharge = newCharges[0].Id;
        placedChargeIds.Clear(); foreach (var charge in charges) placedChargeIds.Add(charge.Id);
        bool automatic = reader.TryReadExplosiveCount(root, out int placed, out int total);
        bool preview = !automatic && Settings.RouteManualRemaining == 0;
        int budget = Settings.RouteManualRemaining > 0 ? Settings.RouteManualRemaining : automatic ? total - placed : 1;
        if (budget <= 0) { routeStatus = "All charges placed."; return; }
        if (bars.Count == 0) { routeStatus = "No Remnant locations currently available."; return; }
        Vector2 start = lastDetonatorPosition ?? default;
        bool uncertainStart = lastDetonatorPosition == null;
        if (charges.Length > 0 || (automatic && placed > 0))
        {
            var last = charges.FirstOrDefault(e => e.Id == lastPlacedCharge);
            if (last == null && charges.Length == 1) last = charges[0];
            if (last == null || !TryGrid(last, out start))
            {
                uncertainStart = true;
            }
            else uncertainStart = false;
        }
        if (start == Vector2.Zero || uncertainStart)
            if (!TryGrid(area.Player, out start)) { routeStatus = "Player and explosive positions unavailable."; return; }
        float radius = (Settings.RouteGrandExpedition ? 34 : 28) * (100 + Settings.RouteRadiusModifier) / 100;
        float range = (Settings.RouteGrandExpedition ? 108 : 90) * (100 + Settings.RouteRangeModifier) / 100;
        var placedPositions = charges.Select(e => TryGrid(e, out var p) ? p : (Vector2?)null).OfType<Vector2>().ToArray();
        var targets = new List<RouteTarget>();
        foreach (var bar in bars)
        {
            if (states.GetValueOrDefault(bar.EntityId) is { Locked: true }) continue;
            var entity = entities.FirstOrDefault(e => e.Id == bar.EntityId);
            if (entity == null || !TryGrid(entity, out var position) || placedPositions.Any(p => Vector2.Distance(p, position) <= radius)) continue;
            if (entity.TryGetComponent<StateMachine>(out var remnantMachine) && remnantMachine.States.Any(s => s.Name == "in_range" && s.Value != 0)) continue;
            var plan = choices.GetValueOrDefault(bar.EntityId);
            var runes = bar.Sockets.Where(s => s.Propagates && s.Rune != null).Select(s => s.Rune!).ToList();
            if (plan is { Estimated: false } && plan.Preferred.FirstOrDefault() is { } best) runes.AddRange(best.Propagated);
            targets.Add(new(bar.EntityId, position, bar.Sockets.Count, runes.DistinctBy(r => r.Id).ToArray()));
        }
        explosiveRoute = ExplosiveRoutePlanner.Plan(start, targets, budget, range, radius, Settings);
        routeStatus = (explosiveRoute.Length == 0 ? $"No reachable Remnants · {targets.Count} targets" : $"Estimated route · {explosiveRoute.Length}/{budget} charges · {explosiveRoute.Sum(s => s.Covered.Length)} remnants")
            + (uncertainStart ? " · player start estimate" : "") + (preview ? " · 1-charge preview; press N for HUD count" : Settings.RouteManualRemaining > 0 ? " · manual count" : " · HUD count");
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
            float height = area.Player.TryGetComponent<Render>(out var playerRender) ? playerRender.TerrainHeight : 0;
            if (y >= 0 && y < area.GridHeightData.Length && x >= 0 && x < area.GridHeightData[y].Length) height = area.GridHeightData[y][x];
            var screen = world.WorldToScreen(step.Position * (250f / 23f), height);
            if (!float.IsFinite(screen.X) || !float.IsFinite(screen.Y)) { last = null; continue; }
            var display = ImGui.GetIO().DisplaySize;
            if (screen.X < 0 || screen.Y < 0 || screen.X > display.X || screen.Y > display.Y)
            {
                DrawLabel(draw, Vector2.Clamp(screen, new Vector2(25, 90), display - new Vector2(110, 100)), $"Go to #{index}", 0xFF55CCFF);
                last = null;
                continue;
            }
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
        if (rerolled?.Value is > 0 || activated?.Value is >= 2) return new(activated?.Value ?? 0, rerolled?.Value is > 0);
        return activated == null || rerolled == null ? null : new(activated.Value, false);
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
            if (state is { Locked: true })
            {
                observedRecipes.Remove(bar.EntityId);
                if (focusedBar?.EntityId == bar.EntityId)
                {
                    focusedBar = null;
                    focusedPlan = RemnantPlan.Unresolved;
                    lastFocusTime = 0;
                    recipeMarkers.Clear();
                }
            }
            var plan = state is { Locked: true } ? RemnantPlan.Unresolved : RuneshapePlanner.Plan(bar, area.CurrentAreaLevel, Settings);
            if (state is not { Locked: true } && observedRecipes.TryGetValue(bar.EntityId, out var observed) && observed.Signature == Signature(bar))
            {
                var verified = observed.Recipes.Where(recipe => recipe.Runes.Length <= bar.Sockets.Count)
                    .Select(recipe => RuneshapePlanner.CreateOption(bar, recipe, Settings)).ToArray();
                if (verified.Length > 0) plan = RuneshapePlanner.FromOptions(verified, Settings, observed.Complete);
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
            if (state is { Locked: true }) continue;
            var plan = choices.GetValueOrDefault(bar.EntityId) ?? RemnantPlan.Unresolved;
            var best = plan.Estimated ? null : plan.Preferred.FirstOrDefault();
            for (int index = 0; index < bar.Sockets.Count; index++)
            {
                var socket = bar.Sockets[index];
                if (socket.Unresolved || !socket.Propagates) continue;
                RuneDefinition? predicted = best != null && index < best.Recipe.Runes.Length ? best.Recipe.Runes[index] : socket.Rune;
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
                    string label = predicted != socket.Rune
                        ? $"{tier} {predicted.Name} → {best!.Recipe.Name}"
                        : $"{tier} {predicted.Name} · GOLD";
                    if (!Settings.ShowAdvice && Settings.ShowSocketCount) label += $" · {bar.Sockets.Count}";
                    Vector2 textSize = ImGui.CalcTextSize(label);
                    DrawLabel(draw, center - new Vector2(textSize.X / 2, radius + textSize.Y + 5 - Settings.LabelOffset), label, color);
                }
            }
            if (Settings.ShowAdvice && state.HasValue)
            {
                RuneAdvice advice = RuneRecommendation.Evaluate(bar, state, Settings, plan);
                DrawAdvice(draw, barPos, barSize, advice, bar.Sockets.Count, best != null && bar.Sockets.Any(socket => socket.Propagates && socket.Rune == null));
            }
        }
    }

    private void DrawRecipeGuide()
    {
        if (focusedBar == null || states.GetValueOrDefault(focusedBar.EntityId) is { Locked: true }) return;
        ImGui.SetNextWindowBgAlpha(.94f);
        ImGui.SetNextWindowPos(new Vector2(Math.Max(10, ImGui.GetIO().DisplaySize.X - 460), 180), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Runeshape propagation guide", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs))
        {
            var goldSlots = focusedBar.Sockets.Select((socket, index) => (socket, index)).Where(pair => pair.socket.Propagates).ToArray();
            ImGui.TextUnformatted($"Remnant #{focusedBar.EntityId} · {focusedBar.Sockets.Count} slots");
            ImGui.TextColored(Settings.SSColor, "Gold slot: " + string.Join(", ", goldSlots.Select(pair => $"#{pair.index + 1} {pair.socket.Rune?.Name ?? "empty"}")));
            if (recipeOpen) ImGui.TextUnformatted($"Offered rows read: {visibleRecipeCount} · preferred gold: {recipeMarkers.Count}");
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
            if (focusedPlan.Preferred.Length == 0) ImGui.TextUnformatted(focusedPlan.Resolved ? "No enabled tier can occupy the gold slot." : recipeOpen ? "Matching offered recipes to this Remnant…" : "Open the Remnant list to confirm recipes.");
            RuneAdvice advice = RuneRecommendation.Evaluate(focusedBar, states.GetValueOrDefault(focusedBar.EntityId), Settings, focusedPlan);
            if (Settings.ShowAdvice && states.GetValueOrDefault(focusedBar.EntityId).HasValue) ImGui.TextColored(advice.Preferred ? Settings.KeepColor : advice.Decision is RuneDecision.Reroll or RuneDecision.Rerolled ? Settings.RerollColor : Settings.ReviewColor, AdviceLabel(advice));
        }
        ImGui.End();
    }

    private void DrawRecipeMarkers()
    {
        var draw = ImGui.GetBackgroundDrawList();
        if (focusedBar == null || states.GetValueOrDefault(focusedBar.EntityId) is { Locked: true }) return;
        foreach (var marker in recipeMarkers)
        {
            if (!reader.IsCurrent(marker) || !PluginUiElementReflection.TryGetAbsoluteRect(marker.Address, out Vector2 pos, out Vector2 size)) continue;
            if (size.X < 14 || size.Y < 14 || size.X / size.Y is < .72f or > 1.38f) continue;
            RuneTier tier = Settings.TierFor(marker.Rune);
            if (!Settings.Shows(tier)) continue;
            uint color = ImGui.ColorConvertFloat4ToU32(Settings.Color(tier));
            draw.AddRect(pos - new Vector2(2), pos + size + new Vector2(2), color, 4, ImDrawFlags.None, 3);
        }
    }

    private static string Signature(RemnantBar bar) => string.Join("|", bar.Sockets.Select(s => $"{s.Rune?.Id}:{s.Propagates}:{s.Unresolved}"));
    private static string AdviceLabel(RuneAdvice advice) => advice.Decision switch
        {
            RuneDecision.Keep => "KEEP", RuneDecision.Reroll => "REROLL",
            RuneDecision.Rerolled => "LOCKED",
            RuneDecision.Selected => "SELECTED",
            RuneDecision.Active => "ACTIVE", _ => "CHECK"
        };

    private void DrawAdvice(ImDrawListPtr draw, Vector2 position, Vector2 size, RuneAdvice advice, int sockets, bool predicted)
    {
        string label = AdviceLabel(advice);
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
        ResetRumours();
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
        lastDetonatorPosition = null;
        diagnostics.Clear();
        areaAddress = uiRoot = 0;
        nextScan = 0;
        status = "Waiting for an Expedition.";
    }
}
