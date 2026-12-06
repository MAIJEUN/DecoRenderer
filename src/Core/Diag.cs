using System.Text;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>MCP invoke로 부르는 조사용 함수. 게임 상태를 읽기만 한다.</summary>
    public static class Diag
    {
        /// <summary>반복 타일 장식의 렌더러·재질·텍스처 상태.</summary>
        public static string Repeat(int max)
        {
            var mgr = scrDecorationManager.instance;
            if (mgr == null) return "장식 매니저 없음";
            var sb = new StringBuilder();
            var ctrl = ADOBase.controller;
            sb.Append($"disableV15Features={(ctrl != null && ctrl.disableV15Features)}\n");
            int total = 0, shown = 0;
            Shader shaderDone = null;
            foreach (var d in mgr.allDecorations)
            {
                if (!(d is scrVisualDecoration v) || (v.repeatX == 1f && v.repeatY == 1f)) continue;
                total++;
                if (shown >= max) continue;
                shown++;
                var sr = v.spriteRenderer;
                var mat = sr != null ? sr.sharedMaterial : null;
                var sp = sr != null ? sr.sprite : null;
                var tex = sp != null ? sp.texture : null;
                sb.Append($"'{v.name}' repeat {v.repeatX}x{v.repeatY} visible {v.GetVisible()} srEnabled {(sr != null && sr.enabled)} drawMode {(sr != null ? sr.drawMode.ToString() : "-")} size {(sr != null ? sr.size.ToString("G6") : "-")} order {(sr != null ? sr.sortingOrder : 0)}\n");
                if (mat != null)
                {
                    sb.Append($"  shader '{mat.shader.name}' kw [{string.Join(",", mat.shaderKeywords)}]");
                    foreach (var p in new[] { "_RepeatX", "_RepeatY", "_Tile", "_Opacity" })
                        if (mat.HasProperty(p)) sb.Append($" {p}={(p == "_Tile" ? mat.GetVector(p).ToString("G6") : mat.GetFloat(p).ToString("G6"))}");
                    if (mat.HasProperty("_Color")) sb.Append($" _Color={mat.GetColor("_Color")}");
                    sb.Append($" srColor={sr.color}\n");
                    if (shaderDone != mat.shader)
                    {
                        shaderDone = mat.shader;
                        var sh = mat.shader;
                        sb.Append("  props:");
                        for (int i = 0; i < sh.GetPropertyCount(); i++) sb.Append($" {sh.GetPropertyName(i)}:{sh.GetPropertyType(i)}");
                        sb.Append($" passes {sh.passCount}\n");
                    }
                }
                if (sp != null)
                    sb.Append($"  sprite rect {sp.rect} texRect {sp.textureRect} pivot {sp.pivot} ppu {sp.pixelsPerUnit} packed {sp.packed} uv [{string.Join(" ", sp.uv)}]\n");
                if (tex != null)
                    sb.Append($"  tex '{tex.name}' {tex.width}x{tex.height} wrap {tex.wrapModeU}/{tex.wrapModeV} filter {tex.filterMode} mip {tex.mipmapCount}\n");
                if (v.meshRendererObj != null) sb.Append($"  meshObj active {v.meshRendererObj.activeSelf}\n");
            }
            sb.Insert(0, $"반복 타일 장식 {total}개\n");
            return sb.ToString();
        }

        /// <summary>카메라마다 붙은 컴포넌트와 렌더 콜백, 명령 버퍼. 원래 그림이 두 번 그릴 때마다 달라지는 원인을 찾는 데 쓴다.</summary>
        public static string Cameras()
        {
            var sb = new StringBuilder();
            const System.Reflection.BindingFlags BF = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var cam in Camera.allCameras)
            {
                sb.Append($"카메라 '{cam.name}' depth {cam.depth} mask {cam.cullingMask:X} clear {cam.clearFlags} target {(cam.targetTexture != null ? cam.targetTexture.name : "화면")} 명령버퍼 {cam.commandBufferCount}\n");
                foreach (var mb in cam.GetComponents<MonoBehaviour>())
                {
                    if (mb == null) continue;
                    var t = mb.GetType();
                    var cbs = new System.Collections.Generic.List<string>();
                    foreach (var m in new[] { "OnPreCull", "OnPreRender", "OnPostRender", "OnRenderImage", "OnRenderObject", "OnWillRenderObject", "LateUpdate" })
                        if (t.GetMethod(m, BF) != null) cbs.Add(m);
                    sb.Append($"  {t.FullName} enabled {mb.enabled} [{string.Join(",", cbs)}]\n");
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// Sprites/Tile 셰이더가 반복을 어떻게 그리는지 잰다. 칸마다 (u,v)를 색으로 넣은 64x64 점 샘플 텍스처를
        /// 1x1 단위 스프라이트로 만들어 반복 (rx, ry)로 그리고, 화면 8x8 단위를 128x128로 읽는다.
        /// 스프라이트를 x 위치 px에 두어 원래 사각형이 화면 밖일 때 잘리는지도 본다.
        /// </summary>
        public static string TileProbe(float rx, float ry, float px)
        {
            var sh = Shader.Find("Sprites/Tile");
            if (sh == null) return "Sprites/Tile 없음";
            const int T = 64, R = 128;
            var tex = new Texture2D(T, T, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            var px32 = new Color32[T * T];
            for (int y = 0; y < T; y++) for (int x = 0; x < T; x++) px32[y * T + x] = new Color32((byte)(x * 4), (byte)(y * 4), 128, 255);
            tex.SetPixels32(px32); tex.Apply();
            var sp = Sprite.Create(tex, new Rect(0, 0, T, T), new Vector2(0.5f, 0.5f), T, 0, SpriteMeshType.FullRect);
            var go = new GameObject("DecoRenderer.TileProbe") { layer = 31 };
            go.transform.position = new Vector3(px, 0f, 0f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sp;
            var mat = new Material(sh);
            mat.SetFloat("RepeatX", rx); mat.SetFloat("RepeatY", ry);
            sr.sharedMaterial = mat;
            var cgo = new GameObject("DecoRenderer.TileProbeCam");
            var cam = cgo.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true; cam.orthographicSize = 4f; cam.aspect = 1f;
            cam.cullingMask = 1 << 31; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.transform.position = new Vector3(0, 0, -10);
            var rt = RenderTexture.GetTemporary(R, R, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.aspect = 1f;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var read = new Texture2D(R, R, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, R, R), 0, 0); read.Apply();
            RenderTexture.active = prev;
            var o = read.GetPixels32();
            int x0 = R, y0 = R, x1 = -1, y1 = -1, cnt = 0;
            for (int y = 0; y < R; y++) for (int x = 0; x < R; x++) if (o[y * R + x].a > 0) { cnt++; if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            var sb = new StringBuilder();
            float W(int p) => (p + 0.5f) / R * 8f - 4f;   // 픽셀 중심의 월드 좌표
            sb.Append($"반복 {rx}x{ry}, 위치 x={px}: 그려진 픽셀 {cnt}");
            if (cnt > 0)
            {
                sb.Append($", 월드 범위 x {W(x0):0.###}..{W(x1):0.###}, y {W(y0):0.###}..{W(y1):0.###}\n");
                // 가로 한 줄(y=화면 가운데)과 세로 한 줄에서 텍셀 번호를 읽는다: (월드 좌표 → 텍셀 x)
                int my = R / 2, mx = Mathf.Clamp(R / 2 + Mathf.RoundToInt(px / 8f * R), 0, R - 1);
                sb.Append("  가로(y=0): ");
                for (int x = 0; x < R; x += 4) { var c = o[my * R + x]; sb.Append(c.a > 0 ? $"{W(x):0.##}:{c.r / 4} " : ""); }
                sb.Append("\n  세로: ");
                for (int y = 0; y < R; y += 4) { var c = o[y * R + mx]; sb.Append(c.a > 0 ? $"{W(y):0.##}:{c.g / 4} " : ""); }
            }
            sb.Append($"\n  스프라이트 bounds {sr.bounds.center:G4} 크기 {sr.bounds.size:G4}");
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(read); Object.Destroy(go); Object.Destroy(cgo); Object.Destroy(mat); Object.Destroy(sp); Object.Destroy(tex);
            return sb.ToString();
        }
    }
}
