using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 조사용(MCP invoke): 곡 전체에서 프레임마다 시간을 나눠 기록하고, 목표(기본 144 FPS)보다 느린 프레임을 원인별로 묶는다.
    /// DiagFrame이 프레임 경계를 주고, 여기서는 게임의 무거운 일 몇 곳에 시간 재기를 붙인다(기록 중이 아니면 거의 비용 없음).
    /// </summary>
    public static class DiagHitch
    {
        struct Frame
        {
            public float song, total, script, render, wait;
            public float fx, deco, tween, tex, mirror;
            public bool gc;
        }

        // 시간을 재는 게임 함수: 효과 시작, 장식 매니저, DOTween 갱신, 이미지 불러오기
        const int Fx = 0, Deco = 1, Tween = 2, Tex = 3, Slots = 4;
        static readonly string[] slotName = { "효과 시작", "장식 매니저", "트윈", "이미지 불러오기" };
        static readonly long[] acc = new long[Slots];
        static readonly Dictionary<MethodBase, int> slotOf = new Dictionary<MethodBase, int>();
        static HarmonyLib.Harmony harmony;
        /// <summary>시간 재기 패치의 Harmony id. 미러의 다른 모드 패치 검사에서 뺀다(재기만 하고 동작은 안 바꿈).</summary>
        internal static string HarmonyId => Mod.Id + ".hitch";
        static readonly double toMs = 1000.0 / Stopwatch.Frequency;

        static bool recording;
        static readonly List<Frame> frames = new List<Frame>(65536);
        static int lastGc;
        static string lastSummary = "";

        /// <summary>기록을 시작한다(이전 기록은 지움). 처음 부르면 시간 재기 패치를 붙인다.</summary>
        public static string Start() => Begin(false, 144f);

        /// <summary>Start와 같고, 게임 스크립트(Assembly-CSharp)의 Update·LateUpdate·FixedUpdate 전부에 함수별 시간 재기를 더 붙인다.
        /// 붙인 함수마다 목표보다 느린 프레임과 빠른 프레임의 평균을 따로 모은다. 재기 비용이 조금 섞인다(호출 많은 함수일수록).</summary>
        public static string StartWide(float targetFps) => Begin(true, targetFps);

        static string Begin(bool withWide, float targetFps)
        {
            DiagFrame.Read();   // 프레임 경계 재기를 켠다
            string note = EnsurePatched();
            if (withWide) note += EnsureWide();
            wideOn = withWide && wideMethods.Count > 0;
            wideLimit = 1000f / Mathf.Max(1f, targetFps);
            Array.Clear(wideAcc, 0, wideAcc.Length); Array.Clear(wideCalls, 0, wideCalls.Length);
            Array.Clear(wideSlow, 0, wideSlow.Length); Array.Clear(wideFast, 0, wideFast.Length);
            Array.Clear(wideCallSum, 0, wideCallSum.Length);
            wideSlowN = 0; wideFastN = 0;
            frames.Clear();
            Array.Clear(acc, 0, Slots);
            lastGc = GC.CollectionCount(0);
            recording = true;
            return "기록 시작" + note;
        }

        /// <summary>기록을 멈추고 CSV를 남긴 뒤 요약을 돌려준다. targetFps 아래 프레임을 원인별·구간별로 묶는다.</summary>
        public static string Stop(string tag, float targetFps)
        {
            recording = false;
            if (frames.Count < 30) return lastSummary = $"프레임이 너무 적음 ({frames.Count})";
            string path = "";
            try
            {
                var dir = Path.Combine(Mod.Dir, "hitch-log");
                Directory.CreateDirectory(dir);
                var safe = new StringBuilder();
                foreach (var ch in tag) safe.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch == '/' ? '_' : ch);
                path = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_" + safe + ".csv");
                using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
                {
                    w.WriteLine("song,total,script,render,wait,fx,deco,tween,tex,mirror,gc");
                    foreach (var f in frames)
                        w.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.000},{1:0.00},{2:0.00},{3:0.00},{4:0.00},{5:0.00},{6:0.00},{7:0.00},{8:0.00},{9:0.00},{10}",
                            f.song, f.total, f.script, f.render, f.wait, f.fx, f.deco, f.tween, f.tex, f.mirror, f.gc ? 1 : 0));
                }
            }
            catch (Exception e) { Log.Error("끊김 기록 쓰기", e); }
            return lastSummary = Summarize(targetFps) + WideReport() + (path.Length > 0 ? "\n파일: " + path : "");
        }

        public static string Last() => lastSummary;

        /// <summary>판이 진행 중인지(측정 세션 기준). 스크립트가 곡 끝을 알 때 쓴다.</summary>
        public static bool Playing => Session.Active;

        /// <summary>DiagFrame이 프레임 끝마다 부른다.</summary>
        internal static void OnFrame(float total, float script, float render, float wait)
        {
            // 판이 시작된 뒤(카운트다운부터)만 기록한다. 플레이를 누른 프레임(레벨 준비, 몇 초)과 에디터 프레임은 뺀다.
            if (!recording || !Session.Active) { Array.Clear(acc, 0, Slots); if (wideOn) { Array.Clear(wideAcc, 0, wideAcc.Length); Array.Clear(wideCalls, 0, wideCalls.Length); } return; }
            var cond = scrConductor.instance;
            int gc = GC.CollectionCount(0);
            frames.Add(new Frame
            {
                song = cond != null ? (float)cond.songposition_minusi : 0f,
                total = total, script = script, render = render, wait = wait,
                fx = (float)(acc[Fx] * toMs), deco = (float)(acc[Deco] * toMs), tween = (float)(acc[Tween] * toMs), tex = (float)(acc[Tex] * toMs),
                mirror = (float)MirrorRenderer.LastTickMs,
                gc = gc != lastGc,
            });
            lastGc = gc;
            Array.Clear(acc, 0, Slots);
            if (wideOn)
            {
                bool slow = total > wideLimit;
                var dst = slow ? wideSlow : wideFast;
                if (slow) wideSlowN++; else wideFastN++;
                int m = wideMethods.Count;
                for (int i = 0; i < m; i++) { dst[i] += wideAcc[i]; wideCallSum[i] += wideCalls[i]; }
                Array.Clear(wideAcc, 0, m); Array.Clear(wideCalls, 0, m);
            }
        }

        // ---- 원인 나누기 ----
        // 한 프레임의 원인: 대기가 메인 스레드 일보다 크면 GPU·화면 넘기기, 아니면 잰 함수 중 가장 큰 것이 메인 스레드 일의 40%를 넘으면 그것,
        // GC가 돌았으면 GC, 그 밖은 스크립트·렌더링 중 큰 쪽.
        static string Cause(in Frame f)
        {
            float main = f.script + f.render;
            if (f.wait > main) return "GPU·화면 넘기기";
            float[] v = { f.fx, f.deco, f.tween, f.tex, f.mirror };
            string[] nm = { slotName[Fx], slotName[Deco], slotName[Tween], slotName[Tex], "미러" };
            int best = 0;
            for (int i = 1; i < v.Length; i++) if (v[i] > v[best]) best = i;
            if (v[best] > main * 0.4f) return nm[best];
            if (f.gc) return "GC";
            return f.script >= f.render ? "스크립트 기타" : "렌더링";
        }

        static string Summarize(float targetFps)
        {
            float limit = 1000f / targetFps;
            // 곡 시작 전(카운트다운)과 곡 처음 WarmupSeconds초는 Session처럼 본 통계에서 빼고 따로 한 줄로 알린다.
            float warm = Mod.Settings.WarmupSeconds;
            int preN = 0; float preWorst = 0, preAt = 0;
            var all = new List<Frame>(frames);
            frames.Clear();
            foreach (var f in all)
            {
                if (f.song >= warm) frames.Add(f);
                else { preN++; if (f.total > preWorst) { preWorst = f.total; preAt = f.song; } }
            }
            try { return SummarizeMain(targetFps, limit) + $"곡 시작 전·처음 {warm:0.#}초(통계에서 뺌): {preN}프레임, 최악 {preWorst:0.0}ms({preAt:0.0}초)\n"; }
            finally { frames.Clear(); frames.AddRange(all); }
        }

        static string SummarizeMain(float targetFps, float limit)
        {
            int n = frames.Count;
            if (n == 0) return "곡 중 프레임 없음\n";
            var ms = new float[n];
            double total = 0;
            for (int i = 0; i < n; i++) { ms[i] = frames[i].total; total += ms[i]; }
            var sorted = (float[])ms.Clone();
            Array.Sort(sorted);
            double Low(double frac)
            {
                int k = Math.Max(1, (int)(n * frac));
                double s = 0; for (int i = n - k; i < n; i++) s += sorted[i];
                return 1000.0 / (s / k);
            }
            var sb = new StringBuilder();
            sb.Append($"프레임 {n}, 평균 {1000.0 * n / total:0.0} FPS, 1% low {Low(0.01):0.0}, 0.1% low {Low(0.001):0.0}, 최악 {sorted[n - 1]:0.0}ms, {targetFps:0} FPS({limit:0.00}ms) 넘음 {CountOver(limit)}프레임\n");

            // 원인별: 프레임 수, 넘은 시간 합, 가장 나쁜 프레임
            var byCause = new Dictionary<string, (int count, double over, float worst, float at)>();
            for (int i = 0; i < n; i++)
            {
                var f = frames[i];
                if (f.total <= limit) continue;
                string c = Cause(f);
                byCause.TryGetValue(c, out var e);
                e.count++; e.over += f.total - limit;
                if (f.total > e.worst) { e.worst = f.total; e.at = f.song; }
                byCause[c] = e;
            }
            var causes = new List<KeyValuePair<string, (int count, double over, float worst, float at)>>(byCause);
            causes.Sort((a, b) => b.Value.over.CompareTo(a.Value.over));
            sb.Append("원인별(넘은 시간 합 순):\n");
            foreach (var kv in causes)
                sb.Append($"  {kv.Key}: {kv.Value.count}프레임, 넘은 합 {kv.Value.over:0}ms, 최악 {kv.Value.worst:0.0}ms({kv.Value.at:0.0}초)\n");

            // 구간: 1초 창으로 묶어 넘은 프레임이 3% 넘는 초를 이어 붙인다
            sb.Append("느린 구간(1초 단위로 넘은 프레임 3% 초과, 이어진 초는 합침):\n");
            int start = -1, segFrames = 0, segBad = 0; float segWorst = 0;
            var segCause = new Dictionary<string, int>();
            int lastSec = int.MinValue;
            void Flush(int endSec)
            {
                if (start < 0) return;
                string top = "", top2 = ""; int tc = 0, tc2 = 0;
                foreach (var kv in segCause)
                {
                    if (kv.Value > tc) { top2 = top; tc2 = tc; top = kv.Key; tc = kv.Value; }
                    else if (kv.Value > tc2) { top2 = kv.Key; tc2 = kv.Value; }
                }
                sb.Append($"  {start}~{endSec + 1}초: 넘음 {segBad}/{segFrames}프레임, 최악 {segWorst:0.0}ms, 주원인 {top} {tc}" + (tc2 > 0 ? $", {top2} {tc2}" : "") + "\n");
                start = -1; segFrames = 0; segBad = 0; segWorst = 0; segCause.Clear();
            }
            int secFrames = 0, secBad = 0, sec = int.MinValue;
            float secWorst = 0;
            var secCause = new Dictionary<string, int>();
            for (int i = 0; i <= n; i++)
            {
                int s = i < n ? (int)Math.Floor(frames[i].song) : int.MaxValue;
                if (s != sec)
                {
                    if (sec != int.MinValue && secFrames > 0)
                    {
                        bool isBad = secBad > secFrames * 0.03f;
                        if (isBad)
                        {
                            if (start < 0 || sec != lastSec + 1) { Flush(lastSec); start = sec; }
                            segFrames += secFrames; segBad += secBad; segWorst = Math.Max(segWorst, secWorst);
                            foreach (var kv in secCause) { segCause.TryGetValue(kv.Key, out int c); segCause[kv.Key] = c + kv.Value; }
                            lastSec = sec;
                        }
                    }
                    sec = s; secFrames = 0; secBad = 0; secWorst = 0; secCause.Clear();
                    if (i == n) break;
                }
                var f = frames[i];
                secFrames++;
                if (f.total > limit)
                {
                    secBad++;
                    secWorst = Math.Max(secWorst, f.total);
                    string c = Cause(f);
                    secCause.TryGetValue(c, out int cc); secCause[c] = cc + 1;
                }
            }
            Flush(lastSec);
            return sb.ToString();
        }

        static int CountOver(float limit)
        {
            int c = 0;
            foreach (var f in frames) if (f.total > limit) c++;
            return c;
        }

        // ---- 시간 재기 패치 ----
        static string EnsurePatched()
        {
            if (harmony != null) return "";
            harmony = new HarmonyLib.Harmony(HarmonyId);
            var pre = new HarmonyMethod(typeof(DiagHitch), nameof(Pre));
            var post = new HarmonyMethod(typeof(DiagHitch), nameof(Post));
            var miss = new List<string>();
            void Hook(MethodBase m, int slot, string name)
            {
                if (m == null) { miss.Add(name); return; }
                try { slotOf[m] = slot; harmony.Patch(m, prefix: pre, postfix: post); }
                catch (Exception e) { miss.Add(name + "(" + e.Message + ")"); }
            }
            Hook(AccessTools.Method(typeof(scrVfxPlus), "Update"), Fx, "scrVfxPlus.Update");
            Hook(AccessTools.Method(typeof(scrDecorationManager), "LateUpdate"), Deco, "scrDecorationManager.LateUpdate");
            // DOTween 갱신: 겹치기(overload)가 있을 수 있어 이름이 Update인 정적 함수를 모두 붙인다
            var tm = AccessTools.TypeByName("DG.Tweening.Core.TweenManager");
            int tweenHooks = 0;
            if (tm != null)
                foreach (var m in AccessTools.GetDeclaredMethods(tm))
                    if (m.Name == "Update" && m.IsStatic) { Hook(m, Tween, "TweenManager.Update"); tweenHooks++; }
            if (tweenHooks == 0) miss.Add("TweenManager.Update");
            Hook(AccessTools.Method(typeof(TextureManager), "LoadTexture"), Tex, "TextureManager.LoadTexture");
            return miss.Count > 0 ? " (못 붙인 곳: " + string.Join(", ", miss.ToArray()) + ")" : "";
        }

        static void Pre(out long __state) => __state = recording ? Stopwatch.GetTimestamp() : 0;

        static void Post(long __state, MethodBase __originalMethod)
        {
            if (__state == 0) return;
            long d = Stopwatch.GetTimestamp() - __state;
            if (slotOf.TryGetValue(__originalMethod, out int s)) acc[s] += d;
            if (wideOn && wideOf.TryGetValue(__originalMethod, out int w)) { wideAcc[w] += d; wideCalls[w]++; }
        }

        // ---- 함수별 넓게 재기 ----
        static readonly Dictionary<MethodBase, int> wideOf = new Dictionary<MethodBase, int>();
        static readonly List<MethodBase> wideMethods = new List<MethodBase>();
        static long[] wideAcc = new long[0], wideSlow = new long[0], wideFast = new long[0], wideCallSum = new long[0];
        static int[] wideCalls = new int[0];
        static int wideSlowN, wideFastN;
        static bool wideOn, wideTried;
        static float wideLimit = 1000f / 144f;
        static string wideNote = "";

        static string EnsureWide()
        {
            if (wideTried) return wideNote;
            wideTried = true;
            var pre = new HarmonyMethod(typeof(DiagHitch), nameof(Pre));
            var post = new HarmonyMethod(typeof(DiagHitch), nameof(Post));
            int fail = 0;
            var sw = Stopwatch.StartNew();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var an = asm.GetName().Name;
                if (!an.StartsWith("Assembly-CSharp", StringComparison.Ordinal)) continue;
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (var t in types)
                {
                    if (t == null || t.ContainsGenericParameters || !typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                    foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (m.Name != "Update" && m.Name != "LateUpdate" && m.Name != "FixedUpdate") continue;
                        if (m.IsAbstract || m.ContainsGenericParameters || m.GetParameters().Length != 0 || m.GetMethodBody() == null) continue;
                        if (wideOf.ContainsKey(m)) continue;
                        try
                        {
                            if (!slotOf.ContainsKey(m)) harmony.Patch(m, prefix: pre, postfix: post);
                            wideOf[m] = wideMethods.Count;
                            wideMethods.Add(m);
                        }
                        catch { fail++; }
                    }
                }
            }
            // 이미 시간 재기가 붙은 함수(장식 매니저 등)도 함수별 표에 넣는다
            foreach (var kv in slotOf)
                if (!wideOf.ContainsKey(kv.Key)) { wideOf[kv.Key] = wideMethods.Count; wideMethods.Add(kv.Key); }
            int n = wideMethods.Count;
            wideAcc = new long[n]; wideSlow = new long[n]; wideFast = new long[n]; wideCallSum = new long[n]; wideCalls = new int[n];
            wideNote = $" (함수별 재기 {n}곳, 실패 {fail}, 붙이기 {sw.ElapsedMilliseconds}ms)";
            return wideNote;
        }

        static string WideReport()
        {
            if (!wideOn || wideMethods.Count == 0 || wideSlowN + wideFastN == 0) return "";
            int n = wideMethods.Count;
            var idx = new int[n];
            for (int i = 0; i < n; i++) idx[i] = i;
            double sN = Math.Max(1, wideSlowN), fN = Math.Max(1, wideFastN), all = wideSlowN + wideFastN;
            double SlowMs(int i) => wideSlow[i] * toMs / sN;
            double FastMs(int i) => wideFast[i] * toMs / fN;
            Array.Sort(idx, (a, b) => SlowMs(b).CompareTo(SlowMs(a)));
            var sb = new StringBuilder();
            sb.Append($"함수별(느린 프레임 {wideSlowN}, 빠른 프레임 {wideFastN}; 느린 프레임 평균 순, 위 20개):\n");
            double slowSum = 0, fastSum = 0;
            for (int i = 0; i < n; i++) { slowSum += SlowMs(i); fastSum += FastMs(i); }
            sb.Append($"  합계: 느린 {slowSum:0.00}ms, 빠른 {fastSum:0.00}ms\n");
            for (int k = 0; k < Math.Min(20, n); k++)
            {
                int i = idx[k];
                var m = wideMethods[i];
                sb.Append($"  {m.DeclaringType?.Name}.{m.Name}: 느린 {SlowMs(i):0.000}ms, 빠른 {FastMs(i):0.000}ms, 프레임당 호출 {wideCallSum[i] / all:0.#}\n");
            }
            return sb.ToString();
        }
    }
}
