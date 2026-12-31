using BepInEx;
using HarmonyLib;
using System;
using System.Linq;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace TarmacCargo
{
    [BepInPlugin("Shadblade5.TarmacCargo", "TarmacCargo", "1.0.1")]
    public class Plugin : BaseUnityPlugin
    {
        // Captured silently from the game's own Initialize call.
        // Unity Object refs (fake-null aware) so destroyed objects read as null after scene changes.
        private static Component boundPanel = null;
        private static UnityEngine.Object capturedUnit = null, capturedBase = null;
        private static string boundUnitName = null, boundBaseName = null;
        private static Type cargoManagerUIType = null;

        private const KeyCode ToggleKey = KeyCode.Insert;

        private static readonly string ProbeLogFile = Path.Combine(BepInEx.Paths.BepInExRootPath, "tarmaccargo.log");

        internal static void Log(string msg)
        {
            Debug.Log("[TarmacCargo] " + msg);
            try { File.AppendAllText(ProbeLogFile, DateTime.Now.ToString("HH:mm:ss") + " " + msg + "\n"); } catch { }
        }

        private void Awake()
        {
            var harmony = new Harmony("shadblade5.tarmaccargo");
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try
                {
                    foreach (var cand in asm.GetTypes()) if (cand.Name == "CargoManagerUI") { t = cand; break; }
                }
                catch { continue; }
                if (t == null) continue;
                cargoManagerUIType = t;
                var mi = AccessTools.Method(t, "Initialize");
                if (mi == null) continue;
                harmony.Patch(mi, postfix: new HarmonyMethod(typeof(Plugin), nameof(OnInitialized)));
                Log("Patched " + t.Assembly.GetName().Name + "!CargoManagerUI.Initialize");
            }
            // --- Vanilla fix: UnitCargo.TryAddUnit/Clear never refresh the ammo counter ---
            // TryAddUnit updates mass/weight but not `ammo`/shownDefinition; only SpawnFromLoadout,
            // DeployNext and RemoveUnitsWithoutDeploy call UpdateAmmo + AccountAmmo. Loading onto a
            // live aircraft (what the tarmac editor does) therefore leaves the HUD showing a stale
            // count/icon. Refresh after every add/clear, exactly like the game's own drop path.
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { foreach (var cand in asm.GetTypes()) if (cand.Name == "UnitCargo" && typeof(MonoBehaviour).IsAssignableFrom(cand)) { t = cand; break; } }
                catch { continue; }
                if (t == null) continue;

                var addMi = AccessTools.Method(t, "TryAddUnit");
                if (addMi != null) harmony.Patch(addMi, postfix: new HarmonyMethod(typeof(Plugin), nameof(TryAddUnit_Postfix)));
                var clearMi = AccessTools.Method(t, "Clear");
                if (clearMi != null) harmony.Patch(clearMi, postfix: new HarmonyMethod(typeof(Plugin), nameof(Clear_Postfix)));
                Log("Patched " + asm.GetName().Name + "!UnitCargo.TryAddUnit/Clear — ammo refresh fix");
                break;
            }

            Log($"Plugin running (v{Info.Metadata.Version}) — ground-only, friendly-airfield cargo editor");
        }

        private static void TryAddUnit_Postfix(object __instance, bool __result)
        {
            if (__result) RefreshCargoAmmo(__instance);
        }

        private static void Clear_Postfix(object __instance)
        {
            RefreshCargoAmmo(__instance);
        }

        // Mirrors what UnitCargo.DeployNext does after every drop:
        //   UpdateAmmo() -> ammo = carriedUnits.Count, shownDefinition = rear-most unit
        //   weaponStation.AccountAmmo() -> station totals from weapon.ammo fields
        //   weaponStation.Updated() -> notify HUD/weapon manager that the station changed
        private static void RefreshCargoAmmo(object unitCargo)
        {
            try
            {
                var t = unitCargo.GetType();
                var updateAmmo = AccessTools.Method(t, "UpdateAmmo");   // private, no args
                if (updateAmmo == null) return;
                updateAmmo.Invoke(unitCargo, null);

                // weaponStation is a protected field on the Weapon base class.
                object station = null;
                for (Type ct = t; ct != null; ct = ct.BaseType)
                {
                    var f = ct.GetField("weaponStation", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (f != null) { station = f.GetValue(unitCargo); break; }
                }
                if (station == null) return;

                var account = AccessTools.Method(station.GetType(), "AccountAmmo");
                account?.Invoke(station, null);
                var updated = AccessTools.Method(station.GetType(), "Updated");
                updated?.Invoke(station, null);
            }
            catch (Exception e) { Log("RefreshCargoAmmo: " + e.GetBaseException().Message); }
        }

        // Parameter names MUST match the game: Initialize(UnitCargo unitCargo, Airbase airbase).
        // v1.8: capture only — never reparent, never touch activeSelf, so the default editor is untouched.
        private static void OnInitialized(Component __instance, object unitCargo, object airbase)
        {
            try
            {
                if (__instance == null || unitCargo == null || airbase == null) return;
                boundPanel = __instance;
                capturedUnit = unitCargo as UnityEngine.Object;
                capturedBase = airbase as UnityEngine.Object;
                boundUnitName = (unitCargo as Component)?.gameObject.name ?? unitCargo.GetType().Name;
                boundBaseName = (airbase as Component)?.gameObject.name ?? airbase.GetType().Name;
                Log($"Captured: {boundUnitName} @ {boundBaseName} (editor left untouched)");
            }
            catch (Exception e) { Log("Postfix error: " + e.GetBaseException()); }
        }

        // True while the game's loadout/spawn menu (and thus its own cargo editor) is on screen.
        private static bool LoadoutMenuOpen()
        {
            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (go == null || !go.name.Contains("SelectionMenu")) continue;
                if (!go.scene.IsValid()) continue;      // skip prefab assets
                if (go.activeInHierarchy) return true;  // menu visible to the player
            }
            return false;
        }

        // Gate: cargo editor is GROUND-ONLY and only within a friendly airfield's radius.
        // Uses the game's own APIs (verified against the decompiled Assembly-CSharp):
        //   CombatHUD.i.aircraft          — aircraft you are currently controlling
        //   Aircraft.IsLanded()           — radarAlt < 5m AND speed < 2.5 m/s (the game's own test)
        //   GameManager.GetLocalPlayer<T> — local player (used by the game itself in CargoManagerUI.OnEnable)
        //   Player.HQ                     — your FactionHQ
        //   FactionHQ.AnyNearAirbase()    — "is this position inside any of MY faction's airfield radii?"
        private static bool CargoGateOpen(out string reason, out Airbase nearBase)
        {
            nearBase = null;
            try
            {
                var hud = SceneSingleton<CombatHUD>.i;
                var ac = hud != null ? hud.aircraft : null;
                if (ac == null) { reason = "no aircraft under control"; return false; }
                if (!ac.IsLanded()) { reason = "aircraft is airborne — cargo editor is ground-only"; return false; }

                if (!GameManager.GetLocalPlayer<NuclearOption.Networking.Player>(out var player) || player.HQ == null)
                { reason = "no local player / faction found"; return false; }

                if (!player.HQ.AnyNearAirbase(ac.transform.position, out nearBase))
                { reason = "not within the radius of a friendly airfield"; return false; }

                reason = null;
                return true;
            }
            catch (Exception e)
            {
                reason = "gate error: " + e.GetBaseException().Message;
                return false;
            }
        }

        private void Update()
        {
            if (!Input.GetKeyDown(ToggleKey)) return;

            // --- GATE: ground-only AND inside a friendly airfield radius ---
            if (!CargoGateOpen(out var gateReason, out var nearBase))
            {
                Log("Insert ignored: " + gateReason + ".");
                return;
            }
            Log($"Gate passed: landed at/near '{nearBase.name}' (friendly)");

            if (LoadoutMenuOpen())
            {
                Log("Insert ignored: loadout menu is open — use the default cargo editor there, or close it first.");
                return;
            }

            try
            {
                // --- 1. Find a live CargoManagerUI panel, or CREATE one (spawn menu is destroyed after Fly) ---
                var ui = boundPanel as Component;
                if (ui == null) ui = FindLiveCargoManagerUI();
                if (ui == null) ui = CreatePanel();
                if (ui == null) { Log("Could not find or create a CargoManagerUI panel."); return; }
                boundPanel = ui;

                // --- 2. Resolve UnitCargo + Airbase: captured refs first, then faction-safe fallbacks ---
                var unit = resolvedUnitCargo();
                var baseObj = resolvedAirbase(nearBase);
                if (unit == null) { Log("No live UnitCargo found in scene — land/spawn a cargo aircraft first."); return; }

                // --- 3. Bind + open/close toggle.
                // Open/closed state is derived from the panel itself, never tracked manually: if the game
                // closes it externally (its own close button, scene unload) our flag can't desync.
                bool isOpen = ui.gameObject.activeInHierarchy;
                if (!isOpen)
                {
                    var init = ui.GetType().GetMethod("Initialize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (init != null && baseObj != null) init.Invoke(ui, new object[] { unit, baseObj });
                    else Log(baseObj == null ? "WARNING: no Airbase in scene — panel opened without rebind" : "WARNING: no Initialize method found");

                    ReparentToGameplayUI(ui);
                    CenterPanel(ui);
                    ui.gameObject.SetActive(true);
                    Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
                    Log($"Panel OPENED — unit={unit.gameObject.name}, base={(baseObj != null ? ((Component)baseObj).gameObject.name : "none")}");
                }
                else
                {
                    ui.gameObject.SetActive(false);
                    Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
                    Log("Panel CLOSED");
                }
            }
            catch (Exception e) { Log("Toggle failed: " + e.GetBaseException()); }
        }

        // Resolve a usable UnitCargo: captured ref if alive, else the one on the controlled aircraft,
        // and only as a last resort any live UnitCargo. A blind first-match scan could bind an AI
        // cargo plane parked nearby — that must not lose to the player's own aircraft.
        private static Component resolvedUnitCargo()
        {
            var unit = capturedUnit as Component;
            if (unit != null) return unit;
            try
            {
                var ac = SceneSingleton<CombatHUD>.i?.aircraft;
                if (ac != null)
                {
                    foreach (var mb in ac.GetComponentsInChildren<MonoBehaviour>(true))
                    {
                        if (mb == null || mb.GetType().Name != "UnitCargo") continue;
                        capturedUnit = mb;
                        Log("Using UnitCargo on controlled aircraft: " + GetHierarchyPath(mb.transform));
                        return mb;
                    }
                }
            }
            catch { /* fall through to scene scan */ }
            foreach (var mb in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (mb == null || mb.GetType().Name != "UnitCargo") continue;
                if (!mb.gameObject.scene.IsValid() || !mb.gameObject.activeInHierarchy) continue;
                capturedUnit = mb;
                Log("Rescanned live UnitCargo: " + GetHierarchyPath(mb.transform));
                return mb;
            }
            return null;
        }

        // Resolve the airbase: captured ref if alive, else the gate-verified friendly base.
        // Never a blind scene scan — first-match could be an ENEMY airbase, which violates the
        // same-faction requirement. nearBase comes from FactionHQ.AnyNearAirbase (already faction-checked).
        private static Component resolvedAirbase(Airbase nearBase)
        {
            var ab = capturedBase as Component;
            if (ab != null) return ab;
            ab = nearBase as Component;
            if (ab != null) capturedBase = ab;
            return ab;
        }

        // v2.1: clone the game's real cargo-editor prefab so every [SerializeField]
        // (dropdown, addButton, cargoSpaceBounds, weightReading, addText, cargoDisplayPrefab)
        // is wired up — a bare AddComponent leaves them all null and Initialize NREs on
        // cargoSpaceBounds.rectTransform. Lesson taken from CargoManagerPlus, which only ever
        // attaches to panels the GAME created (its own runtime UI sidesteps those fields entirely).
        private static Component CreatePanel()
        {
            if (cargoManagerUIType == null) { Log("CreatePanel: CargoManagerUI type unknown"); return null; }
            try
            {
                // 1. Find the prefab/asset template (scene.IsValid()==false → it's an asset, not a live copy).
                GameObject template = null;
                foreach (var mb in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                {
                    if (mb == null || mb.GetType() != cargoManagerUIType) continue;
                    if (mb.gameObject.scene.IsValid()) continue;
                    template = mb.gameObject;
                    break;
                }

                // 2. Clone the found prefab (if we have one), else fall back to bare AddComponent.
                GameObject go;
                if (template != null)
                {
                    go = UnityEngine.Object.Instantiate(template);
                    Log($"CreatePanel: cloned '{template.name}' — children={go.transform.childCount}");
                }
                else
                {
                    go = new GameObject("CargoEditorPanel");
                    Log("CreatePanel: WARNING — no CargoManagerUI prefab found; bare AddComponent cannot wire up UI fields");
                }

                var canvas = FindGameplayCanvas();
                if (canvas != null) go.transform.SetParent(canvas, false);
                else Log("CreatePanel: WARNING — GameplayUICanvas not found, panel will be root-level");

                // 3. Get or add the CargoManagerUI component on this instance.
                var ui = go.GetComponent(cargoManagerUIType);
                if (ui == null)
                    ui = go.AddComponent(cargoManagerUIType); // fallback for bare AddComponent path

                Log($"CreatePanel: added {cargoManagerUIType.Name} to '{(canvas != null ? "GameplayUICanvas" : "root")}' — children={go.transform.childCount}, activeInHierarchy={go.activeInHierarchy}");
                return ui;
            }
            catch (Exception e) { Log("CreatePanel failed: " + e.GetBaseException()); return null; }
        }

        private static Transform FindGameplayCanvas()
        {
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t != null && t.name == "GameplayUICanvas" && t.gameObject.scene.IsValid()) return t;
            return null;
        }

        // Prefer the persistent plain 'HardpointSetSelector' instance; else any live one.
        private static Component FindLiveCargoManagerUI()
        {
            Component fallback = null;
            foreach (var mb in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (mb == null || mb.GetType().Name != "CargoManagerUI") continue;
                if (!mb.gameObject.scene.IsValid()) continue;   // skip prefab assets
                var parentName = mb.transform.parent != null ? mb.transform.parent.name : "";
                if (parentName == "HardpointSetSelector") return mb;
                fallback = fallback ?? mb;
            }
            return fallback;
        }

        private static void ReparentToGameplayUI(Component ui)
        {
            try
            {
                var canvas = FindGameplayCanvas();
                if (canvas != null && ui.transform.parent != canvas) ui.transform.SetParent(canvas, true);
            }
            catch { }
        }

        private static string GetHierarchyPath(Transform t)
        {
            var path = t.name;
            while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
            return path;
        }

        private static void CenterPanel(Component ui)
        {
            var rt = ui.transform as RectTransform;
            if (rt == null) return;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(-150f, -170f);
            rt.offsetMax = new Vector2(150f, 170f);
        }
    }
}
