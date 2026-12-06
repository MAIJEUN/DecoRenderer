using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Jobs;
using UnityEngine.Rendering;

namespace DecoRenderer
{
    /// <summary>
    /// 미러 그리기(검증용 렌더러).
    /// 1c: 원래 렌더러는 화면에만 끄고(forceRenderingOff) 같은 장식을 GPU 경로로 그린다.
    /// 1d: 장식의 C# 상태 필드를 상태 버퍼로 올리고, 카메라에 따라 바뀌는 위치·회전·크기는 컴퓨트(Eval)가 계산한다.
    ///     그래서 맡은 장식은 게임의 장식 갱신(LogicUpdate)에서 뺀다. 상태 비교를 켜면 원래 갱신도 돌리고 결과를 비교한다.
    /// Ctrl+F9로 원래/우리 그림을 바꿔 볼 수 있다.
    /// </summary>
    [DefaultExecutionOrder(32000)]
    internal sealed class MirrorRenderer : MonoBehaviour
    {
        static MirrorRenderer inst;
        public static bool Running => inst != null;
        public static bool ShowOurs = true;
        public static string Status = "", VerifyStatus = "";

        const long SingleFlag = 1L << 40;

        struct Piece { public long key; public int start, count, seg; public Texture tex; public Vector4 texel; }

        sealed class PieceObj
        {
            public GameObject go; public MeshFilter mf; public MeshRenderer mr; public Material mat; public int matId;
        }

        // 장식마다: 스프라이트가 바뀔 때만 다시 계산하는 값
        struct Cache
        {
            public Sprite sprite;
            public long key; public Texture tex; public Vector4 texel, uvRect;
            public Vector2 lo, ax, ay;   // 사각형 모서리·축: childTransform 공간
            public uint page;
        }

        struct ReadMatrices : IJobParallelForTransform
        {
            [WriteOnly] public NativeArray<Matrix4x4> m;
            public void Execute(int i, TransformAccess t) { m[i] = t.localToWorldMatrix; }
        }

        static AccessTools.FieldRef<scrDecoration, Color> colorRef;
        static AccessTools.FieldRef<scrDecoration, bool> enabledRef;

        Plan plan;
        int n;
        ComputeBuffer instBuf, stateBuf;
        DecoState[] states;
        SpriteRenderer[] srs;
        scrVisualDecoration[] decos;
        Cache[] cache;
        Matrix4x4[] crel;      // 스프라이트 렌더러 → childTransform (자식의 로컬 회전·크기 포함)
        float[] zs;
        int[] plannedOrder;
        bool[] dirtyFlag;
        readonly List<int> dirty = new List<int>();
        readonly Dictionary<scrVisualDecoration, int> index = new Dictionary<scrVisualDecoration, int>();
        List<scrDecoration> keep;
        readonly List<Piece> pieces = new List<Piece>(), prev = new List<Piece>();
        readonly List<PieceObj> pool = new List<PieceObj>();
        readonly Dictionary<int, Mesh> meshes = new Dictionary<int, Mesh>();
        readonly List<SpriteRenderer> hidden = new List<SpriteRenderer>();
        bool linear;
        int assigns, frames, validCheck, depthMoved;
        double msSum;
        readonly Stopwatch sw = new Stopwatch();
        int kernel;

        // 상태 비교
        TransformAccessArray taa;
        NativeArray<Matrix4x4> mats;
        bool jobOk = true;
        DecoInst[] refInst, gpuRef;
        bool readbackPending;
        int verifyFrames;

        /// <summary>판 중 장식 갱신에서 맡은 장식을 빼는지. 상태 비교 중이거나 원래 그림을 볼 때는 빼지 않는다.</summary>
        static bool SkipActive => inst != null && ShowOurs && !Mod.Settings.Verify;

