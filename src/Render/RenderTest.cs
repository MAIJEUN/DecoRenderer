using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 1a 연결 시험: 컴퓨트로 사각형 격자를 계산하고 구간 렌더러 하나로 그린다.
    /// 화면 가운데에 색이 바뀌며 도는 사각형들이 보이면 번들·컴퓨트·그리기·정렬 경로가 모두 동작하는 것이다.
    /// </summary>
    internal sealed class RenderTest : MonoBehaviour
    {
        const int Count = 64;
        ComputeBuffer buf;
        Material mat;
        Mesh mesh;
        Texture2DArray atlas;
        GameObject quadObj;
        int kernel;

        static GameObject host;

        public static bool Running => host != null;

        public static void SetEnabled(bool on)
        {
            if (on == Running) return;
            if (!on) { Destroy(host); host = null; return; }
            if (!ShaderBundle.Load()) { Log.Error("1a 시험: " + ShaderBundle.Error); return; }
            host = new GameObject("DecoRenderer.RenderTest");
            DontDestroyOnLoad(host);
            host.AddComponent<RenderTest>();
        }

        void Awake()
        {
            buf = new ComputeBuffer(Count, DecoInst.Stride, ComputeBufferType.Structured);
            mesh = QuadMesh.Create(Count);
            atlas = MakeTestAtlas();
            mat = new Material(ShaderBundle.Draw) { name = "DecoRenderer.Test" };
            mat.SetBuffer("_DecoInst", buf);
            mat.SetTexture("_DecoAtlas", atlas);
            mat.SetInt("_DecoStart", 0);
            mat.SetInt("_DecoCount", Count);
            mat.SetVector("_DecoTexel", new Vector4(1f / 8, 1f / 8, 8, 8));
            kernel = ShaderBundle.Eval.FindKernel("TestGrid");

            quadObj = new GameObject("DecoRenderer.TestSegment");
            quadObj.transform.SetParent(transform, false);
            quadObj.layer = 7;   // 장식 Default 층과 같은 레이어(장식 SetDepth 참고)
            quadObj.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = quadObj.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.sortingLayerName = "Default";
            r.sortingOrder = 32000;   // 맨 앞
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            r.allowOcclusionWhenDynamic = false;
            MakeOrderTest();
            Log.Info("1a 시험 시작");
        }

        // 재질 ID 순서 시험: 같은 셰이더·같은 정렬 키의 렌더러 둘. 재질 ID가 작은 쪽은 빨강, 큰 쪽은 파랑.
        // "같은 키 안에서 재질 ID 오름차순으로 그린다"가 맞으면 파랑이 위에 보인다.
        ComputeBuffer orderBuf;
        readonly Material[] orderMats = new Material[2];
        GameObject[] orderObjs = new GameObject[2];

        void MakeOrderTest()
        {
            orderBuf = new ComputeBuffer(2, DecoInst.Stride, ComputeBufferType.Structured);
            for (int i = 0; i < 2; i++)
            {
                orderMats[i] = new Material(ShaderBundle.Draw) { name = "DecoRenderer.OrderTest" + i };
                orderMats[i].SetBuffer("_DecoInst", orderBuf);
                orderMats[i].SetTexture("_DecoAtlas", atlas);
                orderMats[i].SetInt("_DecoCount", 1);
                orderMats[i].SetVector("_DecoTexel", new Vector4(1f / 8, 1f / 8, 8, 8));
                var go = new GameObject("DecoRenderer.OrderTest" + i);
                go.transform.SetParent(transform, false);
                go.layer = 7;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = orderMats[i];
                r.sortingLayerName = "Default";
                r.sortingOrder = 32001;
                orderObjs[i] = go;
            }
            int small = orderMats[0].GetInstanceID() < orderMats[1].GetInstanceID() ? 0 : 1;
            orderMats[small].SetInt("_DecoStart", 0);       // 빨강
            orderMats[1 - small].SetInt("_DecoStart", 1);   // 파랑
            Log.Info($"재질 순서 시험: 빨강 재질 ID {orderMats[small].GetInstanceID()}, 파랑 재질 ID {orderMats[1 - small].GetInstanceID()} (파랑이 위면 오름차순)");
        }

        void UpdateOrderTest(Vector3 p, float size)
        {
            var arr = new DecoInst[2];
            for (int i = 0; i < 2; i++)
            {
                float off = i == 0 ? -size * 3f : -size * 1.5f;
                arr[i] = new DecoInst
                {
                    origin = new Vector2(p.x + off, p.y - size * 6f),
                    axisX = new Vector2(size * 4f, 0), axisY = new Vector2(0, size * 4f),
                    z = 0, flags = DecoInst.Visible,
                    color = i == 0 ? new Vector4(1, 0.2f, 0.2f, 1) : new Vector4(0.2f, 0.4f, 1, 1),
                    uvRect = new Vector4(0, 0, 1, 1),
                };
            }
            orderBuf.SetData(arr);
        }

        static Texture2DArray MakeTestAtlas()
        {
            // 쪽 0: 체크무늬, 쪽 1: 가운데가 투명한 원. 점·선형 샘플링 차이가 보이도록 8x8로 작게 만든다.
            const int n = 8;
            var tex = new Texture2DArray(n, n, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                px[y * n + x] = ((x + y) & 1) == 0 ? new Color32(255, 255, 255, 255) : new Color32(60, 60, 60, 255);
            tex.SetPixels32(px, 0);
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                float dx = x - 3.5f, dy = y - 3.5f, d = Mathf.Sqrt(dx * dx + dy * dy);
                px[y * n + x] = d < 4f && d > 2f ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
            }
            tex.SetPixels32(px, 1);
            tex.Apply(false, true);
            return tex;
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            var c = scrController.instance;
            if (c != null && c.camy != null && c.camy.camobj != null) cam = c.camy.camobj;
            if (cam == null) return;
            var p = cam.transform.position;
            float size = cam.orthographic ? cam.orthographicSize * 0.08f : 0.5f;
            var cs = ShaderBundle.Eval;
            cs.SetBuffer(kernel, "_DecoOut", buf);
            cs.SetInt("_DecoCount", Count);
            cs.SetVector("_TestParams", new Vector4(p.x, p.y, Time.time, size));
            cs.Dispatch(kernel, (Count + 63) / 64, 1, 1);
            UpdateOrderTest(p, size);
        }

        void OnDestroy()
        {
            buf?.Release();
            orderBuf?.Release();
            foreach (var m in orderMats) if (m != null) Destroy(m);
            if (mat != null) Destroy(mat);
            if (mesh != null) Destroy(mesh);
            if (atlas != null) Destroy(atlas);
            Log.Info("1a 시험 끝");
        }
    }
}
