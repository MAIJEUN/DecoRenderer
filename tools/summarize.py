"""fps-log 요약.

판마다 곡이 끝난 지점이 다를 수 있으므로(재시작·편집기에서 멈춤), 같은 맵의 모든 판이 지나간
곡 구간만 잘라 비교한다. 방식별 평균과 끔 대비 차이, 그리고 구간(기본 10초)별 FPS를 보인다.

python -X utf8 tools/summarize.py "<게임>/Mods/DecoRenderer/fps-log" [구간초] [최소판초]
"""
import csv, glob, os, re, statistics, sys
from collections import defaultdict

MODES = ["Off", "Eligible", "AllImages", "Tiles", "Eligible+Tiles", "AllImages+Tiles"]

def load(f):
    return [(float(r["song_sec"]), float(r["frame_ms"])) for r in csv.DictReader(open(f, encoding="utf-8"))]

def stats(frames, a, b):
    m = [x for t, x in frames if a <= t < b]
    if len(m) < 10:
        return None
    s = sorted(m)
    n = max(1, len(s) // 100)
    return {"fps": 1000 * len(m) / sum(m), "low1": 1000 / statistics.mean(s[-n:]), "p99": s[int(0.99 * len(s))]}

def main():
    d = sys.argv[1]
    binsec = float(sys.argv[2]) if len(sys.argv) > 2 else 10.0
    minsec = float(sys.argv[3]) if len(sys.argv) > 3 else 30.0
    groups = defaultdict(list)   # 맵 → [(파일명, 방식, 프레임)]
    for f in sorted(glob.glob(os.path.join(d, "*.csv"))):
        m = re.match(r"(\d{8}-\d{6})_(.*)_(Off|Tiles|Mirror|(?:Eligible|AllImages)(?:\+Tiles)?)\.csv$", os.path.basename(f))
        if not m:
            continue
        fr = load(f)
        if len(fr) < 30 or fr[-1][0] - fr[0][0] < minsec:
            continue   # 짧은 판(재시작 등)은 뺀다
        groups[m.group(2)].append((m.group(1), m.group(3), fr))
    for level, runs in groups.items():
        lo = max(r[2][0][0] for r in runs) + 1.0
        hi = min(r[2][-1][0] for r in runs)
        print(f"\n== {level}  (공통 곡 구간 {lo:.0f}~{hi:.0f}초, {len(runs)}판)")
        per = defaultdict(list)
        for stamp, mode, fr in runs:
            s = stats(fr, lo, hi)
            if s:
                per[mode].append(s)
                print(f"  {stamp} {mode:9s} {s['fps']:7.1f} FPS  1%low {s['low1']:6.1f}  p99 {s['p99']:5.2f}ms")
        base = statistics.mean(x["fps"] for x in per["Off"]) if per.get("Off") else None
        for mode in MODES:
            if not per.get(mode):
                continue
            f = statistics.mean(x["fps"] for x in per[mode])
            diff = f"  끔 대비 {(f / base - 1) * 100:+.1f}%" if base and mode != "Off" else ""
            print(f"  [{mode:9s}] n={len(per[mode])} 평균 {f:7.1f} FPS, 1%low {statistics.mean(x['low1'] for x in per[mode]):6.1f}{diff}")
        if base and len(per) > 1:
            print(f"  {binsec:g}초 구간별 방식 평균 FPS:")
            t = lo
            while t < hi:
                cells = []
                for mode in MODES:
                    v = [s["fps"] for st, md, fr in runs if md == mode for s in [stats(fr, t, min(t + binsec, hi))] if s]
                    if v:
                        cells.append(f"{mode} {statistics.mean(v):7.1f}")
                print(f"    {t:6.0f}초  " + "  ".join(cells))
                t += binsec

if __name__ == "__main__":
    main()
