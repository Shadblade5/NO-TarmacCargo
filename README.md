# NO-TarmacCargo

Nuclear Option mod (BepInEx 5): A mod that allows aircraft to modify their cargo loadouts outside of the spawn menu while landed at friendly airfields.

Press **Insert** while landed at/near your faction's airbase to open the cargo
editor panel.
Attempts while airborne or outside friendly base radius are ignored with a log line.

Compatible with the Cargo Manager Plus Mod (Last checked v1.2.1 w/ Tarmac v1.0.0)

## Changelog

### 1.0.1
- Base resolution can no longer bind an enemy airbase: if the captured airbase reference dies, the friendly airbase verified by the gate is reused instead of a blind scene scan
- Cargo target resolution prefers the `UnitCargo` on your controlled aircraft before falling back to a scene scan (no more editing a nearby AI cargo plane)
- Panel open/closed state is derived from the panel itself — no more double-press after the panel is closed externally

### 1.0.0
- Initial release: ground-only, friendly-airfield cargo editor on Insert; ammo/HUD counter refresh fix

## Build

- Requires .NET SDK and the Nuclear Option game folder (references pulled from
  `NuclearOption_Data/Managed` via `GameDir` in the csproj).
- `dotnet build -c Release` then copy `bin/Release/net472/TarmacCargo.dll` into
  `<game>/BepInEx/plugins/`.

## Gate logic

1. `Aircraft.IsLanded()` — game's own check (radar alt < 5 m and speed < 2.5 m/s)
2. `GameManager.GetLocalPlayer<Player>().HQ.AnyNearAirbase(pos, out base)` — position
   must be inside one of the player faction's airfield radii

Log output goes to `BepInEx/plugins/tarmaccargo.log`.

## License

MIT (see LICENSE). AI-assisted project.
