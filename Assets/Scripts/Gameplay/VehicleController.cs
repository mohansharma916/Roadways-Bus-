using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class VehicleController : MonoBehaviour
{
    public enum State { InLot, Bumping, Driving, Parked, Departing }

    public VehicleType type;
    [Tooltip("Child that takes punches and bounces, so the root keeps its grid pose.")] public Transform visual;
    public Renderer bodyRenderer;
    public SeatCounterUI seatCounter;
    public Transform[] wheels;
    public BoxCollider box;

    public VehicleColor Color { get; private set; }
    public LevelData.VehicleEntry Entry { get; private set; }
    public State CurrentState { get; private set; }
    public int Capacity => VehicleSpecs.Capacity(type);
    public int Boarded { get; private set; }
    public int Reserved { get; private set; }      // boarded + passengers already running to the door
    public int FreeSeats => Capacity - Reserved;
    public bool HasFreeSeat => CurrentState == State.Parked && Reserved < Capacity;
    public bool IsBusy => CurrentState == State.Bumping || CurrentState == State.Driving || CurrentState == State.Departing || Reserved > Boarded;
    public ParkingSlotManager.Slot Slot { get; private set; }

    public Vector3 DoorPosition
    {
        get
        {
            var size = VehicleSpecs.BodySize(type);
            return transform.position + transform.forward * (size.z * 0.25f) - transform.right * (size.x * 0.5f) + Vector3.up * 0.35f;
        }
    }

    Vector3 RearPosition => transform.position - transform.forward * (VehicleSpecs.BodySize(type).z * 0.45f);

    Vector3 lotPosition, lastPosition;
    float wheelAngle;

    public void Init(LevelData.VehicleEntry entry)
    {
        Entry = entry;
        SetColor(entry.color);
        lotPosition = lastPosition = transform.position;
        seatCounter.gameObject.SetActive(false);
    }

    public void SetColor(VehicleColor color)
    {
        Color = color;
        var tint = ColorPalette.Get(color);
        ColorPalette.Apply(bodyRenderer, tint);
        seatCounter.SetColor(tint);
    }

    /// Shuffle booster: recolor with a pop that ripples across the lot.
    public void Repaint(VehicleColor color, float delay)
    {
        SetColor(color);
        visual.DOPunchScale(new Vector3(0.22f, 0.22f, 0.22f), 0.35f).SetDelay(delay);
    }

    public void OnTapped()
    {
        if (CurrentState != State.InLot) return;
        var gm = GameManager.Instance;
        SoundManager.Instance.PlayTapSfx();
        HapticManager.LightImpact();
        if (gm.IsVipModeActive) { FlyToVip(); return; }

        var half = new Vector3(box.size.x * 0.45f, box.size.y * 0.4f, box.size.z * 0.5f);
        var center = transform.TransformPoint(box.center);
        if (Physics.BoxCast(center, half, transform.forward, out var hit, transform.rotation, 25f, gm.VehicleMask))
            Bump(hit);
        else
            Leave();
    }

    void Bump(RaycastHit hit)
    {
        CurrentState = State.Bumping;
        var other = hit.collider.GetComponent<VehicleController>();
        float travel = Mathf.Max(0f, hit.distance - 0.12f);
        var contact = lotPosition + transform.forward * (box.size.z * 0.5f + travel + 0.06f) + Vector3.up * 0.5f;

        transform.DOMove(lotPosition + transform.forward * travel, 0.12f).SetEase(Ease.InQuad).OnComplete(() =>
        {
            visual.DOPunchRotation(new Vector3(-9f, 0f, 0f), 0.3f);
            if (other != null) other.visual.DOPunchScale(new Vector3(0.08f, -0.08f, 0.08f), 0.3f);
            GameManager.Instance.SpawnImpact(contact);
            SoundManager.Instance.PlayBlockedBumpSfx();
            HapticManager.MediumImpact();
            transform.DOMove(lotPosition, 0.16f).SetEase(Ease.OutBack).OnComplete(() => CurrentState = State.InLot);
        });
    }

    void Leave()
    {
        var gm = GameManager.Instance;
        var slot = gm.Slots.Reserve(this, false);
        if (slot == null)
        {
            Refuse("No free parking bay!");
            return;
        }

        box.enabled = false;   // neighbours can now drive through the space we leave
        Slot = slot;
        CurrentState = State.Driving;
        var route = RouteToBay(slot);
        float length = new CatmullRomPath(route).Length;
        transform.DOPath(route, Mathf.Clamp(length / 22f, 0.55f, 1.4f)).SetEase(Ease.InOutQuad).OnComplete(OnParked);
    }

    void FlyToVip()
    {
        var gm = GameManager.Instance;
        var slot = gm.Slots.Reserve(this, true);
        if (slot == null)
        {
            Refuse("No free bay for the VIP!");
            return;
        }

        gm.ConsumeVip();
        box.enabled = false;
        Slot = slot;
        CurrentState = State.Driving;
        Vector3 p = transform.position, s = slot.Position;
        var arc = new List<Vector3> { p, p + Vector3.up * 2.2f, (p + s) * 0.5f + Vector3.up * 3.2f, s + Vector3.up * 2.2f, s };
        transform.DORotate(slot.Rotation, 0.6f).SetEase(Ease.InOutQuad);
        transform.DOPath(arc, 0.75f, false).SetEase(Ease.InOutSine).OnComplete(OnParked);
    }

    void Refuse(string message)
    {
        var gm = GameManager.Instance;
        transform.DOShakePosition(transform.right * 0.12f, 0.35f);
        gm.Slots.FlashUnavailable();
        gm.Hud.ShowToast(message);
    }

    /// Out of the lot the way the vehicle faces, round the ring road, into the lane, then nose-first into the bay.
    List<Vector3> RouteToBay(ParkingSlotManager.Slot slot)
    {
        Vector3 p = transform.position, f = transform.forward;
        var route = new List<Vector3> { p };

        if (f.z > 0.5f)
        {
            route.Add(new Vector3(p.x, 0f, Board.LaneZ));
        }
        else
        {
            float side;
            if (Mathf.Abs(f.x) > 0.5f)
            {
                side = Mathf.Sign(f.x);
                route.Add(new Vector3(side * Board.SideRoadX, 0f, p.z));
            }
            else
            {
                side = slot.Position.x < 0f ? -1f : 1f;
                route.Add(new Vector3(p.x, 0f, Board.BottomRoadZ));
                route.Add(new Vector3(side * Board.SideRoadX, 0f, Board.BottomRoadZ));
            }
            route.Add(new Vector3(side * Board.SideRoadX, 0f, Board.Top - 0.4f));
            route.Add(new Vector3(side * (Board.SideRoadX - 1.2f), 0f, Board.LaneZ));
        }

        route.Add(slot.Position - slot.Forward * 2.3f);
        route.Add(slot.Position - slot.Forward * 1.1f);
        route.Add(slot.Position);

        // drop waypoints that would fold the curve back on itself
        for (int i = route.Count - 2; i > 0; i--)
            if (Vector3.Distance(route[i], route[i - 1]) < 0.5f) route.RemoveAt(i);
        return route;
    }

    void OnParked()
    {
        CurrentState = State.Parked;
        visual.DOPunchScale(new Vector3(0.06f, -0.1f, 0.06f), 0.35f);
        GameManager.Instance.SpawnDust(RearPosition);
        SoundManager.Instance.PlayParkSfx();
        seatCounter.Show(Capacity - Boarded);
        GameManager.Instance.Queue.TriggerBoardingCheck();
    }

    public void ReserveSeat() => Reserved++;

    public void BoardPassenger()
    {
        Boarded++;
        visual.DOPunchScale(new Vector3(0.14f, 0.16f, 0.14f), 0.25f);
        seatCounter.SetEmptySeats(Capacity - Boarded);
        SoundManager.Instance.PlayBoardPassengerSfx();
        HapticManager.LightImpact();
        if (Boarded >= Capacity) StartCoroutine(Depart());
        else GameManager.Instance.Queue.TriggerBoardingCheck();
    }

    IEnumerator Depart()
    {
        CurrentState = State.Departing;
        yield return new WaitForSeconds(0.18f);   // let the last passenger's pop finish

        var gm = GameManager.Instance;
        gm.SpawnConfetti(transform.position + Vector3.up * 1.2f);
        gm.SpawnDust(RearPosition);
        SoundManager.Instance.PlayVehicleFullSfx();
        HapticManager.HeavySuccess();
        gm.Slots.Release(Slot);
        seatCounter.Hide();

        Vector3 p = transform.position;
        float side = p.x <= 0f ? -1f : 1f;
        var route = new List<Vector3>
        {
            p,
            p + transform.forward * 1.6f,
            new Vector3(p.x + side * 1.6f, 0f, Board.ExitLaneZ),
            new Vector3(side * 12f, 0f, Board.ExitLaneZ),
        };
        transform.DOPath(route, 0.55f).SetEase(Ease.InQuad).OnComplete(() => gm.OnVehicleDeparted(this));
        gm.Queue.TriggerBoardingCheck();
    }

    /// Wheels roll by the distance driven along the vehicle's heading.
    void Update()
    {
        Vector3 p = transform.position;
        float moved = Vector3.Dot(p - lastPosition, transform.forward);
        lastPosition = p;
        if (Mathf.Abs(moved) < 1e-5f) return;
        wheelAngle = (wheelAngle + moved / VehicleSpecs.WheelRadius * Mathf.Rad2Deg) % 360f;
        var spin = Quaternion.Euler(wheelAngle, 0f, 0f);
        foreach (var w in wheels) w.localRotation = spin;
    }
}
