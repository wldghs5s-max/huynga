readonly record struct TilePos(int X, int Y)
{
    public int ManhattanTo(TilePos other) => Math.Abs(X - other.X) + Math.Abs(Y - other.Y);
}

readonly record struct TileRect(int X, int Y, int W, int H)
{
    public bool Contains(TilePos p) => p.X >= X && p.X < X + W && p.Y >= Y && p.Y < Y + H;
}

sealed record FloorSpec(
    int Floor,
    int MaxX,
    int MaxY,
    double MinimapOriginX,
    double MinimapOriginY,
    TilePos Spawn,
    TilePos? AvoidPortal,
    TilePos ExitPortal,
    GameKey ExitStepKey,
    int ExitApproachIndex,
    TileRect[] StaticBlockedRects,
    TilePos[] SweepWaypoints,
    TilePos[]? DownBlockedTiles = null)
{
    private HashSet<TilePos>? downBlockedSet;

    public bool HasClearSight(TilePos from, TilePos to)
    {
        int dx = to.X - from.X;
        int dy = to.Y - from.Y;
        int steps = Math.Max(Math.Abs(dx), Math.Abs(dy)) * 2;
        bool Blocked(TilePos p) => StaticBlockedRects.Any(rect => rect.Contains(p));
        var previous = from;
        for (int i = 1; i <= steps; i++)
        {
            var tile = new TilePos(from.X + (int)Math.Round(dx * i / (double)steps),
                from.Y + (int)Math.Round(dy * i / (double)steps));
            if (Blocked(tile) || (tile.X != previous.X && tile.Y != previous.Y
                && (Blocked(new(previous.X, tile.Y)) || Blocked(new(tile.X, previous.Y)))))
                return false;
            previous = tile;
        }
        return true;
    }

    public bool IsDownBlocked(TilePos tile)
    {
        if (DownBlockedTiles is null || DownBlockedTiles.Length == 0)
            return false;
        downBlockedSet ??= new HashSet<TilePos>(DownBlockedTiles);
        return downBlockedSet.Contains(tile);
    }
}

static class HyunggaMaps
{
    public static readonly TilePos TownEntrance = new(70, 122);
    public static readonly TilePos TownEntranceAlt = new(69, 122);
    public const int MaxFloor = 10;

