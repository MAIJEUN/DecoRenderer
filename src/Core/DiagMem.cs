using System.Text;
using UnityEngine;
using UnityEngine.Profiling;

namespace DecoRenderer
{
    /// <summary>MCP invoke로 부르는 메모리·물체 수 조사. 판을 거듭할수록 느려지는 원인을 찾는 데 쓴다. 읽기만 한다.</summary>
    public static class DiagMem
    {
        public static string Mem()
        {
            var sb = new StringBuilder();
            sb.Append($"GC {System.GC.GetTotalMemory(false) / 1048576}MB 수집 {System.GC.CollectionCount(0)}회, ");
            sb.Append($"Mono 사용 {Profiler.GetMonoUsedSizeLong() / 1048576}MB/힙 {Profiler.GetMonoHeapSizeLong() / 1048576}MB, ");
            sb.Append($"Unity 할당 {Profiler.GetTotalAllocatedMemoryLong() / 1048576}MB, 그래픽 {Profiler.GetAllocatedMemoryForGraphicsDriver() / 1048576}MB\n");
            sb.Append($"물체: GameObject {Count<GameObject>()}, Material {Count<Material>()}, Mesh {Count<Mesh>()}, Texture2D {Count<Texture2D>()}, RenderTexture {Count<RenderTexture>()}, Sprite {Count<Sprite>()}, ");
            sb.Append($"SpriteRenderer {Count<SpriteRenderer>()}, MeshRenderer {Count<MeshRenderer>()}, Camera {Count<Camera>()}, MaterialPropertyBlock -\n");
            sb.Append($"DOTween 트윈 활성 {DG.Tweening.DOTween.TotalActiveTweens()} 재생 {DG.Tweening.DOTween.TotalPlayingTweens()}, 장식 {(scrDecorationManager.instance != null ? scrDecorationManager.instance.allDecorations.Count : -1)}, 누수 고침으로 지운 재질 {LeakFix.Destroyed}");
            return sb.ToString();
        }

        /// <summary>Material을 셰이더·이름별로 묶어 많은 순으로 보여 준다.</summary>
        public static string Materials(int top)
        {
            var d = new System.Collections.Generic.Dictionary<string, int>();
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
            {
                string k = (m.shader != null ? m.shader.name : "-") + " | " + m.name + " | " + m.hideFlags;
                d.TryGetValue(k, out int c); d[k] = c + 1;
            }
            var l = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>(d);
            l.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new StringBuilder($"Material {l.Count}종\n");
            for (int i = 0; i < l.Count && i < top; i++) sb.Append($"{l[i].Value} {l[i].Key}\n");
            return sb.ToString();
        }

        /// <summary>측정용: 전체 GC를 한 번 돌려 걸린 시간과 살아 있는 관리 메모리를 잰다(그 순간 끊김이 생긴다).</summary>
        public static string GcCost()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            sw.Stop();
            long texMem = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Texture>()) texMem += Profiler.GetRuntimeMemorySizeLong(t);
            return $"전체 GC {sw.Elapsed.TotalMilliseconds:0}ms, 살아 있음 {System.GC.GetTotalMemory(false) / 1048576}MB, 힙 {Profiler.GetMonoHeapSizeLong() / 1048576}MB, " +
                   $"Texture2DArray {Count<Texture2DArray>()}, 텍스처 메모리 {texMem / 1048576}MB, 증분 GC {UnityEngine.Scripting.GarbageCollector.isIncremental}";
        }

        /// <summary>GC 횟수, 이 스레드가 지금까지 할당한 바이트, Mono 사용량(공백으로 구분한 숫자).</summary>
        public static string Alloc()
        {
            long a = -1;
            try { a = System.GC.GetAllocatedBytesForCurrentThread(); } catch { }
            return System.GC.CollectionCount(0) + " " + a + " " + Profiler.GetMonoUsedSizeLong();
        }

        static int Count<T>() where T : Object => Resources.FindObjectsOfTypeAll<T>().Length;
    }
}
