# RemnantRunes

Community plugin for GameHelper 3.0.10. Custom GameHelper plugin. Recipe data by [PoE2DB](https://poe2db.tw/Runeshape_Combinations).

Install in GameHelper with Plugins > Add from GitHub using this repository URL. Downloadable releases contain the plugin DLL and plugin.json.

Build with the .NET 10 SDK and an extracted GameHelper installation. For example:

```powershell
dotnet build Source/RemnantRunes.csproj -c Release -p:GameHelperRoot="C:/Games/GameHelper" -p:Version=1.0.1
```

The Publish release workflow builds against the selected GameHelper version and prepares a versioned GitHub release. Local game settings and market caches are excluded.

## Golden propagation planning

World predictions use the pre-inscribed rune's exact socket position, the observed Remnant recipe family, the socket capacity, and the area level. Only enabled rune tiers in a gold propagation slot qualify for KEEP or highlights. When a reroll has already been used, low-value confirmed options display PASS. Visible recipe rows are matched by the complete rune sequence and exact gold index when the in-game recipe panel is open. Missing or ambiguous family data displays CHECK rather than guessing across unrelated recipes.

Recipe sequences and level limits: [PoE2DB](https://poe2db.tw/Runeshape_Combinations). Observed family membership and seed locations: [CraftyXII's community research](https://www.reddit.com/r/PathOfExile2/comments/1w1xunr/better_data_this_time/) and [recipe family data](https://docs.google.com/spreadsheets/d/1rNbiMgQt_sDfJ4-Pku8OS5vzD4AJ5MD5UgXhRe6ZHFs/edit?gid=398243269). The embedded family lookup is a community-derived snapshot; in-game rows take precedence when readable.


## Experimental charge route
Enable Experimental explosive route in settings. It reads the visible HUD charge count when available and allows a remaining-charge override. It suggests grid positions within the configured estimated range and radius, prioritizing preferred propagation runes early and larger remnants later. Actual placement and terrain must be verified in game. The overlay sends no input. Recipe estimates for unknown families are marked unverified; visible recipe rows are cached only when they uniquely match a remnant.


## Live offered recipes

The Remnant's displayed reward labels identify the offered Runeshape recipes. Shared seeds and actual socket capacity associate offers with the selected Remnant. The current filled combination does not exclude alternate offers. Gold rune indicators use the actual propagation socket positions. Reroll and pass recommendations use the verified list; partial lists remain under review when no preferred result is verified.

Experimental explosive suggestions can use a nearby or sleeping detonator, the most recent charge, or an explicitly estimated player start. If the HUD count is unavailable, a manual remaining-count override is supported and a one-charge preview is displayed. Actual game terrain and placement restrictions still apply.

