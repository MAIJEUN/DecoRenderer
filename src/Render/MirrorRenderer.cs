using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Jobs;

namespace DecoRenderer
{
    /// <summary>
    /// 1c 미러 그리기(검증용). 게임 로직은 그대로 두고, 맡은 장식의 원래 렌더러는 화면에만 끈다(forceRenderingOff).
    /// 매 프레임 그 렌더러의 위치·색·이미지를 읽어 GPU 경로로 그린다. 쪽 배열·정렬 구간·조각 순서·셰이더가 원래와 같은지 곡 전체에서 본다.
    /// Ctrl+F9로 원래/우리 그림을 바꿔 볼 수 있다.
    /// </summary>
    [DefaultExecutionOrder(32000)]
    internal sealed class MirrorRenderer : MonoBehaviour
    {
        static MirrorRenderer inst;
        public static bool Running => inst != null;
        public static bool ShowOurs = true;
        public static string Status = "";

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
            public Vector3 lo, ax, ay;   // 로컬 모서리·축 (피벗·픽셀 단위·뒤집기 반영)
            public uint page;
        }

        struct ReadMatrices : IJobParallelForTransform
        {
            [WriteOnly] public NativeArray<Matrix4x4> m;
            public void Execute(int i, TransformAccess t) { m[i] = t.localToWorldMatrix; }
        }

        static AccessTools.FieldRef<scrDecoration, Color> colorRef;

        Plan plan;
        int n;
        SpriteRenderer[] srs;
        scrVisualDecoration[] decos;
        Cache[] cache;
        TransformAccessArray taa;
        NativeArray<Matrix4x4> mats;
        int validCheck;
        Transform[] trsMain;
        bool jobOk = true;
        ComputeBuffer buf;
        DecoInst[] data;
        readonly List<Piece> pieces = new List<Piece>(), prev = new List<Piece>();
        readonly List<PieceObj> pool = new List<PieceObj>();
        readonly Dictionary<int, Mesh> meshes = new Dictionary<int, Mesh>();
        readonly List<SpriteRenderer> hidden = new List<SpriteRenderer>();
        bool linear;
        int assigns, frames;
        double msSum;
        readonly Stopwatch sw = new Stopwatch();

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
            Destroy(inst.gameObject);
            inst = null;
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
            data = new DecoInst[n];
            buf = new ComputeBuffer(Mathf.Max(1, n), DecoInst.Stride, ComputeBufferType.Structured);
            linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (colorRef == null) colorRef = AccessTools.FieldRefAccess<scrDecoration, Color>("rendererColor");
            srs = new SpriteRenderer[n];
            decos = new scrVisualDecoration[n];
            cache = new Cache[n];
            var trs = new Transform[n];
            for (int k = 0; k < n; k++)
            {
                var v = p.Owned[p.Sort.DrawOrder[k]];
                decos[k] = v;
                srs[k] = v.spriteRenderer;
                trs[k] = v.spriteRenderer.transform;
                hidden.Add(v.spriteRenderer);
            }
            trsMain = trs;
            taa = new TransformAccessArray(trs);
            // 코드 생성(ILPP)을 거치지 않은 모드 어셈블리라 잡 반영 정보를 직접 준비한다. 실패하면 메인 스레드에서 읽는다.
            try { IJobParallelForTransformExtensions.EarlyJobInit<ReadMatrices>(); }
            catch (System.Exception e) { jobOk = false; Log.Error("미러: 잡 준비 실패, 메인 스레드로 읽음", e); }
            mats = new NativeArray<Matrix4x4>(n, Allocator.Persistent);
            ApplyShow();
            Log.Info($"미러 그리기 시작: 장식 {n}, 구간 {p.Sort.Segments.Count}, 색 공간 {QualitySettings.activeColorSpace}");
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
            if (jobOk)
            {
                try { new ReadMatrices { m = mats }.ScheduleReadOnly(taa, 256).Complete(); }
                catch (System.Exception e) { jobOk = false; Log.Error("미러: 잡 실패, 메인 스레드로 읽음", e); }
            }
            if (!jobOk) for (int k = 0; k < n; k++) mats[k] = trsMain[k] != null ? trsMain[k].localToWorldMatrix : Matrix4x4.zero;
            Fill();
            buf.SetData(data, 0, 0, n);
            if (!SamePieces()) Assign();
            sw.Stop();
            msSum += sw.Elapsed.TotalMilliseconds;
            if (++frames >= 120)
            {
                Status = $"미러: 장식 {n}, 조각(그리기) {pieces.Count}, 조각 재배정 {assigns}회, 프레임당 {msSum / frames:0.00}ms, 보기 {(ShowOurs ? "우리 그림" : "원래 그림")}";
                frames = 0; msSum = 0;
            }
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