    public static readonly FloorSpec[] Floors =
    [
        new(
            Floor: 1,
            MaxX: 31,
            MaxY: 31,
            MinimapOriginX: 3.5,
            MinimapOriginY: 8.5,
            Spawn: new(1, 14),
            AvoidPortal: new(0, 14),
            ExitPortal: new(11, 24),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 16,
            StaticBlockedRects:
            [
                new(0, 0, 1, 14),   // 좌측 경계 상부 (스폰 포탈 (0,14) 제외)
                new(0, 15, 1, 17),  // 좌측 경계 하부
                new(1, 0, 6, 4),    // 좌상단 절벽
                new(18, 6, 8, 4),   // 우상단 바위/절벽
                new(10, 9, 4, 3),   // 중앙 석조 구덩이 (y=9..11)
                new(26, 17, 4, 4),  // 우측 석조 구덩이
                new(5, 18, 14, 6),  // 남쪽 건물 지붕/뒷벽 (출구 (11,24) 위쪽 차단)
                new(5, 24, 5, 3),   // 남쪽 건물 좌측 날개 (y=27 복도 보존)
                new(14, 24, 7, 3),  // 남쪽 건물 우측 날개 (y=27 복도 보존)
                new(25, 0, 7, 3),   // 우상단 외곽 절벽
                new(27, 3, 5, 2),   // 우상단 절벽 중단
                new(29, 5, 3, 2),   // 우측 동쪽 절벽
                new(31, 0, 1, 32)   // 우측 외곽 경계
            ],
            SweepWaypoints:
            [
                new(4, 14), new(5, 12), new(7, 8), new(8, 6), new(14, 7),
                new(15, 9), new(16, 11), new(22, 11), new(24, 12), new(23, 18),
                new(24, 20), new(27, 22), new(25, 25), new(25, 28), new(19, 28),
                new(13, 28), new(11, 28), new(11, 24)
            ],
            DownBlockedTiles:
            [
                new(2, 15), new(3, 11), new(4, 11), new(4, 12), new(5, 9), new(5, 11),
                new(6, 10), new(6, 11), new(10, 8), new(15, 8), new(16, 10), new(17, 8),
                new(19, 18), new(19, 19), new(24, 22), new(24, 30), new(25, 14), new(25, 22),
                new(25, 24), new(25, 29), new(25, 31), new(26, 13), new(26, 14), new(26, 15),
                new(26, 26), new(28, 9), new(28, 10), new(30, 20), new(30, 21)
            ]),
        new(
            Floor: 2,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 3.5,
            MinimapOriginY: 8.5,
            Spawn: new(6, 27),
            AvoidPortal: new(6, 28),
            ExitPortal: new(23, 0),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 13,
            StaticBlockedRects:
            [
                new(4, 0, 14, 2),   // 상단 북쪽 외벽 좌측
                new(20, 0, 2, 2),   // 상단 북쪽 외벽 중앙
                new(25, 0, 5, 2),   // 상단 북쪽 외벽 우측
                new(0, 16, 24, 2),  // 하단-중단 가로벽 (y=16..17, 우측 통로 x=24..26 개방)
                new(27, 16, 3, 2),  // 하단-중단 가로벽 우측 끝
                new(17, 17, 3, 5),  // 하단 좌/우방 세로벽 상부 (통로 y=22..23 개방)
                new(17, 24, 3, 6),  // 하단 좌/우방 세로벽 하부 (남쪽 외벽까지 연장)
                new(4, 6, 2, 2),    // 중단-상단 가로벽 최좌측 (통로 x=6 개방)
                new(7, 6, 4, 2),    // 중단-상단 가로벽 좌측 (좌측 세로복도 x=1..3 및 중앙 통로 x=11..14 개방)
                new(15, 6, 15, 2),  // 중단-상단 가로벽 우측
                new(15, 9, 7, 2),   // 중단 내부 가로벽 (y=9..10, 우측 세로벽 x=22..23 앞)
                new(8, 8, 2, 8),    // 중단 좌측 세로벽 (x=8..9)
                new(22, 8, 2, 4),   // 중단 우측 세로벽 (x=22..23, 통로 y=12..13 개방)
                new(22, 14, 2, 2),  // 중단 우측 세로벽 하부
                new(18, 0, 2, 3),   // 상단 우측 세로벽 (통로 y=3..5 개방)
                new(0, 5, 1, 23),   // 서쪽 외곽 경계
                new(28, 2, 2, 26),  // 동쪽 외곽 경계
                new(0, 28, 6, 2),   // 남쪽 외벽 좌측 (스폰 포탈 (6,28) 열 제외)
                new(8, 28, 22, 1),  // 남쪽 외벽 우측 (x=7,y=28 줍기 타일 보존)
                new(7, 29, 23, 1)   // 남쪽 최외곽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(6, 24), new(13, 24), new(15, 23), new(17, 22), new(25, 22),
                new(25, 15), new(25, 12), new(19, 12), new(14, 12), new(13, 6),
                new(14, 4), new(18, 4), new(21, 2), new(23, 2), new(23, 0)
            ]),
        new(
            Floor: 3,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 3.5,
            MinimapOriginY: 6.5,
            Spawn: new(21, 16),
            AvoidPortal: new(21, 15),
            ExitPortal: new(16, 11),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 14,
            StaticBlockedRects:
            [
                new(7, 4, 5, 15),   // 중앙 U자 건물 서쪽 날개
                new(12, 4, 4, 7),   // 중앙 건물 본채 지붕/뒷벽 좌측
                new(16, 4, 1, 6),   // 중앙 건물 입구 (16,10) 위쪽 지붕
                new(17, 4, 3, 7),   // 중앙 건물 본채 지붕/뒷벽 우측
                new(20, 5, 3, 11),  // 중앙 건물 동쪽 날개 (역주행 (21,15) 포함 차단)
                new(23, 7, 1, 9),   // 중앙 건물 동쪽 외곽벽 (x=23, y=7..15)
                new(0, 19, 3, 5),   // 좌하단 석조 구덩이
                new(27, 0, 3, 3)    // 우상단 외곽 바위
            ],
            SweepWaypoints:
            [
                new(21, 21), new(15, 21), new(13, 20), new(7, 20), new(5, 19),
                new(5, 13), new(4, 7), new(5, 2), new(11, 2), new(17, 2),
                new(24, 2), new(24, 9), new(24, 17), new(18, 17), new(16, 16),
                new(16, 13), new(16, 11)
            ],
            DownBlockedTiles:
            [
                new(6, 23), new(13, 19), new(13, 21), new(13, 22), new(13, 24),
                new(14, 21), new(14, 23), new(17, 26), new(19, 19), new(23, 23),
                new(23, 24), new(24, 24), new(25, 24), new(26, 21), new(26, 24)
            ]),
        new(
            Floor: 4,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 1.5,
            MinimapOriginY: 7.5,
            Spawn: new(23, 27),
            AvoidPortal: new(23, 28),
            ExitPortal: new(5, 2),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 15,
            StaticBlockedRects:
            [
                new(0, 0, 1, 28),   // 서쪽 외곽 경계
                new(0, 6, 4, 2),    // 좌상단 방 가로벽 좌측 (통로 x=4..6 개방)
                new(7, 6, 3, 2),    // 좌상단 방 가로벽 우측
                new(22, 0, 8, 4),   // 우상단 북쪽 지붕
                new(28, 4, 2, 24),  // 동쪽 외곽 경계
                new(10, 0, 2, 14),  // 좌측 세로벽 상부 (통로 y=14..15 개방)
                new(10, 16, 2, 14), // 좌측 세로벽 하부 (y=16..29 남쪽 외벽까지 연장)
                new(19, 0, 2, 13),  // 우측 세로벽 상부 (통로 y=13..16 개방)
                new(19, 17, 2, 5),  // 우측 세로벽 중부 (통로 y=22..24 개방)
                new(19, 25, 2, 5),  // 우측 세로벽 하부 (남쪽 외벽까지 연장)
                new(21, 18, 9, 3),  // 우측 상/하 방 가로벽
                new(12, 18, 3, 2),  // 중앙 가로벽 좌측 (통로 x=15..17 개방)
                new(18, 18, 1, 2),  // 중앙 가로벽 우측
                new(0, 28, 22, 2),  // 남쪽 외벽 좌측 (스폰 포탈 (22..23,28) 제외)
                new(24, 28, 6, 2)   // 남쪽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(23, 23), new(17, 23), new(15, 22), new(15, 18), new(15, 14),
                new(21, 14), new(25, 11), new(24, 17), new(17, 15), new(12, 15),
                new(7, 16), new(7, 19), new(5, 20), new(5, 25), new(5, 19),
                new(5, 12), new(5, 5), new(5, 2)
            ]),
        new(
            Floor: 5,
            MaxX: 19,
            MaxY: 29,
            MinimapOriginX: 22.5,
            MinimapOriginY: 8.5,
            Spawn: new(9, 27),
            AvoidPortal: new(9, 28),
            ExitPortal: new(16, 6),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 12,
            StaticBlockedRects:
            [
                new(0, 0, 15, 5),   // 북쪽 외벽 좌측 (출구 x=15..17 보존)
                new(18, 0, 2, 5),   // 북쪽 외벽 우측
                new(0, 5, 1, 24),   // 서쪽 외곽 경계
                new(19, 5, 1, 24),  // 동쪽 외곽 경계
                new(6, 8, 2, 8),    // 좌측 세로벽 상부 (통로 y=6..7, y=16..18 개방)
                new(6, 19, 2, 7),   // 좌측 세로벽 하부
                new(12, 8, 2, 18),  // 우측 세로벽 (통로 y=6..7 개방)
                new(0, 23, 8, 7),   // 하단 좌측 가로벽 + 입구 복도 좌측벽 (y=23..29)
                new(11, 23, 9, 7),  // 하단 우측 가로벽 + 입구 복도 우측벽 (y=23..29)
                new(8, 29, 3, 1)    // 입구 복도 최하단 외벽 (y=29)
            ],
            SweepWaypoints:
            [
                new(9, 21), new(8, 18), new(3, 17), new(2, 21), new(4, 17),
                new(4, 11), new(5, 6), new(9, 6), new(15, 6), new(15, 14),
                new(15, 20), new(15, 13), new(16, 12), new(16, 7), new(16, 6)
            ]),
        new(
            Floor: 6,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 3.5,
            MinimapOriginY: 6.5,
            Spawn: new(22, 27),
            AvoidPortal: new(22, 28),
            ExitPortal: new(24, 0),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 14,
            StaticBlockedRects:
            [
                new(12, 0, 2, 5),   // 상단 북쪽 중앙 세로벽
                new(20, 0, 2, 5),   // 상단 북쪽 우측 세로벽 (x=19 통로 보존)
                new(27, 0, 3, 3),   // 우상단 외곽
                new(0, 0, 1, 28),   // 서쪽 외곽 경계
                new(28, 3, 2, 25),  // 동쪽 외곽 경계
                new(0, 16, 11, 3),  // 하단-중단 가로벽 좌측 (통로 x=11..13 개방)
                new(14, 16, 16, 3), // 하단-중단 가로벽 우측
                new(16, 19, 2, 3),  // 하단 세로벽 상부 (통로 y=22..24 개방)
                new(16, 25, 2, 5),  // 하단 세로벽 하부 (남쪽 외벽까지 연장)
                new(7, 8, 2, 3),    // 중단 좌측 세로벽 상부 (통로 y=11..12 개방)
                new(7, 13, 2, 3),   // 중단 좌측 세로벽 하부
                new(20, 7, 2, 4),   // 중단 우측 세로벽 상부 (통로 y=11..13 개방)
                new(20, 14, 2, 2),  // 중단 우측 세로벽 하부
                new(0, 5, 6, 2),    // 상단 가로벽 좌측
                new(11, 5, 4, 2),   // 상단 가로벽 중앙좌
                new(19, 5, 4, 2),   // 상단 가로벽 중앙우 (통로 x=23..25 개방)
                new(26, 5, 4, 2),   // 상단 가로벽 우측
                new(0, 28, 22, 2),  // 남쪽 외벽 좌측
                new(23, 28, 7, 2)   // 남쪽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(22, 24), new(20, 23), new(14, 23), new(9, 23), new(12, 21),
                new(12, 15), new(16, 13), new(20, 12), new(11, 12), new(5, 12),
                new(5, 8), new(9, 6), new(9, 3), new(15, 3), new(16, 5),
                new(24, 3), new(24, 0)
            ]),
        new(
            Floor: 7,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 1.5,
            MinimapOriginY: 6.5,
            Spawn: new(19, 26),
            AvoidPortal: new(19, 25),
            ExitPortal: new(5, 17),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 18,
            StaticBlockedRects:
            [
                new(0, 6, 9, 11),   // 서쪽 건물 (출구 (5,17) 위쪽 차단)
                new(11, 12, 3, 4),  // 중앙 석조 구덩이
                new(16, 15, 12, 11), // 남동쪽 건물 (스폰 (19,26) 위쪽 역주행 (19,25) 차단)
                new(26, 0, 4, 3)     // 우상단 외곽 바위
            ],
            SweepWaypoints:
            [
                new(25, 27), new(19, 27), new(13, 27), new(12, 24), new(13, 21),
                new(14, 12), new(20, 11), new(18, 7), new(18, 4), new(12, 4),
                new(5, 4), new(5, 2), new(17, 2), new(18, 4), new(12, 5),
                new(10, 6), new(10, 12), new(10, 18), new(5, 19), new(5, 18), new(5, 17)
            ],
            DownBlockedTiles:
            [
                new(5, 3), new(6, 4), new(7, 5), new(8, 28), new(10, 3), new(10, 4),
                new(11, 4), new(11, 5), new(11, 7), new(11, 17), new(12, 6), new(12, 7),
                new(12, 8), new(12, 17), new(13, 18), new(15, 3), new(16, 4), new(17, 3),
                new(17, 5), new(18, 6), new(18, 14), new(19, 14), new(20, 28), new(21, 29),
                new(22, 3), new(23, 14), new(23, 26), new(24, 14), new(26, 5), new(26, 7),
                new(27, 13), new(28, 14), new(28, 26)
            ]),
        new(
            Floor: 8,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 1.5,
            MinimapOriginY: 6.5,
            Spawn: new(1, 27),
            AvoidPortal: new(1, 28),
            ExitPortal: new(13, 5),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 19,
            StaticBlockedRects:
            [
                new(0, 0, 12, 5),   // 북쪽 외벽 좌측 (출구 (13,5) 주변 개방)
                new(14, 0, 16, 5),  // 북쪽 외벽 우측
                new(0, 5, 1, 23),   // 서쪽 외곽 경계
                new(28, 5, 2, 23),  // 동쪽 외곽 경계
                new(0, 20, 14, 2),  // 하단-중단 가로벽 좌측 (통로 x=14..16 개방)
                new(17, 20, 13, 2), // 하단-중단 가로벽 우측
                new(0, 12, 4, 2),   // 중단-상단 가로벽 좌측 (통로 x=4..6 개방)
                new(7, 12, 11, 2),  // 중단-상단 가로벽 중앙 (통로 x=18..20 개방)
                new(21, 12, 9, 2),  // 중단-상단 가로벽 우측
                new(11, 14, 3, 6),  // 중단 중앙 세로벽
                new(9, 0, 2, 5),    // 상단 좌측 세로벽 상부 (통로 y=6..8 개방)
                new(9, 9, 2, 3),    // 상단 좌측 세로벽 하부
                new(16, 0, 2, 5),   // 상단 우측 세로벽 상부 (통로 y=6..7 개방)
                new(16, 8, 2, 4),   // 상단 우측 세로벽 하부
                new(0, 28, 1, 2),   // 남쪽 외벽 좌측
                new(2, 28, 28, 2)   // 남쪽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(4, 24), new(9, 24), new(15, 25), new(22, 25), new(15, 25),
                new(15, 17), new(20, 17), new(19, 11), new(19, 7), new(17, 6),
                new(11, 6), new(5, 6), new(6, 12), new(4, 16), new(9, 17),
                new(4, 16), new(4, 10), new(5, 8), new(11, 8), new(12, 6),
                new(13, 6), new(13, 5)
            ]),
        new(
            Floor: 9,
            MaxX: 23,
            MaxY: 24,
            MinimapOriginX: 14.5,
            MinimapOriginY: 19.5,
            Spawn: new(15, 22),
            AvoidPortal: new(15, 23),
            ExitPortal: new(20, 1),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 7,
            StaticBlockedRects:
            [
                new(0, 0, 10, 1),   // 북쪽 외벽 좌측
                new(12, 0, 4, 1),   // 북쪽 외벽 중앙
                new(18, 0, 2, 1),   // 북쪽 외벽 우측
                new(21, 0, 3, 3),   // 우상단 외곽
                new(0, 1, 1, 22),   // 서쪽 외곽 경계
                new(22, 3, 2, 20),  // 동쪽 외곽 경계
                new(10, 0, 2, 6),   // 좌측 세로벽 상부 (통로 y=6..7 개방)
                new(10, 8, 2, 12),  // 좌측 세로벽 하부
                new(16, 0, 2, 6),   // 우측 세로벽 상부 (통로 y=6..7 개방)
                new(16, 8, 2, 12),  // 우측 세로벽 하부
                new(0, 19, 13, 2),  // 하단 가로벽 좌측 (통로 x=13..16 개방)
                new(17, 19, 7, 2),  // 하단 가로벽 우측
                new(0, 23, 15, 2),  // 남쪽 외벽 좌측
                new(16, 23, 8, 2)   // 남쪽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(14, 20), new(14, 14), new(13, 7), new(7, 7), new(6, 14),
                new(7, 7), new(12, 6), new(18, 6), new(20, 5), new(20, 1)
            ]),
        new(
            Floor: 10,
            MaxX: 29,
            MaxY: 29,
            MinimapOriginX: 1.5,
            MinimapOriginY: 6.5,
            Spawn: new(16, 7),
            AvoidPortal: new(16, 6),
            ExitPortal: new(13, 20),
            ExitStepKey: GameKey.Up,
            ExitApproachIndex: 11,
            StaticBlockedRects:
            [
                new(8, 0, 12, 6),   // 북쪽 건물 지붕/상부 (y=0..5)
                new(8, 6, 8, 1),    // 북쪽 건물 입구 좌측 (스폰 (16,7) 위쪽 역주행 (16,6) AvoidPortal 분리)
                new(17, 6, 3, 1),   // 북쪽 건물 입구 우측
                new(22, 0, 8, 6),   // 우상단 절벽
                new(26, 6, 4, 9),   // 동쪽 외곽 절벽
                new(22, 17, 3, 3)   // 우측 석조 구덩이
            ],
            SweepWaypoints:
            [
                new(15, 9), new(15, 15), new(19, 15), new(19, 23), new(13, 24),
                new(11, 23), new(10, 16), new(4, 15), new(5, 9), new(5, 13),
                new(11, 14), new(11, 21), new(13, 21), new(13, 20)
            ],
            DownBlockedTiles:
            [
                new(6, 6), new(6, 7), new(6, 18), new(6, 20), new(10, 20),
                new(16, 13), new(16, 19), new(16, 26), new(17, 14), new(18, 12),
                new(18, 18), new(18, 25), new(19, 14), new(20, 26), new(22, 25),
                new(24, 16), new(26, 18), new(27, 17), new(28, 16)
            ])
    ];

    public static FloorSpec GetFloor(int floor) =>
        Floors[Math.Clamp(floor, 1, MaxFloor) - 1];
}
