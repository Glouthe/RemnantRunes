# RemnantRunes

RemnantRunes is an Expedition planning overlay for **Path of Exile 2** and [GameHelper2](https://github.com/Gordin/GameHelper2). It helps identify valuable Runic Remnants, evaluate their Runeshape Combinations and choose which runes to propagate through an Expedition or Grand Expedition.

The plugin highlights the gold propagation sockets that can carry useful modifiers to subsequent monsters, explains which offered recipes contain those runes, and provides a configurable KEEP/REROLL/PASS recommendation.

## Installation and updates

1. Open GameHelper and select **Plugins > Add from GitHub**.
2. Paste `https://github.com/Glouthe/RemnantRunes` and click **Add**.
3. Enable **RemnantRunes**, then open its settings under **Plugin Settings**.
4. Select the rune tiers you want to highlight. SS and S are enabled by default.

Use **Plugins > Check for updates** to install later releases. The [Releases page](https://github.com/Glouthe/RemnantRunes/releases) contains compatible packages and version-specific changes.

## Atlas: Island Rumours

Open the ocean Atlas and hover a ship to reveal its **Island Rumours**. Each visible English hint gets a coloured tier, the predicted island and a short reward note. Multiple visible rows, including duplicates, are handled individually. The game must expose the hint in its UI. The overlay does not reveal hidden rumours or select an island.

Open **Atlas: Island Rumours → Rumour tiers and rewards** in the plugin settings. The table doubles as a reference for all 20 hints. Choose a goal, show just S+ and A, switch off entire groups, or assign any entry another tier or **Hide**. These controls are independent of rune settings. Adjust position, spacing and vertical alignment, or choose compact labels. **Rune farm + reveals** narrows the list to the rune island, classic Expedition rewards and the extra reveal.

The overlay reads GameHelper UI labels and element bounds. It does not capture the screen or use OCR. With diagnostics enabled, the Atlas status reports how many UI elements and matching rows were found. The grades are editable preferences, not guaranteed profit.

## Ocean ships and locked Remnants

- **Glow S+ ships** draws a pulsing gold ring on visible ships whose Atlas region contains an enabled S+ island. **Preview known islands on hover** shows known island rewards when pointing at a ship, without a modifier key. The data comes from GameHelper Atlas maps and ship UI components, not the screen. Entries may be absent until the game supplies their IDs or the ship's own labels. Region previews can include maps beyond the rumour list. The game's visible rows take priority when present.
- **Show Atlas scan status** includes the number of visible ships and matched regions. Panning and zooming use the live ship position.
- Already activated and rerolled Remnants are excluded from recipe and reroll advice. Random activation with Liquid Verisium cannot be redirected. Recipe boxes only draw on confirmed matching rune icons. A missing or ambiguous icon does not put a box over the reward text.

## Rune priorities

The default priority profile follows the Fubgun Expedition strategy. Customize any tier, individual rune or weight in the plugin settings.

| Tier | Default runes | Default visibility |
| --- | --- | --- |
| SS | Opulent | Enabled |
| S | Power, Death, Bond, Oath | Enabled |
| A | Time, Rebirth | Disabled |
| B | Life, Soul | Disabled |
| C | Other common and lower-priority runes | Disabled |

The tier colors and weights are editable. An optional Fubgun 1.0 profile moves Oath to A tier. Individual overrides let you tailor the recommendations to your strategy.

## How to use the propagation guide

1. Approach a Runic Remnant so its socket bar appears.
2. Look for highlighted gold propagation sockets and the recommendation beneath the bar.
3. Open **Runeshape Combinations** on that Remnant to view the actual offered recipes.
4. The propagation guide identifies the preferred gold-slot runes and ranks compatible recipes by selected tiers, weights and recipe size.
5. Choose a recipe in the game, or use the REROLL/PASS recommendation to decide whether to spend Liquid Verisium or move on.

A gold socket indicates which rune can propagate to later monsters. If a Remnant has multiple gold sockets, each is evaluated. A preferred rune appearing only in an ordinary socket does not qualify as a propagation target. Once a recipe is selected, the guide can identify alternative preferred recipes when the game still allows changes.

Locally stored recipe and seed-family data provide preliminary guidance, using socket capacity, the initial rune position and area level. When the actual Remnant recipe list is open, its offered rewards are matched to the corresponding recipe sequences and take precedence. Incomplete or ambiguous recipe data can produce a CHECK result until the offered list is confirmed.

## Recommendation labels

| Label | Meaning |
| --- | --- |
| KEEP | A current or compatible gold propagation rune matches an enabled tier. |
| PLAN: KEEP | A preferred recipe can fill an eligible gold socket. |
| REROLL | The available data indicates that no enabled priority rune can propagate; reconsider the Remnant before selecting a recipe. |
| PASS | A Remnant has already been rerolled and has no preferred propagation result. |
| CHANGE RECIPE | A different offered recipe may give a preferred propagation rune. |
| CHANGE / PASS | A selected combination has no confirmed preferred result. |
| CHECK | More recipe or socket information is needed for a confident decision. |
| ACTIVE | The encounter has progressed beyond the recipe-planning stage. |

These are advisory labels. Actual recipe selection and rerolling remain player actions.

## Experimental explosive route

Enable **Experimental explosive route** to see numbered suggested charge positions based on available Remnant locations, preferred runes, socket counts and an estimated blast range.

| Setting | Purpose |
| --- | --- |
| Grand Expedition ranges | Select the range profile used for the placement estimate. |
| Remaining charges override | Enter a charge count manually. With zero, the planner attempts to read the Expedition HUD counter. |
| Placement range modifier (%) | Adjust the estimated distance between charges. |
| Blast radius modifier (%) | Adjust the estimated area covered by each charge. |
| Late remnant socket preference | Set the socket count that receives extra priority toward the end of the route. |

The planner prioritizes valuable propagation early and larger remnants later. If the HUD count is unavailable, a one-charge preview can be displayed. It attempts to use the detonator or the last placed charge as its starting point and labels estimates when using the player's position instead.

The route is experimental. It uses approximate geometry and available entity positions; the game determines legal placement, terrain and actual charge coverage. All placement is performed manually by the player.

## Customization and troubleshooting

- Change tier colors, rune weights and individual tier assignments.
- Toggle rune names, gold outlines, recipe highlights, recommendation labels, mod weight and socket counts.
- Adjust ring radius, label position and scan interval to fit your display.
- Enable **Show diagnostics overlay** if a Remnant or recipe is missing. The diagnostics identify scanned Remnants and recipe matching status. When reporting a problem, include the open Runeshape Combinations panel and any diagnostics.

## Türkçe hızlı başlangıç

Atlas'ta bir geminin söylenti listesini aç. **Atlas: Island Rumours** satırları otomatik etiketler. **Rumour tiers and rewards** altında hedef seçebilir, sadece S+ ve A'yı gösterebilir veya her söylentiyi ayrı ayrı değiştirebilirsin. İngilizce söylenti metinleri desteklenir. Bu ayarlar rune önceliklerinden bağımsızdır.

Depo bağlantısını GameHelper'ın **Add from GitHub** bölümüne ekle. SS/S tier rünler varsayılan olarak gösterilir. Remnant'ın tarif ekranını açarak o taştaki golden slotlara gelebilecek rünleri karşılaştır. Rota önerisini denemek için **Experimental explosive route** seçeneğini aç; patlayıcı sayısı okunamazsa ayarlardan elle girebilirsin.

## Data sources and development

- [PoE2DB – Runeshape Combinations](https://poe2db.tw/Runeshape_Combinations) provides the ordered recipe data and level information.
- [Community seed-family research](https://www.reddit.com/r/PathOfExile2/comments/1w1xunr/better_data_this_time/) and the [recipe-family data sheet](https://docs.google.com/spreadsheets/d/1rNbiMgQt_sDfJ4-Pku8OS5vzD4AJ5MD5UgXhRe6ZHFs/edit?gid=398243269) help associate recipes with pre-inscribed rune positions.
- GameHelper exposes the live game UI and entity data used for the overlay.

Build with the .NET 10 SDK and an extracted GameHelper installation.

```powershell
dotnet build Source/RemnantRunes.csproj -c Release -p:GameHelperRoot="C:/Games/GameHelper"
```

The **Publish release** workflow builds against the selected GameHelper tag and packages the plugin DLL and manifest. Local settings are excluded.

See [GitHub Releases](https://github.com/Glouthe/RemnantRunes/releases) for version history and release-specific changes. This README is the general product and usage guide.
