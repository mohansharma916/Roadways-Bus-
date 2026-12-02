using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

public class ParkingSlotManager : MonoBehaviour
{
    public enum Kind { Vip, Standard, Extra }

    [Serializable]
    public class Slot
    {
        public Kind kind;
        public Transform root;
        public Renderer outline, fill, glow;
        public TextMeshPro label;
        public Collider tapCollider;

        [NonSerialized] public bool locked;
        [NonSerialized] public VehicleController occupant;   // parked, or driving in with this bay reserved

        public Vector3 Position => root.position;
        public Quaternion Rotation => root.rotation;
        public Vector3 Forward => root.forward;
        public bool IsFree => !locked && occupant == null;
    }

    public List<Slot> slots = new List<Slot>();
    public int unlockCost = 100;

    static readonly Color White = ColorPalette.Hex("#DCE2EE"), Gold = ColorPalette.Hex("#F5B82E"), Mint = ColorPalette.Hex("#7BE3BD");
    static readonly Color OpenFill = ColorPalette.Hex("#7A8191"), LockedFill = ColorPalette.Hex("#5B6170");
    static readonly Color Red = ColorPalette.Hex("#FF4D4D");

    Tween vipPulse;

    void Awake()
    {
        foreach (var s in slots)
        {
            s.locked = s.kind != Kind.Standard;
            Refresh(s);
            if (s.glow != null) s.glow.gameObject.SetActive(false);
        }
    }

    public bool HasFreeSlot => slots.Exists(s => s.IsFree);
    public bool HasLockedSlot => slots.Exists(s => s.locked);
    public int OpenCount => slots.FindAll(s => !s.locked).Count;

    public IEnumerable<VehicleController> Occupants
    {
        get { foreach (var s in slots) if (s.occupant != null) yield return s.occupant; }
    }

    /// VIP flights prefer the VIP bay; everyone else fills the plain bays first and the VIP bay last.
    public Slot Reserve(VehicleController v, bool vip)
    {
        Slot pick = null;
        if (vip)
        {
            var vipSlot = slots.Find(s => s.kind == Kind.Vip);
            if (vipSlot != null && vipSlot.IsFree) pick = vipSlot;
        }
        pick ??= slots.Find(s => s.kind != Kind.Vip && s.IsFree) ?? slots.Find(s => s.IsFree);
        if (pick != null) pick.occupant = v;
        return pick;
    }

    public void Release(Slot s)
    {
        if (s != null) s.occupant = null;
    }

    public Slot FindByCollider(Collider c) => slots.Find(s => s.tapCollider == c);

    public void UnlockVip()
    {
        var s = slots.Find(x => x.kind == Kind.Vip);
        if (s != null && s.locked) Unlock(s);
    }

    /// Revive: opens the next locked bay, plain extras before the VIP bay.
    public bool UnlockNextLocked()
    {
        var s = slots.Find(x => x.locked && x.kind == Kind.Extra) ?? slots.Find(x => x.locked);
        if (s == null) return false;
        Unlock(s);
        return true;
    }

    public void Unlock(Slot s)
    {
        s.locked = false;
        Refresh(s);
        s.root.DOPunchScale(new Vector3(0.12f, 0f, 0.12f), 0.4f);
    }

    static Color LineColor(Slot s) => s.kind == Kind.Vip ? Gold : s.kind == Kind.Extra && s.locked ? Mint : White;

    void Refresh(Slot s)
    {
        ColorPalette.Apply(s.outline, LineColor(s));
        ColorPalette.Apply(s.fill, s.locked ? LockedFill : OpenFill);
        if (s.label != null) s.label.gameObject.SetActive(s.kind == Kind.Vip || s.locked);
        if (s.tapCollider != null) s.tapCollider.enabled = s.locked;
    }

    /// Full bays blink red and locked ones gold, to show why a vehicle was refused.
    public void FlashUnavailable()
    {
        foreach (var s in slots)
        {
            if (s.occupant == null && !s.locked) continue;
            var slot = s;
            Color rest = LineColor(s);
            Color flash = !s.locked ? Red : s.kind == Kind.Vip ? Color.white : Gold;
            TweenEngine.To(s.outline.transform, 0.6f, e =>
                ColorPalette.Apply(slot.outline, Color.Lerp(rest, flash, Mathf.Abs(Mathf.Sin(e * Mathf.PI * 2f)))));
        }
    }

    public void SetVipHighlight(bool on)
    {
        var s = slots.Find(x => x.kind == Kind.Vip);
        if (s?.glow == null) return;
        vipPulse?.Kill();
        s.glow.gameObject.SetActive(on);
        if (!on) return;
        var t = s.glow.transform;
        ColorPalette.Apply(s.glow, Gold);
        vipPulse = TweenEngine.To(t, 0.7f, e => t.localScale = Vector3.one * (1f + 0.06f * Mathf.Sin(e * Mathf.PI * 2f)))
            .SetEase(Ease.Linear).SetLoops(-1);
    }
}
