// Waypoints sampled in order from session_20261129_144245_299, frames 10–3630.
// These are visit goals. Movement between goals is planned from the current HUD coordinate.
static class RecordedSweep
{
    private static readonly (TilePos[] Visits, TilePos[] Approach)[] Routes =
    [
        ([
            new(3, 12), new(7, 9), new(14, 7), new(19, 3), new(22, 4), new(27, 7),
            new(25, 13), new(20, 13), new(20, 17), new(12, 17), new(21, 17),
            new(21, 24), new(20, 29), new(9, 28)
        ], [new(11, 29), new(11, 28)]),
        ([
            new(9, 22), new(17, 22), new(25, 23), new(25, 17), new(23, 13), new(18, 13),
            new(9, 12), new(6, 12), new(13, 12), new(13, 5), new(7, 5), new(9, 4), new(18, 3)
        ], [new(23, 3)]),
        ([
            new(18, 20), new(11, 23), new(10, 25), new(10, 22), new(5, 18), new(5, 12),
            new(12, 2), new(15, 3), new(23, 2), new(25, 7), new(24, 17)
        ], [new(16, 17), new(16, 15)]),
        ([
            new(21, 23), new(19, 22), new(16, 14), new(23, 13), new(26, 8), new(25, 5),
            new(15, 5), new(13, 3), new(13, 10), new(6, 19), new(6, 17), new(6, 5)
        ], [new(5, 5)]),
        ([
            new(10, 21), new(9, 18), new(2, 16), new(3, 24), new(3, 14), new(4, 7),
            new(6, 7), new(11, 5), new(13, 7), new(15, 6), new(15, 14), new(15, 20)
        ], [new(16, 18), new(16, 12), new(16, 7)]),
        ([
            new(22, 23), new(8, 24), new(9, 22), new(4, 14), new(5, 8), new(2, 6),
            new(4, 10), new(17, 12), new(20, 13), new(15, 12), new(17, 2)
        ], [new(20, 3), new(24, 3)]),
        ([
            new(20, 28), new(16, 27), new(11, 23), new(11, 17), new(23, 12), new(18, 11),
            new(15, 7), new(21, 3), new(22, 2), new(15, 6), new(7, 3), new(10, 3),
            new(2, 17), new(2, 15)
        ], [new(2, 17), new(4, 17)]),
        ([
            new(9, 24), new(15, 25), new(21, 25), new(26, 25), new(25, 14), new(22, 12),
            new(19, 17), new(10, 17), new(5, 18), new(4, 17), new(4, 10), new(11, 8)
        ], [new(12, 7), new(12, 6), new(13, 6)]),
        ([
            new(14, 20), new(13, 15), new(14, 13), new(13, 7), new(11, 7), new(7, 7),
            new(7, 18), new(8, 14), new(7, 6), new(18, 6), new(18, 12), new(22, 17), new(20, 16)
        ], [new(20, 8), new(20, 3)]),
        ([
            new(17, 17), new(20, 16), new(19, 16), new(20, 20), new(19, 23), new(7, 23),
            new(6, 24), new(7, 15), new(6, 13), new(5, 8), new(5, 15), new(11, 15)
        ], [new(11, 19), new(13, 19)])
    ];

    private static readonly FloorSpec[] Floors = Routes.Select((route, index) =>
    {
        FloorSpec map = HyunggaMaps.GetFloor(index + 1);
        return map with
        {
            SweepWaypoints = [.. route.Visits, .. route.Approach, map.ExitPortal],
            ExitApproachIndex = route.Visits.Length,
            AvoidHuntingArea = map.Floor == 10 ? new TileRect(8, 0, 8, 10) : null,
            // Enter the north side of F5's doorway only after reaching the exit checkpoint.
            ReservedExitApproach = map.Floor == 5 ? new TileRect(map.ExitPortal.X, 0, 1, map.ExitPortal.Y) : null
        };
    }).ToArray();

    public static FloorSpec GetFloor(int floor) => Floors[floor - 1];
}
