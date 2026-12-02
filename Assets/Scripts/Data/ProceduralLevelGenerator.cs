using System;
using System.Collections.Generic;
using UnityEngine;

/// Deterministic, deadlock-free levels for any level number, used by the editor bake and at runtime
/// for levels past the baked set. Built in reverse: each vehicle is placed only where its exit ray is
/// already clear, so the reverse placement order always empties the lot. Passengers queue in that
/// order in small same-color waves, and every level is replayed by the rules before it is accepted.
public static class ProceduralLevelGenerator
{
    public const int StandardBays = 4;
    const int PlacementAttempts = 500;
    const int MaxSeeds = 2000;

    struct Difficulty
    {
        public int minVehicles, maxVehicles, minColors, maxColors, window;
        public float car, van, up;            // bus share = 1 - car - van; up = share facing the bays
    }

    static Difficulty For(int level)
    {
        if (level <= 3) return new Difficulty { minVehicles = 6, maxVehicles = 9, minColors = 3, maxColors = 3, window = 1, car = 0.6f, van = 0.4f, up = 0.6f };
        if (level <= 10) return new Difficulty { minVehicles = 10, maxVehicles = 16, minColors = 4, maxColors = 5, window = 2, car = 0.5f, van = 0.35f, up = 0.45f };
        if (level <= 25) return new Difficulty { minVehicles = 17, maxVehicles = 24, minColors = 6, maxColors = 7, window = 3, car = 0.4f, van = 0.35f, up = 0.35f };
        // half buses: about 1 seed in 9 still fits 24+, and buses end up ~37% of the lot
        return new Difficulty { minVehicles = 24, maxVehicles = 32, minColors = 7, maxColors = 9, window = 3, car = 0.2f, van = 0.3f, up = 0.3f };
    }

    /// The same level number always gives the same level.
    public static LevelData GenerateLevel(int levelNumber)
    {
        var d = For(levelNumber);
        for (int seed = 0; seed < MaxSeeds; seed++)
        {
            var rng = new System.Random(unchecked(levelNumber * 7919 + seed * 104729 + 17));
            var order = PlaceVehicles(d, rng);
            if (order == null) continue;
            ColorVehicles(order, d, rng);
            var passengers = QueuePassengers(order, d.window, rng);
            if (!Simulate(order, passengers, null, StandardBays)) continue;

            var level = ScriptableObject.CreateInstance<LevelData>();
            level.name = $"Level_{levelNumber:00}";
            level.levelNumber = levelNumber;
            level.vehicles = order;
            level.passengers = passengers;
            return level;
        }
        throw new InvalidOperationException($"No solvable layout for level {levelNumber} in {MaxSeeds} seeds");
    }

    /// Replays the level by the game's rules with the 4 standard bays: vehicles are tapped in their stored
    /// (escape) order whenever a bay is free, front-row passengers board the fullest parked vehicle of
    /// their color, full vehicles leave. True when the lot and the queue both empty.
    public static bool VerifyLevelSolvable(LevelData data) =>
        data != null && data.SeatsMatchPassengers() && Simulate(data.vehicles, data.passengers, null, StandardBays);

    /// Same replay from a game in progress: `lot` still to tap in order, `parked` already in bays.
    public static bool Simulate(IList<LevelData.VehicleEntry> lot, IList<VehicleColor> passengers,
        IList<(VehicleColor color, int free)> parkedNow, int bays)
    {
        var queue = new List<VehicleColor>(passengers);
        var parked = parkedNow == null ? new List<(VehicleColor color, int free)>() : new List<(VehicleColor color, int free)>(parkedNow);
        int next = 0;
        while (true)
        {
            while (parked.Count < bays && next < lot.Count)
            {
                if (!PathClear(lot[next], lot, next + 1)) return false;
                parked.Add((lot[next].color, VehicleSpecs.Capacity(lot[next].type)));
                next++;
            }

            bool boarded = false;
            for (int i = 0; i < Mathf.Min(3, queue.Count) && !boarded; i++)
            {
                int best = -1;
                for (int k = 0; k < parked.Count; k++)
                    if (parked[k].color == queue[i] && parked[k].free > 0 && (best < 0 || parked[k].free < parked[best].free)) best = k;
                if (best < 0) continue;
                queue.RemoveAt(i);
                parked[best] = (parked[best].color, parked[best].free - 1);
                if (parked[best].free == 0) parked.RemoveAt(best);
                boarded = true;
            }
            if (!boarded) return next == lot.Count && parked.Count == 0 && queue.Count == 0;
        }
    }

