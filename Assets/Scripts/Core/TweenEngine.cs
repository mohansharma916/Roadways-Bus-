using System;
using System.Collections.Generic;
using UnityEngine;

public enum Ease { Linear, InQuad, OutQuad, InOutQuad, OutCubic, OutBack, InOutSine }

/// One running animation, made by the DO* extensions. Chain SetEase / SetDelay / SetLoops / OnComplete.
public class Tween
{
    internal enum Kind { Move, Rotate, Scale, PunchScale, PunchRotation, Shake, Custom }

    internal Transform target;
    internal Kind kind;
    internal float duration, delay, elapsed;
    internal int loops;
    internal Ease ease = Ease.OutQuad;
    internal bool unscaled, started, done;
    internal Action onStart, onComplete;
    internal Action<float> apply;

    public Tween SetEase(Ease e) { ease = e; return this; }
    public Tween SetDelay(float seconds) { delay = seconds; return this; }
    public Tween SetLoops(int count) { loops = count; return this; }       // -1 = forever
    public Tween SetUnscaled() { unscaled = true; return this; }           // keeps running while paused
    public Tween OnComplete(Action action) { onComplete = action; return this; }
    public void Kill() => done = true;
    public bool IsPlaying => !done;
}

/// Zero-dependency tween runner. A new Move/Rotate/Scale tween replaces the running one of the
/// same kind on that transform; a new punch or shake first snaps the old one back to rest.
public class TweenEngine : MonoBehaviour
{
    static TweenEngine instance;
    readonly List<Tween> active = new List<Tween>();
    readonly List<Tween> pending = new List<Tween>();

    static TweenEngine Instance
    {
        get
        {
            if (instance == null)
            {
                var go = new GameObject("[TweenEngine]");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<TweenEngine>();
            }
            return instance;
        }
    }

    internal static Tween Start(Transform target, Tween.Kind kind, float duration, Action<float> apply, Action onStart = null)
    {
        var e = Instance;
        if (kind != Tween.Kind.Custom)
        {
            Stop(e.active, target, kind);
            Stop(e.pending, target, kind);
        }
        var t = new Tween { target = target, kind = kind, duration = duration, apply = apply, onStart = onStart };
        e.pending.Add(t);
        return t;
    }

    /// A free-form tween: apply receives the eased 0..1 progress. Dies with the owner transform.
    public static Tween To(Transform owner, float duration, Action<float> apply) =>
        Start(owner, Tween.Kind.Custom, duration, apply);

    public static void Kill(Transform target)
    {
        if (instance == null) return;
        foreach (var t in instance.active) if (t.target == target) t.done = true;
        foreach (var t in instance.pending) if (t.target == target) t.done = true;
    }

    static void Stop(List<Tween> list, Transform target, Tween.Kind kind)
    {
        foreach (var t in list)
        {
            if (t.done || t.target != target || t.kind != kind) continue;
            if (t.started && kind >= Tween.Kind.PunchScale) t.apply(1f);   // back to the rest pose
            t.done = true;
        }
    }

    void Update()
    {
        if (pending.Count > 0)
        {
            active.AddRange(pending);
            pending.Clear();
        }

        for (int i = 0; i < active.Count; i++)
        {
            var t = active[i];
            if (t.done) continue;
            if (t.target == null) { t.done = true; continue; }

            float dt = t.unscaled ? Time.unscaledDeltaTime : Time.deltaTime;
            if (t.delay > 0f) { t.delay -= dt; continue; }
            if (!t.started) { t.started = true; t.onStart?.Invoke(); }

            t.elapsed += dt;
            float p = t.duration > 0f ? Mathf.Clamp01(t.elapsed / t.duration) : 1f;
            t.apply(Evaluate(t.ease, p));
            if (p < 1f) continue;

            if (t.loops != 0)
            {
                if (t.loops > 0) t.loops--;
                t.elapsed = 0f;
                continue;
            }
            t.done = true;
            t.onComplete?.Invoke();
        }
        active.RemoveAll(t => t.done);
    }

    public static float Evaluate(Ease ease, float t)
    {
        switch (ease)
        {
            case Ease.InQuad: return t * t;
            case Ease.OutQuad: return 1f - (1f - t) * (1f - t);
            case Ease.InOutQuad: return t < 0.5f ? 2f * t * t : 1f - Mathf.Pow(-2f * t + 2f, 2f) * 0.5f;
            case Ease.OutCubic: return 1f - Mathf.Pow(1f - t, 3f);
            case Ease.OutBack:
                const float c1 = 1.70158f, c3 = c1 + 1f;
                return 1f + c3 * Mathf.Pow(t - 1f, 3f) + c1 * Mathf.Pow(t - 1f, 2f);
            case Ease.InOutSine: return -(Mathf.Cos(Mathf.PI * t) - 1f) * 0.5f;
            default: return t;
        }
    }
}

public static class TweenExtensions
{
    public static Tween DOMove(this Transform t, Vector3 to, float duration)
    {
        Vector3 from = default;
        return TweenEngine.Start(t, Tween.Kind.Move, duration, e => t.position = Vector3.LerpUnclamped(from, to, e), () => from = t.position);
    }

    public static Tween DORotate(this Transform t, Quaternion to, float duration)
    {
        Quaternion from = default;
        return TweenEngine.Start(t, Tween.Kind.Rotate, duration, e => t.rotation = Quaternion.SlerpUnclamped(from, to, e), () => from = t.rotation);
    }

    public static Tween DORotate(this Transform t, Vector3 euler, float duration) => t.DORotate(Quaternion.Euler(euler), duration);

