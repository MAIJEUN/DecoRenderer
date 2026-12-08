using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 판 하나(곡 시작~클리어·실패·나가기)의 프레임 시간을 모으고, 끝나면 파일로 쓴다.
    /// 판이 시작될 때 상한 측정 방식을 정해 UpperBound를 켠다.
    /// </summary>
    internal static class Session
    {
        static bool active;
        internal static bool Active => active;
        static UpperMode mode;
        static bool tilesOff;
        static string label;
        static int tilesHidden, floorCount;
        static string level;
        static DateTime startedAt;
        static float[] frameMs = new float[1 << 16];
        static float[] songSec = new float[1 << 16];
        static int count;
        const double MinAbbaSeconds = 30;
        static int abbaIndex;        // ABBA 순서 위치(맵이 바뀌면 처음부터)
        static string abbaLevel;
        static int ownedCount, totalDecos, totalVisual;

        public static readonly List<string> Recent = new List<string>();
        public static string LastLevel = "";
        public static int AbbaStep => abbaIndex % 4;

        /// <summary>상태 기계 값. 아직 준비 전이면 null.</summary>
        public static States? StateOf(scrController c)
        {
            if (c == null) return null;
            try
            {
                var o = c.stateMachine != null ? c.stateMachine.GetState() : null;
                return o is States st ? st : (States?)null;
            }
            catch { return null; }
        }

        static bool IsPlaying(scrController c)
        {
            // currentState 필드는 커스텀 맵(편집기 포함)에서 갱신되지 않아 None으로 남는다. 상태 기계 값(state)을 직접 본다.
            // gameworld도 커스텀 맵에서 믿을 수 없어 쓰지 않는다. 장식 매니저가 있는 판이면 된다.
            var mgr = scrDecorationManager.instance;
            return c != null && mgr != null && mgr.allDecorations != null && mgr.allDecorations.Count > 0 && !c.paused
                && StateOf(c) == States.PlayerControl && !ADOBase.isEditingLevel;
        }

        static bool IsOver(scrController c)
        {
            if (c == null) return true;
            var s = StateOf(c);
            if (s == null) return true;
            return s == States.Won || s == States.Fail || s == States.Fail2 || s == States.Start || s == States.Countdown
                || ADOBase.isEditingLevel;
        }

        static States? lastState;

        public static void Tick()
        {
            var c = scrController.instance;
            // 진단: 판 상태가 바뀔 때만 한 줄 남긴다.
            States? st = StateOf(c);
            if (st != lastState)
            {
                lastState = st;
                Log.Info($"상태: {(st.HasValue ? st.Value.ToString() : "없음")} 장식매니저={(scrDecorationManager.instance != null)} 편집중={(c != null && ADOBase.isEditingLevel)}");
                // 판 준비 상태에 들어설 때 계획이 지금 맵의 것이 아니면 곡 시작 전에 다시 만든다.
                if (!active && (st == States.Start || st == States.Countdown || st == States.Checkpoint) && (Mod.Settings.PlanLog || Mod.Settings.Mirror)
                    && !ADOBase.isEditingLevel && scrDecorationManager.instance != null && scrDecorationManager.instance.allDecorations != null
                    && scrDecorationManager.instance.allDecorations.Count > 0 && (RenderPlan.Current == null || !RenderPlan.Current.Valid))
                    RenderPlan.Run(LevelName());
            }
            if (!active)
            {
                if (IsPlaying(c)) Begin(c);
                return;
            }
            if (IsOver(c)) { End(c == null ? "left" : (StateOf(c)?.ToString() ?? "?")); return; }
            if (!IsPlaying(c)) return;   // 일시정지 등: 기록만 멈춘다
            if (count == frameMs.Length)
            {
                Array.Resize(ref frameMs, count * 2);
                Array.Resize(ref songSec, count * 2);
            }
            frameMs[count] = Time.unscaledDeltaTime * 1000f;
            var cond = scrConductor.instance;
            songSec[count] = cond != null ? (float)cond.songposition_minusi : 0f;
            count++;
        }

        internal static string LevelName()
        {
            try
            {
                var g = scnGame.instance;
                if (g != null)
                {
                    var p = g.levelPath;
                    if (!string.IsNullOrEmpty(p))
                    {
                        // 보통 .../<맵 폴더>/main.adofai 이므로 폴더 이름까지 붙인다.
                        var dir = Path.GetFileName(Path.GetDirectoryName(p));
                        return dir + "/" + Path.GetFileNameWithoutExtension(p);
                    }
                }
                return ADOBase.currentLevel ?? "?";
            }
            catch { return "?"; }
        }

        /// <summary>다음 판이 "켬"(측정 대상을 끄는 판)인지. 순서는 판이 제대로 기록됐을 때만 넘어간다(Write).</summary>
        public static bool NextIsOn
        {
            get
            {
                var s = Mod.Settings;
                if (!s.MeasureEnabled) return false;
                if (!s.Abba) return true;
                int k = abbaIndex % 4;   // 끔, 켬, 켬, 끔 반복
                return k == 1 || k == 2;
            }
        }

        /// <summary>기록용 방식 이름. 예: Off, Eligible, AllImages+Tiles, Tiles</summary>
        public static string Label(UpperMode deco, bool tiles)
        {
            if (deco == UpperMode.Off) return tiles ? "Tiles" : "Off";
            return tiles ? deco + "+Tiles" : deco.ToString();
        }

        static void Begin(scrController c)
        {
            level = LevelName();
            if (level != abbaLevel) { abbaLevel = level; abbaIndex = 0; }
            bool on = NextIsOn;
            mode = on ? Mod.Settings.Mode : UpperMode.Off;
            tilesOff = on && Mod.Settings.Tiles;
            label = Label(mode, tilesOff);
            bool mirror = Mod.Settings.Mirror;
            if (mirror) { mode = UpperMode.Off; tilesOff = false; label = "Mirror"; }   // 미러 그리기는 상한 측정과 같이 쓰지 않는다
            startedAt = DateTime.Now;
            count = 0;
            active = true;
            var beginSw = System.Diagnostics.Stopwatch.StartNew();
            double tPlan = 0, tMirror = 0;
            // 계획은 맵을 불러올 때 만든다. 모드를 중간에 켰거나 맵이 바뀌었으면 여기서 만든다.
            if ((Mod.Settings.PlanLog || mirror) && (RenderPlan.Current == null || !RenderPlan.Current.Valid)) RenderPlan.Run(level);
            tPlan = beginSw.Elapsed.TotalMilliseconds;
            if (mirror)
            {
                MirrorRenderer.Start(RenderPlan.Current);
                tMirror = beginSw.Elapsed.TotalMilliseconds - tPlan;
                if (!MirrorRenderer.Running) label = "MirrorOff";   // 자동 판정·시작 실패로 원래 경로: 기록에서 구분
            }
            UpperBound.Begin(mode, tilesOff, out ownedCount, out totalVisual, out totalDecos);
            tilesHidden = 0; floorCount = 0;
            if (tilesOff) tilesHidden = TileHide.Begin(out floorCount);
            Log.Info($"판 시작: {level} 방식={label} 끈 장식={ownedCount}/{totalVisual}(이미지)/{totalDecos}(전체)"
                + (tilesOff ? $" 끈 타일 렌더러={tilesHidden} (타일 {floorCount}개) 끈 타일 오브젝트={UpperBound.TileObjectCount}" : ""));
            Log.Info("안 끈 장식: " + UpperBound.LastBreakdown);
            Log.Info($"판 시작 처리 시간: 계획 {tPlan:0}ms, 미러 시작 {tMirror:0}ms, 전체 {beginSw.Elapsed.TotalMilliseconds:0}ms");
        }

        public static void Abort()
        {
            if (!active) return;
            active = false;
            UpperBound.End();
            TileHide.End();
            MirrorRenderer.Stop();
        }

        static void End(string reason)
        {
            active = false;
            UpperBound.End();
            TileHide.End();
            // 실패·클리어는 장식이 그 자리에서 계속 움직인다(원래처럼 이어 감). 재시작·나가기·에디터 복귀는 게임이 장식을 다시 맞춘다.
            bool keepMoving = (reason == "Fail" || reason == "Fail2" || reason == "Won") && !ADOBase.isEditingLevel;
            MirrorRenderer.Stop(null, keepMoving);
            if (!Mod.Settings.LogFps) { abbaIndex++; return; }
            try { Write(reason); }
            catch (Exception e) { Log.Error("기록 쓰기", e); }
        }

        static void Write(string reason)
        {
            // 요약은 곡 시작 뒤 WarmupSeconds 이후만 쓴다.
            float startSong = count > 0 ? songSec[0] : 0f;
            var ms = new List<float>(count);
            for (int i = 0; i < count; i++)
                if (songSec[i] - startSong >= Mod.Settings.WarmupSeconds) ms.Add(frameMs[i]);
            if (ms.Count < 30) { Log.Info($"판이 너무 짧아 기록하지 않음 ({ms.Count}프레임), 순서 그대로"); return; }

            double total = 0; foreach (var m in ms) total += m;
            var sorted = ms.ToArray(); Array.Sort(sorted);
            float P(double q) => sorted[Math.Min(sorted.Length - 1, (int)(q * sorted.Length))];
            // 1%·0.1% low: 가장 느린 프레임들의 평균 FPS
            double Low(double frac)
            {
                int n = Math.Max(1, (int)(sorted.Length * frac));
                double sum = 0; for (int i = sorted.Length - n; i < sorted.Length; i++) sum += sorted[i];
                return 1000.0 / (sum / n);
            }
            float p50 = P(0.5);
            int hitches = ms.Count(m => m > Math.Max(8f, p50 * 3f));
            double avgFps = 1000.0 * ms.Count / total;
            double secs = total / 1000.0;

            var dir = Path.Combine(Mod.Dir, "fps-log");
            Directory.CreateDirectory(dir);
            var safeLevel = new string(level.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == '/' ? '_' : ch).ToArray());
            var stamp = startedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var inv = CultureInfo.InvariantCulture;

            // 프레임별 기록(곡 초, 프레임 ms). 구간 비교용.
            var sb = new StringBuilder(count * 16);
            sb.Append("song_sec,frame_ms\n");
            for (int i = 0; i < count; i++)
                sb.Append(songSec[i].ToString("F4", inv)).Append(',').Append(frameMs[i].ToString("F3", inv)).Append('\n');
            File.WriteAllText(Path.Combine(dir, $"{stamp}_{safeLevel}_{label}.csv"), sb.ToString());

            var summaryPath = Path.Combine(dir, "summary.tsv");
            if (!File.Exists(summaryPath))
                File.WriteAllText(summaryPath, "time\tlevel\tmode\tend\towned\tvisual\tdecos\tframes\tseconds\tavg_fps\tp50_ms\tp95_ms\tp99_ms\tlow1_fps\tlow01_fps\tmax_ms\thitches\tscreen\tvsync\ttarget_fps\n");
            var line = string.Join("\t", new[]
            {
                startedAt.ToString("yyyy-MM-dd HH:mm:ss", inv), level, label, reason,
                ownedCount.ToString(inv), totalVisual.ToString(inv), totalDecos.ToString(inv),
                ms.Count.ToString(inv), secs.ToString("F1", inv), avgFps.ToString("F1", inv),
                p50.ToString("F2", inv), P(0.95).ToString("F2", inv), P(0.99).ToString("F2", inv),
                Low(0.01).ToString("F1", inv), Low(0.001).ToString("F1", inv), sorted[sorted.Length - 1].ToString("F1", inv),
                hitches.ToString(inv), Screen.width + "x" + Screen.height,
                QualitySettings.vSyncCount.ToString(inv), Application.targetFrameRate.ToString(inv),
            });
            File.AppendAllText(summaryPath, line + "\n");

            var shortLine = $"{level} [{label}] {avgFps:F1} FPS, 1% low {Low(0.01):F1}, p99 {P(0.99):F2}ms, {secs:F0}초 ({reason})";
            LastLevel = level;
            Recent.Insert(0, shortLine);
            if (Recent.Count > 12) Recent.RemoveAt(Recent.Count - 1);
            Log.Info("판 끝: " + shortLine);
            // 재시작·중간에 멈춘 짧은 판은 순서를 넘기지 않는다. 다음 판이 같은 방식으로 다시 잰다.
            if (secs >= MinAbbaSeconds) abbaIndex++;
            else Log.Info($"{MinAbbaSeconds}초 미만이라 끔·켬 순서는 그대로");
        }
    }
}
