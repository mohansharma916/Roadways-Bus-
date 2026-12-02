using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

public class GameManager : MonoBehaviour
{
    public enum Sfx { Tap, Bump, Pop, Depart, Win, Lose }

    public static GameManager Instance { get; private set; }

    public LevelLoader loader;
    public ParkingSlotManager slots;
    public PassengerQueueManager queue;
    public GameHUDController hud;
    public Camera cam;
    public ParticleSystem confettiPrefab, impactPrefab;

    [Header("Camera framing (FOV and pitch stay fixed; height and depth fit the screen)")]
    public float arenaHalfWidth = 6.2f;
    public float arenaBottomZ = -13.4f, arenaTopZ = 13.0f;
    [Range(0f, 0.5f)] public float bottomViewport = 0.14f;    // keeps the lot above the booster bar
    [Range(0.5f, 1f)] public float topViewport = 0.97f;

    [Header("Economy")]
    public int startCoins = 200;
    public int boosterCost = 100;

    public ParkingSlotManager Slots => slots;
    public PassengerQueueManager Queue => queue;
    public GameHUDController Hud => hud;
    public GameState State { get; private set; }
    public bool IsVipModeActive { get; private set; }
    public int LevelNumber { get; private set; }
    public int VehicleMask { get; private set; }
    public IReadOnlyList<VehicleController> Vehicles => vehicles;

    public int Coins
    {
        get => PlayerPrefs.GetInt("coins", startCoins);
        private set { PlayerPrefs.SetInt("coins", value); hud.SetCoins(value); }
    }

    public bool SoundOn
    {
        get => PlayerPrefs.GetInt("sound", 1) == 1;
        private set { PlayerPrefs.SetInt("sound", value ? 1 : 0); AudioListener.volume = value ? 1f : 0f; }
    }

    readonly List<VehicleController> vehicles = new List<VehicleController>();
    int slotMask, boostersUsed;
    bool revived, losePending;
    Vector2Int framedFor;
    AudioSource audioSource;
    AudioClip[] clips;

    void Awake()
    {
        Instance = this;
        Time.timeScale = 1f;
        Application.targetFrameRate = 60;
        QualitySettings.vSyncCount = 0;
        Input.simulateMouseWithTouches = false;   // touches and mouse each take their own path below
        VehicleMask = LayerMask.GetMask("Vehicle");
        slotMask = LayerMask.GetMask("Slot");
        LevelNumber = Mathf.Max(1, PlayerPrefs.GetInt("level", 1));
        AudioListener.volume = SoundOn ? 1f : 0f;
        audioSource = gameObject.AddComponent<AudioSource>();
        clips = BuildSounds();
    }

    void Start()
    {
        FitCamera();
        vehicles.AddRange(loader.Load(LevelNumber));
        queue.Setup(loader.Current.passengers);
        hud.SetLevel(LevelNumber);
        hud.SetCoins(Coins);
        hud.RefreshBoosters();
        State = GameState.Playing;
    }

    void Update()
    {
        if (Screen.width != framedFor.x || Screen.height != framedFor.y) FitCamera();
        if (State != GameState.Playing) return;

        if (Input.touchCount > 0)
        {
            var touch = Input.GetTouch(0);
            if (touch.phase == TouchPhase.Began && !OverUI(touch.fingerId)) Tap(touch.position);
        }
        else if (Input.GetMouseButtonDown(0) && !OverUI(-1))
        {
            Tap(Input.mousePosition);
        }
    }

    static bool OverUI(int pointerId) => EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(pointerId);

    void Tap(Vector2 screenPos)
    {
        var ray = cam.ScreenPointToRay(screenPos);
        // a fat ray as fallback so small vehicles stay easy to hit with a thumb
        if (!Physics.Raycast(ray, out var hit, 300f, VehicleMask | slotMask) &&
            !Physics.SphereCast(ray, 0.35f, out hit, 300f, VehicleMask)) return;

        var vehicle = hit.collider.GetComponent<VehicleController>();
        if (vehicle != null)
        {
            vehicle.OnTapped();
            return;
        }
        var slot = slots.FindByCollider(hit.collider);
        if (slot != null && slot.locked) TryBuySlot(slot);
    }

    void TryBuySlot(ParkingSlotManager.Slot slot)
    {
        if (slot.kind == ParkingSlotManager.Kind.Vip)
        {
            hud.ShowToast("Use the VIP booster to open this bay");
            return;
        }
        if (Coins < slots.unlockCost)
        {
            hud.ShowToast($"Need {slots.unlockCost} coins to open this bay");
            return;
        }
        Coins -= slots.unlockCost;
        slots.Unlock(slot);
        PlaySfx(Sfx.Pop);
    }

