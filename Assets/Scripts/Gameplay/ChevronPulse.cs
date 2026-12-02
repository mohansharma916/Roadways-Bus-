using UnityEngine;

/// Floor chevrons at the boarding gate: a soft glow marches along them toward the bays.
public class ChevronPulse : MonoBehaviour
{
    public Renderer[] chevrons;     // first = farthest from the bays
    public Color dim = new Color(0.62f, 0.52f, 0.2f), bright = new Color(1f, 0.93f, 0.62f);
    public float cyclesPerSecond = 1.1f;

    void Update()
    {
        for (int i = 0; i < chevrons.Length; i++)
        {
            float wave = 0.5f + 0.5f * Mathf.Sin((Time.time * cyclesPerSecond - i * 0.18f) * Mathf.PI * 2f);
            ColorPalette.Apply(chevrons[i], Color.Lerp(dim, bright, wave * wave));
        }
    }
}
