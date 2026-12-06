using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 같은 프레임 화면 비교 (설계 6장 2). 상태 비교 모드에서만 된다(원래 장식 계산이 돌아야 원래 그림을 그릴 수 있다).
    /// 프레임 끝에서 켜진 카메라 전부를 깊이 순서대로 같은 상태로 세 번 그린다: 원래 → 우리 → 원래.
    /// 카메라 후처리 필터(OnRenderImage가 있는 컴포넌트)는 그리는 동안 잠깐 끈다: 노이즈가 있는 필터는 그릴 때마다 결과가 달라서
    /// 비교가 안 되고, 필터는 같은 입력에 같은 처리를 하므로 장식 비교에는 필요 없다.
    /// 그래도 원래끼리 다른 픽셀은 비교에서 빼고, 그런 픽셀이 1%를 넘으면 그 프레임은 판정하지 않는다.
    /// 불합격 프레임은 나쁜 픽셀을 가장 많이 덮는 맡은 장식을 이름·텍스처 경로·축소 배율·화면 위치 오차와 함께 로그에 남긴다.
    /// 합격선: 3/255 넘는 픽셀 0.01% 이하, 최대 차이 8/255 이하. 불합격 프레임은 원래·우리·차이 그림을 frame-diff 폴더에 남긴다.
    /// </summary>
    internal sealed partial class MirrorRenderer
    {
        public static string FrameDiffStatus = "";
        static readonly WaitForEndOfFrame endOfFrame = new WaitForEndOfFrame();
        const int DiffThreshold = 3, MaxDiffLimit = 8;
        const double RatioLimit = 0.0001;

        bool fdRunning;
        int fdLeft, fdIndex, fdBad, fdSaved, fdWorstMax, fdSkipped;
        static readonly Dictionary<Type, bool> hasRenderImage = new Dictionary<Type, bool>();
        float fdInterval;
        double fdWorstRatio;

        /// <summary>count번, interval초 간격으로 비교한다. 단축키 Ctrl+F11(한 번) 또는 MCP invoke로 부른다.</summary>
        public static string RequestFrameDiff(int count, float interval)
        {
            var m = inst;
            if (m == null) return "미러 그리기가 돌고 있지 않음";
            if (!m.verifyMode) return "상태 비교 모드에서만 됨 (판 시작 전에 상태 비교를 켜야 함)";
            if (m.fdRunning) return "이미 비교 중";
            m.fdLeft = Mathf.Max(1, count);
            m.fdInterval = Mathf.Max(0f, interval);
            m.fdIndex = 0; m.fdBad = 0; m.fdSaved = 0; m.fdWorstMax = 0; m.fdWorstRatio = 0; m.fdSkipped = 0;
            m.fdRunning = true;
            m.StartCoroutine(m.FrameDiffLoop());
            return $"시작: {m.fdLeft}번, {m.fdInterval:0.#}초 간격";
        }

        IEnumerator FrameDiffLoop()
        {
            while (fdLeft > 0 && !shutDown)
            {
                yield return endOfFrame;
                if (shutDown) break;
                try { FrameDiffOnce(); }
                catch (Exception e) { Log.Error("화면 비교 실패", e); ApplyShow(); break; }
                fdLeft--;
                float until = Time.realtimeSinceStartup + fdInterval;
                while (fdLeft > 0 && !shutDown && Time.realtimeSinceStartup < until) yield return null;
            }
            fdRunning = false;
            FrameDiffStatus = $"화면 비교: {fdIndex}프레임, 판정 못 함 {fdSkipped}, 불합격 {fdBad}, 가장 나쁜 비율 {fdWorstRatio * 100:0.####}%, 가장 큰 차이 {fdWorstMax}/255";
            Log.Info("[화면 비교] 요약: " + FrameDiffStatus);
        }

        void FrameDiffOnce()
        {
            int w = Screen.width, h = Screen.height;
            var cams = Camera.allCameras;
            var order = new Dictionary<Camera, int>();
            for (int i = 0; i < cams.Length; i++) order[cams[i]] = i;
            Array.Sort(cams, (a, b) => a.depth != b.depth ? a.depth.CompareTo(b.depth) : order[a].CompareTo(order[b]));   // 같은 깊이는 원래 순서 그대로
            var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, Mathf.Max(1, QualitySettings.antiAliasing));
            Texture2D o1 = null, us = null, o2 = null;
            var filters = new List<MonoBehaviour>();
            // 자기 렌더 텍스처에 그리는 카메라(배경 카메라 등)는 색을 지우지 않으면 그릴 때마다 쌓인다(잔상 효과).
            // 세 번 그리는 비교가 서로 다른 출발점에서 시작하지 않도록 지금 내용을 떠 두고, 매번 되돌린 뒤 그린다. 끝나면 원래대로 돌려 게임의 다음 프레임도 건드리지 않는다.
            var snaps = new List<KeyValuePair<RenderTexture, RenderTexture>>();
            try
            {
                foreach (var cam in cams)
                {
                    var t = cam != null ? cam.targetTexture : null;
                    if (t == null || !t.IsCreated()) continue;
                    bool dup = false;
                    foreach (var s in snaps) if (s.Key == t) dup = true;
                    if (dup) continue;
                    var copy = RenderTexture.GetTemporary(t.descriptor);
                    Graphics.CopyTexture(t, copy);
                    snaps.Add(new KeyValuePair<RenderTexture, RenderTexture>(t, copy));
                }
                foreach (var cam in cams)
                {
                    if (cam == null) continue;
                    foreach (var mb in cam.GetComponents<MonoBehaviour>())
                        if (mb != null && mb.enabled && HasRenderImage(mb.GetType())) { mb.enabled = false; filters.Add(mb); }
                }
                // 필터를 끈 직후 첫 렌더에는 아직 필터가 걸린다: 한 번 버리고 잰다.
                UnityEngine.Object.Destroy(Capture(cams, rt, false, snaps));
                o1 = Capture(cams, rt, false, snaps);
                us = Capture(cams, rt, true, snaps);
                o2 = Capture(cams, rt, false, snaps);
            }
            finally
            {
                foreach (var s in snaps) { if (s.Key != null) Graphics.CopyTexture(s.Value, s.Key); RenderTexture.ReleaseTemporary(s.Value); }
                foreach (var mb in filters) if (mb != null) mb.enabled = true;
                ApplyShow();
                RenderTexture.ReleaseTemporary(rt);
            }
            var a = o1.GetPixels32();
            var b = us.GetPixels32();
            var c = o2.GetPixels32();
            int total = a.Length, noisy = 0, bad = 0, maxd = 0, x0 = w, y0 = h, x1 = -1, y1 = -1;
            var mask = new Color32[total];
            var badMask = new bool[total];
            for (int i = 0; i < total; i++)
            {
                if (Diff(a[i], c[i]) > 0) { noisy++; mask[i] = new Color32(0, 0, 255, 255); continue; }
                int d = Diff(a[i], b[i]);
                if (d > maxd) maxd = d;
                if (d > DiffThreshold)
                {
                    bad++;
                    badMask[i] = true;
                    int x = i % w, y = i / w;
                    if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
                    mask[i] = new Color32(255, (byte)Mathf.Min(255, d * 8), 0, 255);
                }
                else mask[i] = new Color32((byte)(a[i].r / 4), (byte)(a[i].g / 4), (byte)(a[i].b / 4), 255);
            }
            int compared = Mathf.Max(1, total - noisy);
            double ratio = (double)bad / compared;
            bool pass = ratio <= RatioLimit && maxd <= MaxDiffLimit;
            bool judged = noisy <= total / 100;
            fdIndex++;
            if (!judged) fdSkipped++;
            else if (!pass) fdBad++;
            if (ratio > fdWorstRatio) fdWorstRatio = ratio;
            if (maxd > fdWorstMax) fdWorstMax = maxd;
            var cond = scrConductor.instance;
            float song = cond != null ? (float)cond.songposition_minusi : 0f;
            string where = bad > 0 ? $", 범위 ({x0},{h - 1 - y1})-({x1},{h - 1 - y0})" : "";
            string saved = "";
            // 처음 한 장과 불합격 프레임(최대 4장)은 그림으로 남긴다
            // 판정 못 한 프레임도 흔들리지 않은 픽셀에서 기준을 넘으면 그림과 원인 장식을 남긴다(노이즈인지 실제 차이인지 보려고)
            if (fdIndex == 1 || (!pass && fdSaved < 4))
            {
                fdSaved++;
                saved = ", 그림 " + SaveDiff(o1, us, mask, w, h, song);
            }
            Log.Info($"[화면 비교] #{fdIndex} 곡 {song:0.00}초 {w}x{h} 카메라 {cams.Length}: {DiffThreshold}/255 넘음 {bad}픽셀 ({ratio * 100:0.####}%), 최대 {maxd}/255, "
                + $"원래끼리도 다름 {noisy}픽셀 뺌, 필터 끔 {filters.Count}{where} → {(!judged ? "판정 못 함(원래끼리 1% 넘게 다름)" : pass ? "합격" : "불합격")}{saved}");
            if (!pass) NameCulprits(badMask, w, h);
            UnityEngine.Object.Destroy(o1); UnityEngine.Object.Destroy(us); UnityEngine.Object.Destroy(o2);
        }

        static bool HasRenderImage(Type t)
        {
            if (hasRenderImage.TryGetValue(t, out bool v)) return v;
            v = t.GetMethod("OnRenderImage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
            hasRenderImage[t] = v;
            return v;
        }

        // 나쁜 픽셀을 가장 많이 덮는 맡은 장식 다섯 개: GPU 결과(인스턴스 버퍼)의 화면 사각형으로 센다.
        // 화면 위치 오차 = GPU가 계산한 사각형 모서리와 Unity 변환(원래 실행이 갱신한 spriteRenderer 변환)으로 구한 모서리의 거리(픽셀).
        void NameCulprits(bool[] badMask, int w, int h)
        {
            var c = scrController.instance;
            var cam = c != null && c.camy != null ? c.camy.camobj : null;
            if (cam == null) return;
            var vp = cam.projectionMatrix * cam.worldToCameraMatrix;
            var insts = new DecoInst[n];
            instBuf.GetData(insts);
            var integ = new int[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++)
            {
                int row = 0;
                for (int x = 0; x < w; x++)
                {
                    if (badMask[y * w + x]) row++;
                    integ[(y + 1) * (w + 1) + x + 1] = integ[y * (w + 1) + x + 1] + row;
                }
            }
            Vector2 Scr(Vector2 p, float z)
            {
                var q = vp * new Vector4(p.x, p.y, z, 1f);
                return new Vector2((q.x / q.w * 0.5f + 0.5f) * w, (q.y / q.w * 0.5f + 0.5f) * h);
            }
            var hits = new List<(int cnt, int k, Rect r)>();
            for (int k = 0; k < n; k++)
            {
                ref var d = ref insts[k];
                if ((d.flags & DecoInst.Visible) == 0 || !vis[k]) continue;
                var a = Scr(d.origin, d.z); var b = Scr(d.origin + d.axisX, d.z); var e = Scr(d.origin + d.axisY, d.z); var f = Scr(d.origin + d.axisX + d.axisY, d.z);
                int x0 = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(Mathf.Min(a.x, b.x), Mathf.Min(e.x, f.x))), 0, w), x1 = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(Mathf.Max(a.x, b.x), Mathf.Max(e.x, f.x))), 0, w);
                int y0 = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(Mathf.Min(a.y, b.y), Mathf.Min(e.y, f.y))), 0, h), y1 = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(Mathf.Max(a.y, b.y), Mathf.Max(e.y, f.y))), 0, h);
                if (x1 <= x0 || y1 <= y0) continue;
                int cnt = integ[y1 * (w + 1) + x1] - integ[y0 * (w + 1) + x1] - integ[y1 * (w + 1) + x0] + integ[y0 * (w + 1) + x0];
                if (cnt > 0) hits.Add((cnt, k, new Rect(x0, y0, x1 - x0, y1 - y0)));
            }
            hits.Sort((p, q) => q.cnt.CompareTo(p.cnt));
            float pxPerUnit = h / (2f * cam.orthographicSize);
            for (int i = 0; i < hits.Count && i < 5; i++)
            {
                var (cnt, k, r) = hits[i];
                var v = decos[k]; var sr = srs[k]; var sp = sr != null ? sr.sprite : null;
                ref var d = ref insts[k];
                string tex = "?", path = "?", minify = "?", err = "?";
                if (sp != null)
                {
                    var t = sp.texture;
                    tex = $"{t.name} {t.width}x{t.height} {t.format} {t.filterMode} 밉맵 {t.mipmapCount}";
                    path = (cache[k].key & SingleFlag) != 0 ? "원본 텍스처" : $"쪽 배열 {cache[k].page}쪽";
                    float quadPx = (Scr(d.origin + d.axisX, d.z) - Scr(d.origin, d.z)).magnitude;
                    minify = quadPx > 0 ? (sp.rect.width / quadPx).ToString("0.00") : "?";
                    // Unity 변환으로 구한 (0,0) 모서리
                    float ppu = sp.pixelsPerUnit; var piv = sp.pivot;
                    float sx = sr.flipX ? -1f : 1f, sy = sr.flipY ? -1f : 1f;
                    Vector3 wc = sr.transform.localToWorldMatrix.MultiplyPoint3x4(new Vector3(-piv.x / ppu * sx, -piv.y / ppu * sy, 0f));
                    err = (((Vector2)wc - d.origin).magnitude * pxPerUnit).ToString("0.0000");
                }
                Log.Info($"[화면 비교]   나쁜 픽셀 {cnt}: 장식 #{k} '{(v != null ? v.name : "?")}' 화면 {r.width}x{r.height} @({r.x},{h - r.yMax}), 텍스처 {tex}, {path}, 텍셀/픽셀 {minify}, 모서리 위치 오차 {err}px, 순서 {plannedOrder[k]}");
            }
        }

        static int Diff(Color32 p, Color32 q)
        {
            int dr = Math.Abs(p.r - q.r), dg = Math.Abs(p.g - q.g), db = Math.Abs(p.b - q.b);
            return Math.Max(dr, Math.Max(dg, db));
        }

        // 켜진 카메라를 깊이 순서로 그린다. 화면에 그리던 카메라만 잠깐 rt로 돌리고, 원래 RT에 그리는 카메라는 그대로 그린다.
        Texture2D Capture(Camera[] cams, RenderTexture rt, bool ours, List<KeyValuePair<RenderTexture, RenderTexture>> snaps)
        {
            SetShow(ours);
            foreach (var s in snaps) if (s.Key != null) Graphics.CopyTexture(s.Value, s.Key);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(true, true, Color.black);
            RenderTexture.active = prev;
            foreach (var cam in cams)
            {
                if (cam == null || !cam.enabled || !cam.gameObject.activeInHierarchy) continue;
                if (cam.targetTexture == null)
                {
                    cam.targetTexture = rt;
                    try { cam.Render(); }
                    finally { cam.targetTexture = null; }
                }
                else cam.Render();
            }
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            RenderTexture.active = prev;
            return tex;
        }

        string SaveDiff(Texture2D orig, Texture2D ours, Color32[] mask, int w, int h, float song)
        {
            var dir = Path.Combine(Mod.Dir, "frame-diff");
            Directory.CreateDirectory(dir);
            string stem = $"{DateTime.Now:yyyyMMdd-HHmmss}_{fdIndex:00}_{song:000.00}s";
            File.WriteAllBytes(Path.Combine(dir, stem + "_orig.png"), orig.EncodeToPNG());
            File.WriteAllBytes(Path.Combine(dir, stem + "_ours.png"), ours.EncodeToPNG());
            var mt = new Texture2D(w, h, TextureFormat.RGBA32, false);
            mt.SetPixels32(mask);
            File.WriteAllBytes(Path.Combine(dir, stem + "_diff.png"), mt.EncodeToPNG());
            UnityEngine.Object.Destroy(mt);
            return stem;
        }
    }
}