    // ---------- flow ----------

    bool AnythingMoving()
    {
        foreach (var v in vehicles) if (v.IsBusy) return true;
        return queue.IsBusy;
    }

    /// Every bay is taken and none of the parked vehicles can take a front-row passenger.
    bool IsOutOfSpace()
    {
        if (slots.HasFreeSlot) return false;
        foreach (var v in slots.Occupants)
            if (v.HasFreeSeat && queue.FrontRowHas(v.Color)) return false;
        return true;
    }

    public void CheckEndConditions()
    {
        if (State != GameState.Playing) return;
        if (vehicles.Count == 0)
        {
            StartCoroutine(Win());
            return;
        }
        if (!losePending && !AnythingMoving() && IsOutOfSpace()) StartCoroutine(LoseAfterSettle());
    }

    IEnumerator LoseAfterSettle()
    {
        losePending = true;
        yield return new WaitForSeconds(0.5f);
        losePending = false;
        if (State != GameState.Playing || AnythingMoving() || !IsOutOfSpace()) yield break;
        State = GameState.Lost;
        PlaySfx(Sfx.Lose);
        hud.ShowLose(!revived && slots.HasLockedSlot);
    }

    IEnumerator Win()
    {
        State = GameState.Won;
        int helps = boostersUsed + (revived ? 1 : 0);
        int stars = helps == 0 ? 3 : helps == 1 ? 2 : 1;
        int reward = 20 + stars * 10;
        Coins += reward;
        PlayerPrefs.SetInt("level", LevelNumber + 1);
        PlayerPrefs.Save();
        PlaySfx(Sfx.Win);
        SpawnConfetti(new Vector3(-2.5f, 3f, 3f));
        SpawnConfetti(new Vector3(2.5f, 3f, 3f));
        yield return new WaitForSeconds(0.6f);
        hud.ShowVictory(LevelNumber, stars, reward);
    }

    public void OnVehicleDeparted(VehicleController v)
    {
        vehicles.Remove(v);
        Destroy(v.gameObject);
        CheckEndConditions();
    }