    /// Reverse construction: a vehicle goes in only on empty cells with a clear run to the lot edge, so
    /// the last one placed can always leave first. Returns the escape order, or null when too few fit.
    static List<LevelData.VehicleEntry> PlaceVehicles(Difficulty d, System.Random rng)
    {
        int target = rng.Next(d.minVehicles, d.maxVehicles + 1);
        var placed = new List<LevelData.VehicleEntry>();
        for (int attempt = 0; attempt < PlacementAttempts && placed.Count < target; attempt++)
        {
            double roll = rng.NextDouble();
            var e = new LevelData.VehicleEntry
            {
                type = roll < d.car ? VehicleType.Car : roll < d.car + d.van ? VehicleType.Van : VehicleType.Bus,
                heading = rng.NextDouble() < d.up ? Heading.Up : (Heading)(1 + rng.Next(3)),
            };
            var size = e.Size;
            int cx = rng.Next(0, Board.Cols - size.x + 1), cy = rng.Next(0, Board.Rows - size.y + 1);
            if (size.x == 2) cx &= ~1; else cy &= ~1;   // even cells keep columns and rows tidy
            e.cell = new Vector2Int(cx, cy);

            var rect = new RectInt(e.cell, size);
            bool overlaps = false;
            foreach (var o in placed) overlaps |= new RectInt(o.cell, o.Size).Overlaps(rect);
            if (overlaps || !PathClear(e, placed, 0)) continue;
            placed.Add(e);
        }
        if (placed.Count < d.minVehicles) return null;
        placed.Reverse();
        return placed;
    }

    /// Colors balanced by seats (largest vehicles first onto the emptiest color), so every color appears.
    static void ColorVehicles(List<LevelData.VehicleEntry> order, Difficulty d, System.Random rng)
    {
        int count = Mathf.Min(rng.Next(d.minColors, d.maxColors + 1), order.Count);
        var palette = new List<VehicleColor>((VehicleColor[])Enum.GetValues(typeof(VehicleColor)));
        Shuffle(palette, rng);
        palette.RemoveRange(count, palette.Count - count);

        var seats = new int[count];
        var indices = new List<int>();
        for (int i = 0; i < order.Count; i++) indices.Add(i);
        Shuffle(indices, rng);
        indices.Sort((a, b) => VehicleSpecs.Capacity(order[b].type).CompareTo(VehicleSpecs.Capacity(order[a].type)));   // unstable but deterministic per seed
        foreach (int i in indices)
        {
            int pick = 0;
            for (int c = 1; c < count; c++)
                if (seats[c] < seats[pick] || (seats[c] == seats[pick] && rng.Next(2) == 0)) pick = c;
            var e = order[i];
            e.color = palette[pick];
            order[i] = e;
            seats[pick] += VehicleSpecs.Capacity(e.type);
        }
    }

    /// Passengers in escape order, in waves of 2-4 of one vehicle's color; at most `window` vehicles
    /// (so at most 3 colors) are being filled at any point of the queue.
    static List<VehicleColor> QueuePassengers(List<LevelData.VehicleEntry> order, int window, System.Random rng)
    {
        var passengers = new List<VehicleColor>();
        var open = new List<(VehicleColor color, int left)>();
        int next = 0;
        while (next < order.Count || open.Count > 0)
        {
            while (open.Count < window && next < order.Count)
            {
                open.Add((order[next].color, VehicleSpecs.Capacity(order[next].type)));
                next++;
            }
            int k = rng.Next(open.Count);
            int wave = Mathf.Min(open[k].left, 2 + rng.Next(3));
            for (int i = 0; i < wave; i++) passengers.Add(open[k].color);
            if (open[k].left == wave) open.RemoveAt(k);
            else open[k] = (open[k].color, open[k].left - wave);
        }
        return passengers;
    }

    /// Cells v sweeps on its way out of the lot in the direction it faces.
    static RectInt Sweep(LevelData.VehicleEntry v)
    {
        var s = v.Size;
        var c = v.cell;
        switch (v.heading)
        {
            case Heading.Up: return new RectInt(c.x, c.y + s.y, s.x, Board.Rows - c.y - s.y);
            case Heading.Down: return new RectInt(c.x, 0, s.x, c.y);
            case Heading.Right: return new RectInt(c.x + s.x, c.y, Board.Cols - c.x - s.x, s.y);
            default: return new RectInt(0, c.y, c.x, s.y);
        }
    }

    /// True when no vehicle in lot[from..] (other than v) stands between v and the lot edge it faces.
    static bool PathClear(LevelData.VehicleEntry v, IList<LevelData.VehicleEntry> lot, int from)
    {
        var sweep = Sweep(v);
        if (sweep.width == 0 || sweep.height == 0) return true;
        for (int i = from; i < lot.Count; i++)
            if (lot[i].cell != v.cell && new RectInt(lot[i].cell, lot[i].Size).Overlaps(sweep)) return false;
        return true;
    }

    static void Shuffle<T>(IList<T> list, System.Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
