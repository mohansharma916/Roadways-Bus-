using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;

/// The winding 3-lane queue. Every waiting passenger is in the list; only the first `capacity`
/// (as many as fit on the track) have a stickman, the rest appear at the tail as the queue moves.
public class PassengerQueueManager : MonoBehaviour
{
    public SplineContainer path;
    public StickmanAnimator stickmanPrefab;
    public float rowSpacing = 0.62f;
    public float headOffset = 0.35f;
    public float[] laneOffsets = { -0.52f, 0f, 0.52f };

    class Passenger
    {
        public VehicleColor color;
        public StickmanAnimator view;
    }

    const int Lanes = 3;
    readonly List<Passenger> queue = new List<Passenger>();
    readonly List<Vector3> baked = new List<Vector3>();
    readonly List<float> bakedDistance = new List<float>();
    float trackLength;
    int capacity;
    int running;
    bool boarding;

    public int Remaining => queue.Count;
    public bool IsBusy => boarding || running > 0;

    void Awake()
    {
        const int samples = 400;
        for (int i = 0; i < samples; i++)
        {
            baked.Add(path.EvaluatePosition(i / (samples - 1f)));
            bakedDistance.Add(i == 0 ? 0f : bakedDistance[i - 1] + Vector3.Distance(baked[i - 1], baked[i]));
        }
        trackLength = bakedDistance[samples - 1];
        capacity = Mathf.Max(1, Mathf.FloorToInt((trackLength - headOffset) / rowSpacing) + 1) * Lanes;
    }

    public void Setup(IEnumerable<VehicleColor> colors)
    {
        foreach (var c in colors) queue.Add(new Passenger { color = c });
        Relayout(true);
    }

    /// Waiting passengers' colors, front first (not those already running to a vehicle).
    public List<VehicleColor> Colors() => queue.ConvertAll(p => p.color);

    public bool FrontRowHas(VehicleColor c)
    {
        for (int i = 0; i < Mathf.Min(Lanes, queue.Count); i++)
            if (queue[i].color == c) return true;
        return false;
    }

    public void TriggerBoardingCheck()
    {
        if (!boarding && isActiveAndEnabled) StartCoroutine(BoardingLoop());
    }

    IEnumerator BoardingLoop()
    {
        boarding = true;
        while (TryBoardOne()) yield return new WaitForSeconds(0.08f);
        boarding = false;
        GameManager.Instance.CheckEndConditions();
    }

    /// Sends one front-row passenger to a parked vehicle of its color, the fullest one first.
    bool TryBoardOne()
    {
        for (int i = 0; i < Mathf.Min(Lanes, queue.Count); i++)
        {
            VehicleController best = null;
            foreach (var v in GameManager.Instance.Slots.Occupants)
                if (v.HasFreeSeat && v.Color == queue[i].color && (best == null || v.FreeSeats < best.FreeSeats))
                    best = v;
            if (best == null) continue;

            var p = queue[i];
            queue.RemoveAt(i);
            best.ReserveSeat();
            RunToVehicle(p, best);
            Relayout();
            return true;
        }
        return false;
    }

    void RunToVehicle(Passenger p, VehicleController vehicle)
    {
        running++;
        var view = p.view;
        var t = view.transform;
        TweenEngine.Kill(t);
        view.isMoving = true;
        Vector3 door = vehicle.DoorPosition;
        var arc = new List<Vector3> { t.position, Vector3.Lerp(t.position, door, 0.5f) + Vector3.up * 0.9f, door };
        t.DOScale(Vector3.zero, 0.2f).SetEase(Ease.InQuad);
        t.DOPath(arc, 0.2f).SetEase(Ease.Linear).OnComplete(() =>
        {
            running--;
            Destroy(view.gameObject);
            vehicle.BoardPassenger();
        });
    }

    /// Sort booster: pulls passengers that fit the free seats of parked vehicles to the front.
    public bool Arrange()
    {
        var need = new Dictionary<VehicleColor, int>();
        foreach (var v in GameManager.Instance.Slots.Occupants)
        {
            if (v.CurrentState == VehicleController.State.Departing) continue;
            need.TryGetValue(v.Color, out int n);
            need[v.Color] = n + v.FreeSeats;
        }

        var front = new List<Passenger>();
        var rest = new List<Passenger>();
        foreach (var p in queue)
        {
            if (need.TryGetValue(p.color, out int n) && n > 0)
            {
                need[p.color] = n - 1;
                front.Add(p);
            }
            else rest.Add(p);
        }

        bool changed = false;
        for (int i = 0; i < front.Count; i++) changed |= queue[i] != front[i];
        if (!changed) return false;

        queue.Clear();
        queue.AddRange(front);
        queue.AddRange(rest);
        Relayout();
        TriggerBoardingCheck();
        return true;
    }

    void Relayout(bool instant = false)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            var p = queue[i];
            if (i >= capacity)
            {
                if (p.view != null) Despawn(p);
                continue;
            }

            SlotPose(i, out var pos, out var rot);
            if (p.view == null)
            {
                Spawn(p, pos, rot, instant);
                continue;
            }

            var t = p.view.transform;
            float distance = Vector3.Distance(t.position, pos);
            if (distance < 0.01f) continue;
            float duration = Mathf.Clamp(distance / 5f, 0.22f, 0.6f);
            var view = p.view;
            view.isMoving = true;
            t.DORotate(rot, duration);
            t.DOMove(pos, duration).SetEase(Ease.OutQuad).OnComplete(() => view.isMoving = false);
        }
    }

    void Spawn(Passenger p, Vector3 pos, Quaternion rot, bool instant)
    {
        p.view = Instantiate(stickmanPrefab, pos, rot, transform);
        p.view.SetColor(p.color);
        if (instant) return;
        p.view.transform.localScale = Vector3.zero;
        p.view.transform.DOScale(Vector3.one, 0.25f).SetEase(Ease.OutBack);
    }

    void Despawn(Passenger p)
    {
        var go = p.view.gameObject;
        p.view.transform.DOScale(Vector3.zero, 0.2f).OnComplete(() => Destroy(go));
        p.view = null;
    }

    /// Row 0 stands at the gate (end of the spline); rows step back along the track in 3 lanes.
    void SlotPose(int index, out Vector3 pos, out Quaternion rot)
    {
        float back = headOffset + (index / Lanes) * rowSpacing;
        Sample(trackLength - back, out pos, out var forward);
        pos += Vector3.Cross(Vector3.up, forward).normalized * laneOffsets[index % Lanes];
        rot = Quaternion.LookRotation(forward);
    }

    void Sample(float d, out Vector3 pos, out Vector3 forward)
    {
        d = Mathf.Clamp(d, 0f, trackLength);
        int i = bakedDistance.BinarySearch(d);
        if (i < 0) i = ~i;
        i = Mathf.Clamp(i, 1, baked.Count - 1);
        float span = bakedDistance[i] - bakedDistance[i - 1];
        pos = Vector3.Lerp(baked[i - 1], baked[i], span > 0f ? (d - bakedDistance[i - 1]) / span : 0f);
        forward = baked[i] - baked[i - 1];
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-8f ? forward.normalized : Vector3.forward;
        pos.y = 0.05f;
    }
}
