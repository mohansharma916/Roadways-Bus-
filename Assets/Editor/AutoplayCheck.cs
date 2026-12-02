using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// Play-test every level through the real game code:
///   Unity -batchmode -projectPath . -executeMethod AutoplayCheck.Run -logFile Logs/autoplay.log
/// Level 1 also spends Shuffle and VIP, level 3 spends Sort; level 2 first parks vehicles in a bad order until the
/// "out of space" popup shows, revives, then restarts. Otherwise vehicles are tapped in their LevelData
/// (winning) order whenever a bay is free, at 3x speed. Exits 0 when all levels are won, 1 on an
/// unexpected loss, a bump, a stall or a failed check. Saves 720x1600 captures to Logs/.
/// Resets this project's PlayerPrefs (level, coins, boosters).
[InitializeOnLoad]
public static class AutoplayCheck
{
    const string ActiveKey = "AutoplayCheck.Active";
    const float Speed = 3f, StallSeconds = 120f;

    static GameManager attempt;            // a new GameManager means a new level attempt
    static double start, lastTap;
    static int shots;
    static bool done, boostersUsed, loseChecked;
    static VehicleController lastTapped;
    static readonly HashSet<VehicleController> blocked = new HashSet<VehicleController>();

    static AutoplayCheck()
    {
        if (SessionState.GetBool(ActiveKey, false)) EditorApplication.update += Drive;
    }

    public static void Run()
    {
        EditorSceneManager.OpenScene(GameAssetGenerator.ScenePath);
        PlayerPrefs.DeleteAll();
        SessionState.SetBool(ActiveKey, true);
        EditorApplication.EnterPlaymode();
    }

    /// Batch: regenerate everything, then play-test it, in one editor launch.
    public static void GenerateAndRun()
    {
        GameAssetGenerator.GenerateAll();
        Run();
    }

    [MenuItem("Tools/BusJam/Autoplay All Levels")]
    static void RunFromMenu() => Run();

    static void Drive()
    {
        if (!EditorApplication.isPlaying) return;
        var gm = GameManager.Instance;
        if (gm == null) return;
        Application.runInBackground = true;   // batch mode has no focus; without this game time stands still
        EditorApplication.isPaused = false;   // Unity's own search indexer can throw at batch startup and trip Error Pause
        double now = EditorApplication.timeSinceStartup;
        int level = gm.LevelNumber;

        if (gm != attempt)
        {
            attempt = gm;
            start = now;
            shots = 0;
            done = false;
            lastTapped = null;
            blocked.Clear();
        }
        if (done) return;

        if (shots == 0 && now - start > 0.5) { Capture(gm, $"Logs/shot_level{level}_start.png"); shots++; }
        if (shots == 1 && now - start > 4.0) { Capture(gm, $"Logs/shot_level{level}_play.png"); shots++; }

        bool provoking = level == 2 && !loseChecked;
        if (gm.State == GameState.Won)
        {
            done = true;
            if (provoking) { Fail("level 2 was won while trying to run out of space"); return; }
            if (level == 1 && !CheckSpent(gm, BoosterType.Shuffle, BoosterType.Vip)) return;
            if (level == 3 && !CheckSpent(gm, BoosterType.Sort)) return;
            Debug.Log($"[Autoplay] Level {level} won in {now - start:0.0}s");
            if (level >= 5) Finish(0);
            else gm.NextLevel();
            return;
        }
        if (gm.State == GameState.Lost)
        {
            done = true;
            if (!provoking) { Fail($"level {level} lost: out of parking space"); return; }
            CheckReviveThenRestart(gm, now);
            return;
        }
        if (now - start > StallSeconds)
        {
            Fail($"level {level} stalled: {gm.Vehicles.Count} vehicles and {gm.Queue.Remaining} passengers left");
            return;
        }

        Time.timeScale = Speed;
        if (lastTapped != null && lastTapped.CurrentState == VehicleController.State.Bumping)
        {
            if (!provoking) { Fail($"{lastTapped.name} at {lastTapped.transform.position} was blocked"); return; }
            blocked.Add(lastTapped);
            lastTapped = null;
        }

        if (level == 1) UseShuffleAndVip(gm, now);
        if (level == 3) UseSort(gm);
        if (now - lastTap < 0.12 || !gm.Slots.HasFreeSlot) return;

        if (provoking)
        {
            // the end of the winning order first: wrong colours fill the bays
            for (int i = gm.Vehicles.Count - 1; i >= 0; i--)
                if (TryTap(gm.Vehicles[i], now)) return;
            blocked.Clear();   // everything tried was blocked; retry as the lot opens up
            return;
        }
        foreach (var v in gm.Vehicles)
            if (TryTap(v, now)) return;
    }