    public static Tween DOScale(this Transform t, Vector3 to, float duration)
    {
        Vector3 from = default;
        return TweenEngine.Start(t, Tween.Kind.Scale, duration, e => t.localScale = Vector3.LerpUnclamped(from, to, e), () => from = t.localScale);
    }

    public static Tween DOScale(this Transform t, float to, float duration) => t.DOScale(Vector3.one * to, duration);

    public static Tween DOPunchScale(this Transform t, Vector3 punch, float duration, int vibrato = 4)
    {
        Vector3 rest = default;
        return TweenEngine.Start(t, Tween.Kind.PunchScale, duration, e => t.localScale = rest + punch * Wave(e, vibrato), () => rest = t.localScale)
            .SetEase(Ease.Linear);
    }

    public static Tween DOPunchRotation(this Transform t, Vector3 punchEuler, float duration, int vibrato = 4)
    {
        Quaternion rest = default;
        return TweenEngine.Start(t, Tween.Kind.PunchRotation, duration, e => t.localRotation = rest * Quaternion.Euler(punchEuler * Wave(e, vibrato)), () => rest = t.localRotation)
            .SetEase(Ease.Linear);
    }

    public static Tween DOShakePosition(this Transform t, Vector3 strength, float duration, int vibrato = 8)
    {
        Vector3 rest = default;
        return TweenEngine.Start(t, Tween.Kind.Shake, duration, e => t.localPosition = rest + strength * Wave(e, vibrato), () => rest = t.localPosition)
            .SetEase(Ease.Linear);
    }

    /// Moves through the points along a centripetal Catmull-Rom curve at constant speed.
    /// With orient, the transform faces along the curve (yaw only).
    public static Tween DOPath(this Transform t, IList<Vector3> points, float duration, bool orient = true)
    {
        var path = new CatmullRomPath(points);
        return TweenEngine.Start(t, Tween.Kind.Move, duration, e =>
        {
            float d = path.Length * e;
            t.position = path.PositionAt(d);
            if (!orient) return;
            Vector3 dir = path.PositionAt(d + 0.05f) - path.PositionAt(d - 0.05f);
            dir.y = 0f;
            if (dir.sqrMagnitude > 1e-6f) t.rotation = Quaternion.LookRotation(dir);
        });
    }

    // Decaying oscillation that starts and ends at rest.
    static float Wave(float p, int vibrato) => p >= 1f ? 0f : Mathf.Sin(p * Mathf.PI * vibrato) * (1f - p);
}

/// A centripetal Catmull-Rom curve through knots, baked to a polyline for constant-speed travel.
public class CatmullRomPath
{
    readonly List<Vector3> points = new List<Vector3>();
    readonly List<float> distances = new List<float>();

    public float Length { get; }

    public CatmullRomPath(IList<Vector3> knots, int samplesPerSegment = 16)
    {
        var k = new List<Vector3>();
        foreach (var p in knots)
            if (k.Count == 0 || (p - k[k.Count - 1]).sqrMagnitude > 1e-4f) k.Add(p);   // coincident knots make zero-length segments

        if (k.Count == 1) points.Add(k[0]);
        for (int i = 0; i < k.Count - 1; i++)
        {
            Vector3 p1 = k[i], p2 = k[i + 1];
            Vector3 p0 = i > 0 ? k[i - 1] : 2f * p1 - p2;                  // phantom end knots keep the ends straight
            Vector3 p3 = i + 2 < k.Count ? k[i + 2] : 2f * p2 - p1;
            for (int s = i == 0 ? 0 : 1; s <= samplesPerSegment; s++)
                points.Add(Centripetal(p0, p1, p2, p3, s / (float)samplesPerSegment));
        }

        distances.Add(0f);
        for (int i = 1; i < points.Count; i++) distances.Add(distances[i - 1] + Vector3.Distance(points[i - 1], points[i]));
        Length = distances[distances.Count - 1];
    }

    public Vector3 PositionAt(float d)
    {
        if (d <= 0f || points.Count == 1) return points[0];
        if (d >= Length) return points[points.Count - 1];
        int lo = 0, hi = distances.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (distances[mid] <= d) lo = mid; else hi = mid;
        }
        float span = distances[hi] - distances[lo];
        return Vector3.Lerp(points[lo], points[hi], span > 0f ? (d - distances[lo]) / span : 0f);
    }

    static Vector3 Centripetal(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u)
    {
        float t0 = 0f, t1 = t0 + Knot(p0, p1), t2 = t1 + Knot(p1, p2), t3 = t2 + Knot(p2, p3);
        float t = Mathf.Lerp(t1, t2, u);
        Vector3 a1 = (t1 - t) / (t1 - t0) * p0 + (t - t0) / (t1 - t0) * p1;
        Vector3 a2 = (t2 - t) / (t2 - t1) * p1 + (t - t1) / (t2 - t1) * p2;
        Vector3 a3 = (t3 - t) / (t3 - t2) * p2 + (t - t2) / (t3 - t2) * p3;
        Vector3 b1 = (t2 - t) / (t2 - t0) * a1 + (t - t0) / (t2 - t0) * a2;
        Vector3 b2 = (t3 - t) / (t3 - t1) * a2 + (t - t1) / (t3 - t1) * a3;
        return (t2 - t) / (t2 - t1) * b1 + (t - t1) / (t2 - t1) * b2;
    }

    static float Knot(Vector3 a, Vector3 b) => Mathf.Max(Mathf.Sqrt(Vector3.Distance(a, b)), 1e-3f);
}
