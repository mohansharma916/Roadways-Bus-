using System.Collections.Generic;
using UnityEngine;

public class LevelLoader : MonoBehaviour
{
    public VehicleController carPrefab, vanPrefab, busPrefab;

    public LevelData Current { get; private set; }

    /// The baked level (Resources/Levels/Level_NN) or, past the baked set, the same level generated on the fly.
    public static LevelData Find(int levelNumber)
    {
        var level = Resources.Load<LevelData>($"Levels/Level_{levelNumber:00}");
        return level != null ? level : ProceduralLevelGenerator.GenerateLevel(levelNumber);
    }

    /// Spawns the lot for a 1-based level number, in the level's tap order.
    public List<VehicleController> Load(int levelNumber)
    {
        Current = Find(levelNumber);
        if (!Current.SeatsMatchPassengers()) Debug.LogError($"{Current.name}: seats and passengers differ for some color");

        var spawned = new List<VehicleController>();
        foreach (var e in Current.vehicles)
        {
            var prefab = e.type == VehicleType.Car ? carPrefab : e.type == VehicleType.Van ? vanPrefab : busPrefab;
            var v = Instantiate(prefab, Board.FootprintCenter(e.cell, e.Size), Board.Rotation(e.heading), transform);
            v.Init(e);
            spawned.Add(v);
        }
        return spawned;
    }
}
