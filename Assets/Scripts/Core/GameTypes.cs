using UnityEngine;

public enum VehicleColor { Red, Pink, Purple, Blue, Cyan, LightGreen, DarkGreen, Yellow, Orange }
public enum VehicleType { Car, Van, Bus }
public enum Heading { Up, Right, Down, Left }          // +Z, +X, -Z, -X on the lot
public enum BoosterType { Vip, Sort, Shuffle }
public enum GameState { Playing, Paused, Won, Lost }

public static class ColorPalette
{
    public static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    static readonly Color[] vehicleColors =
    {
        Hex("#F23838"), Hex("#FA59B8"), Hex("#9447EB"), Hex("#2E8CFA"), Hex("#26D1EB"),
        Hex("#52E040"), Hex("#1F946B"), Hex("#FAD126"), Hex("#FA851F"),
    };

    static MaterialPropertyBlock block;

    public static Color Get(VehicleColor c) => vehicleColors[(int)c];

    public static Color Hex(string hex) => ColorUtility.TryParseHtmlString(hex, out var c) ? c : Color.magenta;

    /// Tints a renderer that uses a shared material without instancing the material.
    public static void Apply(Renderer r, Color c)
    {
        block ??= new MaterialPropertyBlock();
        r.GetPropertyBlock(block);
        block.SetColor(BaseColorId, c);
        r.SetPropertyBlock(block);
    }
}

public static class VehicleSpecs
{
    public const float WheelRadius = 0.18f;

    public static int Capacity(VehicleType t) => t == VehicleType.Car ? 4 : t == VehicleType.Van ? 6 : 10;

    /// Length in lot cells; every vehicle is 2 cells wide.
    public static int LengthCells(VehicleType t) => t == VehicleType.Car ? 3 : t == VehicleType.Van ? 4 : 5;

    /// Width, height, length of the body.
    public static Vector3 BodySize(VehicleType t) =>
        t == VehicleType.Car ? new Vector3(1.15f, 0.85f, 1.85f) :
        t == VehicleType.Van ? new Vector3(1.20f, 0.95f, 2.55f) : new Vector3(1.22f, 1.05f, 3.35f);

    public static Vector3 ColliderSize(VehicleType t) =>
        t == VehicleType.Car ? new Vector3(1.02f, 0.9f, 1.72f) :
        t == VehicleType.Van ? new Vector3(1.06f, 0.95f, 2.40f) : new Vector3(1.08f, 1.0f, 3.20f);
}

/// World layout shared by the runtime and the editor generator.
public static class Board
{
    public const float Cell = 0.7f;
    public const int Cols = 16, Rows = 18;
    public const float Top = -0.5f;                  // lot's upper edge
    public const float Left = -Cols * Cell * 0.5f;
    public const float Bottom = Top - Rows * Cell;

    public const float SideRoadX = 6.3f;             // ring road around the lot
    public const float BottomRoadZ = -13.8f;
    public const float LaneZ = 0.2f;                 // lane between the lot and the bays
    public const float ExitLaneZ = 5.3f;             // full vehicles leave along this lane
    public const float BayZ = 2.75f, BaySpacing = 1.6f;
    public static readonly Vector2 BaySize = new Vector2(1.45f, 3.7f);
    public const int BayCount = 7;

    public static Vector2Int Footprint(VehicleType t, Heading h)
    {
        int l = VehicleSpecs.LengthCells(t);
        return h == Heading.Up || h == Heading.Down ? new Vector2Int(2, l) : new Vector2Int(l, 2);
    }

    public static Vector3 FootprintCenter(Vector2Int cell, Vector2Int size) =>
        new Vector3(Left + (cell.x + size.x * 0.5f) * Cell, 0f, Bottom + (cell.y + size.y * 0.5f) * Cell);

    public static Quaternion Rotation(Heading h) => Quaternion.Euler(0f, (int)h * 90f, 0f);

    public static Vector2Int Step(Heading h) =>
        h == Heading.Up ? Vector2Int.up : h == Heading.Right ? Vector2Int.right : h == Heading.Down ? Vector2Int.down : Vector2Int.left;

    public static Vector3 BayPosition(int i) => new Vector3((i - (BayCount - 1) * 0.5f) * BaySpacing, 0f, BayZ);

    /// Bays lean their tops toward the boarding gate in the middle.
    public static Quaternion BayRotation(int i) => Quaternion.Euler(0f, -BayPosition(i).x * 1.5f, 0f);
}
