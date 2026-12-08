using System.Collections;
using System.Diagnostics;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 조사용: 프레임마다 메인 스레드 시간을 나눠 잰다. CPU와 GPU 중 어디가 막히는지, CPU면 스크립트와 렌더링 중 어디인지 가른다.
    /// 스크립트 = 첫 Update ~ 마지막 LateUpdate, 렌더링 = 마지막 LateUpdate ~ 프레임 끝(컬링·그리기 제출·카메라 필터),
    /// 나머지 = 프레임 끝 ~ 다음 Update(화면 넘기기·GPU 대기·입력·FixedUpdate).
    /// </summary>
    [DefaultExecutionOrder(-32000)]
    public sealed class DiagFrame : MonoBehaviour
    {
        static DiagFrame inst;
        long t0, lastEnd; double sum, waitSum, scriptSum, renderSum; int frames;
        internal long lateEnd;
        static readonly double toMs = 1000.0 / Stopwatch.Frequency;

        /// <summary>재기 시작하거나(이미 있으면 값 초기화) 지금까지 평균을 돌려준다.</summary>
        public static string Read()
        {
            if (inst == null)
            {
                var go = new GameObject("DecoRenderer.DiagFrame") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(go);
                inst = go.AddComponent<DiagFrame>();
                go.AddComponent<DiagFrameLate>().owner = inst;
                return "시작";
            }
            int f = inst.frames;
            string s = f > 0 ? $"프레임 {f}, 메인 스레드 Update~프레임 끝 {inst.sum / f:0.00}ms, 프레임 끝~다음 Update {inst.waitSum / f:0.00}ms, 스크립트 {inst.scriptSum / f:0.00}ms, 렌더링 {inst.renderSum / f:0.00}ms" : "프레임 없음";
            inst.sum = 0; inst.waitSum = 0; inst.scriptSum = 0; inst.renderSum = 0; inst.frames = 0;
            return s;
        }

        void Start() { StartCoroutine(End()); }

        void Update()
        {
            t0 = Stopwatch.GetTimestamp();
            if (lastEnd > 0) waitSum += (t0 - lastEnd) * toMs;
        }

        IEnumerator End()
        {
            var w = new WaitForEndOfFrame();
            while (true)
            {
                yield return w;
                long prevEnd = lastEnd;
                lastEnd = Stopwatch.GetTimestamp();
                if (t0 == 0) continue;
                sum += (lastEnd - t0) * toMs;
                if (lateEnd > t0) { scriptSum += (lateEnd - t0) * toMs; renderSum += (lastEnd - lateEnd) * toMs; }
                frames++;
                if (prevEnd > 0 && prevEnd < t0)
                    DiagHitch.OnFrame((float)((lastEnd - prevEnd) * toMs), lateEnd > t0 ? (float)((lateEnd - t0) * toMs) : 0f, lateEnd > t0 ? (float)((lastEnd - lateEnd) * toMs) : 0f, (float)((t0 - prevEnd) * toMs));
            }
        }
    }

    /// <summary>DiagFrame용: 모든 LateUpdate가 끝난 시각을 남긴다.</summary>
    [DefaultExecutionOrder(32000)]
    public sealed class DiagFrameLate : MonoBehaviour
    {
        internal DiagFrame owner;
        void LateUpdate() { if (owner != null) owner.lateEnd = Stopwatch.GetTimestamp(); }
    }
}
