using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 상한 측정(0단계). 판이 도는 동안 고른 이미지 장식을 그리지도, 갱신하지도 않는다.
    /// 화면은 틀리지만 판정·소리·입력·행성·카메라·필터는 건드리지 않는다.
    /// 히트박스가 있거나 다른 장식의 히트박스에 잡히는 장식은 절대 고르지 않는다.
    /// </summary>
    internal static class UpperBound
    {
        public static bool Active;

        static scrDecorationManager manager;
        static List<scrDecoration> keep = new List<scrDecoration>();
        static readonly HashSet<scrDecoration> owned = new HashSet<scrDecoration>();
        static readonly Dictionary<int, bool> moveSkip = new Dictionary<int, bool>();

        struct Hidden
        {
            public scrVisualDecoration deco;
            public bool sprite, mask, meshObj;
        }
        static readonly List<Hidden> hidden = new List<Hidden>();
        // 타일 모양 오브젝트 장식(종류 Floor)에서 끈 렌더러
        static readonly List<(Renderer r, bool was)> hiddenRenderers = new List<(Renderer, bool)>();
        public static int TileObjectCount;

        static AccessTools.FieldRef<scrVisualDecoration, Behaviour> blendRef;

        public static void Patch(HarmonyLib.Harmony h)
        {
            var self = typeof(UpperBound);
            h.Patch(AccessTools.Method(typeof(scrDecorationManager), "LateUpdate"),
                prefix: new HarmonyMethod(self, nameof(SwapPrefix)),
                finalizer: new HarmonyMethod(self, nameof(SwapFinalizer)));
            h.Patch(AccessTools.Method(typeof(scrDecorationManager), "Update"),
                prefix: new HarmonyMethod(self, nameof(SwapPrefix)),
                finalizer: new HarmonyMethod(self, nameof(SwapFinalizer)));
            h.Patch(AccessTools.Method(typeof(ffxMoveDecorationsPlus), nameof(ffxMoveDecorationsPlus.StartEffect), new[] { typeof(scrPlanet) }),
                prefix: new HarmonyMethod(self, nameof(MovePrefix)));
            h.Patch(AccessTools.Method(typeof(scrVisualDecoration), nameof(scrVisualDecoration.SetVisible)),
                postfix: new HarmonyMethod(self, nameof(SetVisiblePostfix)));

            var f = AccessTools.Field(typeof(scrVisualDecoration), "blendModeEffect");
            if (f != null && typeof(Behaviour).IsAssignableFrom(f.FieldType))
                blendRef = AccessTools.FieldRefAccess<scrVisualDecoration, Behaviour>(f);
        }

        /// <summary>장식이 "시제품이 맡을 수 있는" 조건을 만족하는지. 마스크·마스크 대상·특수 블렌드·반복 타일·필터·바닥 붙음·행성 따라감은 뺀다.</summary>
        static bool IsEligible(scrVisualDecoration d) => Ineligible(d) == null;

        /// <summary>맡을 수 없는 이유. 맡을 수 있으면 null.</summary>
        static string Ineligible(scrVisualDecoration d)
        {
            if (d.isMask()) return "마스크";
            if (d.spriteRenderer == null) return "렌더러없음";
            if (d.spriteRenderer.maskInteraction != SpriteMaskInteraction.None) return "마스크대상";
            if (blendRef != null) { var b = blendRef(d); if (b != null && b.enabled) return "특수블렌드"; }
            if (d.repeatX != 1f || d.repeatY != 1f) return "반복타일";
            if (d.stickToFloor) return "바닥붙음";
            if (d.followPlanet != null) return "행성따라감";
            var cfp = d.cfpCache;
            if (cfp != null) foreach (var m in cfp) if (m != null) return "필터";
            return null;
        }

        /// <summary>마지막 판에서 안 끈 장식의 이유별 개수(로그용).</summary>
        public static string LastBreakdown = "";

        public static void Begin(UpperMode mode, bool tileObjects, out int ownedCount, out int visualCount, out int totalCount)
        {
            End();
            ownedCount = visualCount = totalCount = 0;
            manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null) return;
            var all = manager.allDecorations;
            totalCount = all.Count;

            // 다른 장식의 히트박스가 "장식"을 감지할 때 쓰는 충돌체의 주인은 위치가 판정에 쓰이므로 뺀다.
            var detected = new HashSet<scrDecoration>();
            if (manager.hitboxCollidersToDecorations != null)
                foreach (var kv in manager.hitboxCollidersToDecorations) if (kv.Value != null) detected.Add(kv.Value);

            keep.Clear();
            TileObjectCount = 0;
            var reasons = new Dictionary<string, int>();
            void Count(string r) { reasons.TryGetValue(r, out int n); reasons[r] = n + 1; }
            foreach (var d in all)
            {
                if (d == null) { keep.Add(d); continue; }
                if (d is scrVisualDecoration v)
                {
                    visualCount++;
                    string why = v.useHitbox ? "히트박스" : detected.Contains(v) ? "히트박스가감지" : mode == UpperMode.AllImages ? null : Ineligible(v);
                    if (why == null && mode != UpperMode.Off)
                    {
                        owned.Add(v);
                        continue;
                    }
                    Count("이미지:" + (why ?? "대상(끔 판)"));
                }
                else if (d is scrObjectDecoration o)
                {
                    bool isFloor = o.objectType == ObjectDecorationType.Floor;
                    string why = o.useHitbox ? "히트박스" : detected.Contains(o) ? "히트박스가감지" : null;
                    if (isFloor && tileObjects && why == null)
                    {
                        owned.Add(o);
                        TileObjectCount++;
                        continue;
                    }
                    Count("오브젝트:" + o.objectType + (why != null ? "(" + why + ")" : ""));
                }
                else Count("이미지아님:" + d.GetType().Name);
                keep.Add(d);
            }
            var parts = new List<string>();
            foreach (var kv in reasons) parts.Add(kv.Key + " " + kv.Value);
            parts.Sort(string.CompareOrdinal);
            LastBreakdown = string.Join(", ", parts);
            ownedCount = owned.Count - TileObjectCount;   // 이미지 장식만 센다(타일 오브젝트는 따로)
            if (owned.Count == 0) { keep.Clear(); return; }

            var rbuf = new List<Renderer>();
            foreach (var d in owned)
            {
                if (d is scrObjectDecoration od)
                {
                    if (od.floorObject == null) continue;
                    od.floorObject.GetComponentsInChildren(true, rbuf);
                    foreach (var r in rbuf)
                        if (r != null) { hiddenRenderers.Add((r, r.enabled)); r.enabled = false; }
                    continue;
                }
                var v = (scrVisualDecoration)d;
                var h = new Hidden { deco = v };
                if (v.spriteRenderer != null && v.spriteRenderer.enabled) { h.sprite = true; v.spriteRenderer.enabled = false; }
                if (v.spriteMask != null && v.spriteMask.enabled) { h.mask = true; v.spriteMask.enabled = false; }
                if (v.meshRendererObj != null && v.meshRendererObj.activeSelf) { h.meshObj = true; v.meshRendererObj.SetActive(false); }
                hidden.Add(h);
            }
            Active = true;
        }

        public static void End()
        {
            if (!Active && hidden.Count == 0 && hiddenRenderers.Count == 0) { owned.Clear(); keep.Clear(); moveSkip.Clear(); return; }
            Active = false;
            foreach (var h in hidden)
            {
                var v = h.deco;
                if (v == null) continue;   // 장면이 바뀌어 사라짐
                try
                {
                    if (h.sprite && v.spriteRenderer != null) v.spriteRenderer.enabled = true;
                    if (h.mask && v.spriteMask != null) v.spriteMask.enabled = true;
                    if (h.meshObj && v.meshRendererObj != null) v.meshRendererObj.SetActive(true);
                }
                catch (Exception e) { Log.Error("장식 되돌리기", e); }
            }
            hidden.Clear();
            foreach (var (r, was) in hiddenRenderers) if (r != null) r.enabled = was;
            hiddenRenderers.Clear();
            owned.Clear();
            keep.Clear();
            moveSkip.Clear();
            manager = null;
        }

        // 매니저의 Update·LateUpdate 동안만 장식 목록을 "남긴 장식"으로 바꿔 끼운다.
        static void SwapPrefix(scrDecorationManager __instance, out List<scrDecoration> __state)
        {
            __state = null;
            if (!Active || __instance != manager) return;
            __state = __instance.allDecorations;
            __instance.allDecorations = keep;
        }

        static Exception SwapFinalizer(scrDecorationManager __instance, List<scrDecoration> __state, Exception __exception)
        {
            if (__state != null) __instance.allDecorations = __state;
            return __exception;
        }

        // 대상이 전부 끈 장식인 이동 이벤트는 트윈을 만들지 않는다.
        static bool MovePrefix(ffxMoveDecorationsPlus __instance)
        {
            if (!Active) return true;
            int id = __instance.GetInstanceID();
            if (!moveSkip.TryGetValue(id, out bool skip))
            {
                skip = false;
                var mgr = __instance.decManager != null ? __instance.decManager : manager;
                if (mgr != null && __instance.targetTags != null)
                {
                    int n = 0;
                    skip = true;
                    foreach (var d in mgr.GetTaggedDecorations(__instance.targetTags))
                    {
                        n++;
                        if (!owned.Contains(d)) { skip = false; break; }
                    }
                    if (n == 0) skip = false;
                }
                moveSkip[id] = skip;
            }
            return !skip;
        }

        static void SetVisiblePostfix(scrVisualDecoration __instance)
        {
            if (!Active || !owned.Contains(__instance)) return;
            if (__instance.spriteRenderer != null) __instance.spriteRenderer.enabled = false;
            if (__instance.spriteMask != null) __instance.spriteMask.enabled = false;
        }
    }
}
