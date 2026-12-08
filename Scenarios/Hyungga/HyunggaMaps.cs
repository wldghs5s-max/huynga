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
    TilePos[]? DownBlockedTiles = null,
    (TilePos A, TilePos B)[]? BlockedEdges = null)
{
    private HashSet<TilePos>? downBlockedSet;
    private HashSet<(TilePos From, TilePos To)>? blockedEdgeSet;
    public TileRect? ReservedExitApproach { get; init; }
    public TileRect? AvoidHuntingArea { get; init; }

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
            if (Blocked(tile)
                || (tile.X != previous.X && tile.Y != previous.Y
                    && ((Blocked(new(previous.X, tile.Y)) || IsStaticEdgeBlocked(previous, new(previous.X, tile.Y)) || IsStaticEdgeBlocked(new(previous.X, tile.Y), tile))
                        || (Blocked(new(tile.X, previous.Y)) || IsStaticEdgeBlocked(previous, new(tile.X, previous.Y)) || IsStaticEdgeBlocked(new(tile.X, previous.Y), tile))))
                || (previous.ManhattanTo(tile) == 1 && IsStaticEdgeBlocked(previous, tile)))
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

    public bool IsStaticEdgeBlocked(TilePos from, TilePos to)
    {
        if (BlockedEdges is null || BlockedEdges.Length == 0)
            return false;
        if (blockedEdgeSet is null)
        {
            var set = new HashSet<(TilePos, TilePos)>(BlockedEdges.Length * 2);
            foreach (var (a, b) in BlockedEdges)
            {
                set.Add((a, b));
                set.Add((b, a));
            }
            blockedEdgeSet = set;
        }
        return blockedEdgeSet.Contains((from, to));
    }

    public bool IsStaticBlocked(TilePos pos)
    {
        foreach (TileRect rect in StaticBlockedRects)
        {
            if (rect.Contains(pos))
                return true;
        }
        return false;
    }

    public bool CanStep(TilePos from, GameKey dir, bool allowExitPortal = false, TilePos? explicitTarget = null)
    {
        TilePos next = dir switch
        {
            GameKey.Up => new(from.X, from.Y - 1),
            GameKey.Down => new(from.X, from.Y + 1),
            GameKey.Left => new(from.X - 1, from.Y),
            GameKey.Right => new(from.X + 1, from.Y),
            _ => from
        };
        if (next == from || next.X < 0 || next.X > MaxX || next.Y < 0 || next.Y > MaxY)
            return false;
        if (AvoidHuntingArea is TileRect corner && corner.Contains(next) && !corner.Contains(from))
            return false;
        // Recovery from the displaced upper passage, as walked in 203649.
        if (Floor == 4 && (from == new TilePos(20, 8) || from.X == 19 && from.Y is 7 or 8))
            return from.X == 20 ? dir == GameKey.Left : dir == GameKey.Up;
        if (dir == GameKey.Down && IsDownBlocked(next))
            return false;
        if (Floor == 10 && ((next.X is 16 or 17 && next.Y == 6) || (from.Y >= 8 && next.X is 16 or 17 && next.Y == 7)))
            return false;
        if (IsStaticEdgeBlocked(from, next))
            return false;
        if (next == AvoidPortal || IsStaticBlocked(next))
            return false;
        if ((next == ExitPortal || ReservedExitApproach?.Contains(next) == true)
            && !allowExitPortal && explicitTarget != ExitPortal)
            return false;
        return true;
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
                new(11, 9, 2, 1),   // 검은 우물 상단. (13,9)는 hunt_20261129_165134 영상 프레임 114에서 보행 확인.
                new(11, 10, 3, 2),  // 검은 우물 본체 (x=10 복도 보존)
                new(1, 15, 15, 2),  // 북쪽 턱과 절벽. 메인 PC 두 세션 모두 x=16에서 양방향 통행.
                new(11, 14, 2, 1),  // 절벽 돌출부. x=10/13 측면 및 y=13에서 반복 차단.
                new(26, 17, 4, 4),  // 우측 석조 구덩이
                new(5, 18, 14, 6),  // 남쪽 건물 지붕/뒷벽 (출구 (11,24) 위쪽 차단)
                new(19, 20, 1, 2),  // 남쪽 건물 동측 외벽 (0017)
                new(19, 22, 2, 2),  // 남쪽 건물 동측 처마 (0016)
                new(5, 24, 5, 3),   // 남쪽 건물 좌측 날개 (y=27 복도 보존)
                new(14, 24, 7, 3),  // 남쪽 건물 우측 날개 (y=27 복도 보존)
                new(20, 27, 1, 1),  // 남쪽 건물 동남 모서리 (0021; (14..15,27) 보행 보존)
                new(25, 0, 7, 3),   // 우상단 외곽 절벽
                new(27, 3, 5, 2),   // 우상단 절벽 중단
                new(29, 5, 3, 2),   // 우측 동쪽 절벽
                new(31, 0, 1, 32),  // 우측 외곽 경계
                new(9, 8, 2, 2),    // 2x2 밝은 둥근 자갈 장애물 (05)
                new(12, 5, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(21, 15, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(23, 7, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(27, 10, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(22, 21, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(22, 23, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(24, 22, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(23, 25, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(13, 1, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(21, 2, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(0, 26, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(2, 29, 2, 2)    // 2x2 밝은 둥근 자갈 장애물 (05)
            ],
            SweepWaypoints:
            [
                new(4, 14), new(5, 12), new(7, 8), new(8, 6), new(14, 7),
                new(15, 9), new(16, 11), new(22, 13), new(24, 12), new(23, 18),
                new(24, 20), new(27, 22), new(25, 25), new(25, 28), new(19, 28),
                new(13, 28), new(11, 29), new(11, 24)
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
                new(20, 19, 5, 2),  // 하단 우측방 상단 가로벽 (x=20..24, y=19..20; x=25..26 통로 개방)
                new(17, 24, 3, 6),  // 하단 좌/우방 세로벽 하부 (남쪽 외벽까지 연장)
                new(4, 6, 2, 2),    // 중단-상단 가로벽 최좌측 (통로 x=6 개방)
                new(7, 6, 4, 2),    // 중단-상단 가로벽 좌측 (좌측 세로복도 x=1..3 및 중앙 통로 x=11..14 개방)
                new(15, 6, 15, 2),  // 중단-상단 가로벽 우측
                new(15, 9, 7, 2),   // 중단 내부 가로벽 (y=9..10, 우측 세로벽 x=22..23 앞)
                new(10, 9, 1, 1),   // 좌측 중단 돌출 벽 ((11,9)->Left 0/6 차단, 230506 0016 확인)
                new(11, 10, 1, 1),  // (12,10)->Left 0/9, (11,9)->Down 0/4 차단
                new(8, 8, 2, 4),    // 수동 주행으로 확인한 (8..9,12..13) 통로
                new(8, 14, 2, 2),
                new(22, 8, 2, 4),   // 중단 우측 세로벽 (x=22..23, 통로 y=12..13 개방)
                new(25, 10, 1, 1),  // 우측 중단 내부 돌출 ((25,11)->Up 0/8 차단)
                new(22, 14, 2, 2),  // 중단 우측 세로벽 하부
                new(14, 20, 1, 1),  // 하단 좌측방 통로 장애물 (0/12 차단)
                new(19, 4, 1, 1),   // 상단 우측 방 기둥 (0/13 차단)
                new(18, 0, 2, 3),   // 상단 우측 세로벽 (통로 y=3..5 개방)
                new(0, 5, 1, 23),   // 서쪽 외곽 경계
                new(28, 2, 2, 26),  // 동쪽 외곽 경계
                new(10, 20, 2, 1),  // 하단 좌측방 상부 돌출 ((10,21)->Up 0/7, (11,21)->Up 0/6)
                new(0, 28, 6, 2),   // 남쪽 외벽 좌측 (스폰 포탈 (6,28) 열 제외)
                new(8, 28, 22, 1),  // 남쪽 외벽 우측 (x=7,y=28 줍기 타일 보존)
                new(7, 29, 23, 1)   // 남쪽 최외곽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(6, 24), new(13, 24), new(15, 23), new(17, 22), new(25, 22),
                new(25, 15), new(25, 12), new(19, 12), new(14, 12), new(13, 6),
                new(14, 4), new(18, 4), new(21, 3), new(23, 3), new(23, 0)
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
                new(6, 16, 1, 1),   // 좌측 중앙 기둥 ((5,16)->Right 0/3 차단, 230506 0034 확인)
                new(23, 16, 1, 1),  // 중앙 동측 돌출 ((22,16)->Right 0/12 차단)
                new(27, 0, 3, 3),   // 우상단 외곽 바위
                new(15, 4, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(24, 19, 2, 2)   // 2x2 밝은 둥근 자갈 장애물 (05)
            ],
            SweepWaypoints:
            [
                new(21, 21), new(15, 21), new(13, 20), new(7, 20), new(5, 19),
                new(5, 13), new(4, 7), new(5, 2), new(11, 2), new(17, 2),
                new(24, 2), new(24, 9), new(24, 17), new(18, 17), new(16, 17),
                new(16, 13), new(16, 11)
            ],
            DownBlockedTiles:
            [
                new(6, 23), new(13, 19), new(13, 21), new(13, 22), new(13, 24),
                new(14, 21), new(14, 23), new(17, 26), new(19, 19), new(23, 23),
                new(23, 24), new(24, 24), new(25, 24), new(26, 21), new(26, 24)
            ],
            BlockedEdges:
            [
                (new(18, 21), new(18, 20)),
                (new(20, 20), new(20, 19)),
                (new(14, 22), new(14, 21)),
                (new(23, 18), new(23, 17)),
                (new(24, 5), new(24, 4)) // 025031/실전 누적 0/155↑, 0/34↓ 검증; (24,4) 자체는 동/서/북 통과 가능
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
                new(10, 0, 2, 13),  // 좌측 세로벽 상부. y=13..15는 6굴 표기 이미지와 일치하는 어두운 통로.
                new(10, 16, 2, 14), // 좌측 세로벽 하부 (y=16..29 남쪽 외벽까지 연장)
                new(19, 0, 2, 4),   // 우측 세로벽 상부 (y=0..3; y=4..5 (25,5)->(15,5) 직진 통로 개방)
                new(24, 4, 1, 1),   // 우상단 내벽 돌출 ((24,5)->Up 0/15 차단)
                new(19, 7, 2, 6),   // 우측 세로벽 중단 (통로 y=13..16 개방)
                new(16, 7, 3, 3),   // 중상단 가로벽 좌측 (y=7..9; y=4..6 및 y=10..12 개방)
                new(21, 7, 3, 3),   // 중상단 가로벽 우측 (y=7..9)
                new(19, 17, 2, 5),  // 우측 세로벽 중부 (통로 y=22..24 개방)
                new(19, 25, 2, 5),  // 우측 세로벽 하부 (남쪽 외벽까지 연장)
                new(21, 18, 9, 3),  // 우측 상/하 방 가로벽
                new(21, 21, 4, 1),  // 우측 하단 방 상단 문틀 하부 (0075/0076)
                new(12, 18, 3, 2),  // 중앙 가로벽 좌측 (통로 x=15..17 개방)
                new(17, 21, 1, 1),  // 중앙 하단 돌출 ((17,22)->Up 0/8 차단)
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
                new(6, 5, 2, 1),    // 좌측 상단 격벽 북쪽 막힘 (0/7 실패)
                new(6, 8, 2, 8),    // 좌측 세로벽 상부 (통로 y=6..7, y=16..17 개방)
                new(8, 9, 1, 1),    // (8,9) 내부 기둥/벽 차단 (0/17 실패, 162951 검증)
                new(6, 18, 2, 8),   // 좌측 세로벽 하부 (y=18 포함; 0098/0100 확인)
                new(12, 8, 2, 18),  // 우측 세로벽 (통로 y=6..7 개방)
                new(1, 12, 2, 2),   // 좌측방 가로 격벽 좌측 문틀 ((3..4,12..13) 아치 개방)
                new(5, 12, 1, 2),   // 좌측방 가로 격벽 우측 문틀
                new(8, 12, 1, 2),   // 중앙방 가로 격벽 좌측 문틀 ((9..10,12..13) 아치 개방)
                new(11, 12, 1, 2),  // 중앙방 가로 격벽 우측 문틀
                new(0, 23, 2, 2),   // 하단 좌측벽((2,23) 마당 호박 및 (2,24) 144245 f1584 착지 타일 개방)
                new(4, 23, 4, 1),
                new(5, 24, 3, 1),
                new(0, 25, 8, 5),
                new(11, 23, 9, 7),  // 하단 우측 가로벽 + 입구 복도 우측벽 (y=23..29)
                new(8, 29, 3, 1)    // 입구 복도 최하단 외벽 (y=29)
            ],
            SweepWaypoints:
            [
                new(9, 21), new(8, 18), new(3, 17), new(2, 21), new(4, 17),
                new(4, 11), new(5, 6), new(9, 6), new(15, 6), new(15, 14),
                new(15, 20), new(15, 13), new(16, 12), new(16, 7), new(16, 6)
            ],
            BlockedEdges:
            [
                (new(2, 22), new(2, 23)) // (2,22) 방과 (2,23) 마당 사이 목재 벽 이음매(우회는 (3,22)->(3,23)->(2,23))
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
                new(6, 0, 17, 2),   // 상단 북쪽 외벽 좌측 (x=6..22, y=0..1, 03-f6-walkability 기준; 출구 (23..24) 개방)
                new(25, 0, 4, 2),   // 상단 북쪽 외벽 우측 (x=25..28, y=0..1)
                new(0, 0, 1, 28),   // 서쪽 외곽 경계
                new(29, 0, 1, 28),  // 동쪽 외곽 경계 (x=28 복도 보존)
                new(13, 5, 2, 6),   // 중단 좌측 세로벽 (x=13..14, y=5..10; y=2..4 통로 개방)
                new(19, 5, 2, 6),   // 중단 우측 세로벽 (x=19..20, y=5..10; y=2..4 통로 개방)
                new(7, 9, 6, 2),    // 중단-하단 가로벽 좌측 (x=7..12, y=9..10)
                new(3, 10, 1, 1),   // 중단 좌측 내벽 ((4,10)->Left 0/16 차단)
                new(6, 10, 1, 1),   // 중단 좌측 문틀 하부 ((6,9) 발판 허용)
                new(15, 9, 1, 2),   // 중단 중앙 아치 좌측 벽 (x=15, y=9..10)
                new(18, 10, 1, 1),  // 중단 중앙 아치 우측 문틀 ((18,9) 발판 허용)
                new(21, 9, 5, 2),   // 중단 우측 아치 벽 (x=21..25, y=9..10; (26..27) 통로 개방)
                new(28, 9, 1, 2),   // 중단 우측 끝 벽 (x=28, y=9..10)
                new(8, 11, 2, 1),   // 좌측 아치 입구 상인방 ((8..9,12..13) 초록 복도 보존)
                new(22, 11, 2, 1),  // 우측 아치 입구 상인방 ((22..23,12..13) 초록 복도 보존)
                new(0, 16, 11, 3),  // 하단-중단 가로벽 좌측 (통로 x=11..13 개방)
                new(9, 14, 1, 2),   // 중단 좌측 내벽 ((10,14)->Left 0/19, (10,15)->Left 0/13, 232502 0067 확인)
                new(11, 19, 1, 2),  // 하단 좌측 돌출 내벽 ((11,21)->Up 0/27, (12,20)->Left 0/24, 232502 0064 확인)
                new(14, 16, 16, 3), // 하단-중단 가로벽 우측
                new(16, 19, 2, 3),  // 하단 세로벽 상부 (통로 y=22..24 개방)
                new(16, 25, 2, 5),  // 하단 세로벽 하부 (남쪽 외벽까지 연장)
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
                new(0, 6, 9, 9),    // 서쪽 건물. (1..2,15..16)은 수동 주행 경로
                new(0, 15, 1, 2),
                new(3, 15, 6, 1),
                new(3, 16, 2, 1), new(6, 16, 3, 1), // (5,16) is the F7 warp trigger.
                new(11, 12, 3, 4),  // 중앙 석조 구덩이
                new(17, 16, 4, 9),  // 남동쪽 건물 본채 ((16,15) 주변 줍기 타일 보존, (19,25) AvoidPortal 분리)
                new(21, 16, 7, 7),  // 남동쪽 건물 동쪽 지붕/벽 (x=21..27, y=16..22)
                new(22, 9, 1, 2),   // 상단 우측 기둥/바위 ((22,11)->Up 0/7, (22,8)->Down 0/5 차단)
                new(20, 10, 1, 1),  // 상단 중앙 우측 바위 ((20,11)->Up 0/11 차단)
                new(18, 15, 1, 1),  // 남동쪽 건물 북서 돌출 ((17,15)->Right 0/13 차단)
                new(22, 15, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(26, 0, 4, 3)     // 우상단 외곽 바위
            ],
            SweepWaypoints:
            [
                new(25, 27), new(19, 27), new(13, 27), new(12, 24), new(13, 21),
                new(14, 12), new(20, 11), new(18, 7), new(18, 4), new(12, 4),
                new(5, 4), new(5, 2), new(17, 2), new(18, 4), new(12, 5),
                new(10, 6), new(10, 12), new(10, 18), new(5, 19), new(4, 17), new(5, 17)
            ],
            DownBlockedTiles:
            [
                new(5, 3), new(6, 4), new(7, 5), new(8, 28), new(10, 3), new(10, 4),
                new(11, 4), new(11, 5), new(11, 7), new(11, 17), new(12, 6), new(12, 7),
                new(12, 8), new(12, 17), new(13, 18), new(15, 3), new(16, 4), new(17, 3),
                new(17, 5), new(18, 6), new(18, 14), new(19, 14), new(20, 28), new(21, 29),
                new(22, 3), new(23, 14), new(23, 26), new(24, 14), new(26, 5), new(26, 7),
                new(27, 13), new(28, 14), new(28, 26)
            ]) { ReservedExitApproach = new(5, 16, 1, 1) },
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
                new(26, 12, 4, 2),  // (21..25,12) 및 세로 전환 (25,13) 통과 확인
                new(21, 13, 4, 1),
                new(11, 14, 6, 3),  // 중단 중앙 건물 본채 ((11..16,14..16) 0회 방문·021950 F8 벽비빔 방지, y=17 통로 보존)
                new(17, 16, 1, 1),  // 중단 중앙 우측 모서리 ((17,15)->Down 0/14, (18,16)->Left 0/10 차단)
                new(25, 15, 1, 1),  // 우측 중단 내부 돌출 ((26,15)->Left 0/13 차단)
                new(16, 23, 1, 1),  // 하단 중앙 돌출 ((15,23)->Right 0/8 차단)
                new(24, 23, 1, 1),  // 하단 우측 돌출 ((24,24)->Up 0/8 차단)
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
            ],
            BlockedEdges:
            [
                (new(5, 17), new(5, 16)),
                (new(6, 17), new(6, 16)),
                (new(7, 17), new(7, 16)),
                (new(17, 17), new(17, 16)),
                (new(20, 15), new(20, 16)),
                (new(13, 24), new(13, 23))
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
                new(21, 0, 3, 1),   // 우상단 외곽 (10→9 역워프 복귀 타일 (21,1),(21,2) 보존)
                new(22, 1, 2, 2),   // 우상단 외곽 우측 벽
                new(0, 1, 1, 22),   // 서쪽 외곽 경계
                new(23, 3, 1, 20),  // 동쪽 외곽 경계, 바로 안쪽의 수동 주행 경로 보존
                new(22, 3, 1, 11),
                new(22, 15, 1, 1),
                new(22, 19, 1, 4),
                new(10, 0, 2, 6),   // 좌측 세로벽 상부 (통로 y=6..7 개방)
                new(10, 8, 2, 12),  // 좌측 세로벽 하부
                new(16, 0, 2, 6),   // 우측 세로벽 상부 (통로 y=6..7 개방)
                new(16, 8, 2, 12),  // 우측 세로벽 하부
                new(0, 19, 13, 2),  // 하단 가로벽 좌측 (통로 x=13..16 개방)
                // 하단 가로벽 아래 서쪽 띠. (12,21)->Left 0/19, (12,21)->Down 0/24, (13,22)->Left 실패,
                // 12-04~12-09 전 세션 방문 0회. 벽 너머 처치로 떨어진 드랍을 쫓다 막히는 루프 방지(hunt_20261208_234900).
                new(0, 21, 12, 1),
                new(0, 22, 13, 1),
                new(17, 19, 4, 1), new(22, 19, 2, 1), // (21,19) reached after the recorded south dash.
                new(17, 20, 7, 1),  // 하단 가로벽 우측
                new(0, 23, 15, 2),  // 남쪽 외벽 좌측
                new(16, 23, 8, 2)   // 남쪽 외벽 우측
            ],
            SweepWaypoints:
            [
                new(14, 20), new(14, 14), new(13, 7), new(7, 7), new(6, 14),
                new(7, 7), new(12, 6), new(18, 6), new(20, 5), new(20, 1)
            ],
            BlockedEdges:
            [
                (new(21, 1), new(20, 1))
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
                new(22, 17, 3, 3),  // 우측 석조 구덩이
                new(13, 10, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(22, 12, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(23, 14, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(13, 12, 2, 2),  // 2x2 밝은 둥근 자갈 장애물 (05)
                new(18, 13, 1, 2),  // 중앙 우측 바위 ((17,13..14)->Right 0/30, (18,12)->Down 0/7 차단)
                new(21, 6, 1, 1),   // 우상단 바위 ((22,6)->Left 0/16, (21,7)->Up 0/8 차단)
                new(2, 13, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(7, 27, 2, 2),   // 2x2 밝은 둥근 자갈 장애물 (05)
                new(21, 9, 2, 2)    // 2x2 밝은 둥근 자갈 장애물 (05)
            ],
            SweepWaypoints:
            [
                new(15, 9), new(15, 15), new(19, 15), new(19, 23), new(13, 24),
                new(11, 23), new(10, 16), new(4, 15), new(5, 9), new(5, 13),
                new(11, 14), new(11, 19), new(13, 19), new(13, 20)
            ],
            DownBlockedTiles:
            [
                new(6, 6), new(6, 7), new(6, 18), new(6, 20), new(10, 20),
                new(16, 13), new(16, 19), new(16, 26), new(17, 14), new(18, 12),
                new(18, 18), new(18, 21), new(18, 25), new(19, 14), new(20, 26), new(22, 25),
                new(24, 16), new(26, 18), new(27, 17), new(28, 16)
            ],
            BlockedEdges:
            [
                (new(7, 19), new(7, 18))
            ])
    ];

    public static FloorSpec GetFloor(int floor) =>
        Floors[Math.Clamp(floor, 1, MaxFloor) - 1];
}
