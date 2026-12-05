"""fps-log 요약: summary.tsv를 맵·방식별로 묶고, 끔 대비 켬의 차이를 보인다.
구간 비교: 같은 맵의 프레임 CSV를 곡 초 단위 구간(기본 5초)으로 묶어 가장 무거운 구간을 비교한다.

python tools/summarize.py "D:/SteamLibrary/steamapps/common/A Dance of Fire and Ice/Mods/DecoRenderer/fps-log" [구간초]
"""
import csv, glob, os, statistics, sys
from collections import defaultdict

def main():
    d = sys.argv[1]
    binsec = float(sys.argv[2]) if len(sys.argv) > 2 else 5.0
    rows = list(csv.DictReader(open(os.path.join(d, "summary.tsv"), encoding="utf-8"), delimiter="\t"))
    by = defaultdict(lambda: defaultdict(list))
    for r in rows:
        by[r["level"]][r["mode"]].append(r)
    for level, modes in by.items():
        print(f"\n== {level}")
        base = None
        for mode in ["Off", "Eligible", "AllImages"]:
            rs = modes.get(mode)
            if not rs: continue
            fps = [float(r["avg_fps"]) for r in rs]
            low = [float(r["low1_fps"]) for r in rs]
            p99 = [float(r["p99_ms"]) for r in rs]
            m = statistics.mean(fps)
            if mode == "Off": base = m
            diff = f"  ({(m / base - 1) * 100:+.1f}%)" if base and mode != "Off" else ""
            print(f"  {mode:9s} n={len(rs)} 평균FPS {m:7.1f} [{' '.join(f'{x:.1f}' for x in fps)}]{diff}"
                  f"  1%low {statistics.mean(low):6.1f}  p99 {statistics.mean(p99):5.2f}ms"
                  f"  끈장식 {rs[0]['owned']}/{rs[0]['visual']}  히치 {' '.join(r['hitches'] for r in rs)}")
        # 구간 비교
        safe = "".join("_" if c in '<>:"/\|?*' else c for c in level)
        curves = {}
        for mode in ["Off", "Eligible", "AllImages"]:
            files = glob.glob(os.path.join(d, f"*_{safe}_{mode}.csv"))
            if not files: continue
            acc = defaultdict(list)
            for f in files:
                for r in csv.DictReader(open(f, encoding="utf-8")):
                    acc[int(float(r["song_sec"]) // binsec)].append(float(r["frame_ms"]))
            curves[mode] = {k: 1000.0 / statistics.mean(v) for k, v in acc.items() if len(v) >= 10}
        if "Off" in curves and len(curves) > 1:
            worst = sorted(curves["Off"].items(), key=lambda kv: kv[1])[:5]
            print(f"  끔에서 가장 느린 {binsec:g}초 구간:")
            for k, f0 in worst:
                others = "  ".join(f"{m} {c[k]:6.1f}({(c[k] / f0 - 1) * 100:+.0f}%)" for m, c in curves.items() if m != "Off" and k in c)
                print(f"    {k * binsec:6.0f}초~  Off {f0:6.1f}  {others}")

if __name__ == "__main__":
    main()
