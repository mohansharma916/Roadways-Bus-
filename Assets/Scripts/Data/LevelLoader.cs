using System.Collections.Generic;
using UnityEngine;

public class LevelLoader : MonoBehaviour
{
    public LevelData[] levels;
    public VehicleController carPrefab, vanPrefab, busPrefab;

    public LevelData Current { get; private set; }

    /// Spawns the lot for a 1-based level number; past the last level the list repeats.
    public List<VehicleController> Load(int levelNumber)
    {
        Current = levels[(levelNumber - 1) % levels.Length];
        if (!Current.SeatsMatchPassengers()) Debug.LogError($"{Current.name}: seats and passengers differ for some color");

        var spawned = new List<VehicleController>();
        foreach (var e in Current.vehicles)
        {
            var prefab = e.type == VehicleType.Car ? carPrefab : e.type == VehicleType.Van ? vanPrefab : busPrefab;
            var v = Instantiate(prefab, Board.FootprintCenter(e.cell, e.Size), Board.Rotation(e.heading), transform);
            v.Init(e.color);
            spawned.Add(v);
        }
        return spawned;
    }
}