    public void RestartLevel() => SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);

    public void NextLevel() => RestartLevel();   // the level number was already advanced on win

    public void SetPaused(bool paused)
    {
        if (State != GameState.Playing && State != GameState.Paused) return;
        State = paused ? GameState.Paused : GameState.Playing;
        Time.timeScale = paused ? 0f : 1f;
        hud.ShowPause(paused);
    }

    public void ToggleSound()
    {
        SoundOn = !SoundOn;
        hud.SetSoundLabel(SoundOn);
    }

    public void Revive()
    {
        if (State != GameState.Lost || revived || !slots.UnlockNextLocked()) return;
        revived = true;
        State = GameState.Playing;
        hud.HideLose();
        queue.TriggerBoardingCheck();
    }

    // ---------- boosters ----------

    public int BoosterCount(BoosterType b) => PlayerPrefs.GetInt("booster_" + b, 1);

    void SetBoosterCount(BoosterType b, int n) => PlayerPrefs.SetInt("booster_" + b, n);

    /// Uses one booster; with none left it buys one for coins first.
    public void UseBooster(BoosterType b)
    {
        if (State != GameState.Playing) return;
        if (BoosterCount(b) == 0)
        {
            if (Coins < boosterCost)
            {
                hud.ShowToast($"Need {boosterCost} coins");
                return;
            }
            Coins -= boosterCost;
            SetBoosterCount(b, 1);
        }

        bool used;
        switch (b)
        {
            case BoosterType.Vip: ActivateVip(); used = false; break;   // spent when a vehicle actually flies
            case BoosterType.Sort:
                used = queue.Arrange();
                if (!used) hud.ShowToast(HasOpenSeats() ? "Already in order!" : "Park a vehicle first");
                break;
            default: used = Shuffle(); break;
        }
        if (used) Spend(b);
        hud.RefreshBoosters();
    }

    bool HasOpenSeats()
    {
        foreach (var v in slots.Occupants) if (v.FreeSeats > 0) return true;
        return false;
    }

    void Spend(BoosterType b)
    {
        SetBoosterCount(b, BoosterCount(b) - 1);
        boostersUsed++;
        PlaySfx(Sfx.Pop);
    }

    void ActivateVip()
    {
        if (IsVipModeActive)
        {
            hud.ShowToast("Tap any vehicle!");
            return;
        }
        slots.UnlockVip();
        if (!slots.HasFreeSlot)
        {
            hud.ShowToast("No free bay for the VIP");
            return;
        }
        IsVipModeActive = true;
        slots.SetVipHighlight(true);
        hud.SetBoosterHighlight(BoosterType.Vip, true);
        hud.ShowToast("Tap any vehicle to fly it to the VIP bay");
    }

    /// Called by the vehicle that takes the VIP flight.
    public void ConsumeVip()
    {
        IsVipModeActive = false;
        slots.SetVipHighlight(false);
        hud.SetBoosterHighlight(BoosterType.Vip, false);
        Spend(BoosterType.Vip);
        hud.RefreshBoosters();
    }

    /// Jumble booster: shuffles colors among lot vehicles of the same type, so every color keeps
    /// exactly the seats its passengers need.
    bool Shuffle()
    {
        bool any = false;
        foreach (VehicleType t in Enum.GetValues(typeof(VehicleType)))
        {
            var group = vehicles.FindAll(v => v.type == t && v.CurrentState == VehicleController.State.InLot);
            if (group.Count < 2) continue;
            var colors = group.ConvertAll(v => v.Color);
            for (int i = colors.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                (colors[i], colors[j]) = (colors[j], colors[i]);
            }
            for (int i = 0; i < group.Count; i++)
                group[i].Repaint(colors[i], (group[i].transform.position.z - Board.Bottom) * 0.025f);
            any = true;
        }
        if (!any) hud.ShowToast("Nothing to shuffle");
        return any;
    }

    // ---------- effects ----------

    public void SpawnConfetti(Vector3 at) => Instantiate(confettiPrefab, at, Quaternion.identity);

    public void SpawnImpact(Vector3 at) => Instantiate(impactPrefab, at, Quaternion.identity);

    public void PlaySfx(Sfx s) => audioSource.PlayOneShot(clips[(int)s]);

    static AudioClip[] BuildSounds() => new[]
    {
        Tone(900f, 1200f, 0.05f, 0.25f),   // Tap
        Tone(180f, 90f, 0.12f, 0.5f),      // Bump
        Tone(620f, 1050f, 0.07f, 0.3f),    // Pop
        Tone(260f, 520f, 0.3f, 0.3f),      // Depart
        Tone(520f, 1560f, 0.6f, 0.35f),    // Win
        Tone(400f, 150f, 0.5f, 0.35f),     // Lose
    };

    static AudioClip Tone(float fromHz, float toHz, float seconds, float volume)
    {
        const int rate = 44100;
        int n = Mathf.CeilToInt(rate * seconds);
        var data = new float[n];
        float phase = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n;
            phase += 2f * Mathf.PI * Mathf.Lerp(fromHz, toHz, t) / rate;
            float envelope = Mathf.Min(1f, i / 120f) * (1f - t) * (1f - t);
            data[i] = (Mathf.Sin(phase) + 0.3f * Mathf.Sin(phase * 2f)) * volume * envelope;
        }
        var clip = AudioClip.Create("sfx", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ---------- camera ----------

    /// Keeps the spec's FOV and pitch, then finds the lowest camera that shows the whole arena
    /// between the booster bar and the top of the screen on this aspect ratio.
    public void FitCamera()
    {
        framedFor = new Vector2Int(Screen.width, Screen.height);
        cam.fieldOfView = 28f;
        cam.transform.rotation = Quaternion.Euler(68f, 0f, 0f);
        float lo = 10f, hi = 200f;
        for (int i = 0; i < 40; i++)
        {
            float h = (lo + hi) * 0.5f;
            PlaceCamera(h);
            bool fits = Ground(0.5f, topViewport).z >= arenaTopZ && Ground(0f, bottomViewport).x <= -arenaHalfWidth;
            if (fits) hi = h; else lo = h;
        }
        PlaceCamera(hi);
    }

    void PlaceCamera(float height)
    {
        cam.transform.position = new Vector3(0f, height, 0f);
        float z = Ground(0.5f, bottomViewport).z;
        cam.transform.position = new Vector3(0f, height, arenaBottomZ - z);
    }

    Vector3 Ground(float vx, float vy)
    {
        var r = cam.ViewportPointToRay(new Vector3(vx, vy, 0f));
        return r.origin + r.direction * (-r.origin.y / r.direction.y);
    }
}