    static bool TryTap(VehicleController v, double now)
    {
        if (v.CurrentState != VehicleController.State.InLot || blocked.Contains(v)) return false;
        v.OnTapped();
        lastTapped = v;
        lastTap = now;
        return true;
    }

    /// Shuffle at once, then arm VIP so the first tap flies.
    static void UseShuffleAndVip(GameManager gm, double now)
    {
        if (boostersUsed || now - start < 0.3) return;
        boostersUsed = true;
        gm.UseBooster(BoosterType.Shuffle);
        gm.UseBooster(BoosterType.Vip);
        if (!gm.IsVipModeActive) Fail("VIP booster did not arm");
    }

    /// Sort only spends itself when it actually reorders the queue, so keep offering it until it does.
    static void UseSort(GameManager gm)
    {
        if (gm.BoosterCount(BoosterType.Sort) == 0) return;   // spent (with none left, using it would buy one)
        foreach (var v in gm.Slots.Occupants)
        {
            if (!v.HasFreeSeat || gm.Queue.FrontRowHas(v.Color)) continue;
            gm.UseBooster(BoosterType.Sort);
            return;
        }
    }

    static bool CheckSpent(GameManager gm, params BoosterType[] boosters)
    {
        foreach (var b in boosters)
        {
            if (gm.BoosterCount(b) == 0) continue;
            Fail($"booster {b} was not spent ({gm.BoosterCount(b)} left)");
            return false;
        }
        Debug.Log($"[Autoplay] {string.Join(", ", boosters)} booster(s) used and spent");
        return true;
    }

    static void CheckReviveThenRestart(GameManager gm, double now)
    {
        Debug.Log($"[Autoplay] Level 2 ran out of space after {now - start:0.0}s (expected)");
        Capture(gm, "Logs/shot_level2_lost.png");
        gm.Revive();
        if (gm.State != GameState.Playing || !gm.Slots.HasFreeSlot)
        {
            Fail("revive did not reopen play with a free bay");
            return;
        }
        Debug.Log("[Autoplay] Revive opened a bay; restarting level 2 to play it properly");
        loseChecked = true;
        gm.RestartLevel();
    }

    static void Fail(string message)
    {
        Debug.LogError("[Autoplay] FAIL: " + message);
        Finish(1);
    }

    static void Finish(int code)
    {
        done = true;
        SessionState.EraseBool(ActiveKey);
        EditorApplication.update -= Drive;
        if (Application.isBatchMode) EditorApplication.Exit(code);
        else EditorApplication.ExitPlaymode();
    }

    /// Renders the game camera plus the HUD (switched to camera space for the shot) at phone size.
    static void Capture(GameManager gm, string file)
    {
        var cam = gm.cam;
        var canvas = gm.hud.GetComponent<Canvas>();
        var rt = new RenderTexture(720, 1600, 24);
        cam.targetTexture = rt;
        gm.FitCamera();
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = cam;
        canvas.planeDistance = 2f;
        Canvas.ForceUpdateCanvases();
        cam.Render();

        RenderTexture.active = rt;
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllBytes(file, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);

        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        cam.targetTexture = null;
        rt.Release();
        gm.FitCamera();
    }
}
