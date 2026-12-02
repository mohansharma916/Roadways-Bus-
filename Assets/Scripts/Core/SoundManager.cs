using System;
using UnityEngine;

/// Every sound effect is synthesised as 44.1 kHz PCM when the scene starts; nothing is imported.
public class SoundManager : MonoBehaviour
{
    const int Rate = 44100;
    const float BoardBaseHz = 587.33f;          // D5; each boarding in a combo climbs a semitone
    const float ComboResetSeconds = 0.6f;
    const int MaxCombo = 16;

    public static SoundManager Instance { get; private set; }

    public AudioSource source;

    public static bool SoundOn
    {
        get => PlayerPrefs.GetInt("sound", 1) == 1;
        set
        {
            PlayerPrefs.SetInt("sound", value ? 1 : 0);
            if (Instance != null) Instance.source.mute = !value;
        }
    }

    AudioClip tap, bump, park, full, booster, win, lose;
    readonly AudioClip[] board = new AudioClip[MaxCombo + 1];
    readonly System.Random noise = new System.Random(7);
    int combo;
    float lastBoard = -10f;

    void Awake()
    {
        Instance = this;
        source.playOnAwake = false;
        source.mute = !SoundOn;

        tap = Clip("Tap", 0.06f, b => Tone(b, 0f, 0.06f, 520f, 780f, 0.35f, 3f));
        bump = Clip("Bump", 0.14f, b =>
        {
            Tone(b, 0f, 0.14f, 140f, 65f, 0.7f, 3.5f, 0.15f);
            Noise(b, 0f, 0.07f, 0.3f, 5f, 0.2f);
        });
        park = Clip("Park", 0.10f, b =>
        {
            Noise(b, 0f, 0.07f, 0.16f, 3f, 0.7f);                 // brake hiss
            Tone(b, 0.015f, 0.085f, 440f, 440f, 0.3f, 4f, 0.5f);   // chime
        });
        for (int i = 0; i <= MaxCombo; i++)
        {
            float f = BoardBaseHz * Mathf.Pow(1.059463f, i);
            board[i] = Clip("Board" + i, 0.07f, b => Tone(b, 0f, 0.07f, f, f * 1.06f, 0.3f, 5f));
        }
        full = Clip("VehicleFull", 0.35f, b =>
        {
            float[] notes = { 523.25f, 659.25f, 783.99f, 1046.5f };   // C5 E5 G5 C6
            for (int i = 0; i < notes.Length; i++) Tone(b, i * 0.07f, 0.14f, notes[i], notes[i], 0.28f, 3.5f, 0.4f);
        });
        booster = Clip("Booster", 0.28f, b =>
        {
            Tone(b, 0f, 0.28f, 300f, 1200f, 0.28f, 1.5f);
            Tone(b, 0f, 0.28f, 450f, 1800f, 0.12f, 2f);
            for (int i = 0; i < b.Length; i++) b[i] *= 0.75f + 0.25f * Mathf.Sin(2f * Mathf.PI * 28f * i / Rate);   // shimmer
        });
        win = Clip("Win", 0.95f, b =>
        {
            float[] notes = { 392f, 523.25f, 659.25f };   // G4 C5 E5, then a held C major chord
            for (int i = 0; i < notes.Length; i++) Tone(b, i * 0.12f, 0.14f, notes[i], notes[i], 0.26f, 2f, 0.45f);
            foreach (float f in new[] { 523.25f, 659.25f, 783.99f }) Tone(b, 0.36f, 0.59f, f, f, 0.18f, 2.5f, 0.45f);
        });
        lose = Clip("Lose", 0.75f, b =>
        {
            Tone(b, 0f, 0.28f, 392f, 380f, 0.3f, 1f, 0.6f);         // two-tone horn, falling
            Tone(b, 0.28f, 0.47f, 311.13f, 290f, 0.3f, 1.5f, 0.6f);
        });
    }

    public void PlayTapSfx() => Play(tap);
    public void PlayBlockedBumpSfx() => Play(bump);
    public void PlayParkSfx() => Play(park);
    public void PlayVehicleFullSfx() => Play(full);
    public void PlayBoosterSfx() => Play(booster);
    public void PlayWinSfx() => Play(win);
    public void PlayLoseSfx() => Play(lose);

    /// Next note of the boarding combo; the combo restarts after 0.6 s without a boarding.
    public void PlayBoardPassengerSfx()
    {
        if (Time.time - lastBoard > ComboResetSeconds) combo = 0;
        lastBoard = Time.time;
        PlayBoardPassengerSfx(combo++);
    }

    public void PlayBoardPassengerSfx(int comboIndex) => Play(board[Mathf.Clamp(comboIndex, 0, MaxCombo)]);

    void Play(AudioClip clip) => source.PlayOneShot(clip);

    // ---------- synthesis ----------

    static AudioClip Clip(string name, float seconds, Action<float[]> write)
    {
        var data = new float[Mathf.CeilToInt(seconds * Rate)];
        write(data);
        float peak = 0f;
        foreach (float s in data) peak = Mathf.Max(peak, Mathf.Abs(s));
        if (peak > 0.9f) for (int i = 0; i < data.Length; i++) data[i] *= 0.9f / peak;
        var clip = AudioClip.Create(name, data.Length, 1, Rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    /// Adds a sine sweep (plus an octave harmonic) with a 2 ms attack and an exponential decay that ends at zero.
    static void Tone(float[] b, float start, float seconds, float fromHz, float toHz, float amp, float decay, float harmonic = 0.3f)
    {
        int offset = Mathf.RoundToInt(start * Rate);
        int n = Mathf.Min(b.Length - offset, Mathf.CeilToInt(seconds * Rate));
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n;
            phase += 2.0 * Math.PI * Mathf.Lerp(fromHz, toHz, t) / Rate;
            float env = Mathf.Min(1f, i / 88f) * Mathf.Exp(-decay * t) * (1f - t);
            b[offset + i] += amp * env * (float)(Math.Sin(phase) + harmonic * Math.Sin(2.0 * phase));
        }
    }

    /// Adds low-passed white noise; `brightness` 0..1 is the one-pole filter coefficient.
    void Noise(float[] b, float start, float seconds, float amp, float decay, float brightness)
    {
        int offset = Mathf.RoundToInt(start * Rate);
        int n = Mathf.Min(b.Length - offset, Mathf.CeilToInt(seconds * Rate));
        float y = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n;
            y += brightness * ((float)(noise.NextDouble() * 2.0 - 1.0) - y);
            b[offset + i] += amp * y * Mathf.Min(1f, i / 44f) * Mathf.Exp(-decay * t) * (1f - t);
        }
    }
}
