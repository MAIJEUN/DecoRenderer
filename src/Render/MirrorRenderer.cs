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
    /// 미러 그리기.
    /// 1c: 원래 렌더러는 화면에만 끄고(forceRenderingOff) 같은 장식을 GPU 경로로 그린다.
    /// 1d: 카메라에 따라 바뀌는 위치·회전·크기는 컴퓨트가 계산한다.
    /// 1e: 장식 상태는 GPU의 고정값 표 + 구간 표로 둔다. 이동 이벤트는 대상마다 트윈을 만드는 대신
    ///     이벤트당 탐침 트윈 하나와 구간 기록으로 실행한다(MirrorEvents.cs). 매 프레임 CPU 일은 탐침 값 업로드와 디스패치뿐이다.
    ///     상태 비교를 켜고 시작하면 원래 실행도 그대로 두고(이동 이벤트·장식 갱신), 원래가 만든 C# 상태와 GPU 결과를 비교한다.
    /// 1g: 맵 단위 자동 판정(맡을 장식이 적거나 다른 모드가 장식을 패치하면 원래 경로), 곡 중에 멈추면 진행 중인 구간을 원래 트윈으로 넘겨 이어 가기,
    ///     매 프레임 경로 할당 0(이 게임의 Mono(Boehm GC)는 GC.GetAllocatedBytesForCurrentThread가 늘 0이라 잴 수 없어, 코드에서 new·LINQ·람다·문자열을 뺐다).
    /// 상태 비교 모드에서는 Ctrl+F9로 원래/우리 그림을 바꿔 볼 수 있고, Ctrl+F11로 같은 프레임 화면 비교를 한다(MirrorFrameDiff.cs).
    /// </summary>
    [DefaultExecutionOrder(32000)]
    internal sealed partial class MirrorRenderer : MonoBehaviour
    {
        static MirrorRenderer inst;
        public static bool Running => inst != null;
        public static bool ShowOurs = true;
        public static string VerifyStatus = "";
        /// <summary>설정 창이 그릴 때만 만든다(곡 중 문자열 할당을 피함).</summary>
        public static string Status => inst != null ? inst.StatusText() : "";
        /// <summary>DiagHitch용: 마지막 프레임의 미러 LateUpdate 시간(ms). 미러가 없으면 0.</summary>
        public static double LastTickMs;

        /// <summary>조사용(MCP invoke): 조각 렌더러를 켜고 끈다. 원래 렌더러는 그대로 꺼 둔다.</summary>
        public static string DiagPieces(bool on)
        {
            if (inst == null) return "미러 없음";
            int k = 0;
            foreach (var po in inst.pool) if (po.mr != null && po.go.activeSelf) { po.mr.enabled = on; k++; }
            return $"조각 {k}개 {(on ? "켬" : "끔")}";
        }

        static string diagVisLast = "";
        static bool diagVisPending;

        /// <summary>
        /// 조사용(MCP invoke): GPU 결과 버퍼를 비동기로 읽어, 보이는(보임 플래그·알파 > 0) 장식 목록을 파일로 남긴다.
        /// 같은 곡 시간에 두 세션의 목록을 비교해 빠진 장식을 찾는다. 부를 때마다 직전 결과를 돌려준다.
        /// </summary>
        public static string DiagVisible(string path)
        {
            if (inst == null) return "미러 없음";
            if (diagVisPending) return "읽는 중";
            var m = inst;
            float song = scrConductor.instance != null ? (float)scrConductor.instance.songposition_minusi : -1f;
            diagVisPending = true;
            AsyncGPUReadback.Request(m.instBuf, req =>
            {
                diagVisPending = false;
                if (inst != m || req.hasError) { diagVisLast = "읽기 실패"; return; }
                var data = req.GetData<DecoInst>();
                var sb = new System.Text.StringBuilder();
                int vis = 0;
                for (int k = 0; k < m.n && k < data.Length; k++)
                {
                    var d = data[k];
                    if ((d.flags & DecoInst.Visible) == 0u || d.color.w <= 0f) continue;
                    vis++;
                    sb.Append(k).Append('\t').Append(m.decos[k] != null ? m.decos[k].name : "-").Append('\t')
                      .Append(d.origin.x.ToString("0.0")).Append(',').Append(d.origin.y.ToString("0.0")).Append('\t')
                      .Append(d.color.w.ToString("0.00")).Append('\t').Append(d.uvRect.ToString("0.000")).Append('\n');
                }
                try { System.IO.File.WriteAllText(path, $"# 곡 {song:0.00}초, 보임 {vis}/{m.n}\n" + sb); } catch (System.Exception e) { diagVisLast = "쓰기 실패: " + e.Message; return; }
                diagVisLast = $"곡 {song:0.00}초 보임 {vis}/{m.n} → {path}";
            });
            return diagVisLast;
        }

        /// <summary>조사용(MCP invoke): 맡은 원래 렌더러의 forceRenderingOff를 바꾼다(true = 원래 렌더러도 그림).</summary>
        public static string DiagOriginals(bool show)
        {
            if (inst == null) return "미러 없음";
            foreach (var sr in inst.hidden) if (sr != null) sr.forceRenderingOff = !show;
            return $"원래 렌더러 {inst.hidden.Count}개 {(show ? "보임" : "숨김")}";
        }

        /// <summary>조사용(MCP invoke): 조각마다 장식 수·텍스처·크기.</summary>
        public static string DiagPieceInfo(int max)
        {
            if (inst == null) return "미러 없음";
            var sb = new System.Text.StringBuilder();
            long px = 0;
            for (int i = 0; i < inst.pieces.Count; i++)
            {
                var p = inst.pieces[i];
                if (p.tex != null) px += (long)p.tex.width * p.tex.height;
                for (int t = 0; t < p.texCount; t++) { var tx = inst.ptex[p.texStart + t]; if (tx != null) px += (long)tx.width * tx.height; }
                if (i < max) sb.Append($"#{i} 장식 {p.count} 텍스처 {p.texCount}장 단독 {(p.key & SingleFlag) != 0} 텍스처 '{(p.tex != null ? p.tex.name : "-")}' {(p.tex != null ? p.tex.width + "x" + p.tex.height + " mip" + p.tex.mipmapCount + " " + p.tex.filterMode : "")} 마스크 {p.mask}\n");
            }
            sb.Insert(0, $"조각 {inst.pieces.Count}, 텍스처 픽셀 합 {px / 1000000}M\n");
            return sb.ToString();
        }
        /// <summary>조사용(MCP invoke): 조각 하나에 원본 텍스처를 최대 N장 붙이면(쪽 배열 없이) 지금 보이는 상태로 조각이 몇 개 나오는지. 공백으로 구분한 N 목록.</summary>
        public static string DiagMultiEstimate(string ns)
        {
            if (inst == null) return "미러 없음";
            var m = inst;
            var sb = new System.Text.StringBuilder($"지금 조각 {m.pieces.Count}");
            var segs = m.plan.Sort.Segments;
            var set = new HashSet<int>();
            foreach (var tok in ns.Split(' '))
            {
                int N = int.Parse(tok);
                int count = 0, segIdx = 0, segEnd = segs.Count > 0 ? segs[0].count : 0, visible = 0;
                byte curMask = 255;
                bool open = false;
                set.Clear();
                for (int k = 0; k < m.n; k++)
                {
                    bool segStart = k == 0;
                    while (k >= segEnd && segIdx + 1 < segs.Count) { segIdx++; segEnd = segs[segIdx].start + segs[segIdx].count; segStart = true; }
                    if (segStart) { open = false; set.Clear(); }
                    if (!m.vis[k]) { if (!open) { open = true; count++; } continue; }
                    visible++;
                    int id = m.cache[k].tex != null ? m.cache[k].tex.GetInstanceID() : 0;
                    if (open && set.Count == 0) { curMask = m.maskMode[k]; set.Add(id); continue; }   // 보이지 않는 장식만 있던 조각에 이어 붙임
                    if (!open || m.maskMode[k] != curMask || (!set.Contains(id) && set.Count >= N))
                    {
                        count++; open = true; set.Clear(); curMask = m.maskMode[k];
                    }
                    set.Add(id);
                }
                sb.Append($", N={N}: {count}");
            }
            return sb.ToString();
        }

        /// <summary>조사용(MCP invoke): 지금 보이는 맡은 장식의 스프라이트 메시가 사각형보다 얼마나 작은지(Tight 메시). 원래는 메시만 칠하고 우리는 사각형 전체를 칠한다.</summary>
        public static string DiagTight()
        {
            if (inst == null) return "미러 없음";
            var m = inst;
            int vis = 0, tight = 0;
            double rectArea = 0, meshArea = 0, bigRect = 0, bigMesh = 0;
            var seen = new Dictionary<int, double>();
            for (int k = 0; k < m.n; k++)
            {
                if (!m.vis[k]) continue;
                var sp = m.cache[k].sprite;
                if (sp == null) continue;
                vis++;
                int id = sp.GetInstanceID();
                if (!seen.TryGetValue(id, out double ratio))
                {
                    var v = sp.vertices; var t = sp.triangles;
                    double a = 0;
                    for (int i = 0; i + 2 < t.Length; i += 3)
                    {
                        Vector2 p0 = v[t[i]], p1 = v[t[i + 1]], p2 = v[t[i + 2]];
                        a += Mathf.Abs((p1.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p1.y - p0.y)) * 0.5;
                    }
                    double r = (double)sp.rect.width * sp.rect.height / (sp.pixelsPerUnit * sp.pixelsPerUnit);
                    ratio = r > 0 ? a / r : 1;
                    seen[id] = ratio;
                }
                if (ratio < 0.999) tight++;
                // 화면에서의 크기 대신 원본 픽셀 크기로 가중(큰 이미지가 칠하는 양이 많다)
                double area = (double)sp.rect.width * sp.rect.height;
                rectArea += area; meshArea += area * ratio;
                if (sp.rect.width * sp.rect.height > 2048 * 2048) { bigRect += area; bigMesh += area * ratio; }
            }
            return $"보이는 맡은 장식 {vis}, 사각형보다 작은 메시 {tight}, 스프라이트 {seen.Count}종, 픽셀 가중 메시/사각형 {(rectArea > 0 ? meshArea / rectArea : 1):P1}, 큰 이미지(2048²+) {(bigRect > 0 ? bigMesh / bigRect : 1):P1}";
        }

        /// <summary>마지막 판에서 미러를 시작하지 않은 이유(자동 판정 등). 시작했으면 빈 문자열.</summary>
        public static string SkipReason = "";

        const long SingleFlag = 1L << 40;
        const int TR = Tr.Count;

        struct Piece { public long key; public int start, count, seg; public Texture tex; public Vector4 texel; public byte mask; public int texStart, texCount; }
        /// <summary>2c: 조각 하나에 붙이는 원본 텍스처 수. 셰이더 DECO_SLOTS와 같아야 한다.</summary>
        const int Slots = 16;
        static readonly int[] idSlotTex = MakeSlotIds();
        static readonly int idSlotTexels = Shader.PropertyToID("_DecoTexels");
        static int[] MakeSlotIds() { var a = new int[Slots]; for (int i = 0; i < Slots; i++) a[i] = Shader.PropertyToID("_DecoT" + i); return a; }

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
            public uint wrap;   // DecoInst.WrapU/WrapV: 원본 텍스처의 감싸기 상태
        }

        static readonly int idRepeatX = Shader.PropertyToID("RepeatX"), idRepeatY = Shader.PropertyToID("RepeatY"),
            idStencilComp = Shader.PropertyToID("_StencilComp"), idStencilRef = Shader.PropertyToID("_StencilRef");
        byte[] maskMode;   // 장식별 마스크 대상 종류(0 없음, 1 안쪽, 2 바깥). 곡 중에 바뀌는 장식은 맡지 않는다.

        struct ReadMatrices : IJobParallelForTransform
        {
            [WriteOnly] public NativeArray<Matrix4x4> m;
            public void Execute(int i, TransformAccess t) { m[i] = t.localToWorldMatrix; }
        }

        static AccessTools.FieldRef<scrDecoration, Color> colorRef;
        static AccessTools.FieldRef<scrDecoration, bool> enabledRef;

        Plan plan;
        int n;
        bool verifyMode, shutDown;
        ComputeBuffer instBuf, staticBuf, trackBuf, probeBuf, trackPatchBuf, staticPatchBuf;
        DecoStatic[] stat;
        TrackCell[] trk;        // 구간 표의 CPU 거울
        int[] probeOf;          // 칸마다 탐침 번호, 없으면 -1 (trk[].probe와 같음)
        bool[] exactEnd;        // 끝날 때 끝값을 그대로 쓰는 속성인지 (OnComplete가 목표값을 넣는 트윈)
        bool[] vis;
        SpriteRenderer[] srs;
        scrVisualDecoration[] decos;
        Cache[] cache;
        Matrix4x4[] crel;      // 스프라이트 렌더러 → childTransform (자식의 로컬 회전·크기 포함)
        float[] zs;
        int[] plannedOrder;
        bool[] staticDirtyFlag, trackDirtyFlag;
        readonly List<int> staticDirty = new List<int>(), trackDirty = new List<int>();
        TrackPatch[] tpatch = new TrackPatch[0];
        StaticPatch[] spatch = new StaticPatch[0];
        bool piecesDirty;
        readonly Dictionary<scrVisualDecoration, int> index = new Dictionary<scrVisualDecoration, int>();
        List<scrDecoration> keep;
        readonly List<Piece> pieces = new List<Piece>(), prev = new List<Piece>();
        readonly List<Texture> ptex = new List<Texture>(), prevTex = new List<Texture>();   // 2c: 조각마다 붙인 텍스처(texStart부터 texCount장)
        readonly Vector4[] slotTexels = new Vector4[Slots];
        int slotCap = Slots;
        bool multi;   // 2c: 조각마다 원본 텍스처 여러 장 (쪽 배열 안 씀)
        readonly List<PieceObj> pool = new List<PieceObj>();
        readonly Dictionary<int, Mesh> meshes = new Dictionary<int, Mesh>();
        readonly List<SpriteRenderer> hidden = new List<SpriteRenderer>();
        bool linear;
        int assigns, frames, validCheck, depthMoved, patchedTracks, patchedStatics, fullUploads;
        double msSum, msAvg, evAvg, finAvg, msMax, msMaxShown;
        long evTicks, finTicks;   // 이동 이벤트 처리·탐침 끝 처리에 쓴 시간(Tick 밖에서 일어남)
        bool failed;   // DOTween 콜백 안에서 난 오류: 다음 LateUpdate에서 원래 경로로 돌린다

        static readonly int idStatic = Shader.PropertyToID("_Static"), idTrack = Shader.PropertyToID("_Track"), idProbe = Shader.PropertyToID("_Probe"),
            idDecoOut = Shader.PropertyToID("_DecoOut"), idDecoCount = Shader.PropertyToID("_DecoCount"), idLinear = Shader.PropertyToID("_Linear"),
            idAspect = Shader.PropertyToID("_Aspect"), idCam = Shader.PropertyToID("_Cam"), idInvVP = Shader.PropertyToID("_InvVP"),
            idTrackRW = Shader.PropertyToID("_TrackRW"), idTrackPatch = Shader.PropertyToID("_TrackPatch"), idPatchCount = Shader.PropertyToID("_PatchCount"),
            idStaticRW = Shader.PropertyToID("_StaticRW"), idStaticPatch = Shader.PropertyToID("_StaticPatch");
        readonly Stopwatch sw = new Stopwatch();
        int kEval, kPatchT, kPatchS;

        // 상태 비교
        DecoState[] states;
        TransformAccessArray taa;
        NativeArray<Matrix4x4> mats;
        bool jobOk = true;
        DecoInst[] refInst, gpuRef;
        bool readbackPending;
        int verifyFrames;

        /// <summary>판 중 장식 갱신에서 맡은 장식을 빼는지. 상태 비교 모드에서는 원래 갱신을 그대로 둔다.</summary>
        static bool SkipActive => inst != null && !inst.verifyMode && inst.keep != null;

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
            PatchEvents(h);
        }

        static void SwapPrefix(scrDecorationManager __instance, out List<scrDecoration> __state)
        {
            __state = null;
            if (!SkipActive || __instance != inst.plan.Manager) return;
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
            if (inst != null && inst.index.TryGetValue(__instance, out int k)) inst.MarkStatic(k);
        }

        public static void Start(Plan p)
        {
            Stop();
            SkipReason = "";
            if (p == null || !p.Valid) { SkipReason = "계획 없음"; return; }
            SkipReason = p.Refuse(Mod.Settings.MirrorMinOwned) ?? "";   // 설정 창에서 기준을 바꿀 수 있으므로 지금 값으로 다시 본다
            if (SkipReason.Length > 0)
            {
                Log.Info($"미러 그리기 안 함(자동 판정): {SkipReason}, 원래 경로로 둠");
                return;
            }
            var staleSw = Stopwatch.StartNew();
            var stale = p.Stale();
            double staleMs = staleSw.Elapsed.TotalMilliseconds;
            if (staleMs > 10) Log.Info($"미러: 계획 이후 바뀜 검사 {staleMs:0}ms");
            if (stale != null)
            {
                p.Expired = true;
                SkipReason = "계획 이후 바뀜";
                Log.Info($"미러 그리기 안 함: 계획을 만든 뒤 장식 상태가 바뀜({stale}). 이번 판은 원래 경로, 다음 판 준비 때 계획을 다시 만듦");
                return;
            }
            if (!Mod.Patched) { Log.Error("미러 그리기: 패치가 실패해 시작하지 않음"); return; }
            if (!ShaderBundle.Load()) { Log.Error("미러 그리기: " + ShaderBundle.Error); return; }
            if (Mod.Settings.MultiTex) p.DisposeAtlas();   // 쪽 배열을 쓰지 않으면 VRAM에서 내린다
            else p.EnsureAtlas();
            var go = new GameObject("DecoRenderer.Mirror");
            inst = go.AddComponent<MirrorRenderer>();
            try { inst.Init(p); }
            catch (System.Exception e) { Log.Error("미러 그리기 시작 실패", e); SkipReason = "시작 실패"; Stop(); }
        }

        /// <summary>
        /// 미러를 멈추고 원래 경로로 돌린다. handOff면 진행 중인 이동을 원래 트윈으로 넘겨 이어 간다(단독 모드).
        /// 재시작·맵 나가기·에디터 복귀처럼 게임이 장식을 다시 맞추는 때에는 넘기지 않는다(넘기면 새 판에 지난 판의 이동이 남는다).
        /// </summary>
        public static void Stop(string reason = null, bool handOff = true)
        {
            if (inst == null) return;
            var go = inst.gameObject;
            var m = inst;
            inst = null;
            if (reason != null) Log.Info("미러 그리기 멈춤: " + reason + " → 원래 경로");
            m.Shutdown(handOff);
            LastTickMs = 0;
            Destroy(go);
        }

        public static void Toggle()
        {
            if (inst == null) return;
            if (!inst.verifyMode) { Log.Info("원래 그림 보기는 상태 비교 모드에서만 됩니다(1e부터 원래 이동 이벤트를 실행하지 않음)."); return; }
            ShowOurs = !ShowOurs;
            inst.ApplyShow();
        }

        void Init(Plan p)
        {
            var initSw = Stopwatch.StartNew();
            plan = p;
            verifyMode = Mod.Settings.Verify;
            multi = Mod.Settings.MultiTex;
            slotCap = Mathf.Clamp(Mod.Settings.MultiTexSlots, 1, Slots);
            if (!verifyMode) ShowOurs = true;
            n = p.Sort.DrawOrder.Count;
            int cap = Mathf.Max(1, n);
            instBuf = new ComputeBuffer(cap, DecoInst.Stride, ComputeBufferType.Structured);
            staticBuf = new ComputeBuffer(cap, DecoStatic.Stride, ComputeBufferType.Structured);
            trackBuf = new ComputeBuffer(cap * TR, 16, ComputeBufferType.Structured);
            probeBuf = new ComputeBuffer(probeT.Length, 4, ComputeBufferType.Structured);
            var cs = ShaderBundle.Eval;
            kEval = cs.FindKernel("EvalTracks");
            kPatchT = cs.FindKernel("PatchTracks");
            kPatchS = cs.FindKernel("PatchStatics");
            linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            stat = new DecoStatic[n];
            trk = new TrackCell[n * TR];
            probeOf = new int[n * TR];
            exactEnd = new bool[n * TR];
            trackDirtyFlag = new bool[n * TR];
            vis = new bool[n];
            srs = new SpriteRenderer[n];
            decos = new scrVisualDecoration[n];
            cache = new Cache[n];
            crel = new Matrix4x4[n];
            zs = new float[n];
            plannedOrder = new int[n];
            maskMode = new byte[n];
            staticDirtyFlag = new bool[n];
            var trs = new Transform[n];
            var ownedSet = new HashSet<scrDecoration>();
            for (int i = 0; i < probeOf.Length; i++) probeOf[i] = -1;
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
                maskMode[k] = (byte)(sr.maskInteraction == SpriteMaskInteraction.VisibleInsideMask ? 1 : sr.maskInteraction == SpriteMaskInteraction.VisibleOutsideMask ? 2 : 0);
                // 스프라이트 렌더러에서 childTransform까지 로컬 변환을 곱한다(역행렬을 쓰지 않아 크기 0이어도 된다).
                var m = Matrix4x4.identity;
                for (var t = sr.transform; t != null && t != v.childTransform; t = t.parent)
                    m = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * m;
                var ct = v.childTransform;
                crel[k] = Matrix4x4.TRS(Vector3.zero, ct.localRotation, ct.localScale) * m;
                int b = k * TR;
                for (int tr = 0; tr < TR; tr++) { float val = ReadCs(v, tr); trk[b + tr] = new TrackCell(val, 0f, val, -1); }
                ReadStatic(k);
            }
            double tRead = initSw.Elapsed.TotalMilliseconds;
            trackBuf.SetData(trk);
            staticBuf.SetData(stat);
            keep = new List<scrDecoration>();
            foreach (var d in p.Manager.allDecorations) if (!ownedSet.Contains(d)) keep.Add(d);
            if (verifyMode)
            {
                states = new DecoState[n];
                taa = new TransformAccessArray(trs);
                mats = new NativeArray<Matrix4x4>(n, Allocator.Persistent);
                try { IJobParallelForTransformExtensions.EarlyJobInit<ReadMatrices>(); }
                catch (System.Exception e) { jobOk = false; Log.Error("미러: 잡 준비 실패, 메인 스레드로 읽음", e); }
                refInst = new DecoInst[n];
                gpuRef = new DecoInst[n];
            }
            CameraCapture.Capture();
            BuildPieces();
            piecesDirty = false;
            if (staticDirty.Count > 0)   // 2c: 조각 나누기가 정한 텍스처 자리 번호를 올린다
            {
                staticBuf.SetData(stat);
                foreach (int k in staticDirty) staticDirtyFlag[k] = false;
                staticDirty.Clear();
            }
            double tPieces = initSw.Elapsed.TotalMilliseconds;
            Assign();
            ApplyShow();
            CollectRealTweens();
            Log.Info($"미러 그리기 시작(1g): 장식 {n}, 구간 {p.Sort.Segments.Count}, 조각 {pieces.Count}, 이어받은 원래 트윈 {realTweens.Count}, 모드 {(verifyMode ? "상태 비교(원래 실행도 함)" : "단독")}, 색 공간 {QualitySettings.activeColorSpace}, 준비 {initSw.Elapsed.TotalMilliseconds:0}ms (장식 상태 읽기 {tRead:0}, 조각 나누기까지 {tPieces - tRead:0}, 붙이기·숨기기·트윈 {initSw.Elapsed.TotalMilliseconds - tPieces:0})");
        }

        void ApplyShow() => SetShow(ShowOurs);

        void SetShow(bool ours)
        {
            foreach (var sr in hidden) if (sr != null) sr.forceRenderingOff = ours;
            foreach (var po in pool) if (po.mr != null) po.mr.enabled = ours && po.go.activeSelf;
        }

        void LateUpdate()
        {
            try { Tick(); }
            catch (System.Exception e)
            {
                Log.Error("미러 그리기 오류", e);
                if (inst == this) Stop("오류");
                return;
            }
        }

        void Tick()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.F9)) Toggle();
            if (ctrl && Input.GetKeyDown(KeyCode.F11)) Log.Info("[화면 비교] " + RequestFrameDiff(1, 0f));
            if (failed) { Stop("탐침 처리 오류"); return; }
            if (plan == null || (++validCheck % 30 == 0 && !plan.Valid)) { Stop("장식 목록이 바뀜"); return; }
            sw.Restart();
            if (realTweens.Count > 0) FollowRealTweens();
            ProcessDirty();
            if (piecesDirty)
            {
                piecesDirty = false;
                BuildPieces();
                if (!SamePieces()) Assign();
            }
            var cs = ShaderBundle.Eval;
            FlushPatches(cs);
            if (probeBuf.count < probeT.Length)
            {
                probeBuf.Release();
                probeBuf = new ComputeBuffer(probeT.Length, 4, ComputeBufferType.Structured);
            }
            if (slotHigh > 0) probeBuf.SetData(probeT, 0, 0, slotHigh);
            cs.SetBuffer(kEval, idStatic, staticBuf);
            cs.SetBuffer(kEval, idTrack, trackBuf);
            cs.SetBuffer(kEval, idProbe, probeBuf);
            cs.SetBuffer(kEval, idDecoOut, instBuf);
            cs.SetInt(idDecoCount, n);
            cs.SetInt(idLinear, linear ? 1 : 0);
            cs.SetFloat(idAspect, (float)Screen.height / (float)Screen.width);
            cs.SetVector(idCam, CameraCapture.Cam);
            cs.SetMatrix(idInvVP, CameraCapture.InvVP);
            cs.Dispatch(kEval, (n + 63) / 64, 1, 1);
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            LastTickMs = ms;
            msSum += ms;
            if (ms > msMax) msMax = ms;
            if (verifyMode && Mod.Settings.Verify && ++verifyFrames >= 60 && !readbackPending) { verifyFrames = 0; Verify(); }
            if (++frames >= 120)
            {
                double toMs = 1000.0 / Stopwatch.Frequency / frames;
                msAvg = msSum / frames; evAvg = evTicks * toMs; finAvg = finTicks * toMs; msMaxShown = msMax;
                frames = 0; msSum = 0; msMax = 0; evTicks = 0; finTicks = 0;
            }
        }

        string StatusText() => $"미러(1g): 장식 {n}, 조각 {pieces.Count}, 재배정 {assigns}회, 프레임당 {msAvg:0.00}ms(최대 {msMaxShown:0.00}, 이벤트 {evAvg:0.00}, 탐침 끝 {finAvg:0.00}), "
                    + $"이벤트 {events}회(대상 {eventTargets}), 탐침 {LiveSlots()}개, 원래 트윈 따라감 {realTweens.Count}/끝냄 {realKilled}, 구간 칸 고침 {patchedTracks}/전체 올림 {fullUploads}, 고정값 고침 {patchedStatics}, 깊이 바뀜 {depthMoved}, "
                    + $"모드 {(verifyMode ? "상태 비교" : "단독")}, 보기 {(ShowOurs ? "우리 그림" : "원래 그림")}";

        // ---- 고정값 ----
        void MarkStatic(int k)
        {
            if (staticDirtyFlag[k]) return;
            staticDirtyFlag[k] = true;
            staticDirty.Add(k);
        }

        void MarkTrack(int idx)
        {
            if (trackDirtyFlag[idx]) return;
            trackDirtyFlag[idx] = true;
            trackDirty.Add(idx);
        }

        // 스프라이트·보임·깊이·크기 배율 등을 바꾸는 호출이 있었던 장식만 다시 읽는다.
        void ProcessDirty()
        {
            for (int i = 0; i < staticDirty.Count; i++)
            {
                int k = staticDirty[i];
                ReadStatic(k);
                var sr = srs[k];
                if (sr != null && sr.sortingOrder != plannedOrder[k]) { plannedOrder[k] = sr.sortingOrder; depthMoved++; }   // 정렬 구간 옮기기는 1f
            }
            // staticDirty는 FlushPatches가 올린 뒤 비운다.
        }

        void ReadStatic(int k)
        {
            var v = decos[k];
            var sr = srs[k];
            ref var c = ref cache[k];
            long oldKey = c.key;
            var sp = sr != null ? sr.sprite : null;
            if (sp == null) c.sprite = null;
            else if (!ReferenceEquals(c.sprite, sp)) Refresh(k, sp);
            bool visible = v != null && c.sprite != null && enabledRef(v);
            if (visible != vis[k] || (visible && c.key != oldKey)) piecesDirty = true;
            vis[k] = visible;
            ref var s = ref stat[k];
            s.lo = c.lo; s.ax = c.ax; s.ay = c.ay;
            s.uvRect = c.uvRect;
            s.z = zs[k];
            if (v == null) { s.flags = 0; return; }
            s.tsm = v.trueScaleMultiplier;
            s.tex = v.textureScaleMultiplier;
            s.cropped = v.croppedPivotOffset;
            s.startRot = v.startRot;
            var par = v.parallax;
            s.flags = (visible ? DecoInst.Visible : 0u) | (v.smoothing ? 0u : DecoInst.Point) | (c.page << 8) | c.wrap
                | (v.lockScale ? DecoState.LockScale : 0u) | (v.lockRotation ? DecoState.LockRot : 0u)
                | (par != null && par.clampToScreen ? DecoState.Clamp : 0u)
                | (v.placementType == DecPlacementType.CameraAspect ? DecoStatic.Aspect : 0u);
        }

        void FlushPatches(ComputeShader cs)
        {
            if (trackDirty.Count > 0)
            {
                int cnt = trackDirty.Count;
                if (cnt * 4 > trk.Length) { trackBuf.SetData(trk); fullUploads++; }
                else
                {
                    if (tpatch.Length < cnt) tpatch = new TrackPatch[NextPow2(cnt)];
                    for (int i = 0; i < cnt; i++) { int idx = trackDirty[i]; tpatch[i].idx = (uint)idx; tpatch[i].v = trk[idx]; }
                    EnsureBuf(ref trackPatchBuf, tpatch.Length, TrackPatch.Stride);
                    trackPatchBuf.SetData(tpatch, 0, 0, cnt);
                    cs.SetBuffer(kPatchT, idTrackRW, trackBuf);
                    cs.SetBuffer(kPatchT, idTrackPatch, trackPatchBuf);
                    cs.SetInt(idPatchCount, cnt);
                    cs.Dispatch(kPatchT, (cnt + 63) / 64, 1, 1);
                    patchedTracks += cnt;
                }
                for (int i = 0; i < cnt; i++) trackDirtyFlag[trackDirty[i]] = false;
                trackDirty.Clear();
            }
            if (staticDirty.Count > 0)
            {
                int cnt = staticDirty.Count;
                if (cnt * 4 > n) staticBuf.SetData(stat);
                else
                {
                    if (spatch.Length < cnt) spatch = new StaticPatch[NextPow2(cnt)];
                    for (int i = 0; i < cnt; i++) { int k = staticDirty[i]; spatch[i].idx = (uint)k; spatch[i].s = stat[k]; }
                    EnsureBuf(ref staticPatchBuf, spatch.Length, StaticPatch.Stride);
                    staticPatchBuf.SetData(spatch, 0, 0, cnt);
                    cs.SetBuffer(kPatchS, idStaticRW, staticBuf);
                    cs.SetBuffer(kPatchS, idStaticPatch, staticPatchBuf);
                    cs.SetInt(idPatchCount, cnt);
                    cs.Dispatch(kPatchS, (cnt + 63) / 64, 1, 1);
                }
                patchedStatics += cnt;
                for (int i = 0; i < cnt; i++) staticDirtyFlag[staticDirty[i]] = false;
                staticDirty.Clear();
            }
        }

        static int NextPow2(int x) { int s = 64; while (s < x) s <<= 1; return s; }

        static void EnsureBuf(ref ComputeBuffer b, int count, int stride)
        {
            if (b != null && b.count >= count) return;
            b?.Release();
            b = new ComputeBuffer(count, stride, ComputeBufferType.Structured);
        }

        // 스프라이트가 바뀌었을 때만: 텍스처 자리(쪽 배열/원본), UV, childTransform 공간의 사각형
        void Refresh(int k, Sprite sp)
        {
            ref var c = ref cache[k];
            c.sprite = sp;
            var tex = sp.texture;
            var atlas = multi ? null : plan.Atlas;
            Vector4 uvBase;
            // 2c: page는 조각 안의 텍스처 자리 번호(BuildPieces가 정함). 같은 텍스처면 자리를 그대로 둔다(조각을 다시 나누지 않을 수 있다).
            c.page = multi && ReferenceEquals(c.tex, tex) ? c.page : 0u;
            c.tex = tex;
            // GPU가 이 텍스처를 감싸서 읽는 축(반복 타일이 쓰는 이미지면 게임이 Repeat로 둔다). 쪽 배열은 감쌀 수 없어 원본 텍스처로 그린다.
            c.wrap = (tex.wrapModeU == TextureWrapMode.Repeat ? DecoInst.WrapU : 0u) | (tex.wrapModeV == TextureWrapMode.Repeat ? DecoInst.WrapV : 0u);
            if (c.wrap == 0u && atlas != null && atlas.TryGet(tex, out var slot))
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
            var sr = srs[k];
            // Sprites/Tile: 사각형은 그대로, uv에 반복을 곱한다(TileProbe로 확인). 반복은 재질에 들어간 값을 그대로 쓴다.
            var mat = sr.sharedMaterial;
            if (mat != null && mat.HasProperty(idRepeatX))
            {
                float rx = mat.GetFloat(idRepeatX), ry = mat.GetFloat(idRepeatY);
                if (rx != 1f || ry != 1f) c.uvRect = new Vector4(c.uvRect.x * rx, c.uvRect.y * ry, c.uvRect.z * rx, c.uvRect.w * ry);
            }
            float ppu = sp.pixelsPerUnit;
            var rect = sp.rect; var piv = sp.pivot;
            float sx = sr.flipX ? -1f : 1f, sy = sr.flipY ? -1f : 1f;
            var m = crel[k];
            Vector3 lo = m.MultiplyPoint3x4(new Vector3(-piv.x / ppu * sx, -piv.y / ppu * sy, 0f));
            Vector3 ax = m.MultiplyVector(new Vector3(rect.width / ppu * sx, 0f, 0f));
            Vector3 ay = m.MultiplyVector(new Vector3(0f, rect.height / ppu * sy, 0f));
            c.lo = new Vector2(lo.x, lo.y); c.ax = new Vector2(ax.x, ax.y); c.ay = new Vector2(ay.x, ay.y);
        }

        // ---- 상태 비교 (설계 6장 1): 원래 실행이 만든 C# 상태로 CPU 식 계산 = 실제 행렬? GPU(구간) 결과 = CPU 식? ----
        // 1d 방식으로 C# 상태 필드를 읽는다. 비교할 때만 쓴다.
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
            double deg = (double)(v.startRot + v.rotAngle);
            st.rot = (float)(deg - 360.0 * System.Math.Round(deg / 360.0));
            st.z = zs[k];
            var col = colorRef(v);   // 장식이 spriteRenderer.color에 넣는 값 (ApplyColor)
            if (linear) col = new Color(Mathf.GammaToLinearSpace(col.r), Mathf.GammaToLinearSpace(col.g), Mathf.GammaToLinearSpace(col.b), col.a);
            st.color = new Vector4(col.r, col.g, col.b, col.a);
            st.uvRect = c.uvRect;
            st.lo = c.lo; st.ax = c.ax; st.ay = c.ay;
            st.flags = DecoInst.Visible | (v.smoothing ? 0u : DecoInst.Point) | (c.page << 8) | c.wrap
                | (v.lockScale ? DecoState.LockScale : 0u) | (v.lockRotation ? DecoState.LockRot : 0u) | (par.clampToScreen ? DecoState.Clamp : 0u);
        }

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

        static float ColErr(in DecoInst a, in DecoInst b)
        {
            var d = a.color - b.color;
            return Mathf.Max(Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y)), Mathf.Max(Mathf.Abs(d.z), Mathf.Abs(d.w)));
        }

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
                var v = decos[k];
                if (!vis[k] || v == null) { states[k] = default; refInst[k] = default; continue; }
                WriteState(k, v, ref cache[k], ref states[k]);
                EvalCpu(states[k], cam, invVP, out refInst[k]);
                if (states[k].color.w <= 0f) continue;
                var sp = cache[k].sprite;
                if (sp == null) continue;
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

            // 2) GPU(구간·탐침) 결과 vs 원래 실행이 만든 C# 상태로 계산한 값: 같은 프레임 버퍼를 비동기로 읽는다
            System.Array.Copy(refInst, gpuRef, n);
            readbackPending = true;
            AsyncGPUReadback.Request(instBuf, req =>
            {
                readbackPending = false;
                if (inst != this || req.hasError) return;
                var data = req.GetData<DecoInst>();
                int cmp = 0, gbad = 0, cbad = 0, vbad = 0, gworst = -1, cworst = -1; float gmax = 0f, cmax = 0f;
                for (int k = 0; k < n && k < data.Length; k++)
                {
                    var rr = gpuRef[k]; var g = data[k];
                    bool rv = (rr.flags & DecoInst.Visible) != 0, gv = (g.flags & DecoInst.Visible) != 0;
                    if (rv != gv) { vbad++; continue; }
                    if (!rv) continue;
                    float ce = ColErr(rr, g);
                    if (ce > 1f / 255f) cbad++;
                    if (ce > cmax) { cmax = ce; cworst = k; }
                    if (rr.color.w <= 0f) continue;
                    // float 상대 오차로 본다: 좌표가 클수록 같은 식이어도 GPU/CPU 반올림 차이가 커진다.
                    float mag = Mathf.Max(1f, rr.origin.magnitude + rr.axisX.magnitude + rr.axisY.magnitude);
                    float e = Err(rr, g) / mag;
                    cmp++;
                    if (e > 1e-4f) gbad++;
                    if (e > gmax) { gmax = e; gworst = k; }
                }
                if (gworst >= 0 && gmax > 1e-4f) LogWorst("위치", gworst, gpuRef[gworst], data[gworst]);
                if (cworst >= 0 && cmax > 1f / 255f) LogWorst("색", cworst, gpuRef[cworst], data[cworst]);
                VerifyStatus = cpuLine + $" | GPU구간-원래(상대): 비교 {cmp}, 1e-4 넘음 {gbad}, 최대 {gmax:G3} | 색 1/255 넘음 {cbad}, 최대 {cmax:G3} | 보임 다름 {vbad}";
                Log.Info("[비교] " + VerifyStatus);
            });
        }

        void LogWorst(string what, int k, in DecoInst r, in DecoInst g)
        {
            var v = decos[k];
            string tracks = "";
            int b = k * TR;
            for (int tr = 0; tr < TR; tr++)
            {
                var t = trk[b + tr];
                tracks += $" {tr}:{(t.probe >= 0 ? $"[{t.start:G6}+{t.change:G6}*t{t.probe}={(t.probe < probeT.Length ? probeT[t.probe] : -1f):G6}]" : t.end.ToString("G6"))}";
            }
            Log.Info($"[비교] GPU {what} 가장 큰 차이 '{(v != null ? v.name : "-")}': 원래 원점 {r.origin} 축 {r.axisX}/{r.axisY} 색 {r.color}, GPU 원점 {g.origin} 축 {g.axisX}/{g.axisY} 색 {g.color}; 구간{tracks}");
        }

        // ---- 조각 ----
        void BuildPieces()
        {
            prev.Clear(); prev.AddRange(pieces);
            pieces.Clear();
            prevTex.Clear(); prevTex.AddRange(ptex);
            ptex.Clear();
            if (multi) { BuildPiecesMulti(); return; }
            var segs = plan.Sort.Segments;
            int segIdx = 0, segEnd = segs.Count > 0 ? segs[0].count : 0;
            long curKey = long.MinValue;
            byte curMask = 0;
            for (int k = 0; k < n; k++)
            {
                bool segStart = k == 0;
                while (k >= segEnd && segIdx + 1 < segs.Count) { segIdx++; segEnd = segs[segIdx].start + segs[segIdx].count; segStart = true; }
                ref var c = ref cache[k];
                if (!vis[k])
                {
                    if (segStart || curKey == long.MinValue) StartPiece(ref curKey, curKey == long.MinValue ? 0 : curKey, k, segIdx, null, Vector4.zero, curMask);
                    else Extend();
                    continue;
                }
                if (segStart || c.key != curKey || maskMode[k] != curMask) { curMask = maskMode[k]; StartPiece(ref curKey, c.key, k, segIdx, c.tex, c.texel, curMask); }
                else Extend();
            }
        }

        void StartPiece(ref long curKey, long key, int start, int seg, Texture tex, Vector4 texel, byte mask)
        {
            curKey = key;
            pieces.Add(new Piece { key = key, start = start, count = 1, seg = seg, tex = tex, texel = texel, mask = mask });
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
                if (a.key != b.key || a.start != b.start || a.count != b.count || a.seg != b.seg || a.mask != b.mask) return false;
                if (a.tex != b.tex && b.tex != null) return false;
                if (a.texCount != b.texCount) return false;
                for (int t = 0; t < b.texCount; t++) if (!ReferenceEquals(prevTex[a.texStart + t], ptex[b.texStart + t])) return false;
            }
            return true;
        }

        // 2c: 그리기 순서대로 보이는 장식을 훑어, 정렬 구간·마스크 대상이 같고 서로 다른 텍스처가 Slots장 이하인 동안 한 조각으로 묶는다.
        // 장식마다 조각 안의 텍스처 자리 번호를 c.page(플래그의 쪽 번호 자리)에 두고, 바뀐 장식만 고정값을 고친다.
        // 보이지 않는 장식은 아무 조각에나 붙는다(그리지 않음). 보이게 되면 ReadStatic이 다시 나누게 한다.
        void BuildPiecesMulti()
        {
            var segs = plan.Sort.Segments;
            int segIdx = 0, segEnd = segs.Count > 0 ? segs[0].count : 0;
            bool open = false;
            byte curMask = 0;
            for (int k = 0; k < n; k++)
            {
                bool segStart = k == 0;
                while (k >= segEnd && segIdx + 1 < segs.Count) { segIdx++; segEnd = segs[segIdx].start + segs[segIdx].count; segStart = true; }
                if (segStart) open = false;
                if (!vis[k])
                {
                    if (!open) { open = true; pieces.Add(new Piece { key = 0, start = k, count = 1, seg = segIdx, mask = curMask, texStart = ptex.Count }); }
                    else Extend();
                    continue;
                }
                ref var c = ref cache[k];
                var cur = open ? pieces[pieces.Count - 1] : default;
                int slot = -1;
                if (open)
                {
                    if (cur.texCount == 0) { cur.mask = maskMode[k]; curMask = cur.mask; }   // 보이지 않는 장식만 있던 조각: 마스크를 이 장식에 맞춘다
                    if (maskMode[k] == cur.mask)
                    {
                        for (int t = 0; t < cur.texCount; t++) if (ReferenceEquals(ptex[cur.texStart + t], c.tex)) { slot = t; break; }
                        if (slot < 0 && cur.texCount < slotCap) { ptex.Add(c.tex); slot = cur.texCount++; }
                    }
                }
                if (slot < 0)
                {
                    curMask = maskMode[k];
                    pieces.Add(new Piece { key = 0, start = k, count = 1, seg = segIdx, mask = curMask, texStart = ptex.Count, texCount = 1 });
                    ptex.Add(c.tex);
                    slot = 0;
                    open = true;
                }
                else
                {
                    cur.count++;
                    pieces[pieces.Count - 1] = cur;
                }
                if (c.page != (uint)slot)
                {
                    c.page = (uint)slot;
                    stat[k].flags = (stat[k].flags & ~(0xFFFFu << 8)) | ((uint)slot << 8);
                    MarkStatic(k);
                }
            }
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
                if (!multi && p.tex == null) for (int j = i - 1; j >= 0 && p.tex == null; j--) { p.tex = pieces[j].tex; p.key = pieces[j].key; p.texel = pieces[j].texel; }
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
                // 마스크 대상: Unity 스프라이트 마스크와 같은 비교(MaskProbe 실측). 안쪽 = 스텐실 ≥ 1, 바깥 = 스텐실 0.
                mat.SetInt(idStencilComp, p.mask == 1 ? (int)CompareFunction.LessEqual : p.mask == 2 ? (int)CompareFunction.Greater : (int)CompareFunction.Always);
                mat.SetInt(idStencilRef, p.mask != 0 ? 1 : 0);
                bool single = !multi && p.tex != null && (p.key & SingleFlag) != 0;   // 쪽 배열 모드에서 쪽 배열에 없는 텍스처: 여러 장 경로를 한 장으로 쓴다
                if (multi || single)
                {
                    mat.EnableKeyword("DECO_MULTI");
                    for (int t = 0; t < Slots; t++)
                    {
                        var tx = multi ? (t < p.texCount ? ptex[p.texStart + t] : null) : (t == 0 ? p.tex : null);
                        if (tx == null) tx = Texture2D.whiteTexture;   // 빈 자리(그리지 않음)
                        mat.SetTexture(idSlotTex[t], tx);
                        slotTexels[t] = new Vector4(1f / tx.width, 1f / tx.height, tx.width, tx.height);
                    }
                    mat.SetVectorArray(idSlotTexels, slotTexels);
                }
                else
                {
                    mat.DisableKeyword("DECO_MULTI");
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

        // 원래 경로로 돌아간다: 살아 있는 탐침을 멈춰 그 순간 값을 C# 상태에 넣고, 원래 렌더러를 켜고, 변환을 한 번 갱신한다.
        void Shutdown(bool handOff)
        {
            if (shutDown) return;
            var downSw = Stopwatch.StartNew();
            int handed = 0;
            if (handOff)
            {
                try { handed = HandOff(); }
                catch (System.Exception e) { Log.Error("진행 중인 이동 넘기기 실패", e); }
            }
            KillProbes();
            shutDown = true;
            keep = null;
            foreach (var sr in hidden) if (sr != null) sr.forceRenderingOff = false;
            hidden.Clear();
            if (decos != null && !verifyMode)
            {
                selfCall = true;
                try
                {
                    for (int k = 0; k < decos.Length; k++)
                    {
                        var v = decos[k];
                        if (v == null) continue;
                        try
                        {
                            v.SetPosition(v.pivotPosVec, v.pivotOffsetVec);   // 화면 고정·UpdatePosition(회전·크기 포함)까지
                            if (srs[k] != null) srs[k].color = colorRef(v);
                        }
                        catch { }
                    }
                }
                finally { selfCall = false; }
            }
            foreach (var po in pool) if (po.mat != null) Destroy(po.mat);
            pool.Clear();
            foreach (var m in meshes.Values) if (m != null) Destroy(m);
            meshes.Clear();
            instBuf?.Release(); instBuf = null;
            staticBuf?.Release(); staticBuf = null;
            trackBuf?.Release(); trackBuf = null;
            probeBuf?.Release(); probeBuf = null;
            trackPatchBuf?.Release(); trackPatchBuf = null;
            staticPatchBuf?.Release(); staticPatchBuf = null;
            if (taa.isCreated) taa.Dispose();
            if (mats.IsCreated) mats.Dispose();
            VerifyStatus = "";
            Log.Info($"미러 그리기 끝: 이벤트 {events}회, 대상 {eventTargets}, 넘긴 진행 중 트윈 {handed}, 정리 {downSw.Elapsed.TotalMilliseconds:0}ms");
        }

        void OnDestroy()
        {
            if (inst == this) inst = null;
            Shutdown(false);   // 씬이 내려가는 중: 장식도 사라지므로 넘기지 않는다
        }
    }
}