        public static void Patch(HarmonyLib.Harmony h)
        {
            var self = typeof(MirrorRenderer);
            foreach (var name in new[] { "Update", "LateUpdate" })
                h.Patch(AccessTools.Method(typeof(scrDecorationManager), name),
                    prefix: new HarmonyMethod(self, nameof(SwapPrefix)) { priority = Priority.Low },
                    finalizer: new HarmonyMethod(self, nameof(SwapFinalizer)));
            h.Patch(AccessTools.Method(typeof(scrDecorationManager), "LateUpdate"), postfix: new HarmonyMethod(self, nameof(CapturePostfix)));
            var dirtyPost = new HarmonyMethod(self, nameof(DirtyPostfix));
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(scrVisualDecoration)))
                if (m.Name == "SetSprite" || m.Name == "SetVisible" || m.Name == "SetDepth") h.Patch(m, postfix: dirtyPost);
            colorRef = AccessTools.FieldRefAccess<scrDecoration, Color>("rendererColor");
            enabledRef = AccessTools.FieldRefAccess<scrDecoration, bool>("rendererEnabled");
        }

        static void SwapPrefix(scrDecorationManager __instance, out List<scrDecoration> __state)
        {
            __state = null;
            if (!SkipActive || inst.keep == null || __instance != inst.plan.Manager) return;
            __state = __instance.allDecorations;
            __instance.allDecorations = inst.keep;
        }

        static System.Exception SwapFinalizer(scrDecorationManager __instance, List<scrDecoration> __state, System.Exception __exception)
        {
            if (__state != null) __instance.allDecorations = __state;
            return __exception;
        }

        static void CapturePostfix()
        {
            if (inst != null) CameraCapture.Capture();
        }

        static void DirtyPostfix(scrVisualDecoration __instance)
        {
            if (inst != null && inst.index.TryGetValue(__instance, out int k) && !inst.dirtyFlag[k])
            {
                inst.dirtyFlag[k] = true;
                inst.dirty.Add(k);
            }
        }

        public static void Start(Plan p)
        {
            Stop();
            if (p == null || !p.Valid || p.FinalOwned == 0) return;
            if (!ShaderBundle.Load()) { Log.Error("미러 그리기: " + ShaderBundle.Error); return; }
            p.EnsureAtlas();
            var go = new GameObject("DecoRenderer.Mirror");
            inst = go.AddComponent<MirrorRenderer>();
            inst.Init(p);
        }

        public static void Stop()
        {
            if (inst == null) return;
            var go = inst.gameObject;
            inst.Shutdown();
            inst = null;
            Destroy(go);
        }

        public static void Toggle()
        {
            ShowOurs = !ShowOurs;
            if (inst != null) inst.ApplyShow();
        }

        void Init(Plan p)
        {
            plan = p;
            n = p.Sort.DrawOrder.Count;
            states = new DecoState[n];
            instBuf = new ComputeBuffer(Mathf.Max(1, n), DecoInst.Stride, ComputeBufferType.Structured);
            stateBuf = new ComputeBuffer(Mathf.Max(1, n), DecoState.Stride, ComputeBufferType.Structured);
            kernel = ShaderBundle.Eval.FindKernel("Eval");
            linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            srs = new SpriteRenderer[n];
            decos = new scrVisualDecoration[n];
            cache = new Cache[n];
            crel = new Matrix4x4[n];
            zs = new float[n];
            plannedOrder = new int[n];
            dirtyFlag = new bool[n];
            var trs = new Transform[n];
            var ownedSet = new HashSet<scrDecoration>();
            for (int k = 0; k < n; k++)
            {
                var v = p.Owned[p.Sort.DrawOrder[k]];
                decos[k] = v;
                ownedSet.Add(v);
                index[v] = k;
                var sr = v.spriteRenderer;
                srs[k] = sr;
                trs[k] = sr.transform;
                hidden.Add(sr);
                zs[k] = sr.transform.position.z;
                plannedOrder[k] = sr.sortingOrder;
                // 스프라이트 렌더러에서 childTransform까지 로컬 변환을 곱한다(역행렬을 쓰지 않아 크기 0이어도 된다).
                var m = Matrix4x4.identity;
                for (var t = sr.transform; t != null && t != v.childTransform; t = t.parent)
                    m = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * m;
                var ct = v.childTransform;
                crel[k] = Matrix4x4.TRS(Vector3.zero, ct.localRotation, ct.localScale) * m;
                dirtyFlag[k] = true; dirty.Add(k);
            }
            keep = new List<scrDecoration>();
            foreach (var d in p.Manager.allDecorations) if (!ownedSet.Contains(d)) keep.Add(d);
            taa = new TransformAccessArray(trs);
            mats = new NativeArray<Matrix4x4>(n, Allocator.Persistent);
            try { IJobParallelForTransformExtensions.EarlyJobInit<ReadMatrices>(); }
            catch (System.Exception e) { jobOk = false; Log.Error("미러: 잡 준비 실패, 메인 스레드로 읽음", e); }
            refInst = new DecoInst[n];
            gpuRef = new DecoInst[n];
            CameraCapture.Capture();
            ApplyShow();
            Log.Info($"미러 그리기 시작(1d GPU 계산): 장식 {n}, 구간 {p.Sort.Segments.Count}, 장식 갱신에서 뺀 수 {n}, 색 공간 {QualitySettings.activeColorSpace}");
        }

        void ApplyShow()
        {
            foreach (var sr in hidden) if (sr != null) sr.forceRenderingOff = ShowOurs;
            foreach (var po in pool) if (po.mr != null) po.mr.enabled = ShowOurs && po.go.activeSelf;
        }

        void LateUpdate()
        {
            if (Input.GetKeyDown(KeyCode.F9) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) Toggle();
            if (plan == null || (++validCheck % 30 == 0 && !plan.Valid)) { Stop(); return; }
            sw.Restart();
            ProcessDirty();
            Fill();
            stateBuf.SetData(states, 0, 0, n);
            var cs = ShaderBundle.Eval;
            cs.SetBuffer(kernel, "_State", stateBuf);
            cs.SetBuffer(kernel, "_DecoOut", instBuf);
            cs.SetInt("_DecoCount", n);
            cs.SetVector("_Cam", CameraCapture.Cam);
            cs.SetMatrix("_InvVP", CameraCapture.InvVP);
            cs.Dispatch(kernel, (n + 63) / 64, 1, 1);
            if (!SamePieces()) Assign();
            sw.Stop();
            msSum += sw.Elapsed.TotalMilliseconds;
            if (Mod.Settings.Verify && ++verifyFrames >= 60 && !readbackPending) { verifyFrames = 0; Verify(); }
            if (++frames >= 120)
            {
                Status = $"미러(1d): 장식 {n}, 조각 {pieces.Count}, 재배정 {assigns}회, 프레임당 {msSum / frames:0.00}ms, 깊이 바뀜 {depthMoved}, 장식 갱신 {(SkipActive ? "뺌" : "원래대로")}, 보기 {(ShowOurs ? "우리 그림" : "원래 그림")}";
                frames = 0; msSum = 0;
            }
        }

        // 스프라이트·보임·깊이를 바꾸는 setter가 불린 장식만 다시 읽는다.
        void ProcessDirty()
        {
            for (int i = 0; i < dirty.Count; i++)
            {
                int k = dirty[i];
                dirtyFlag[k] = false;
                var sr = srs[k];
                if (sr == null) continue;
                var sp = sr.sprite;
                if (sp == null) cache[k].sprite = null;
                else if (!ReferenceEquals(cache[k].sprite, sp)) Refresh(k, sp);
                if (sr.sortingOrder != plannedOrder[k]) { plannedOrder[k] = sr.sortingOrder; depthMoved++; }   // 정렬 구간 옮기기는 1f
            }
            dirty.Clear();
        }

        void Fill()
        {
            prev.Clear(); prev.AddRange(pieces);
            pieces.Clear();
            var segs = plan.Sort.Segments;
            int segIdx = 0, segEnd = segs.Count > 0 ? segs[0].count : 0;
            long curKey = long.MinValue;
            for (int k = 0; k < n; k++)
            {
                bool segStart = k == 0;
                while (k >= segEnd && segIdx + 1 < segs.Count) { segIdx++; segEnd = segs[segIdx].start + segs[segIdx].count; segStart = true; }

                var v = decos[k];
                ref var c = ref cache[k];
                ref var st = ref states[k];
                bool visible = v != null && c.sprite != null && enabledRef(v);
                if (!visible)
                {
                    st.flags = 0;
                    if (segStart || curKey == long.MinValue) StartPiece(ref curKey, curKey == long.MinValue ? 0 : curKey, k, segIdx, null, Vector4.zero);
                    else Extend();
                    continue;
                }
                if (segStart || c.key != curKey) StartPiece(ref curKey, c.key, k, segIdx, c.tex, c.texel);
                else Extend();
                WriteState(k, v, ref c, ref st);
            }
        }

        void WriteState(int k, scrVisualDecoration v, ref Cache c, ref DecoState st)
        {
            var par = v.parallax;
            Vector2 tsm = v.trueScaleMultiplier;
            st.pivot = v.pivotPosVec;
            st.mult = new Vector2(par.multiplier_x, par.multiplier_y);
            st.parOff = v.parallaxOffset * tsm / v.textureScaleMultiplier;
            st.scale = v.scaleVec * tsm;
            st.childLocal = (v.pivotOffsetVec + v.croppedPivotOffset) / tsm;
            st.screenRel = par.screenRelativePos;
            // GPU sin/cos는 큰 각도에서 정밀도가 떨어진다. 같은 float 값을 double로 정확히 360도 안으로 줄인다.
            double deg = (double)(v.startRot + v.rotAngle);
            st.rot = (float)(deg - 360.0 * System.Math.Round(deg / 360.0));
            st.z = zs[k];
            var col = colorRef(v);   // 장식이 spriteRenderer.color에 넣는 값 (ApplyColor)
            if (linear) col = new Color(Mathf.GammaToLinearSpace(col.r), Mathf.GammaToLinearSpace(col.g), Mathf.GammaToLinearSpace(col.b), col.a);
            st.color = new Vector4(col.r, col.g, col.b, col.a);
            st.uvRect = c.uvRect;
            st.lo = c.lo; st.ax = c.ax; st.ay = c.ay;
            st.flags = DecoInst.Visible | (v.smoothing ? 0u : DecoInst.Point) | (c.page << 8)
                | (v.lockScale ? DecoState.LockScale : 0u) | (v.lockRotation ? DecoState.LockRot : 0u) | (par.clampToScreen ? DecoState.Clamp : 0u);
        }

        // 스프라이트가 바뀌었을 때만: 텍스처 자리(쪽 배열/원본), UV, childTransform 공간의 사각형
        void Refresh(int k, Sprite sp)
        {
            ref var c = ref cache[k];
            c.sprite = sp;
            var tex = sp.texture;
            var atlas = plan.Atlas;
            Vector4 uvBase;
            c.page = 0; c.tex = tex;
            if (atlas != null && atlas.TryGet(tex, out var slot))
            {
                c.key = slot.array; uvBase = slot.uv; c.page = (uint)slot.page;
                float ps = atlas.PageSize;
                c.texel = new Vector4(1f / ps, 1f / ps, ps, ps);
            }
            else
            {
                c.key = SingleFlag | (uint)tex.GetInstanceID(); uvBase = new Vector4(0, 0, 1, 1);
                c.texel = new Vector4(1f / tex.width, 1f / tex.height, tex.width, tex.height);
            }
            var tr = sp.textureRect;
            float tw = tex.width, th = tex.height;
            c.uvRect = new Vector4(uvBase.x + uvBase.z * tr.x / tw, uvBase.y + uvBase.w * tr.y / th, uvBase.z * tr.width / tw, uvBase.w * tr.height / th);
            float ppu = sp.pixelsPerUnit;
            var rect = sp.rect; var piv = sp.pivot;
            var sr = srs[k];
            float sx = sr.flipX ? -1f : 1f, sy = sr.flipY ? -1f : 1f;
            var m = crel[k];
            Vector3 lo = m.MultiplyPoint3x4(new Vector3(-piv.x / ppu * sx, -piv.y / ppu * sy, 0f));
            Vector3 ax = m.MultiplyVector(new Vector3(rect.width / ppu * sx, 0f, 0f));
            Vector3 ay = m.MultiplyVector(new Vector3(0f, rect.height / ppu * sy, 0f));
            c.lo = new Vector2(lo.x, lo.y); c.ax = new Vector2(ax.x, ax.y); c.ay = new Vector2(ay.x, ay.y);
        }

        // ---- 상태 비교 (설계 6장 1): CPU 식 = 실제 행렬? GPU 결과 = CPU 식? ----
        static Vector2 Rot(Vector2 v, float c, float s) => new Vector2(c * v.x - s * v.y, s * v.x + c * v.y);

        static void EvalCpu(in DecoState st, Vector4 cam, Matrix4x4 invVP, out DecoInst o)
        {
            float lf = (st.flags & DecoState.LockScale) != 0 ? cam.w : 1f;
            Vector2 pos;
            if ((st.flags & DecoState.Clamp) != 0)
            {
                var w = invVP * new Vector4(st.screenRel.x * 2f - 1f, st.screenRel.y * 2f - 1f, 0f, 1f);
                pos = new Vector2(w.x / w.w, w.y / w.w);
            }
            else pos = (new Vector2(cam.x, cam.y) - st.pivot) * st.mult + st.pivot;
            pos += st.parOff * lf;
            float deg = st.rot + ((st.flags & DecoState.LockRot) != 0 ? cam.z : 0f);
            float r = deg * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            Vector2 sc = st.scale * lf;
            o = default;
            o.origin = pos + Rot(sc * (st.childLocal + st.lo), c, s);
            o.axisX = Rot(sc * st.ax, c, s);
            o.axisY = Rot(sc * st.ay, c, s);
            o.z = st.z;
            o.flags = st.flags & ~(DecoState.LockScale | DecoState.LockRot | DecoState.Clamp);
            o.color = st.color;
            o.uvRect = st.uvRect;
        }

        static float Err(in DecoInst a, in DecoInst b) =>
            Mathf.Max((a.origin - b.origin).magnitude, Mathf.Max((a.axisX - b.axisX).magnitude, (a.axisY - b.axisY).magnitude));

        void Verify()
        {
            // 1) CPU 식 vs 실제 행렬 (원래 갱신이 이번 프레임에 돈 보이는 장식만)
            if (jobOk)
            {
                try { new ReadMatrices { m = mats }.ScheduleReadOnly(taa, 256).Complete(); }
                catch (System.Exception e) { jobOk = false; Log.Error("미러: 잡 실패, 메인 스레드로 읽음", e); }
            }
            if (!jobOk) for (int k = 0; k < n; k++) mats[k] = srs[k] != null ? srs[k].transform.localToWorldMatrix : Matrix4x4.zero;
            var cam = CameraCapture.Cam; var invVP = CameraCapture.InvVP;
            int compared = 0, bad = 0, worst = -1; float maxErr = 0f;
            for (int k = 0; k < n; k++)
            {
                if ((states[k].flags & DecoInst.Visible) == 0) { refInst[k] = default; continue; }
                EvalCpu(states[k], cam, invVP, out refInst[k]);
                if (states[k].color.w <= 0f) continue;
                var sp = cache[k].sprite;
                if (sp == null) continue;
                // 실제: 스프라이트 렌더러 월드 행렬로 만든 사각형 (1c와 같은 방법)
                var m = mats[k];
                float ppu = sp.pixelsPerUnit; var rect = sp.rect; var piv = sp.pivot;
                var a = default(DecoInst);
                Vector3 o3 = m.MultiplyPoint3x4(new Vector3(-piv.x / ppu, -piv.y / ppu, 0f));
                Vector3 ax = m.MultiplyVector(new Vector3(rect.width / ppu, 0f, 0f));
                Vector3 ay = m.MultiplyVector(new Vector3(0f, rect.height / ppu, 0f));
                a.origin = new Vector2(o3.x, o3.y); a.axisX = new Vector2(ax.x, ax.y); a.axisY = new Vector2(ay.x, ay.y);
                float e = Err(refInst[k], a);
                compared++;
                if (e > 1e-3f) bad++;
                if (e > maxErr) { maxErr = e; worst = k; }
            }
            string worstName = worst >= 0 && decos[worst] != null ? decos[worst].name : "-";
            string cpuLine = $"CPU식-실제: 비교 {compared}, 1e-3 넘음 {bad}, 최대 {maxErr:G3} ({worstName})";
            if (worst >= 0 && maxErr > 1e-3f)
            {
                var v = decos[worst]; var st = states[worst];
                Log.Info($"[비교] 가장 큰 차이 '{v.name}': 배치 {v.placementType} 시차 {st.mult} lockScale {v.lockScale} lockRot {v.lockRotation} 회전 {st.rot} 크기 {st.scale} 자식 {st.childLocal}");
            }

            // 2) GPU 결과 vs CPU 식: 같은 프레임 버퍼를 비동기로 읽는다
            System.Array.Copy(refInst, gpuRef, n);
            readbackPending = true;
            AsyncGPUReadback.Request(instBuf, req =>
            {
                readbackPending = false;
                if (inst != this || req.hasError) return;
                var data = req.GetData<DecoInst>();
                int cmp = 0, gbad = 0, gworst = -1; float gmax = 0f;
                for (int k = 0; k < n && k < data.Length; k++)
                {
                    if ((gpuRef[k].flags & DecoInst.Visible) == 0 || gpuRef[k].color.w <= 0f) continue;
                    // float 상대 오차로 본다: 좌표가 클수록 같은 식이어도 GPU/CPU 반올림 차이가 커진다.
                    var rr = gpuRef[k];
                    float mag = Mathf.Max(1f, rr.origin.magnitude + rr.axisX.magnitude + rr.axisY.magnitude);
                    float e = Err(rr, data[k]) / mag;
                    cmp++;
                    if (e > 1e-4f) gbad++;
                    if (e > gmax) { gmax = e; gworst = k; }
                }
                if (gworst >= 0 && gmax > 1e-4f)
                {
                    var r = gpuRef[gworst]; var g = data[gworst];
                    Log.Info($"[비교] GPU 가장 큰 차이 '{(decos[gworst] != null ? decos[gworst].name : "-")}': CPU 원점 {r.origin} 축 {r.axisX}/{r.axisY}, GPU 원점 {g.origin} 축 {g.axisX}/{g.axisY}");
                }
                VerifyStatus = cpuLine + $" | GPU-CPU식(상대): 비교 {cmp}, 1e-4 넘음 {gbad}, 최대 {gmax:G3}";
                Log.Info("[비교] " + VerifyStatus);
            });
        }

        // ---- 조각 ----
        void StartPiece(ref long curKey, long key, int start, int seg, Texture tex, Vector4 texel)
        {
            curKey = key;
            pieces.Add(new Piece { key = key, start = start, count = 1, seg = seg, tex = tex, texel = texel });
        }

        void Extend()
        {
            var p = pieces[pieces.Count - 1];
            p.count++;
            pieces[pieces.Count - 1] = p;
        }

        bool SamePieces()
        {
            if (prev.Count != pieces.Count) return false;
            for (int i = 0; i < pieces.Count; i++)
            {
                var a = prev[i]; var b = pieces[i];
                if (a.key != b.key || a.start != b.start || a.count != b.count || a.seg != b.seg) return false;
                if (a.tex != b.tex && b.tex != null) return false;
            }
            return true;
        }

        // 조각 i는 재질 ID가 i번째로 작은 렌더러가 그린다. 같은 정렬 키 안에서는 재질 ID 오름차순으로 그려지기 때문이다(1c에서 확인).
        void Assign()
        {
            assigns++;
            while (pool.Count < pieces.Count) pool.Add(NewPieceObj());
            pool.Sort((a, b) => a.matId.CompareTo(b.matId));
            var segs = plan.Sort.Segments;
            var atlas = plan.Atlas;
            for (int i = 0; i < pool.Count; i++)
            {
                var po = pool[i];
                if (i >= pieces.Count) { po.go.SetActive(false); continue; }
                var p = pieces[i];
                if (p.tex == null) for (int j = i - 1; j >= 0 && p.tex == null; j--) { p.tex = pieces[j].tex; p.key = pieces[j].key; p.texel = pieces[j].texel; }
                var s = segs[p.seg];
                po.go.SetActive(true);
                po.go.layer = s.unityLayer;
                po.go.transform.position = new Vector3(0f, 0f, s.z);
                po.mr.sortingLayerID = s.sortLayerId;
                po.mr.sortingOrder = s.order;
                po.mr.enabled = ShowOurs;
                po.mf.sharedMesh = MeshFor(p.count);
                var mat = po.mat;
                mat.SetInt("_DecoStart", p.start);
                mat.SetInt("_DecoCount", p.count);
                mat.SetVector("_DecoTexel", p.texel);
                if (p.tex != null && (p.key & SingleFlag) != 0)
                {
                    mat.EnableKeyword("DECO_SINGLE");
                    mat.SetTexture("_DecoTex", p.tex);
                }
                else
                {
                    mat.DisableKeyword("DECO_SINGLE");
                    if (atlas != null && atlas.Arrays.Count > 0) mat.SetTexture("_DecoAtlas", atlas.Arrays[(int)Mathf.Clamp(p.key, 0, atlas.Arrays.Count - 1)]);
                }
            }
        }

        PieceObj NewPieceObj()
        {
            var go = new GameObject("DecoRenderer.Piece");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            var mat = new Material(ShaderBundle.Draw) { name = "DecoRenderer.Piece" };
            mat.SetBuffer("_DecoInst", instBuf);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            mr.allowOcclusionWhenDynamic = false;
            return new PieceObj { go = go, mf = mf, mr = mr, mat = mat, matId = mat.GetInstanceID() };
        }

        Mesh MeshFor(int count)
        {
            int size = 64;
            while (size < count) size <<= 1;
            if (!meshes.TryGetValue(size, out var m)) meshes[size] = m = QuadMesh.Create(size);
            return m;
        }

        // 장식 갱신을 원래대로 돌리고, 건너뛴 동안 멈춰 있던 위치를 한 번 갱신해 원래 그림이 바로 맞게 한다.
        void Shutdown()
        {
            keep = null;
            foreach (var sr in hidden) if (sr != null) sr.forceRenderingOff = false;
            hidden.Clear();
            if (decos != null)
                foreach (var v in decos)
                    if (v != null) { try { if (v.GetVisible()) v.UpdatePosition(); } catch { } }
            foreach (var po in pool) if (po.mat != null) Destroy(po.mat);
            pool.Clear();
            foreach (var m in meshes.Values) if (m != null) Destroy(m);
            meshes.Clear();
            instBuf?.Release(); instBuf = null;
            stateBuf?.Release(); stateBuf = null;
            if (taa.isCreated) taa.Dispose();
            if (mats.IsCreated) mats.Dispose();
            Status = ""; VerifyStatus = "";
            Log.Info("미러 그리기 끝");
        }

        void OnDestroy()
        {
            if (inst == this) { Shutdown(); inst = null; }
        }
    }
}
