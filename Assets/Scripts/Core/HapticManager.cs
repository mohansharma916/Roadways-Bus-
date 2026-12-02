using UnityEngine;

/// Short vibrations on Android (amplitude-controlled on API 26+); silent in the Editor and elsewhere.
public static class HapticManager
{
    public static bool Enabled
    {
        get => PlayerPrefs.GetInt("haptics", 1) == 1;
        set => PlayerPrefs.SetInt("haptics", value ? 1 : 0);
    }

    public static void LightImpact() => Vibrate(12, 60);       // tap, each boarding
    public static void MediumImpact() => Vibrate(28, 140);     // blocked bump
    public static void HeavySuccess() => Vibrate(45, 220);     // full vehicle leaves, level won

#if UNITY_ANDROID && !UNITY_EDITOR
    static bool initialised, broken;
    static int sdk;
    static AndroidJavaObject vibrator;
    static AndroidJavaClass vibrationEffect;

    static void Vibrate(long milliseconds, int amplitude)
    {
        if (!Enabled || broken) return;
        try
        {
            if (!initialised)
            {
                initialised = true;
                using (var version = new AndroidJavaClass("android.os.Build$VERSION")) sdk = version.GetStatic<int>("SDK_INT");
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    vibrator = activity.Call<AndroidJavaObject>("getSystemService", "vibrator");
                if (sdk >= 26) vibrationEffect = new AndroidJavaClass("android.os.VibrationEffect");
            }
            if (vibrator == null || !vibrator.Call<bool>("hasVibrator"))
            {
                broken = true;
                return;
            }
            if (sdk >= 26)
            {
                using (var effect = vibrationEffect.CallStatic<AndroidJavaObject>("createOneShot", milliseconds, amplitude))
                    vibrator.Call("vibrate", effect);
            }
            else vibrator.Call("vibrate", milliseconds);
        }
        catch (System.Exception e)
        {
            broken = true;   // no more JNI attempts; fall back to Unity's fixed-length buzz for this one
            Debug.LogWarning("Haptics unavailable: " + e.Message);
            Handheld.Vibrate();   // also makes Unity add the VIBRATE permission to the manifest
        }
    }
#else
    static void Vibrate(long milliseconds, int amplitude) { }
#endif
}
