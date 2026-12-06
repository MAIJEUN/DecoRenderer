using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace DecoRenderer
{
    /// <summary>
    /// 작은 텍스처(한 변 MaxSide 이하)를 쪽 배열(RenderTexture Tex2DArray)에 GPU 복사로 모은다(설계 결정 5).
    /// 원본과 같은 GraphicsFormat으로 만들어 바이트 그대로 복사한다. 큰 텍스처·복사할 수 없는 형식은 원본을 그대로 쓴다.
    /// </summary>
    internal sealed class Atlas : IDisposable
    {
        public const int MaxSide = 2048;

        public struct Slot
        {
            public int array;       // 쪽 배열 번호, 원본 그대로면 -1
            public int page;
            public Vector4 uv;      // 텍스처 전체가 차지하는 UV 사각형 (xy 시작, zw 크기)
        }

        public readonly List<RenderTexture> Arrays = new List<RenderTexture>();
        public int PageSize { get; private set; }
        public int Pages, Packed, Skipped;
        public long Bytes;
        public string Note = "";

        readonly Dictionary<int, Slot> slots = new Dictionary<int, Slot>();

        public bool TryGet(Texture tex, out Slot s) => slots.TryGetValue(tex.GetInstanceID(), out s);

        struct Item { public Texture2D tex; public int w, h, page, x, y; }

        public static Atlas Build(IEnumerable<Texture2D> textures, long maxBytes)
        {
            var a = new Atlas();
            a.PageSize = Math.Min(4096, SystemInfo.maxTextureSize);
            if (SystemInfo.copyTextureSupport == UnityEngine.Rendering.CopyTextureSupport.None) { a.Note = "GPU 복사 미지원"; return a; }

            // 형식별로 묶는다 (복사는 같은 형식끼리만 된다).
            var groups = new Dictionary<GraphicsFormat, List<Item>>();
            var seen = new HashSet<int>();
            foreach (var t in textures)
            {
                if (t == null || !seen.Add(t.GetInstanceID())) continue;
                if (t.width > MaxSide || t.height > MaxSide || t.mipmapCount > 1) { a.Skipped++; continue; }
                var gf = t.graphicsFormat;
                if (!SystemInfo.IsFormatSupported(gf, GraphicsFormatUsage.Render)) { a.Skipped++; continue; }
                if (!groups.TryGetValue(gf, out var list)) groups[gf] = list = new List<Item>();
                list.Add(new Item { tex = t, w = t.width, h = t.height });
            }

            // 메모리 상한: 넘으면 큰 것부터 원본 경로로 돌린다.
            foreach (var kv in groups)
            {
                var items = kv.Value;
                items.Sort((p, q) => (q.w * q.h).CompareTo(p.w * p.h));
                int bpp = Math.Max(1, (int)GraphicsFormatUtility.GetBlockSize(kv.Key));
                int pages;
                while (true)
                {
                    pages = Pack(items, a.PageSize);
                    long bytes = (long)pages * a.PageSize * a.PageSize * bpp;
                    if (a.Bytes + bytes <= maxBytes || items.Count == 0) { a.Bytes += bytes; break; }
                    items.RemoveAt(0);
                    a.Skipped++;
                }
                if (items.Count == 0) continue;

                var desc = new RenderTextureDescriptor(a.PageSize, a.PageSize)
                {
                    graphicsFormat = kv.Key,
                    depthStencilFormat = GraphicsFormat.None,
                    dimension = UnityEngine.Rendering.TextureDimension.Tex2DArray,
                    volumeDepth = pages,
                    msaaSamples = 1,
                    useMipMap = false,
                    autoGenerateMips = false,
                };
                var rt = new RenderTexture(desc) { name = "DecoRenderer.Atlas." + kv.Key, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                rt.Create();
                int idx = a.Arrays.Count;
                a.Arrays.Add(rt);
                a.Pages += pages;
                float inv = 1f / a.PageSize;
                foreach (var it in items)
                {
                    Graphics.CopyTexture(it.tex, 0, 0, 0, 0, it.w, it.h, rt, it.page, 0, it.x, it.y);
                    a.slots[it.tex.GetInstanceID()] = new Slot { array = idx, page = it.page, uv = new Vector4(it.x * inv, it.y * inv, it.w * inv, it.h * inv) };
                    a.Packed++;
                }
            }
            return a;
        }

        /// <summary>선반 채우기. 높이 내림차순으로 줄을 채운다. 쓴 쪽 수를 돌려준다.</summary>
        static int Pack(List<Item> items, int size)
        {
            var order = new List<int>(items.Count);
            for (int i = 0; i < items.Count; i++) order.Add(i);
            order.Sort((p, q) => items[q].h != items[p].h ? items[q].h.CompareTo(items[p].h) : items[q].w.CompareTo(items[p].w));
            int page = 0, x = 0, y = 0, shelf = 0;
            bool any = false;
            foreach (int i in order)
            {
                var it = items[i];
                if (x + it.w > size) { x = 0; y += shelf; shelf = 0; }
                if (y + it.h > size) { page++; x = 0; y = 0; shelf = 0; }
                it.page = page; it.x = x; it.y = y;
                items[i] = it;
                x += it.w; shelf = Math.Max(shelf, it.h);
                any = true;
            }
            return any ? page + 1 : 0;
        }

        public void Dispose()
        {
            foreach (var rt in Arrays) if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
            Arrays.Clear();
            slots.Clear();
        }
    }
}
