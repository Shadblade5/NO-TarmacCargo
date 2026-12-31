# NO-TarmacCargo

Nuclear Option mod (BepInEx 5): A mod that allows aircraft to modify their cargo loadouts outside of the spawn menu while landed at friendly airfields.

Press **Insert** while landed at/near your faction's airbase to open the cargo
editor panel.
Attempts while airborne or outside friendly base radius are ignored with a log line.

Compatible with the Cargo Manager Plus Mod (Last checked v1.2.1 w/ Tarmac v1.0.0)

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
