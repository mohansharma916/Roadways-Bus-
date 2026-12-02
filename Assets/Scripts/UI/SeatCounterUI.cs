using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// World-space pill over a parked vehicle showing its empty seats. Hidden in the lot, pops in on parking,
/// punches on every boarding, shrinks away on departure. Always faces the camera.
public class SeatCounterUI : MonoBehaviour
{
    public RectTransform badge;     // the animated child; the canvas root keeps its tiny world scale
    public Image pill;
    public TMP_Text label;

    Transform cam;

    public void SetColor(Color c) => pill.color = c;

    public void Show(int emptySeats)
    {
        label.text = emptySeats.ToString();
        gameObject.SetActive(true);
        badge.localScale = Vector3.zero;
        badge.DOScale(Vector3.one, 0.3f).SetEase(Ease.OutBack);
    }

    public void SetEmptySeats(int emptySeats)
    {
        label.text = emptySeats.ToString();
        TweenEngine.Kill(badge);   // boarding can start before the pop-in ends; punch from full size
        badge.localScale = Vector3.one;
        badge.DOPunchScale(Vector3.one * 0.25f, 0.2f, 3);
    }

    public void Hide()
    {
        if (!gameObject.activeSelf) return;
        badge.DOScale(Vector3.zero, 0.15f).SetEase(Ease.InQuad).OnComplete(() => gameObject.SetActive(false));
    }

    void LateUpdate()
    {
        if (cam == null) cam = Camera.main.transform;
        transform.rotation = cam.rotation;
    }
}
