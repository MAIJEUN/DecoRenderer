using System.Collections.Generic;
using System.Text;
using BlendModes;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>MCP invoke로 부르는 특수 블렌드(BlendModes) 조사 함수.</summary>
    public static class DiagBlend
    {
        static readonly List<BlendModeEffect> turnedOff = new List<BlendModeEffect>();

        /// <summary>지금 맵의 특수 블렌드 장식: 모드별 개수, 셰이더, 패스.</summary>
        public static string Blends(int max)
        {
            var mgr = scrDecorationManager.instance;
            if (mgr == null) return "장식 매니저 없음";
            var sb = new StringBuilder();
            var modes = new Dictionary<string, int>();
            var shaders = new Dictionary<string, int>();
            int total = 0, visible = 0, shown = 0;
            var passDone = new HashSet<Shader>();
            foreach (var d in mgr.allDecorations)
            {
                if (!(d is scrVisualDecoration v) || v.blendModeEffect == null || !v.blendModeEffect.enabled) continue;
                total++;
                var e = v.blendModeEffect;
                var sr = v.spriteRenderer;
                bool vis = sr != null && sr.enabled && sr.isVisible;
                if (vis) visible++;
                string key = $"{e.BlendMode}/{e.RenderMode}/통합{e.UnifiedGrabEnabled}/마스크{e.MaskMode}";
                modes.TryGetValue(key, out int c); modes[key] = c + 1;
                var mat = sr != null ? sr.sharedMaterial : null;
                string sh = mat != null ? mat.shader.name : "-";
                shaders.TryGetValue(sh, out int c2); shaders[sh] = c2 + 1;
                if (mat != null && passDone.Add(mat.shader))
                {
                    sb.Append($"셰이더 '{sh}' 패스 {mat.passCount}:");
                    for (int i = 0; i < mat.passCount; i++)
                        sb.Append($" [{i} '{mat.GetPassName(i)}' LightMode={mat.shader.FindPassTagValue(i, new UnityEngine.Rendering.ShaderTagId("LightMode")).name}]");
                    sb.Append($" 키워드 [{string.Join(",", mat.shaderKeywords)}] 공유 {e.ShareMaterial}\n");
                }
                if (shown++ < max)
                    sb.Append($"'{v.name}' {key} 보임 {vis} 순서 {(sr != null ? SortingLayer.IDToName(sr.sortingLayerID) + "/" + sr.sortingOrder : "-")} 크기 {(sr != null ? sr.bounds.size.ToString("G4") : "-")}\n");
            }
            sb.Insert(0, $"특수 블렌드 {total}개 (지금 보임 {visible})\n모드: {string.Join(", ", Pairs(modes))}\n셰이더: {string.Join(", ", Pairs(shaders))}\n");
            return sb.ToString();
        }

        /// <summary>측정용: 켜진 특수 블렌드를 모두 끄거나(true) 끈 것을 되돌린다(false). 레벨은 건드리지 않는다.</summary>
        public static string Off(bool off)
        {
            if (off)
            {
                var mgr = scrDecorationManager.instance;
                if (mgr == null) return "장식 매니저 없음";
                foreach (var d in mgr.allDecorations)
                    if (d is scrVisualDecoration v && v.blendModeEffect != null && v.blendModeEffect.enabled)
                    { v.blendModeEffect.enabled = false; turnedOff.Add(v.blendModeEffect); }
                return $"끔 {turnedOff.Count}";
            }
            int n = 0;
            foreach (var e in turnedOff) if (e != null) { e.enabled = true; n++; }
            turnedOff.Clear();
            return $"되돌림 {n}";
        }

        static IEnumerable<string> Pairs(Dictionary<string, int> d) { foreach (var kv in d) yield return kv.Key + ":" + kv.Value; }
    }
}