                var sr = srs[k];
                Sprite sp = null;
                bool visible = sr != null && sr.enabled && (sp = sr.sprite) != null;
                ref var d = ref data[k];
                if (!visible)
                {
                    d.flags = 0;
                    if (segStart || curKey == long.MinValue) StartPiece(ref curKey, curKey == long.MinValue ? 0 : curKey, k, segIdx, null, Vector4.zero);
                    else Extend();
                    continue;
                }
                ref var c = ref cache[k];
                if (!ReferenceEquals(c.sprite, sp)) Refresh(ref c, sr, sp);
                if (segStart || c.key != curKey) StartPiece(ref curKey, c.key, k, segIdx, c.tex, c.texel);
                else Extend();

                var m = mats[k];
                Vector3 o3 = m.MultiplyPoint3x4(c.lo);
                Vector3 ax = m.MultiplyVector(c.ax);
                Vector3 ay = m.MultiplyVector(c.ay);
                d.origin = new Vector2(o3.x, o3.y); d.z = o3.z;
                d.axisX = new Vector2(ax.x, ax.y); d.axisY = new Vector2(ay.x, ay.y);
                d.uvRect = c.uvRect;
                var col = colorRef(decos[k]);   // 장식이 spriteRenderer.color에 넣는 값과 같다 (ApplyColor)
                if (linear) col = new Color(Mathf.GammaToLinearSpace(col.r), Mathf.GammaToLinearSpace(col.g), Mathf.GammaToLinearSpace(col.b), col.a);
                d.color = new Vector4(col.r, col.g, col.b, col.a);
                d.flags = DecoInst.Visible | (decos[k].smoothing ? 0u : DecoInst.Point) | (c.page << 8);
            }
        }

        // 스프라이트가 바뀌었을 때만: 텍스처 자리(쪽 배열/원본), UV, 로컬 모양
        void Refresh(ref Cache c, SpriteRenderer sr, Sprite sp)
        {
            c.sprite = sp;
            var tex = sp.texture;
            var atlas = plan.Atlas;
            Vector4 uvBase;
            c.page = 0;
            if (atlas != null && atlas.TryGet(tex, out var slot))
            {
                c.key = slot.array; uvBase = slot.uv; c.page = (uint)slot.page; c.tex = tex;
                float ps = atlas.PageSize;
                c.texel = new Vector4(1f / ps, 1f / ps, ps, ps);
            }
            else
            {
                c.key = SingleFlag | (uint)tex.GetInstanceID(); uvBase = new Vector4(0, 0, 1, 1); c.tex = tex;
                c.texel = new Vector4(1f / tex.width, 1f / tex.height, tex.width, tex.height);
            }
            var tr = sp.textureRect;
            float tw = tex.width, th = tex.height;
            c.uvRect = new Vector4(uvBase.x + uvBase.z * tr.x / tw, uvBase.y + uvBase.w * tr.y / th, uvBase.z * tr.width / tw, uvBase.w * tr.height / th);
            float ppu = sp.pixelsPerUnit;
            var rect = sp.rect; var piv = sp.pivot;
            float sx = sr.flipX ? -1f : 1f, sy = sr.flipY ? -1f : 1f;   // 장식은 뒤집기를 쓰지 않지만 스프라이트가 바뀔 때 함께 읽는다
            c.lo = new Vector3(-piv.x / ppu * sx, -piv.y / ppu * sy, 0f);
            c.ax = new Vector3(rect.width / ppu * sx, 0f, 0f);
            c.ay = new Vector3(0f, rect.height / ppu * sy, 0f);
        }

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

        // 조각 i는 재질 ID가 i번째로 작은 렌더러가 그린다. 같은 정렬 키 안에서는 재질 ID 오름차순으로 그려지기 때문이다.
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
                // 텍스처가 없는 조각(전부 안 보임)은 앞 조각 텍스처를 빌린다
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
            mat.SetBuffer("_DecoInst", buf);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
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

        void OnDestroy()
        {
            foreach (var sr in hidden) if (sr != null) sr.forceRenderingOff = false;
            hidden.Clear();
            foreach (var po in pool) if (po.mat != null) Destroy(po.mat);
            pool.Clear();
            foreach (var m in meshes.Values) if (m != null) Destroy(m);
            meshes.Clear();
            buf?.Release();
            if (taa.isCreated) taa.Dispose();
            if (mats.IsCreated) mats.Dispose();
            if (inst == this) inst = null;
            Status = "";
            Log.Info("미러 그리기 끝");
        }
    }
}
