using System;
using System.Collections.Generic;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 정렬 계획(설계 결정 4). 장면의 렌더러를 Unity 투명 정렬 순서로 줄 세우고,
    /// 맡은 장식만 이어지는 구간마다 구간 렌더러 하나를 둔다.
    /// 같은 (층, 순서, 큐, 거리)에 맡지 않은 렌더러가 붙어 있으면 셰이더 ID 비교로 순서가 정해지므로,
    /// 지킬 수 없는 쪽의 장식은 원래 경로로 내린다.
    /// </summary>
    internal sealed class SortPlan
    {
        public struct Entry
        {
            public Renderer r;
            public int owned;          // 맡은 장식 번호, 아니면 -1
            public bool demoted;
            public byte mask;          // 맡은 장식의 마스크 대상 종류: 0 없음, 1 안쪽, 2 바깥
            public int camMask, unityLayer, sortLayer, order, queue;
            public float dist, z;      // z: 계획을 만든 때의 월드 z (판 시작 때 바뀌었는지 본다)
            public int shaderId, matId, rid;
        }

        public struct Segment
        {
            public int start, count;   // DrawOrder 안의 범위
            public int camMask, unityLayer, sortLayerId, order;
            public float z;
            public bool reliesOnShaderOrder;
        }

        public readonly List<Entry> Entries = new List<Entry>();
        public readonly List<Segment> Segments = new List<Segment>();
        /// <summary>맡은 장식 번호를 그리는 순서대로. 구간은 이 배열의 연속 범위다.</summary>
        public readonly List<int> DrawOrder = new List<int>();
        public readonly HashSet<int> Demoted = new HashSet<int>();

        /// <summary>계획을 만든 때 켜져 있던 카메라들의 cullingMask(정렬해 둠). 판 시작 때 카메라 구성이 바뀌었는지 본다.</summary>
        public int[] CamMasks = new int[0];
        public int Cameras, Renderers, RunsTiedFree, RunsShaderDependent, DemoteIterations, MaskDemoted;
        long[] bounds = new long[0];
        readonly HashSet<long> onBound = new HashSet<long>();

        /// <summary>정렬 위치(정렬층 값, 순서)를 비교 가능한 수 하나로.</summary>
        public static long Key(int layerValue, int order) => ((long)layerValue << 32) + order;
        public int SegShaderId;
        public string ShaderNote = "";

        /// <summary>owned[i]의 렌더러가 맡은 장식 i. ownedSkip은 맡은 장식에 딸려 함께 꺼질 렌더러(마스크·메시).</summary>
        /// <summary>
        /// maskModes[i]: owned[i]가 마스크 대상인지(1 안쪽, 2 바깥). maskBounds: 사용자 범위 마스크의 뒤·앞 위치(Key).
        /// Unity 스프라이트는 뒤 &lt; 위치 ≤ 앞이면 그 마스크를 보고, 우리 구간 렌더러는 그리는 위치 q에서 뒤 ≤ q &lt; 앞이면 본다(MaskProbe 실측):
        /// 같은 정렬 키에서 스프라이트 → 마스크 시작·끝 → 우리 순서다. 그래서 마스크 대상은 경계 위치에 있지 않고, 구간의 그리는 위치와의 사이에 경계가 없을 때만 맡는다.
        /// </summary>
        public void Build(IList<Renderer> owned, HashSet<Renderer> ownedSkip, Camera mainCam, byte[] maskModes, List<long> maskBounds)
        {
            bounds = maskBounds.ToArray();
            Array.Sort(bounds);
            foreach (var b in bounds) onBound.Add(b);
            var cams = Camera.allCameras;
            Cameras = cams.Length;
            CamMasks = new int[cams.Length];
            for (int c = 0; c < cams.Length; c++) CamMasks[c] = cams[c].cullingMask;
            Array.Sort(CamMasks);
            var ownedIndex = new Dictionary<Renderer, int>(owned.Count);
            for (int i = 0; i < owned.Count; i++) ownedIndex[owned[i]] = i;

            Vector3 camPos = mainCam != null ? mainCam.transform.position : Vector3.zero;
            Vector3 camFwd = mainCam != null ? mainCam.transform.forward : Vector3.forward;

            var all = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var r in all)
            {
                if (r == null || !r.gameObject.scene.IsValid() || ownedSkip.Contains(r)) continue;
                int layer = r.gameObject.layer;
                int mask = 0;
                for (int c = 0; c < cams.Length && c < 31; c++)
                    if ((cams[c].cullingMask & (1 << layer)) != 0) mask |= 1 << c;
                if (mask == 0) continue;   // 어느 카메라도 그리지 않음
                var mat = r.sharedMaterial;
                Entries.Add(new Entry
                {
                    r = r,
                    owned = ownedIndex.TryGetValue(r, out int oi) ? oi : -1,
                    mask = oi >= 0 && ownedIndex.ContainsKey(r) && maskModes != null ? maskModes[oi] : (byte)0,
                    camMask = mask,
                    unityLayer = layer,
                    sortLayer = SortingLayer.GetLayerValueFromID(r.sortingLayerID),
                    order = r.sortingOrder,
                    queue = mat != null ? mat.renderQueue : 3000,
                    dist = Vector3.Dot(r.transform.position - camPos, camFwd),
                    z = r.transform.position.z,
                    shaderId = mat != null && mat.shader != null ? mat.shader.GetInstanceID() : 0,
                    matId = mat != null ? mat.GetInstanceID() : 0,
                    rid = r.GetInstanceID(),
                });
            }
            Renderers = Entries.Count;
            Entries.Sort(Compare);

            SegShaderId = ShaderBundle.Draw != null ? ShaderBundle.Draw.GetInstanceID() : 0;
            ShaderNote = SegShaderId == 0 ? "셰이더 없음: 셰이더 순서에 기대는 구간은 전부 내림" : "셰이더 ID 오름차순 가정(미확인)";

            // 내릴 것이 없어질 때까지 구간을 다시 나눈다.
            for (DemoteIterations = 1; DemoteIterations <= 64; DemoteIterations++)
                if (!Pass(final: false)) break;
            Pass(final: true);
        }

        static int Compare(Entry a, Entry b)
        {
            int c;
            if ((c = a.camMask.CompareTo(b.camMask)) != 0) return c;
            if ((c = a.sortLayer.CompareTo(b.sortLayer)) != 0) return c;
            if ((c = a.order.CompareTo(b.order)) != 0) return c;
            if ((c = a.queue.CompareTo(b.queue)) != 0) return c;
            if ((c = b.dist.CompareTo(a.dist)) != 0) return c;   // 먼 것 먼저
            if ((c = a.shaderId.CompareTo(b.shaderId)) != 0) return c;
            if ((c = a.matId.CompareTo(b.matId)) != 0) return c;
            return a.rid.CompareTo(b.rid);
        }

        static bool SameTie(in Entry a, in Entry b) =>
            a.camMask == b.camMask && a.sortLayer == b.sortLayer && a.order == b.order && a.queue == b.queue && a.dist == b.dist;

        bool IsOwned(int i) => Entries[i].owned >= 0 && !Entries[i].demoted;

        /// <summary>구간을 나누고 지킬 수 없는 쪽을 내린다. 내린 것이 있으면 true.</summary>
        bool Pass(bool final)
        {
            bool changed = false;
            if (final) { Segments.Clear(); DrawOrder.Clear(); RunsTiedFree = RunsShaderDependent = 0; }
            int n = Entries.Count;
            int i = 0;
            while (i < n)
            {
                if (!IsOwned(i)) { i++; continue; }
                int s = i;
                while (i < n && IsOwned(i) && Entries[i].unityLayer == Entries[s].unityLayer && Entries[i].camMask == Entries[s].camMask) i++;
                int e = i - 1;   // [s, e] 맡은 장식만 이어진 구간

                bool tiedBefore = s > 0 && !IsOwned(s - 1) && SameTie(Entries[s - 1], Entries[s]);
                bool tiedAfter = e + 1 < n && !IsOwned(e + 1) && SameTie(Entries[e + 1], Entries[e]);

                // 구간 렌더러를 놓을 정렬 키를 고른다. 동점이 없는 키가 있으면 그것을 쓴다.
                int pick = -1; bool relies = false;
                for (int k = s; k <= e; k++)
                {
                    if (k > s && SameTie(Entries[k], Entries[k - 1])) continue;   // 같은 키는 한 번만
                    bool needAfter = tiedBefore && SameTie(Entries[k], Entries[s]);
                    bool needBefore = tiedAfter && SameTie(Entries[k], Entries[e]);
                    if (!needAfter && !needBefore) { pick = k; relies = false; break; }
                    if (pick < 0 && !(needAfter && needBefore) && ShaderOrderOk(k, needAfter, s, e)) { pick = k; relies = true; }
                }

                if (pick < 0)
                {
                    // 지킬 수 없다: 동점인 끝 쪽(적은 쪽) 키의 장식을 내린다.
                    int cntFirst = 0, cntLast = 0;
                    for (int k = s; k <= e && SameTie(Entries[k], Entries[s]); k++) cntFirst++;
                    for (int k = e; k >= s && SameTie(Entries[k], Entries[e]); k--) cntLast++;
                    bool dropFirst = tiedBefore && (!tiedAfter || cntFirst <= cntLast);
                    if (dropFirst) for (int k = s; k < s + cntFirst; k++) Demote(k);
                    else for (int k = e; k > e - cntLast; k--) Demote(k);
                    changed = true;
                    continue;
                }

                // 마스크 대상: 구간이 그려지는 위치에서 보이는 마스크 묶음이 원래와 같아야 한다
                bool maskDrop = false;
                long q = Key(Entries[pick].sortLayer, Entries[pick].order);
                bool qOn = onBound.Contains(q);
                for (int k = s; k <= e; k++)
                {
                    if (Entries[k].mask == 0) continue;
                    long p = Key(Entries[k].sortLayer, Entries[k].order);
                    if (qOn || onBound.Contains(p) || BoundBetween(p, q)) { Demote(k); MaskDemoted++; maskDrop = true; }
                }
                if (maskDrop) { changed = true; continue; }

                if (final)
                {
                    if (tiedBefore || tiedAfter) { if (relies) RunsShaderDependent++; else RunsTiedFree++; }
                    var p = Entries[pick];
                    Segments.Add(new Segment
                    {
                        start = DrawOrder.Count, count = e - s + 1,
                        camMask = p.camMask, unityLayer = p.unityLayer, sortLayerId = p.r.sortingLayerID, order = p.order,
                        z = p.r.transform.position.z,
                        reliesOnShaderOrder = relies,
                    });
                    for (int k = s; k <= e; k++) DrawOrder.Add(Entries[k].owned);
                }
            }
            return changed;
        }

        /// <summary>a와 b 사이(양 끝 제외)에 마스크 경계가 있는지.</summary>
        bool BoundBetween(long a, long b)
        {
            if (a == b || bounds.Length == 0) return false;
            long lo = Math.Min(a, b), hi = Math.Max(a, b);
            int i = Array.BinarySearch(bounds, lo + 1);
            if (i < 0) i = ~i;
            return i < bounds.Length && bounds[i] < hi;
        }

        void Demote(int k)
        {
            var en = Entries[k];
            en.demoted = true;
            Entries[k] = en;
            Demoted.Add(en.owned);
        }

        /// <summary>셰이더 ID 오름차순 가정에서 구간 렌더러가 동점인 맡지 않은 렌더러들의 올바른 쪽에 놓이는지.</summary>
        bool ShaderOrderOk(int k, bool needAfter, int s, int e)
        {
            if (SegShaderId == 0) return false;
            if (needAfter)
            {
                for (int j = s - 1; j >= 0 && SameTie(Entries[j], Entries[k]); j--)
                    if (!(SegShaderId > Entries[j].shaderId)) return false;
            }
            else
            {
                for (int j = e + 1; j < Entries.Count && SameTie(Entries[j], Entries[k]); j++)
                    if (!(SegShaderId < Entries[j].shaderId)) return false;
            }
            return true;
        }
    }
}
