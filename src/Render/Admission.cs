using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 입장 심사: 어느 이미지 장식을 GPU 경로가 맡을지 정한다(설계 문서 3장).
    /// 맵을 열 때 한 번 돈다. 곡 중에는 쓰지 않는다.
    /// </summary>
    internal sealed class Admission
    {
        static AccessTools.FieldRef<scrVisualDecoration, Behaviour> blendRef;
        static bool blendRefTried;

        /// <summary>장식 하나만 보고 알 수 있는 제외 이유. 맡을 수 있으면 null. 0단계 측정도 같은 규칙을 쓴다.</summary>
        public static string Basic(scrVisualDecoration d)
        {
            if (!blendRefTried)
            {
                blendRefTried = true;
                var f = AccessTools.Field(typeof(scrVisualDecoration), "blendModeEffect");
                if (f != null && typeof(Behaviour).IsAssignableFrom(f.FieldType))
                    blendRef = AccessTools.FieldRefAccess<scrVisualDecoration, Behaviour>(f);
            }
            if (d.isMask()) return "마스크";
            if (d.spriteRenderer == null) return "렌더러없음";
            // 마스크 대상: 옛 방식은 Unity SpriteMask + 스텐실이라 맡는다(스텐실 시점은 SortPlan이 맞춘다). 새 방식은 알파 마스크 RT라 원래 경로.
            if (d.spriteRenderer.maskInteraction != SpriteMaskInteraction.None && !(ADOBase.controller != null && ADOBase.controller.disableV15Features)) return "마스크대상";
            if (d.spriteRenderer.drawMode != SpriteDrawMode.Simple) return "그리기모드";
            if (blendRef != null) { var b = blendRef(d); if (b != null && b.enabled) return "특수블렌드"; }
            // 반복 타일: 옛 방식(disableV15Features)에서는 Sprites/Tile 재질의 RepeatX/Y로 uv만 곱해 그린다. 그 방식만 맡는다.
            if ((d.repeatX != 1f || d.repeatY != 1f) && !(ADOBase.controller != null && ADOBase.controller.disableV15Features)) return "반복타일";
            var st = d.spriteRenderer.sprite != null ? d.spriteRenderer.sprite.texture : null;
            if (st != null && (Unsupported(st.wrapModeU) || Unsupported(st.wrapModeV))) return "감싸기모드";
            if (d.stickToFloor) return "바닥붙음";
            if (d.syncFloorDepth) return "타일깊이맞춤";
            if (d.followPlanet != null) return "행성따라감";
            var cfp = d.cfpCache;
            if (cfp != null) foreach (var m in cfp) if (m != null) return "필터";
            if (d.meshRendererObj != null && d.meshRendererObj.activeSelf) return "메시경로";
            // GPU 계산이 가정하는 변환 구조: 시차 = 피벗, 자식 → 피벗 바로 아래, 스프라이트 → 자식 아래, 피벗 부모는 회전·크기 없음
            if (d.parallax == null || d.pivotTrans == null || d.parallax.transform != d.pivotTrans) return "구조다름";
            if (d.childTransform == null || d.childTransform.parent != d.pivotTrans) return "구조다름";
            var srT = d.spriteRenderer.transform;
            if (srT != d.childTransform && !srT.IsChildOf(d.childTransform)) return "구조다름";
            var par = d.pivotTrans.parent;
            if (par != null && (Quaternion.Angle(par.rotation, Quaternion.identity) > 0.001f || (par.lossyScale - Vector3.one).sqrMagnitude > 1e-8f)) return "부모변환";
            return null;
        }

        static bool Unsupported(TextureWrapMode m) => m != TextureWrapMode.Clamp && m != TextureWrapMode.Repeat;

        // ---- 맵 단위 정보 ----
        readonly scrDecorationManager mgr;
        readonly HashSet<scrDecoration> detected = new HashSet<scrDecoration>();
        readonly HashSet<scrDecoration> filterTargets = new HashSet<scrDecoration>();
        readonly HashSet<scrDecoration> maskChangeTargets = new HashSet<scrDecoration>();
        readonly Dictionary<scrDecoration, string> moveChange = new Dictionary<scrDecoration, string>();
        readonly Dictionary<string, List<scrDecoration>> tagSetCache = new Dictionary<string, List<scrDecoration>>();

        public readonly List<ffxMoveDecorationsPlus> MoveEvents = new List<ffxMoveDecorationsPlus>();
        public readonly List<string> ForeignPatches = new List<string>();
        /// <summary>곡 중에 마스크가 생기거나 없어지거나 범위가 바뀜: 마스크 대상은 맡지 않는다.</summary>
        public bool MaskRangesUnstable { get; private set; }

        /// <summary>이 장식의 마스크 설정을 곡 중 이벤트가 바꾸는지.</summary>
        public bool MaskMayChange(scrDecoration d) => maskChangeTargets.Contains(d);

        public Admission(scrDecorationManager mgr)
        {
            this.mgr = mgr;
            if (mgr.hitboxCollidersToDecorations != null)
                foreach (var kv in mgr.hitboxCollidersToDecorations) if (kv.Value != null) detected.Add(kv.Value);

            // 조건·히트박스 이벤트처럼 효과 목록 밖에 있는 것까지 잡으려고 장면 전체에서 찾는다.
            var effects = UnityEngine.Object.FindObjectsByType<ffxPlusBase>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var e in effects)
            {
                if (e is ffxMoveDecorationsPlus mv)
                {
                    MoveEvents.Add(mv);
                    if (mv.maskingTypeUsed || mv.maskingTargetUsed || mv.useMaskingDepthUsed || mv.maskingFrontDepthUsed || mv.maskingBackDepthUsed)
                        foreach (var d in Targets(mv))
                        {
                            maskChangeTargets.Add(d);
                            // 마스크가 생기거나 없어지거나 범위가 바뀌면 SortPlan이 맞춘 스텐실 시점이 틀어진다
                            if (mv.maskingTypeUsed || mv.useMaskingDepthUsed || mv.maskingFrontDepthUsed || mv.maskingBackDepthUsed)
                                if (mv.maskingTypeUsed || (d is scrVisualDecoration mvd && mvd.isMask())) MaskRangesUnstable = true;
                        }
                    // 1e 구간 실행이 모르는 변화: 원본 크기(자식 위치가 다음 SetPosition까지 옛 배율을 씀), 배치 종류가 행성·카메라 쪽으로 바뀜
                    if (mv.originalSizeUsed)
                        foreach (var d in Targets(mv)) moveChange[d] = "곡중원본크기";
                    // 깊이가 바뀌면 정렬 위치가 바뀐다: 곡 중 구간 렌더러 사이를 옮기는 대신 원래 경로에 둔다(맵마다 몇 개 수준)
                    if (mv.depthUsed)
                        foreach (var d in Targets(mv)) if (!moveChange.ContainsKey(d)) moveChange[d] = "곡중깊이바뀜";
                    if (mv.movementTypeUsed && mv.movementType != DecPlacementType.LastPosition)
                    {
                        var p = mv.movementType;
                        bool planet = p == DecPlacementType.RedPlanet || p == DecPlacementType.BluePlanet || p == DecPlacementType.GreenPlanet;
                        foreach (var d in Targets(mv))
                        {
                            if (planet) moveChange[d] = "곡중행성배치";
                            else if ((IsCam(p) || IsCam(d.placementType)) && p != d.placementType && !moveChange.ContainsKey(d)) moveChange[d] = "곡중배치바뀜";
                        }
                    }
                }
                else if (e is ffxSetFilterAdvancedPlus fa && fa.targetType == FilterTargetType.Decoration && fa.decorationTag != null)
                {
                    // 게임의 Setup과 같은 조회: 태그 문자열 하나
                    if (mgr.taggedDecorations != null && mgr.taggedDecorations.TryGetValue(fa.decorationTag, out var list))
                        foreach (var d in list) if (d != null) filterTargets.Add(d);
                }
            }
            FindForeignPatches();
        }

        /// <summary>이동 이벤트의 대상. GetTaggedDecorations와 같은 결과(태그 순서대로, 중복 없음)를 태그 묶음별로 캐시한다.</summary>
        public List<scrDecoration> Targets(ffxMoveDecorationsPlus mv)
        {
            var tags = mv.targetTags;
            if (tags == null || tags.Count == 0) return Empty;
            string key = tags.Count == 1 ? tags[0] : string.Join("\n", tags);
            if (tagSetCache.TryGetValue(key, out var hit)) return hit;
            var res = new List<scrDecoration>();
            var seen = tags.Count == 1 ? null : new HashSet<scrDecoration>();
            if (mgr.taggedDecorations != null)
                foreach (var t in tags)
                    if (t != null && mgr.taggedDecorations.TryGetValue(t, out var list))
                        foreach (var d in list)
                            if (seen == null || seen.Add(d)) res.Add(d);
            tagSetCache[key] = res;
            return res;
        }
        static readonly List<scrDecoration> Empty = new List<scrDecoration>();

        static bool IsCam(DecPlacementType p) => p == DecPlacementType.Camera || p == DecPlacementType.CameraAspect;

        /// <summary>제외 이유. 맡을 수 있으면 null.</summary>
        public string Reason(scrDecoration d)
        {
            if (!(d is scrVisualDecoration v)) return "이미지아님:" + d.GetType().Name;
            if (v.useHitbox) return "히트박스";
            if (detected.Contains(v)) return "히트박스가감지";
            var r = Basic(v);
            if (r != null) return r;
            if (filterTargets.Contains(v)) return "필터대상";
            if (maskChangeTargets.Contains(v)) return "곡중마스크바뀜";
            if (v.spriteRenderer.maskInteraction != SpriteMaskInteraction.None && MaskRangesUnstable) return "마스크범위바뀜";
            if (moveChange.TryGetValue(v, out var mc)) return mc;
            return null;
        }

        // 장식 갱신 경로를 다른 모드가 패치했으면 그 동작을 모르므로 맵 전체를 원래 경로로 둔다(특정 모드 이름이 아닌 일반 규칙).
        void FindForeignPatches()
        {
            var watched = new HashSet<Type>
            {
                typeof(scrDecoration), typeof(scrVisualDecoration), typeof(scrDecorationManager),
                typeof(ffxMoveDecorationsPlus), typeof(scrParallax),
            };
            try
            {
                foreach (var m in HarmonyLib.Harmony.GetAllPatchedMethods())
                {
                    if (m.DeclaringType == null || !watched.Contains(m.DeclaringType)) continue;
                    var info = HarmonyLib.Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    foreach (var owner in info.Owners)
                        if (owner != Mod.Id && owner != DiagHitch.HarmonyId) ForeignPatches.Add(m.DeclaringType.Name + "." + m.Name + " (" + owner + ")");
                }
            }
            catch (Exception e) { Log.Error("패치 목록 검사", e); }
        }
    }
}
