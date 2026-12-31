# NO-TarmacCargo

Nuclear Option mod (BepInEx 5): a cargo editor for cargo-capable aircraft that is
**ground-only** and only available **inside the radius of a friendly airfield**.

Press **Insert** while landed at/near your faction's airbase to open the cargo
editor panel (cloned from the game's own prefab, so all UI fields are wired).
Attempts while airborne or outside friendly base radius are ignored with a log line.

## Build

- Requires .NET SDK and the Nuclear Option game folder (references pulled from
  `NuclearOption_Data/Managed` via `GameDir` in the csproj).
- `dotnet build -c Release` then copy `bin/Release/net472/CargoUIProbe.dll` into
  `<game>/BepInEx/plugins/`.

## Gate logic (v2.2)

1. `Aircraft.IsLanded()` — game's own check (radar alt < 5 m and speed < 2.5 m/s)
2. `GameManager.GetLocalPlayer<Player>().HQ.AnyNearAirbase(pos, out base)` — position
   must be inside one of the player faction's airfield radii

Log output goes to `BepInEx/plugins/cargoprobe.log`.

## License

MIT (see LICENSE). AI-assisted project.
