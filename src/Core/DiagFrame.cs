using System.Collections;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>조사용: 프레임마다 메인 스레드가 첫 Update부터 프레임 끝까지 쓴 시간을 잰다. CPU와 GPU 중 어디가 막히는지 가른다.</summary>
    [DefaultExecutionOrder(-32000)]
    public sealed class DiagFrame : MonoBehaviour
    {
        static DiagFrame inst;
        float t0; double sum, waitSum; int frames; float lastEnd;

        /// <summary>재기 시작하거나(이미 있으면 값 초기화) 지금까지 평균을 돌려준다.</summary>
        public static string Read()
        {
            if (inst == null)
            {
                var go = new GameObject("DecoRenderer.DiagFrame") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(go);
                inst = go.AddComponent<DiagFrame>();
                return "시작";
            }
            string s = inst.frames > 0 ? $"프레임 {inst.frames}, 메인 스레드 Update~프레임 끝 {inst.sum / inst.frames:0.00}ms, 프레임 끝~다음 Update {inst.waitSum / inst.frames:0.00}ms" : "프레임 없음";
            inst.sum = 0; inst.waitSum = 0; inst.frames = 0;
            return s;
        }

        void Start() { StartCoroutine(End()); }

        void Update()
        {
            t0 = Time.realtimeSinceStartup;
            if (lastEnd > 0f) waitSum += (t0 - lastEnd) * 1000.0;
        }

        IEnumerator End()
        {
            var w = new WaitForEndOfFrame();
            while (true)
            {
                yield return w;
                lastEnd = Time.realtimeSinceStartup;
                sum += (lastEnd - t0) * 1000.0;
                frames++;
            }
        }
    }
}
