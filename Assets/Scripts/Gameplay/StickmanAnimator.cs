using UnityEngine;

/// Procedural waddle while isMoving, gentle breathing while idle. Legs pivot at the hips.
public class StickmanAnimator : MonoBehaviour
{
    public Transform body, leftLeg, rightLeg;
    public Renderer[] renderers;
    public bool isMoving;

    public VehicleColor Color { get; private set; }

    Vector3 bodyRest;
    float phase, breathOffset;

    void Awake()
    {
        bodyRest = body.localPosition;
        breathOffset = Random.value * 10f;
    }

    public void SetColor(VehicleColor c)
    {
        Color = c;
        var tint = ColorPalette.Get(c);
        foreach (var r in renderers) ColorPalette.Apply(r, tint);
    }

    void Update()
    {
        float dt = Time.deltaTime;
        if (isMoving)
        {
            phase += dt * 18f;
            float swing = Mathf.Sin(phase);
            leftLeg.localRotation = Quaternion.Euler(swing * 38f, 0f, 0f);
            rightLeg.localRotation = Quaternion.Euler(-swing * 38f, 0f, 0f);
            body.localPosition = bodyRest + Vector3.up * (Mathf.Abs(Mathf.Cos(phase)) * 0.07f);
            body.localRotation = Quaternion.Euler(0f, 0f, swing * 7f);
            body.localScale = Vector3.one;
            return;
        }

        float k = 1f - Mathf.Exp(-12f * dt);
        leftLeg.localRotation = Quaternion.Slerp(leftLeg.localRotation, Quaternion.identity, k);
        rightLeg.localRotation = Quaternion.Slerp(rightLeg.localRotation, Quaternion.identity, k);
        body.localPosition = Vector3.Lerp(body.localPosition, bodyRest, k);
        body.localRotation = Quaternion.Slerp(body.localRotation, Quaternion.identity, k);
        float breath = Mathf.Sin((Time.time + breathOffset) * 2.6f) * 0.025f;
        body.localScale = new Vector3(1f - breath * 0.5f, 1f + breath, 1f - breath * 0.5f);
    }
}
