"""
Extract and validate 10-floor static walls and one-way (Down-blocked) obstacles
from recorded gameplay videos, traces, snapshots, and user obstacle crops.
"""

import glob
import json
import os
from collections import Counter, defaultdict
from pathlib import Path
import cv2
import numpy as np

ROOT = Path(r"c:\Users\wldgh\Documents\흉가")
REC_ROOT = ROOT / "bin" / "publish" / "HyunggaHunt-win-x64" / "recordings"
OBS_DIR = ROOT / "obstacles"
TMPL_DIR = OBS_DIR / "templates"
SCRATCH_WALKED = Path(
    r"C:\Users\wldgh\.gemini\antigravity\brain\541cb84e-4bfb-41e4-916f-3e07bf44b385\scratch\maps10\exact_walked_10floors.json"
)

# Current + planned updated StaticBlockedRects (1..10)
FLOORS = {
    1: {
        "maxX": 31, "maxY": 31, "spawn": (1, 14), "avoid": (0, 14), "exit": (11, 24),
        "rects": [
            (1, 0, 6, 4), (18, 6, 8, 4), (10, 11, 4, 3), (26, 17, 4, 4),
            (5, 18, 14, 6), (5, 24, 5, 4), (14, 24, 7, 4),
        ],
        "waypoints": [
            (4, 14), (5, 12), (7, 8), (8, 6), (14, 7), (15, 9), (16, 11),
            (22, 11), (24, 12), (23, 18), (24, 20), (27, 22), (25, 25),
            (25, 28), (19, 28), (13, 28), (11, 28), (11, 24),
        ],
    },
    2: {
        "maxX": 29, "maxY": 29, "spawn": (6, 27), "avoid": (6, 28), "exit": (23, 0),
        "rects": [
            (0, 14, 24, 3), (27, 14, 3, 3), (17, 17, 3, 5), (17, 24, 3, 6),
            (0, 6, 11, 2), (15, 6, 15, 2), (15, 9, 9, 2), (6, 8, 2, 6),
            (19, 8, 4, 4), (10, 0, 2, 6), (18, 0, 2, 3),
            (0, 28, 6, 2), (7, 28, 23, 2),
        ],
        "waypoints": [
            (6, 24), (13, 24), (15, 23), (17, 22), (25, 22), (25, 15), (25, 12),
            (19, 12), (14, 12), (13, 6), (14, 4), (18, 4), (21, 2), (23, 2), (23, 0),
        ],
    },
    3: {
        "maxX": 29, "maxY": 29, "spawn": (21, 16), "avoid": (21, 15), "exit": (16, 11),
        "rects": [
            (7, 4, 5, 15), (12, 4, 4, 7), (16, 4, 1, 6), (17, 4, 3, 7),
            (20, 5, 3, 11), (23, 7, 1, 9), (0, 19, 3, 5),
        ],
        "waypoints": [
            (21, 21), (15, 21), (13, 20), (7, 20), (5, 19), (5, 13), (4, 7),
            (5, 2), (11, 2), (17, 2), (24, 2), (24, 9), (24, 17), (18, 17),
            (16, 16), (16, 13), (16, 11),
        ],
    },
    4: {
        "maxX": 29, "maxY": 29, "spawn": (23, 27), "avoid": (23, 28), "exit": (5, 2),
        "rects": [
            (10, 0, 2, 14), (10, 16, 2, 14), (19, 0, 2, 13), (19, 17, 2, 5),
            (19, 25, 2, 5), (21, 18, 9, 3), (12, 18, 3, 2), (18, 18, 1, 2),
            (0, 28, 22, 2), (24, 28, 6, 2),
        ],
        "waypoints": [
            (23, 23), (17, 23), (15, 22), (15, 18), (15, 14), (21, 14),
            (25, 11), (24, 17), (17, 15), (12, 15), (7, 16), (7, 19),
            (5, 20), (5, 25), (5, 19), (5, 12), (5, 5), (5, 2),
        ],
    },
    5: {
        "maxX": 19, "maxY": 29, "spawn": (9, 27), "avoid": (9, 28), "exit": (16, 6),
        "rects": [
            (6, 8, 2, 8), (6, 19, 2, 7), (12, 8, 2, 18),
            (0, 23, 8, 7), (11, 23, 9, 7), (8, 29, 3, 1),
        ],
        "waypoints": [
            (9, 21), (8, 18), (3, 17), (2, 21), (4, 17), (4, 11), (5, 6),
            (9, 6), (15, 6), (15, 14), (15, 20), (15, 13), (16, 12), (16, 7), (16, 6),
        ],
    },
    6: {
        "maxX": 29, "maxY": 29, "spawn": (22, 27), "avoid": (22, 28), "exit": (24, 0),
        "rects": [
            (0, 16, 11, 3), (14, 16, 16, 3), (16, 19, 2, 3), (16, 25, 2, 5),
            (7, 8, 2, 3), (7, 13, 2, 3), (20, 7, 2, 4), (20, 14, 2, 2),
            (0, 5, 6, 2), (11, 5, 4, 2), (19, 5, 4, 2), (26, 5, 4, 2),
            (0, 28, 22, 2), (23, 28, 7, 2),
        ],
        "waypoints": [
            (22, 24), (20, 23), (14, 23), (9, 23), (12, 21), (12, 15),
            (16, 13), (20, 12), (11, 12), (5, 12), (5, 8), (9, 6),
            (9, 3), (15, 3), (16, 5), (24, 3), (24, 0),
        ],
    },
    7: {
        "maxX": 29, "maxY": 29, "spawn": (19, 26), "avoid": (19, 25), "exit": (5, 17),
        "rects": [(0, 6, 9, 11), (11, 12, 3, 4), (16, 15, 12, 11)],
        "waypoints": [
            (25, 27), (19, 27), (13, 27), (12, 24), (13, 21), (14, 12),
            (20, 11), (18, 7), (18, 4), (12, 4), (5, 4), (5, 2), (17, 2),
            (18, 4), (12, 5), (10, 6), (10, 12), (10, 18), (5, 19), (5, 18), (5, 17),
        ],
    },
    8: {
        "maxX": 29, "maxY": 29, "spawn": (1, 27), "avoid": (1, 28), "exit": (13, 5),
        "rects": [
            (0, 20, 14, 2), (17, 20, 13, 2), (0, 12, 4, 2), (7, 12, 11, 2),
            (21, 12, 9, 2), (11, 14, 3, 6), (9, 0, 2, 5), (9, 9, 2, 3),
            (16, 0, 2, 5), (16, 8, 2, 4), (0, 28, 1, 2), (2, 28, 28, 2),
        ],
        "waypoints": [
            (4, 24), (9, 24), (15, 25), (22, 25), (15, 25), (15, 17),
            (20, 17), (19, 11), (19, 7), (17, 6), (11, 6), (5, 6),
            (6, 12), (4, 16), (9, 17), (4, 16), (4, 10), (5, 8),
            (11, 8), (12, 6), (13, 6), (13, 5),
        ],
    },
    9: {
        "maxX": 23, "maxY": 24, "spawn": (15, 22), "avoid": (15, 23), "exit": (20, 1),
        "rects": [
            (10, 0, 2, 6), (10, 8, 2, 12), (16, 0, 2, 6), (16, 8, 2, 12),
            (0, 19, 13, 2), (17, 19, 7, 2), (0, 23, 15, 2), (16, 23, 8, 2),
        ],
        "waypoints": [
            (14, 20), (14, 14), (13, 7), (7, 7), (6, 14), (7, 7),
            (12, 6), (18, 6), (20, 5), (20, 1),
        ],
    },
    10: {
        "maxX": 29, "maxY": 29, "spawn": (16, 7), "avoid": (16, 6), "exit": (13, 20),
        "rects": [(8, 0, 12, 7), (22, 17, 3, 3)],
        "waypoints": [
            (15, 9), (15, 15), (19, 15), (19, 23), (13, 24), (11, 23),
            (10, 16), (4, 15), (5, 9), (5, 13), (11, 14), (11, 21),
            (13, 21), (13, 20),
        ],
    },
}

