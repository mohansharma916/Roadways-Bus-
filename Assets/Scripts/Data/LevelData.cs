using System;
using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(menuName = "BusJam/Level Data", fileName = "Level_00")]
public class LevelData : ScriptableObject
{
    [Serializable]
    public struct VehicleEntry
    {
        public VehicleType type;
        public VehicleColor color;
        public Heading heading;
        [Tooltip("Bottom-left lot cell of the footprint.")] public Vector2Int cell;

        public Vector2Int Size => Board.Footprint(type, heading);
    }

    public int levelNumber;
    [Tooltip("Listed in one winning tap order.")] public List<VehicleEntry> vehicles = new List<VehicleEntry>();
    [Tooltip("Front of the queue first.")] public List<VehicleColor> passengers = new List<VehicleColor>();

    /// Every color must have exactly as many seats as waiting passengers, or the level cannot end.
    public bool SeatsMatchPassengers()
    {
        var balance = new int[Enum.GetValues(typeof(VehicleColor)).Length];
        foreach (var v in vehicles) balance[(int)v.color] += VehicleSpecs.Capacity(v.type);
        foreach (var p in passengers) balance[(int)p]--;
        foreach (int b in balance) if (b != 0) return false;
        return true;
    }
}
