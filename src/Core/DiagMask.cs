using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace DecoRenderer
{
    /// <summary>MCP invoke로 부르는 마스크 조사 함수. 게임 상태는 읽기만 하고, 재기용 물체는 만든 뒤 바로 지운다.</summary>
    public static class DiagMask
    {
        /// <summary>지금 맵의 마스크(SpriteMask)와 마스크 대상 설정.</summary>
        public static string Masks(int max)
        {
            var mgr = scrDecorationManager.instance;
            if (mgr == null) return "장식 매니저 없음";
            var sb = new StringBuilder();
            int masks = 0, custom = 0, targets = 0, inside = 0, outside = 0, shown = 0;
            var cutoffs = new Dictionary<float, int>();
            foreach (var d in mgr.allDecorations)
            {
                if (!(d is scrVisualDecoration v)) continue;
                if (v.isMask())
                {
                    masks++;
                    var m = v.spriteMask;
                    if (m == null) continue;
                    if (m.isCustomRangeActive) custom++;
                    cutoffs.TryGetValue(m.alphaCutoff, out int c); cutoffs[m.alphaCutoff] = c + 1;
                    if (shown++ < max)
                        sb.Append($"마스크 '{v.name}' 켜짐 {m.enabled} 층 {SortingLayer.IDToName(m.sortingLayerID)}/{m.sortingOrder} 범위 {(m.isCustomRangeActive ? $"앞 {SortingLayer.IDToName(m.frontSortingLayerID)}/{m.frontSortingOrder} 뒤 {SortingLayer.IDToName(m.backSortingLayerID)}/{m.backSortingOrder}" : "없음")} 자르기 {m.alphaCutoff} 태그 [{string.Join(",", (IEnumerable<string>)v.tags ?? new string[0])}]\n");
                }
                else if (v.spriteRenderer != null && v.spriteRenderer.maskInteraction != SpriteMaskInteraction.None)
                {
                    targets++;
                    if (v.spriteRenderer.maskInteraction == SpriteMaskInteraction.VisibleInsideMask) inside++; else outside++;
                }
            }
            sb.Insert(0, $"마스크 {masks}개 (사용자 범위 {custom}), 마스크 대상 {targets}개 (안쪽 {inside}, 바깥 {outside}), 자르기 값 [{string.Join(" ", Pairs(cutoffs))}]\n");
            return sb.ToString();
        }

        static IEnumerable<string> Pairs(Dictionary<float, int> d) { foreach (var kv in d) yield return kv.Key + ":" + kv.Value; }

        /// <summary>
        /// Unity 스프라이트 마스크가 스텐실을 언제 어떻게 쓰는지 잰다. 층은 모두 Default.
        /// 마스크(가운데 1x1, 정렬 순서 maskOrder, custom이면 앞/뒤 순서 front/back) 하나와 대상 하나(4x4, 정렬 순서 targetOrder)를 그린다.
        /// oursComp &lt; 0이면 대상은 SpriteRenderer(interaction 1=안쪽, 2=바깥), 아니면 StencilProbe 메시(비교 oursComp, 값 oursRef).
        /// 결과: 마스크 안(x=0)과 밖(x=1.5)에 대상이 그려졌는지.
        /// </summary>
        public static string MaskProbe(bool custom, int maskOrder, int front, int back, int targetOrder, int interaction, int oursComp, int oursRef, int count)
        {
            const int R = 64;
            var objs = new List<Object>();
            try
            {
                var white = new Texture2D(16, 16, TextureFormat.RGBA32, false);
                var px = new Color32[256]; for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
                white.SetPixels32(px); white.Apply(); objs.Add(white);
                var sp = Sprite.Create(white, new Rect(0, 0, 16, 16), new Vector2(0.5f, 0.5f), 16, 0, SpriteMeshType.FullRect); objs.Add(sp);
                int def = SortingLayer.NameToID("Default");

                var mgo = new GameObject("DecoRenderer.MaskProbeMask") { layer = 31 }; objs.Add(mgo);
                var mask = mgo.AddComponent<SpriteMask>();
                mask.sprite = sp;
                mask.sortingLayerID = def; mask.sortingOrder = maskOrder;
                mask.isCustomRangeActive = custom;
                mask.frontSortingLayerID = def; mask.frontSortingOrder = front;
                mask.backSortingLayerID = def; mask.backSortingOrder = back;
                for (int extra = 1; extra < count; extra++)   // 같은 자리에 겹친 마스크
                {
                    var g2 = Object.Instantiate(mgo); objs.Add(g2);
                }

                var tgo = new GameObject("DecoRenderer.MaskProbeTarget") { layer = 31 }; objs.Add(tgo);
                tgo.transform.localScale = new Vector3(4f, 4f, 1f);
                if (oursComp < 0)
                {
                    var sr = tgo.AddComponent<SpriteRenderer>();
                    sr.sprite = sp; sr.color = Color.red;
                    sr.sortingLayerID = def; sr.sortingOrder = targetOrder;
                    sr.maskInteraction = interaction == 1 ? SpriteMaskInteraction.VisibleInsideMask : interaction == 2 ? SpriteMaskInteraction.VisibleOutsideMask : SpriteMaskInteraction.None;
                }
                else
                {
                    if (ShaderBundle.Probe == null) { ShaderBundle.Load(); if (ShaderBundle.Probe == null) return "조사 셰이더 없음"; }
                    var mesh = new Mesh();
                    mesh.vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(0.5f, 0.5f), new Vector3(-0.5f, 0.5f) };
                    mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                    objs.Add(mesh);
                    var mat = new Material(ShaderBundle.Probe); objs.Add(mat);
                    mat.SetColor("_Color", Color.red);
                    mat.SetInt("_StencilComp", oursComp); mat.SetInt("_StencilRef", oursRef);
                    tgo.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = tgo.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = mat; mr.sortingLayerID = def; mr.sortingOrder = targetOrder;
                }

                var cgo = new GameObject("DecoRenderer.MaskProbeCam"); objs.Add(cgo);
                var cam = cgo.AddComponent<Camera>();
                cam.enabled = false; cam.orthographic = true; cam.orthographicSize = 2f; cam.aspect = 1f;
                cam.cullingMask = 1 << 31; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0, 0, 0, 0);
                cam.transform.position = new Vector3(0, 0, -10);
                var rt = RenderTexture.GetTemporary(R, R, 24, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt; cam.aspect = 1f;
                cam.Render();
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var read = new Texture2D(R, R, TextureFormat.RGBA32, false); objs.Add(read);
                read.ReadPixels(new Rect(0, 0, R, R), 0, 0); read.Apply();
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                var o = read.GetPixels32();
                bool In = o[(R / 2) * R + R / 2].a > 0, Out = o[(R / 2) * R + R / 2 + R * 3 / 8].a > 0;   // x=0, x=1.5
                return $"{(In ? "안O" : "안X")} {(Out ? "밖O" : "밖X")}";
            }
            finally
            {
                foreach (var ob in objs) if (ob != null) Object.Destroy(ob);
            }
        }
    }
}