OUTDOOR_FLOORS = {1, 3, 7, 10}


def imread_u(path: Path):
    return cv2.imdecode(np.fromfile(str(path), dtype=np.uint8), cv2.IMREAD_COLOR)


def compute_exact_foot(fl: int, cx: int, cy: int):
    info = FLOORS[fl]
    mx, my = info["maxX"], info["maxY"]
    if mx <= 24:
        fx = 731 + (cx - ((mx + 1) // 2)) * 54
    elif cx <= 12:
        fx = 83 + cx * 54
    elif cx >= mx - 12:
        fx = 1381 - (mx - cx) * 54
    else:
        fx = 731

    if my <= 14:
        fy = 429 + (cy - (my // 2)) * 54
    elif cy <= 7:
        fy = 53 + cy * 54
    elif cy >= my - 7:
        fy = 807 - (my - cy) * 54
    else:
        fy = 429
    return fx, fy


def in_rects(fl: int, x: int, y: int) -> bool:
    for rx, ry, rw, rh in FLOORS[fl]["rects"]:
        if rx <= x < rx + rw and ry <= y < ry + rh:
            return True
    return False


def has_bfs_path(fl: int, p_from, p_to, down_blocked: set) -> bool:
    if p_from == p_to:
        return True
    info = FLOORS[fl]
    mx, my = info["maxX"], info["maxY"]
    av = info["avoid"]
    visited = {p_from}
    queue = [p_from]
    qi = 0
    while qi < len(queue):
        cx, cy = queue[qi]
        qi += 1
        for dx, dy, name in ((-1, 0, "Left"), (1, 0, "Right"), (0, -1, "Up"), (0, 1, "Down")):
            nx, ny = cx + dx, cy + dy
            if nx < 0 or nx > mx or ny < 0 or ny > my:
                continue
            nxt = (nx, ny)
            if nxt == av:
                continue
            if name == "Down" and nxt in down_blocked:
                continue
            if nxt != p_to and in_rects(fl, nx, ny):
                continue
            if nxt == p_to:
                return True
            if nxt not in visited:
                visited.add(nxt)
                queue.append(nxt)
    return False


def load_session_floor_timeline():
    """Segment session_20261128_160211/actions.jsonl into floors 1..10 with (ms, x, y)."""
    act_path = REC_ROOT / "session_20261128_160211" / "actions.jsonl"
    if not act_path.exists():
        return [], {}
    segs = []
    cur = []
    t0 = t1 = 0
    prev = None
    for line in act_path.read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        r = json.loads(line)
        if "x" not in r or "y" not in r:
            continue
        x, y, ms = int(r["x"]), int(r["y"]), int(r.get("ms", 0))
        if prev is not None and (abs(x - prev[0]) + abs(y - prev[1])) >= 8 and cur:
            segs.append((t0, t1, cur))
            cur = []
        if not cur:
            t0 = ms
        t1 = ms
        cur.append((ms, x, y))
        prev = (x, y)
    if cur:
        segs.append((t0, t1, cur))

    timeline = []
    walked_edges = defaultdict(set)
    walked_tiles = defaultdict(set)
    floor = 0
    for t0, t1, pts in segs:
        if pts[0][1] >= 50 or pts[0][2] >= 50:
            continue
        if t1 - t0 > 10_000 and floor < 10:
            floor += 1
            prev_xy = None
            for ms, x, y in pts:
                timeline.append((ms, floor, x, y))
                walked_tiles[floor].add((x, y))
                if prev_xy is not None:
                    dx, dy = x - prev_xy[0], y - prev_xy[1]
                    if abs(dx) + abs(dy) == 1:
                        d = {(1, 0): "Right", (-1, 0): "Left", (0, 1): "Down", (0, -1): "Up"}[(dx, dy)]
                        walked_edges[floor].add((prev_xy, d))
                prev_xy = (x, y)
    return timeline, (walked_tiles, walked_edges)


def main():
    OBS_DIR.mkdir(parents=True, exist_ok=True)
    tmpls = {
        "mound": (imread_u(TMPL_DIR / "mound.png"), 0.72),
        "stump": (imread_u(TMPL_DIR / "stump.png"), 0.72),
        "deadtree": (imread_u(TMPL_DIR / "deadtree.png"), 0.68),
    }

    walked_tiles = defaultdict(set)
    walked_edges = defaultdict(set)
    blocked_hits = defaultdict(Counter)

    if SCRATCH_WALKED.exists():
        sw = json.loads(SCRATCH_WALKED.read_text(encoding="utf-8"))
        for fl_s, pts in sw.items():
            for x, y in pts:
                walked_tiles[int(fl_s)].add((int(x), int(y)))

    sess_timeline, sess_data = load_session_floor_timeline()
    if sess_data:
        wt, we = sess_data
        for fl, pts in wt.items():
            walked_tiles[fl].update(pts)
        for fl, eds in we.items():
            walked_edges[fl].update(eds)

    # Scan all hunt_* traces for walked tiles, walked edges, and stuck >= 350ms edges
    hunt_dirs = sorted(REC_ROOT.glob("hunt_*"))
    for hd in hunt_dirs:
        tf = hd / "trace.jsonl"
        if not tf.exists():
            continue
        rows = [json.loads(l) for l in tf.read_text(encoding="utf-8").splitlines() if l.strip()]
        prev = None
        i = 0
        while i < len(rows):
            r = rows[i]
            fl, x, y = int(r.get("floor", 0)), int(r.get("x", -1)), int(r.get("y", -1))
            if 1 <= fl <= 10 and x >= 0 and y >= 0:
                walked_tiles[fl].add((x, y))
                if prev and prev[0] == fl:
                    dx, dy = x - prev[1], y - prev[2]
                    if abs(dx) + abs(dy) == 1:
                        d = {(1, 0): "Right", (-1, 0): "Left", (0, 1): "Down", (0, -1): "Up"}[(dx, dy)]
                        walked_edges[fl].add(((prev[1], prev[2]), d))
                prev = (fl, x, y)
                h = r.get("hold")
                if h in ("Up", "Down", "Left", "Right"):
                    j = i + 1
                    while (
                        j < len(rows)
                        and rows[j].get("floor") == fl
                        and rows[j].get("x") == x
                        and rows[j].get("y") == y
                        and rows[j].get("hold") == h
                    ):
                        j += 1
                    dur = rows[j - 1]["ms"] - r["ms"] if j > i + 1 else 0
                    if dur >= 350:
                        blocked_hits[fl][((x, y), h)] += 1
                    i = j
                    continue
            i += 1

    # Template scan helper
    tmpl_votes = defaultdict(lambda: defaultdict(lambda: {"count": 0, "max_score": 0.0, "kinds": Counter()}))

    def scan_frame(img, fl: int, cx: int, cy: int):
        if img is None or img.shape[0] != 1080 or img.shape[1] != 1920:
            return
        fx, fy = compute_exact_foot(fl, cx, cy)
        pf = img[45:835, 35:1405].copy()
        pf[0:130, 1225:1370] = 0
        mx, my = FLOORS[fl]["maxX"], FLOORS[fl]["maxY"]
        for name, (tmpl, thresh) in tmpls.items():
            th, tw = tmpl.shape[:2]
            res = cv2.matchTemplate(pf, tmpl, cv2.TM_CCOEFF_NORMED)
            loc = np.where(res >= thresh)
            pts = sorted(zip(loc[1], loc[0], res[loc]), key=lambda t: -t[2])
            kept = []
            for x0, y0, sc in pts:
                if all(abs(x0 - kx) > 32 or abs(y0 - ky) > 32 for kx, ky, _ in kept):
                    kept.append((x0, y0, sc))
            for x0, y0, sc in kept:
                sx = 35 + x0 + tw * 0.5
                sy = 45 + y0 + th * 0.85
                tx = cx + round((sx - fx) / 54.0)
                ty = cy + round((sy - fy) / 54.0)
                if 0 <= tx <= mx and 1 <= ty <= my:
                    entry = tmpl_votes[fl][(tx, ty)]
                    entry["count"] += 1
                    entry["max_score"] = max(entry["max_score"], float(sc))
                    entry["kinds"][name] += 1

    # 1. Scan all outdoor snapshots across hunt_*
    snap_count = 0
    for hd in hunt_dirs:
        tf = hd / "trace.jsonl"
        if not tf.exists():
            continue
        snap_rows = {}
        for line in tf.read_text(encoding="utf-8").splitlines():
            if not line.strip():
                continue
            r = json.loads(line)
            if r.get("snapshot") and r.get("floor") in OUTDOOR_FLOORS:
                snap_rows[os.path.basename(r["snapshot"])] = r
        for bn, r in snap_rows.items():
            sp = hd / "snapshots" / bn
            if not sp.exists():
                continue
            scan_frame(imread_u(sp), int(r["floor"]), int(r["x"]), int(r["y"]))
            snap_count += 1

    # 2. Sample frames from session_20261128_160211/video.avi (covers F1, F3, F7, F10!)
    video_frames_scanned = 0
    sess_vid = REC_ROOT / "session_20261128_160211" / "video.avi"
    if sess_vid.exists() and sess_timeline:
        cap = cv2.VideoCapture(str(sess_vid))
        total_f = int(cap.get(cv2.CAP_PROP_FRAME_COUNT))
        t_min = sess_timeline[0][0]
        t_max = sess_timeline[-1][0]
        # Build quick lookup by ms using pointer
        tl_idx = 0
        for fidx in range(0, total_f, 12):  # ~once every ~2.9s (~80 frames across 4 outdoor floors)
            target_ms = (fidx / max(1, total_f - 1)) * t_max
            while tl_idx + 1 < len(sess_timeline) and sess_timeline[tl_idx + 1][0] <= target_ms:
                tl_idx += 1
            ms, fl, cx, cy = sess_timeline[tl_idx]
            if fl not in OUTDOOR_FLOORS or abs(ms - target_ms) > 1500:
                continue
            cap.set(cv2.CAP_PROP_POS_FRAMES, fidx)
            ok, frame = cap.read()
            if ok and frame is not None:
                scan_frame(frame, fl, cx, cy)
                video_frames_scanned += 1
        cap.release()

    # Build final catalog with 0 conflict guarantee against walked Down edges and full BFS reachability!
    catalog_floors = {}
    all_walk_overlaps = []
    all_down_conflicts = []
    all_bfs_breaks = []

    for fl in range(1, 11):
        info = FLOORS[fl]
        mx, my = info["maxX"], info["maxY"]

        # Verify StaticBlockedRects 0 overlap with walked tiles and waypoints/spawn/exit
        for x, y in walked_tiles[fl]:
            if in_rects(fl, x, y):
                all_walk_overlaps.append((fl, (x, y)))

        # Candidate DownBlockedTiles for outdoor floors
        candidates = {}  # (x, y) -> {"source": ..., "kind": ..., "score": ..., "hits": ...}
        if fl in OUTDOOR_FLOORS:
            # A. From permanent Down-stuck trace hits (never walked Down)
            for ((sx, sy), dirn), cnt in blocked_hits[fl].items():
                if dirn != "Down" or ((sx, sy), "Down") in walked_edges[fl]:
                    continue
                ox, oy = sx, sy + 1
                if not (0 <= ox <= mx and 1 <= oy <= my):
                    continue
                candidates[(ox, oy)] = {
                    "x": ox, "y": oy, "source": "trace", "kind": "down_stuck",
                    "score": 1.0, "hits": cnt,
                }

            # B. Known F1 stone objects at (24,22), (25,22)
            if fl == 1:
                for ox, oy in ((24, 22), (25, 22)):
                    if (ox, oy) not in candidates and ((ox, oy - 1), "Down") not in walked_edges[fl]:
                        candidates[(ox, oy)] = {
                            "x": ox, "y": oy, "source": "verified_map", "kind": "mound",
                            "score": 0.90, "hits": 1,
                        }

            # C. From template matching (requires strong score or multi-frame detection, 0 conflict with walked Down edges)
            for (ox, oy), v in tmpl_votes[fl].items():
                if ((ox, oy - 1), "Down") in walked_edges[fl]:
                    continue
                top_kind = v["kinds"].most_common(1)[0][0]
                min_sc = 0.74 if top_kind == "deadtree" else 0.76
                if v["max_score"] < min_sc and v["count"] < 2:
                    continue
                if (ox, oy) not in candidates:
                    candidates[(ox, oy)] = {
                        "x": ox, "y": oy, "source": "template", "kind": top_kind,
                        "score": round(v["max_score"], 3), "hits": v["count"],
                    }

            # Filter out walls, spawn, portals, and any tile whose removal would break BFS
            filtered = {}
            for pos, meta in sorted(candidates.items()):
                if pos in (info["spawn"], info["exit"], info["avoid"]) or pos in info["waypoints"]:
                    continue
                if in_rects(fl, pos[0], pos[1]):
                    continue
                filtered[pos] = meta

            # Ensure 100% BFS reachability of SweepWaypoints; drop any borderline template tile that breaks BFS
            test_down = set(filtered.keys())
            removed_for_bfs = []
            while True:
                broken_seg = None
                prev = info["spawn"]
                for wp in info["waypoints"]:
                    if not has_bfs_path(fl, prev, wp, test_down):
                        broken_seg = (prev, wp)
                        break
                    prev = wp
                if broken_seg is None:
                    break
                # Drop lowest-priority template item until BFS passes
                template_keys = [k for k in test_down if filtered[k]["source"] == "template"]
                if not template_keys:
                    all_bfs_breaks.append((fl, broken_seg))
                    break
                template_keys.sort(key=lambda k: (filtered[k]["hits"], filtered[k]["score"]))
                drop_k = template_keys[0]
                test_down.remove(drop_k)
                removed_for_bfs.append((drop_k, filtered[drop_k]))
                del filtered[drop_k]

            down_list = [filtered[k] for k in sorted(filtered)]
            down_set = set(filtered.keys())
        else:
            down_list = []
            down_set = set()
            prev = info["spawn"]
            for wp in info["waypoints"]:
                if not has_bfs_path(fl, prev, wp, down_set):
                    all_bfs_breaks.append((fl, (prev, wp)))
                    break
                prev = wp

        # Verify 0 Down conflict
        for item in down_list:
            pos = (item["x"], item["y"])
            if ((pos[0], pos[1] - 1), "Down") in walked_edges[fl]:
                all_down_conflicts.append((fl, pos))

        catalog_floors[str(fl)] = {
            "floor": fl,
            "type": "outdoor" if fl in OUTDOOR_FLOORS else "indoor",
            "maxX": mx,
            "maxY": my,
            "staticBlockedRects": [list(r) for r in info["rects"]],
            "downBlockedTiles": down_list,
        }

    catalog = {
        "scanStats": {
            "outdoorSnapshotsScanned": snap_count,
            "sessionOutdoorFramesScanned": video_frames_scanned,
            "staticRectWalkOverlaps": len(all_walk_overlaps),
            "downBlockedWalkConflicts": len(all_down_conflicts),
            "bfsBreaks": len(all_bfs_breaks),
        },
        "floors": catalog_floors,
    }
    (OBS_DIR / "catalog.json").write_text(json.dumps(catalog, indent=2, ensure_ascii=False), encoding="utf-8")

    # Write concise Korean README.md in obstacles/
    lines = [
        "# 동부여흉가 1~10굴 장애물 카탈로그 (`obstacles`)",
        "",
        "## 1. 바람의나라 단방향(아래 이동만 차단) 장애물 규칙",
        "- 야외 굴(**1, 3, 7, 10굴**)에 배치된 아래 3종 오브젝트(`templates/*.png`)는 **위/좌/우에서 밟아 들어가는 이동은 가능**하고, **위칸 `(x, y-1)` 에서 아래(`Down`) 방향으로 진입할 때만 막힘**:",
        "  - `templates/mound.png`: 흙무더기 / 작은 돌무더기",
        "  - `templates/stump.png`: 작은 바위 기둥 / 그루터기",
        "  - `templates/deadtree.png`: 말라죽은 나무 / 잔가지",
        "- 따라서 `HyunggaPilot` BFS는 `StaticBlockedRects`(4방 벽)와 달리, `DownBlockedTiles` 에 대해서는 **오직 `(x, y-1) -> Down -> (x, y)` 간선만 차단**하고 `Left`/`Right`/`Up` 진입과 해당 타일 위 호박 줍기는 허용합니다.",
        "- 실내 굴(**2, 4, 5, 6, 8, 9굴**)은 4방 벽(`StaticBlockedRects`) + **남쪽 외벽(`y=28..29`, 9굴 `y=23..24`)** 으로 구성되어 지하 터널 오인 경로를 원천 차단합니다.",
        "",
        "## 2. 검증 통계 (실제 영상 + 6회 실전 테스트 로그 기준)",
        f"- 스캔 프레임: 실전 야외 스냅샷 {snap_count}장 + 녹화 영상(`session_20261128_160211`) 야외 프레임 {video_frames_scanned}장",
        f"- 4방 벽 vs 실제 보행 좌표 겹침: **{len(all_walk_overlaps)}건**",
        f"- 아래차단 타일 vs 실제 아래(`Down`) 보행 충돌: **{len(all_down_conflicts)}건**",
        f"- 1~10굴 웨이포인트 BFS 경로 단절: **{len(all_bfs_breaks)}건**",
        "",
        "## 3. 층별 요약",
        "| 굴 | 형태 | 4방 벽(Rect) | 아래차단(DownBlocked) | 주요 보정 내역 |",
        "|---:|:---:|---:|---:|:---|",
    ]
    notes = {
        1: "`(24,22)` 4방벽 해제 -> 아래차단 이동, 돌/나무/덤불 아래차단 등록",
        2: "내부 가로/세로벽 + 남쪽 외벽(`y=28..29`) 보강",
        3: "U자 건물 동쪽 날개 `x=23` 보강 + 그루터기/죽은나무 아래차단 등록",
        4: "좌측 세로벽 `y=16..29` 보강 + 남쪽 외벽(`y=28..29`) + `wp=9 (12,15)` 정렬",
        5: "입구 복도 양측 벽(`y=23..29`) + 하단 외벽 보강 -> `(9,28)` 4굴 역주행 차단",
        6: "하단 세로벽 연장 + 남쪽 외벽(`y=28..29`) 보강",
        7: "서쪽/남동쪽 건물 + 중앙 구덩이 + 야외 아래차단 등록",
        8: "남쪽 외벽(`y=28..29`) 보강",
        9: "남쪽 외벽(`y=23..24`) 보강",
        10: "북쪽 건물 + 우측 구덩이 + 야외 아래차단 등록",
    }
    for fl in range(1, 11):
        cf = catalog_floors[str(fl)]
        lines.append(
            f"| {fl}굴 | {'야외' if cf['type']=='outdoor' else '실내'} | {len(cf['staticBlockedRects'])}개 | {len(cf['downBlockedTiles'])}칸 | {notes[fl]} |"
        )
    (OBS_DIR / "README.md").write_text("\n".join(lines) + "\n", encoding="utf-8")

    print(json.dumps(catalog["scanStats"], indent=2))
    if all_walk_overlaps:
        print("WALK OVERLAPS:", all_walk_overlaps[:10])
    if all_down_conflicts:
        print("DOWN CONFLICTS:", all_down_conflicts[:10])
    if all_bfs_breaks:
        print("BFS BREAKS:", all_bfs_breaks)
    for fl in OUTDOOR_FLOORS:
        tiles = [(d["x"], d["y"], d["source"], d["kind"], d["score"]) for d in catalog_floors[str(fl)]["downBlockedTiles"]]
        print(f"F{fl} DownBlockedTiles ({len(tiles)}): {tiles}")


if __name__ == "__main__":
    main()
